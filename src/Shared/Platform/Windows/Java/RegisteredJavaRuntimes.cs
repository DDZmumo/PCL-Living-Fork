// LF WindowsJavaDiscovery.cs, original repository LICENCE.
using System.Security;
using Microsoft.Win32;

namespace PCLCS.Platform;

internal static class RegisteredJavaRuntimes {
    private static readonly (string Key, string Value, string Suffix)[] RegistrationLocations = [
        (@"SOFTWARE\JavaSoft\Java Development Kit", "JavaHome", ""),
        (@"SOFTWARE\JavaSoft\Java Runtime Environment", "JavaHome", ""),
        (@"SOFTWARE\JavaSoft\JDK", "JavaHome", ""),
        (@"SOFTWARE\JavaSoft\JRE", "JavaHome", ""),
        (@"SOFTWARE\Eclipse Adoptium\JDK", "Path", @"hotspot\MSI"),
        (@"SOFTWARE\Eclipse Adoptium\JRE", "Path", @"hotspot\MSI"),
        (@"SOFTWARE\Eclipse Foundation\JDK", "Path", @"hotspot\MSI"),
        (@"SOFTWARE\AdoptOpenJDK\JDK", "Path", @"hotspot\MSI"),
        (@"SOFTWARE\AdoptOpenJDK\JRE", "Path", @"hotspot\MSI"),
        (@"SOFTWARE\AdoptOpenJDK\JDK", "Path", @"openj9\MSI"),
        (@"SOFTWARE\AdoptOpenJDK\JRE", "Path", @"openj9\MSI"),
        (@"SOFTWARE\Microsoft\JDK", "Path", @"hotspot\MSI"),
        (@"SOFTWARE\Azul Systems\Zulu", "InstallationPath", ""),
        (@"SOFTWARE\BellSoft\Liberica", "InstallationPath", ""),
        (@"SOFTWARE\Semeru\JDK", "Path", @"openj9\MSI"),
        (@"SOFTWARE\Semeru\JRE", "Path", @"openj9\MSI")
    ];

    internal static IEnumerable<string> Read(CancellationToken token) {
        token.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows()) return Array.Empty<string>();
        var homes = new List<string>();
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser }) {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 }) {
                token.ThrowIfCancellationRequested();
                try {
                    using RegistryKey root = RegistryKey.OpenBaseKey(hive, view);
                    foreach (var (key, value, suffix) in RegistrationLocations) {
                        token.ThrowIfCancellationRequested();
                        try {
                            using RegistryKey? installation = root.OpenSubKey(key);
                            if (installation is null) continue;
                            foreach (string version in installation.GetSubKeyNames()) {
                                token.ThrowIfCancellationRequested();
                                string subkey = suffix.Length == 0 ? version : version + "\\" + suffix;
                                using RegistryKey? entry = installation.OpenSubKey(subkey);
                                if (entry?.GetValue(value) is string home) homes.Add(home);
                            }
                        } catch (Exception ex) when (ex is IOException or SecurityException or UnauthorizedAccessException) {
                            // Another installer may remove/update this registration while scanning.
                        }
                    }
                } catch (Exception ex) when (ex is IOException or SecurityException or UnauthorizedAccessException) {
                    // The other registry view and the filesystem search remain available.
                }
            }
        }
        return homes;
    }

}

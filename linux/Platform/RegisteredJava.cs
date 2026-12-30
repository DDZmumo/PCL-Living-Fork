// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace PCLLF.Desktop.Platform;

// Optional system registrations supplement JAVA_HOME, PATH and on-disk bundles.
// Only return directories; validation and probing stay in JavaDiscovery.
public static class RegisteredJava
{
    public static async Task<IReadOnlyList<string>> Homes(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (OperatingSystem.IsWindows()) return WindowsHomes(token);
        const string javaHome = "/usr/libexec/java_home";
        if (!OperatingSystem.IsMacOS() || !File.Exists(javaHome)) return [];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            using var process = Process.Start(new ProcessStartInfo(javaHome) {
                ArgumentList = { "-F" }, UseShellExecute = false,
                RedirectStandardError = true, RedirectStandardOutput = true
            });
            if (process == null) return [];
            try
            {
                var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
                var error = process.StandardError.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
                var home = (await output).Trim();
                await error;
                return process.ExitCode == 0 && Directory.Exists(home) ? [home] : [];
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill();
                token.ThrowIfCancellationRequested();
                return [];
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return [];
        }
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<string> WindowsHomes(CancellationToken token)
    {
        var homes = new List<string>();
        foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
        foreach (var group in new[] { "JDK", "JRE", "Java Development Kit", "Java Runtime Environment" })
        {
            try
            {
                using var root = hive.OpenSubKey(@"SOFTWARE\JavaSoft\" + group);
                if (root == null) continue;
                foreach (var version in root.GetSubKeyNames())
                {
                    token.ThrowIfCancellationRequested();
                    using var key = root.OpenSubKey(version);
                    if (key?.GetValue("JavaHome") is string home) homes.Add(home.Trim('"'));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // An unavailable key does not make the other registrations unusable.
            }
        }
        return homes;
    }
}

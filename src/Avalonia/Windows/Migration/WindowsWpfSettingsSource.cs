// SPDX-License-Identifier: MPL-2.0
using Microsoft.Win32;
using System.Runtime.Versioning;
using PCLLF.Desktop.Platform;
using static PCLLF.Desktop.Platform.WpfSettingsSource;

namespace PCLLF.Host.Windows;

internal sealed class WindowsWpfSettingsSource : IWpfSettingsSource
{
    public WpfSettingsSnapshot? Read(string? location = null)
    {
        if (!OperatingSystem.IsWindows()) return null;
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PCLLF_PREVIEW_HOME")))
            return ReadIsolated(location);
        return ReadWindows(location);
    }

    [SupportedOSPlatform("windows")]
    private static WpfSettingsSnapshot? ReadWindows(string? location)
    {
        using var shared = Open(Shared);
        using var fork = Open(Fork);
        using var legacy = Open(Legacy);
        return ReadSnapshot(location, AppContext.BaseDirectory, Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            (folder, key) => ReadValue(folder switch { Shared => shared, Fork => fork, Legacy => legacy, _ => null }, key));
    }

    [SupportedOSPlatform("windows")]
    private static RegistryKey? Open(string folder)
    {
        try { return Registry.CurrentUser.OpenSubKey(@"Software\" + folder, writable: false); }
        catch (Exception e) when (Unavailable(e)) { return null; }
    }

    [SupportedOSPlatform("windows")]
    private static string? ReadValue(RegistryKey? key, string name)
    {
        try
        {
            var value = key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            return value is string { Length: <= MaxBytes } text ? text : null;
        }
        catch (Exception e) when (Unavailable(e)) { return null; }
    }
}

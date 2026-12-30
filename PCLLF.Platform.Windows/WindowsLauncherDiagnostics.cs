// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using System.Runtime.InteropServices;
using MeloongCore;

namespace PCLCS.Platform;

public static class WindowsLauncherDiagnostics {
    public static LauncherEnvironmentFacts Read(string channel) {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        string? shell = RegistryUtils.TryRead($@"HKEY_CURRENT_USER\Software\{LfRegistryStorage.Folder}", "UiShellStyle", 1)?.ToString() switch {
            "0" => "经典界面", "1" => "现代工作台", _ => null
        };
        return new(channel, shell, GetPhysicallyInstalledSystemMemory(out ulong memory) ? memory : null,
            OperatingSystem.IsWindowsVersionAtLeast(10, 0, 14393) ? GetDpiForSystem() : null);
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPhysicallyInstalledSystemMemory(out ulong totalMemoryInKilobytes);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetDpiForSystem();
}

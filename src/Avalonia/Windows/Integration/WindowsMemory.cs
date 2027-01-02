// SPDX-License-Identifier: MPL-2.0
using System.Security.Principal;
using PCLCS;
using PCLCS.Platform;
using PCLLF.Desktop.Backend;

namespace PCLLF.Host.Windows;

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal static class WindowsMemory
{
    internal const string Command = "--memory";

    private static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static long Available(ILauncherPlatform platform) =>
        checked((long)(platform.PhysicalMemory()?.AvailablePhysicalMemory
            ?? throw new IOException("无法读取系统可用内存。")));

    internal static ToolboxMemory Create(ILauncherPlatform platform) =>
        new(IsAdministrator, () => Available(platform), platform.OptimizeMemory, () =>
        {
            // Only the packaged apphost can handle this one operation. Never
            // elevate dotnet, a test runner, a path from settings or user arguments.
            string host = Path.Combine(AppContext.BaseDirectory, LaunchScriptExport.Executable);
            if (!string.Equals(Environment.ProcessPath, host, StringComparison.OrdinalIgnoreCase) || !File.Exists(host))
                throw new IOException("请使用 PCLLF.Desktop.Windows.exe 打开启动器后再优化内存。");
            return WindowsShell.RunAsAdmin(Command, host);
        });

    internal static int Serve()
    {
        if (!IsAdministrator()) return LegacyMemoryOptimizationOperation.FailedExitCode;
        var platform = new WindowsLauncherPlatform();
        return LegacyMemoryOptimizationOperation.ExecuteHelper(() => Available(platform), platform.OptimizeMemory);
    }
}

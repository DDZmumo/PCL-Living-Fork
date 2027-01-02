// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;

namespace PCLLF.Host.Windows;

internal static class WindowsServices
{
    private static WindowsRoomPlatform? Rooms(PCLCS.Platform.ILauncherPlatform? platform) =>
        platform != null && DesktopTarget.Current.SupportsTerracotta &&
        System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.X64
            ? new WindowsRoomPlatform(platform) : null;

    internal static DesktopHostServices Create(PCLCS.Platform.ILauncherPlatform? platform = null) => new()
    {
        Rooms = Rooms(platform),
        MemoryOptimization = OperatingSystem.IsWindows() && platform is { MemoryOptimizationAvailable: true }
            ? WindowsMemory.Create(platform) : null,
        CreateWorkerGroup = platform == null ? null : platform.CreateChildProcessGroup,
        LaunchScripts = new WindowsLaunchScript(),
        Audio = new WindowsAudioOutput(),
        Notifications = new WindowsNotifications(),
        Credentials = platform?.Credentials is { } dpapi ? new WindowsCredentials(DesktopPaths.Config, dpapi) : null,
        Capabilities = new("Windows  ·  " + DesktopTarget.Current.Cpu, "只修改本次启动的游戏窗口。支持 {date}、{time}。")
        {
            HasStartupGuide = true, CanEditManagedLaunch = true,
            SupportsGameTitle = true, CanMaximize = true, CanExitForGame = true
        },
        Video = new WindowsMedia(),
        WpfSettings = new WindowsWpfSettingsSource(),
        GameWindow = new WindowsGameWindow(),
        Java = new WindowsJavaDiscovery(),
        Files = new(new WindowsFileActions())
    };
}

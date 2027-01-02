// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;

namespace PCLLF.Host.MacOS;

internal static class MacServices
{
    internal static DesktopHostServices Create() => new()
    {
        Rooms = UnixRoomPlatform.Create(DesktopTarget.Current),
        LegacyMacProfile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "PCL Living Fork Mac", "workbench-v1.json"),
        LaunchScripts = new UnixLaunchScript(DesktopFamily.MacOS),
        Notifications = new MacNotifications(),
        Credentials = new MacCredentials(DesktopPaths.Config),
        Capabilities = DesktopCapabilities.Default with { CanEditManagedLaunch = DesktopTarget.Current.Cpu == System.Runtime.InteropServices.Architecture.Arm64,
            ReopenFromDock = true, Session = "macOS  ·  " + DesktopTarget.Current.Cpu },
        Java = new MacJavaDiscovery(),
        Video = new FfmpegWallpaper("/opt/homebrew/bin/ffmpeg", "/usr/local/bin/ffmpeg"),
        Audio = MacAudio.Create(),
        Files = new(new MacFileActions())
    };
}

// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;

namespace PCLLF.Host.Linux;

internal static class LinuxServices
{
    internal static DesktopHostServices Create(bool nativeWayland) => new()
    {
        Rooms = UnixRoomPlatform.Create(DesktopTarget.Current),
        Video = new FfmpegWallpaper("/usr/bin/ffmpeg", "/usr/local/bin/ffmpeg"),
        Audio = LinuxAudio.Create(),
        LaunchScripts = new UnixLaunchScript(DesktopFamily.Linux),
        Notifications = new LinuxNotifications(),
        Credentials = new LinuxCredentials(DesktopPaths.Config),
        Capabilities = LinuxSession.Detect(nativeWayland),
        GameWindow = new X11GameWindow(),
        JavaPackages = new DebianJavaPackages(),
        Java = new LinuxJavaDiscovery(),
        Files = new(new LinuxFileActions())
    };
}

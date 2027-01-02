// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Platform;

namespace PCLLF.Host.Linux;

internal static class LinuxSession
{
    internal static DesktopCapabilities Detect(bool nativeWayland)
    {
        var name = (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "Linux") + "  ·  " +
            (nativeWayland ? "原生 Wayland" : "X11 / XWayland");
        return new DesktopCapabilities(name, "自定义游戏标题需要 X11 或 XWayland 及 xdotool。")
        {
            CanEditManagedLaunch = DesktopTarget.Current.Cpu == System.Runtime.InteropServices.Architecture.X64,
            CanPlaceWindow = !nativeWayland,
            SupportsGameTitle = DesktopCapabilities.CanAddressX11(nativeWayland,
                Environment.GetEnvironmentVariable("DISPLAY"), File.Exists("/usr/bin/xdotool"))
        };
    }
}

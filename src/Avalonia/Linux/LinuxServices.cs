// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Platform;

namespace PCLLF.Host.Linux;

internal static class LinuxServices
{
    internal static DesktopServices Create(bool nativeWayland) => new()
    {
        Capabilities = LinuxSession.Detect(nativeWayland),
        GameWindow = new X11GameWindow(),
        Java = new LinuxJavaDiscovery(),
        Files = new(new LinuxFileActions())
    };
}

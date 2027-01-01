// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Platform;

namespace PCLLF.Host.MacOS;

internal static class MacServices
{
    internal static DesktopServices Create() => new()
    {
        Capabilities = DesktopCapabilities.Default with { Session = "macOS  ·  " + DesktopTarget.Current.Cpu },
        Java = new MacJavaDiscovery(),
        Files = new(new MacFileActions())
    };
}

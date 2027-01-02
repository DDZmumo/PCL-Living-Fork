// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;

namespace PCLLF.Host.MacOS;

internal static class MacServices
{
    internal static DesktopHostServices Create() => new()
    {
        Credentials = new MacCredentials(DesktopPaths.Config),
        Capabilities = DesktopCapabilities.Default with { ReopenFromDock = true, Session = "macOS  ·  " + DesktopTarget.Current.Cpu },
        Java = new MacJavaDiscovery(),
        Audio = MacAudio.Create(),
        Files = new(new MacFileActions())
    };
}

// SPDX-License-Identifier: MPL-2.0

namespace PCLLF.Desktop.Platform;

/// <summary>Host capabilities belong to one runtime. Headless consumers opt into individual services.</summary>
public sealed record DesktopServices
{
    public DesktopCapabilities Capabilities { get; init; } = DesktopCapabilities.Default;
    public IGameWindowService? GameWindow { get; init; }
    public IJavaDiscoverySource? Java { get; init; }
    public DesktopFiles Files { get; init; } = new();
}

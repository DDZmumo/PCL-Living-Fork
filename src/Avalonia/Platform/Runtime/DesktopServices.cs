// SPDX-License-Identifier: MPL-2.0

namespace PCLLF.Desktop.Platform;

/// <summary>Host capabilities belong to one runtime. Headless consumers opt into individual services.</summary>
public sealed record DesktopServices
{
    public DesktopFiles Files { get; init; } = new();
}

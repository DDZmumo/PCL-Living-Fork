// SPDX-License-Identifier: MPL-2.0

namespace PCLLF.Desktop.Platform;

/// <summary>Observed host features, independent of the target used to plan a launch.</summary>
public sealed record DesktopCapabilities(string Session, string TitleHelp)
{
    public bool SupportsGameTitle { get; init; }
    public bool CanMaximize { get; init; }
    public bool CanPlaceWindow { get; init; } = true;
    public bool HasStartupGuide { get; init; }
    public bool CanEditManagedLaunch { get; init; }
    public bool ReopenFromDock { get; init; }
    public bool CanExitForGame { get; init; }

    public static DesktopCapabilities Default { get; } = new(DesktopTarget.Current.Label,
        "此预览宿主尚未接入游戏窗口标题。");

    public static bool CanAddressX11(bool nativeWayland, string? display, bool hasTool) =>
        !nativeWayland && !string.IsNullOrWhiteSpace(display) && hasTool;
}

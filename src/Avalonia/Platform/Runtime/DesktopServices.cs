// SPDX-License-Identifier: MPL-2.0

namespace PCLLF.Desktop.Platform;

/// <summary>Host capabilities belong to one runtime. Headless consumers opt into individual services.</summary>
public record DesktopServices
{
    public DesktopNotifications? Notifications { get; init; }
    public DesktopCredentials? Credentials { get; init; }
    public DesktopCapabilities Capabilities { get; init; } = DesktopCapabilities.Default;
    public IGameWindowService? GameWindow { get; init; }
    public IJavaPackageSource? JavaPackages { get; init; }
    public IJavaDiscoverySource? Java { get; init; }
    public IVideoWallpaper Video { get; init; } = new UnavailableVideo();
    public IWpfSettingsSource? WpfSettings { get; init; }
    public DesktopFiles Files { get; init; } = new();
}

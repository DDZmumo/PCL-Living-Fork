// SPDX-License-Identifier: MPL-2.0
namespace PCLCS.Applications;

/// <summary>The values match the existing UiShellStyle preference.</summary>
public enum ShellKind { Classic = 0, Modern = 1 }

/// <summary>
/// A shell handoff contains only value data. Bounds are the normal window's visible frame in
/// device-independent units. The editor may be open on a different instance from the launch selection.
/// </summary>
public sealed record ShellSnapshot {
    public ShellKind Kind { get; init; }
    public string RouteId { get; init; } = "home";
    public string? SubPage { get; init; }
    public string? InstancePath { get; init; }
    public string? SettingsInstancePath { get; init; }

    /// <summary>Fraction of the page's vertical scroll range, or null for a page without an anchor.</summary>
    public double? ScrollAnchor { get; init; }
    public double Left { get; init; }
    public double Top { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }
    public bool Maximized { get; init; }
    public string? MonitorId { get; init; }
    public string? FocusName { get; init; }
}

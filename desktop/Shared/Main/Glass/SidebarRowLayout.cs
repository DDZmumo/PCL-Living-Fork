// SPDX-License-Identifier: MPL-2.0
namespace PCLLF;

// Logical dimensions and interaction policy from GlassLauncherView.Sidebar.
// Both Windows renderers keep their own framework controls and event handlers.
internal static class SidebarRowLayout
{
    internal const double Height = 33, HorizontalInset = 11, VerticalInset = 4;
    internal const double IconSize = 16, IconSpacing = 10;
    internal const double LabelSize = 14.5, CommandSize = 13.5;
    internal const double AccessorySize = 28, AccessoryIcon = 14, AccessoryInset = 4;

    internal static string? Hint(string? label, string? tooltip) =>
        string.IsNullOrWhiteSpace(tooltip) || label == tooltip ? null : tooltip;

    internal static bool RevealAccessory(bool pointerInside, bool keyboardWithin) =>
        pointerInside || keyboardWithin;
}

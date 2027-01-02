// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Windows;
using System.Windows.Media;

namespace PCL;

/// <summary>Shared colours for the workbench, its pages and detached WPF popups.
/// Keep wallpaper tint, transparency and native high contrast in the host that applies them.</summary>
internal sealed record GlassTheme(bool IsDark)
{
    internal const string ResourceKey = "GlassWorkbenchTheme";
    internal static GlassTheme For(bool dark) => dark ? Dark : Light;

    internal required Color Window { get; init; }
    internal required Color Main { get; init; }
    internal required Color ShellText { get; init; }
    internal required Color Text { get; init; }
    internal required Color Secondary { get; init; }
    internal required Color Card { get; init; }
    internal required Color Accent { get; init; }
    internal required Color OnAccent { get; init; }
    internal required Color DangerText { get; init; }
    internal required Color CautionText { get; init; }
    internal required Color PopupBase { get; init; }
    internal required Color PopupFill { get; init; }
    internal required Color PopupEdge { get; init; }
    internal required Color PopupText { get; init; }
    internal required Color PopupSecondary { get; init; }
    internal required Color PopupHover { get; init; }
    internal required Color PopupSelected { get; init; }
    internal required Color MenuHighlight { get; init; }
    internal required Color ToastFill { get; init; }
    internal required Color ToastEdge { get; init; }
    internal required Color ToastText { get; init; }
    // Data series keep their identity independently of wallpaper tint.
    internal required Color LogInfo { get; init; }
    internal required Color Cpu { get; init; }
    internal required Color Gpu { get; init; }
    internal required Color Memory { get; init; }

    private static readonly GlassTheme Light = new(false) {
        Window = Color.FromRgb(245, 246, 248), Main = Color.FromRgb(241, 243, 246),
        ShellText = Color.FromRgb(32, 43, 58), Text = Color.FromRgb(36, 36, 36),
        Secondary = Color.FromRgb(38, 43, 52), Card = Color.FromRgb(250, 250, 251),
        Accent = Color.FromRgb(43, 43, 43), OnAccent = Colors.White,
        DangerText = Color.FromRgb(196, 43, 28), CautionText = Color.FromRgb(158, 98, 0),
        PopupBase = Color.FromRgb(246, 248, 252), PopupFill = Color.FromArgb(200, 246, 248, 252),
        PopupEdge = Color.FromArgb(36, 23, 35, 48), PopupText = Color.FromArgb(239, 38, 51, 57),
        PopupSecondary = Color.FromArgb(171, 53, 66, 73), PopupHover = Color.FromArgb(50, 255, 255, 255),
        PopupSelected = Color.FromArgb(68, 255, 255, 255), MenuHighlight = Color.FromArgb(220, 231, 238, 248),
        ToastFill = Color.FromArgb(250, 255, 255, 255), ToastEdge = Color.FromArgb(24, 0, 0, 0),
        ToastText = Color.FromRgb(31, 31, 31),
        LogInfo = Color.FromRgb(0x25, 0x63, 0xEB), Cpu = Color.FromRgb(0x1F, 0x7A, 0xE0),
        Gpu = Color.FromRgb(0x7C, 0x5C, 0xE0), Memory = Color.FromRgb(0x18, 0x9C, 0x6A)
    };

    private static readonly GlassTheme Dark = new(true) {
        Window = Color.FromRgb(24, 24, 24), Main = Color.FromRgb(24, 24, 24),
        ShellText = Color.FromRgb(244, 244, 244), Text = Color.FromRgb(244, 244, 244),
        Secondary = Color.FromRgb(214, 214, 214), Card = Color.FromRgb(60, 60, 60),
        Accent = Color.FromRgb(230, 230, 230), OnAccent = Color.FromRgb(26, 26, 26),
        DangerText = Color.FromRgb(255, 138, 128), CautionText = Color.FromRgb(255, 204, 102),
        PopupBase = Color.FromRgb(32, 32, 32), PopupFill = Color.FromArgb(176, 32, 32, 32),
        PopupEdge = Color.FromArgb(32, 255, 255, 255), PopupText = Color.FromArgb(245, 255, 255, 255),
        PopupSecondary = Color.FromArgb(188, 255, 255, 255), PopupHover = Color.FromArgb(42, 255, 255, 255),
        PopupSelected = Color.FromArgb(58, 255, 255, 255), MenuHighlight = Color.FromArgb(228, 59, 74, 97),
        ToastFill = Color.FromArgb(245, 43, 43, 43), ToastEdge = Color.FromArgb(34, 255, 255, 255),
        ToastText = Color.FromRgb(242, 242, 242),
        LogInfo = Color.FromRgb(0x8A, 0xB4, 0xF8), Cpu = Color.FromRgb(0x5A, 0xAE, 0xFA),
        Gpu = Color.FromRgb(0xB3, 0x96, 0xFB), Memory = Color.FromRgb(0x4C, 0xCB, 0x94)
    };
}

/// <summary>Snapshot of the existing sidebar tint, including the shell's panel share.</summary>
internal readonly record struct GlassPanelTint(Color Tone, double Share)
{
    internal const string ResourceKey = "GlassPanelTintBrush";

    internal static GlassPanelTint From(FrameworkElement owner) =>
        !SystemParameters.HighContrast && owner.TryFindResource(ResourceKey) is SolidColorBrush { Opacity: > 0 } brush
            ? new(brush.Color, Math.Clamp(brush.Opacity, 0, 1)) : default;

    internal Color Apply(Color basis)
    {
        if (Share <= 0) return basis;
        double share = Share;
        byte Mix(byte from, byte to) => (byte)Math.Round(from + (to - from) * share);
        return Color.FromArgb(basis.A, Mix(basis.R, Tone.R), Mix(basis.G, Tone.G), Mix(basis.B, Tone.B));
    }
}

// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.Windows;
using System.Windows.Controls;
using PCLLF.Wpf.Glass;

namespace PCL;

internal static partial class GlassPageLayout
{
    internal enum Mode { None, Cards, Settings }
    internal enum CardRole { Content, SettingsSection, Expander, Toolbar, Java }

    internal const double CompactResourceRowHeight = 44;
    internal static readonly Thickness CompactResourceRowPadding = new(8, 2, 8, 2);

    // Measured in DIPs. These are the distinct surfaces used by ProjectCard, Toolbar and JavaPlate.
    internal static void SetCardFrame(GlassSurface surface, CardRole role)
    {
        (string padding, string radius) = role switch
        {
            CardRole.SettingsSection => ("GlassCardSettingsPadding", "GlassCardSettingsRadius"),
            CardRole.Expander => ("GlassCardExpanderPadding", "GlassPresentationCardRadius"),
            CardRole.Toolbar => ("GlassCardToolbarPadding", "GlassCardToolbarRadius"),
            CardRole.Java => ("GlassCardJavaPadding", "GlassCardJavaRadius"),
            _ => ("GlassCardContentPadding", "GlassPresentationCardRadius")
        };
        var resources = GlassPageResources.GetSharedResources();
        surface.Padding = (Thickness)resources[padding];
        surface.CornerRadius = (CornerRadius)resources[radius];
    }

    internal static double CardGap(CardRole role, Mode mode = Mode.Cards) => role switch
    {
        CardRole.Java => 14,
        CardRole.Toolbar or CardRole.SettingsSection => 18,
        _ => mode == Mode.Settings ? 18 : 16
    };

    internal static void PreserveCard(GlassSurface card) => card.SetValue(DoneProperty, true);
    internal static void PreserveRowSize(Grid grid) => grid.SetValue(DoneProperty, true);
    /// <summary>Keeps a tile-like button out of the compact command sizing (34 px height, command padding).</summary>
    internal static void PreserveTile(Button button) => button.SetValue(DoneProperty, true);

    /// <summary>Opts an element out of the fixed settings editor width.</summary>
    internal static readonly DependencyProperty KeepWidthProperty = DependencyProperty.RegisterAttached(
        "KeepWidth", typeof(bool), typeof(GlassPageLayout), new PropertyMetadata(false));
    internal static void SetKeepWidth(DependencyObject element, bool value) => element.SetValue(KeepWidthProperty, value);
    private static bool KeepsWidth(DependencyObject element) => (bool)element.GetValue(KeepWidthProperty);

    private static readonly DependencyProperty DoneProperty = DependencyProperty.RegisterAttached(
        "LayoutDone", typeof(bool), typeof(GlassPageLayout), new PropertyMetadata(false));
}

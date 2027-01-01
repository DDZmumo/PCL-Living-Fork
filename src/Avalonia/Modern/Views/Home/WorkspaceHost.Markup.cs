// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using PCLCS;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class WorkspaceLayout : WorkspacePage
{
    // Match LauncherMarkupNotice's legacy precedence. Only the text and tone
    // reach the callout, never resource names, settings keys or handlers.
    internal static GlassPanel MarkupHint(string text, string theme, bool warn) =>
        PageHint(text, theme == "Red" ? HintTone.Danger :
            warn || theme == "Yellow" ? HintTone.Warning : HintTone.Information);

    private enum HintTone { Information, Warning, Danger }

    private static GlassPanel PageHint(string text, HintTone tone = HintTone.Information)
    {
        bool info = tone == HintTone.Information;
        var (ink, description) = tone switch
        {
            HintTone.Warning => ("WarningInk", "注意"),
            HintTone.Danger => ("DangerInk", "警告"),
            _ => ("Muted", "提示")
        };
        var disc = new Ellipse { StrokeThickness = 1.4, Fill = Brushes.Transparent };
        var mark = new Avalonia.Controls.Shapes.Path
        {
            StrokeThickness = 1.6, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
            Stretch = Stretch.None, Data = Geometry.Parse(info ? "M9,8 V13 M9,5.4 V5.6" : "M9,5 V10 M9,12.6 V12.8")
        };
        disc.Bind(Shape.StrokeProperty, new DynamicResourceExtension(ink));
        mark.Bind(Shape.StrokeProperty, new DynamicResourceExtension(ink));
        var badge = new Grid
        {
            Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 1, 0, 0), IsHitTestVisible = false, Children = { disc, mark }
        };
        var label = Text(text, 13);
        label.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension(info ? "Muted" : "Ink"));
        var field = new Border
        {
            CornerRadius = new(10), BorderThickness = new(.7), Padding = new(14, 10, 12, 10),
            Child = Leading(badge, label, 10)
        };
        if (info)
        {
            field.Bind(Border.BackgroundProperty, new DynamicResourceExtension("GlassField"));
            field.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("GlassLine"));
        }
        else
        {
            // GlassPageResources defines a separate translucent fill and rim per theme.
            void Paint()
            {
                bool dark = field.ActualThemeVariant == ThemeVariant.Dark;
                var (fill, edge) = (tone, dark) switch
                {
                    (HintTone.Warning, true) => ("#1AFFB340", "#36FFC45C"),
                    (HintTone.Warning, false) => ("#16FF9F0A", "#32C97D00"),
                    (_, true) => ("#1EFF453A", "#3CFF6961"),
                    _ => ("#14FF3B30", "#36D70015")
                };
                field.Background = Brush.Parse(fill);
                field.BorderBrush = Brush.Parse(edge);
            }
            field.ActualThemeVariantChanged += (_, _) => Paint();
            Paint();
        }
        var panel = new GlassPanel { Child = field, Edge = false, CornerRadius = field.CornerRadius };
        AutomationProperties.SetHelpText(panel, LauncherText.Get(description));
        return panel;
    }

    internal static void StyleMarkupLink(Button button)
    {
        button.Classes.Remove("primary");
        button.Classes.Remove("slim");
        button.Background = Brushes.Transparent;
        button.Padding = button.BorderThickness = default;
        button.MinWidth = button.MinHeight = 0;
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        if (button.Content is string text)
            button.Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        button.Styles.Add(new Style(x => x.OfType<Button>().Class(":pointerover"))
        {
            Setters = { new Setter(Button.ForegroundProperty, new DynamicResourceExtension("GlassAccent")) }
        });
    }
}

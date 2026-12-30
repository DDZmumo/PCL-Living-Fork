// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using PCLLF.Wpf.Glass;
using Path = System.Windows.Shapes.Path;

namespace PCL;

/// <summary>Modern workbench controls. Pages supply content, placement and behaviour.
/// Sizes and templates live in GlassPresentationResources, colours in the nearest page palette.</summary>
internal static class GlassControls
{
    internal enum Tone { Normal, Primary, Caution, Danger }
    internal enum Size { Standard, Search, Compact, Inline }

    private static ResourceDictionary Resources => GlassPageResources.GetSharedResources();
    internal static FontFamily BodyFont => (FontFamily)Resources["GlassPresentationFont"];
    internal static FontFamily DisplayFont => (FontFamily)Resources["GlassPresentationDisplayFont"];
    internal static FontFamily MonoFont => (FontFamily)Resources["GlassMonoFont"];
    internal static Style ChoiceTile => (Style)Resources["GlassChoiceTile"];
    internal static Thickness ChoiceGap => (Thickness)Resources["GlassChoiceGap"];
    internal static double ControlHeight => (double)Resources["GlassControlHeight"];
    internal static double SearchHeight => (double)Resources["GlassSearchHeight"];
    internal static CornerRadius ControlRadius => (CornerRadius)Resources["GlassControlRadius"];

    internal static Border GroupChip(string text)
    {
        var chip = GlassHeroCard.Chip(text, accent: true);
        chip.CornerRadius = new CornerRadius(6);
        chip.MinHeight = 22;
        chip.Padding = new Thickness(8, 2, 8, 2);
        chip.VerticalAlignment = VerticalAlignment.Center;
        return chip;
    }

    internal const double BranchWidth = 24;
    internal static Path ChildBranch()
    {
        var branch = new Path { Data = Geometry.Parse("M1,0 V6 Q1,10 5,10 H12 M8,6 L12,10 8,14"),
            StrokeThickness = 1.4, StrokeLineJoin = PenLineJoin.Round, Width = 14, Height = 16,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
            IsHitTestVisible = false };
        branch.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "GlassPresentationSecondary");
        return branch;
    }

    // Custom templates keep the same keyboard focus and motion policy as standard commands.
    internal static void ApplyButtonFeedback(Button button)
    {
        button.FocusVisualStyle = (Style)Resources["GlassPresentationFocus"];
        PCLLF.Wpf.Motion.PressFeedback.SetIsEnabled(button, true);
    }

    internal static Button Command(string text, Action? invoke = null, Tone tone = Tone.Normal, Size size = Size.Standard)
    {
        var button = new Button { Content = text, Style = (Style)Resources[tone switch {
            Tone.Normal => "GlassCommand",
            Tone.Primary => "GlassPrimaryCommand",
            Tone.Caution => "GlassCautionCommand",
            Tone.Danger => "GlassDangerCommand",
            _ => throw new ArgumentOutOfRangeException(nameof(tone))
        }] };
        if (size != Size.Standard)
        {
            double height = size switch {
                Size.Search => SearchHeight,
                Size.Compact => (double)Resources["GlassCompactHeight"],
                Size.Inline => (double)Resources["GlassInlineHeight"],
                _ => throw new ArgumentOutOfRangeException(nameof(size))
            };
            button.Height = button.MinHeight = height;
            button.MinWidth = 0;
            if (size != Size.Search) button.Padding = (Thickness)Resources["GlassCompactPadding"];
        }
        if (invoke != null) button.Click += (_, _) => invoke();
        return button;
    }

    // Add after defining the columns. Keep the hover layer behind selection and actions.
    internal static void AddHoverBand(Grid row)
    {
        var band = new Border { IsHitTestVisible = false, Opacity = 0 };
        band.SetResourceReference(Border.BackgroundProperty, "GlassPresentationHoverBand");
        Grid.SetColumnSpan(band, Math.Max(1, row.ColumnDefinitions.Count));
        row.Children.Insert(0, band);
        var hover = new PCLLF.Wpf.Motion.SpringMotion(row, 0, value => band.Opacity = Math.Clamp(value, 0, 1),
            new PCLLF.Wpf.Motion.SpringParameters(.18, 1));
        row.MouseEnter += (_, _) => hover.Retarget(1);
        row.MouseLeave += (_, _) => hover.Retarget(0);
        row.Unloaded += (_, _) => hover.Snap(0);
    }

    internal static Button Icon(UIElement glyph, string label, double size, Action? invoke = null) =>
        Icon(glyph, label, size, size, invoke);

    internal static Button Icon(UIElement glyph, string label, double width, double height, Action? invoke = null)
    {
        var button = new Button {
            Style = (Style)Resources["GlassPresentationIconButton"], Content = glyph,
            Width = width, Height = height, ToolTip = label
        };
        AutomationProperties.SetName(button, label);
        if (invoke != null) button.Click += (_, _) => invoke();
        return button;
    }

    internal enum CircleKind { Toolbar, Subtle, Primary }

    internal static Button Circle(string geometry, string label, CircleKind kind = CircleKind.Toolbar)
    {
        var glyph = new Path {
            Data = Geometry.Parse(geometry), Stretch = Stretch.Uniform,
            Width = kind == CircleKind.Primary ? 14 : 14.5, Height = kind == CircleKind.Primary ? 14 : 14.5,
            StrokeThickness = kind switch { CircleKind.Primary => 2, CircleKind.Subtle => 1.75, _ => 1.65 },
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round
        };
        var button = new Button { Content = glyph, ToolTip = label, Style = (Style)Resources[kind switch {
            CircleKind.Toolbar => "GlassCircleCommand",
            CircleKind.Subtle => "GlassSubtleCircleCommand",
            CircleKind.Primary => "GlassPrimaryCircleCommand",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        }] };
        glyph.SetBinding(Path.StrokeProperty, new System.Windows.Data.Binding(nameof(Button.Foreground)) { Source = button });
        AutomationProperties.SetName(button, label);
        return button;
    }

    internal static Button Segment(UIElement content, string label)
    {
        var button = new Button { Content = content, Style = (Style)Resources["GlassSegmentCommand"] };
        AutomationProperties.SetName(button, label);
        return button;
    }

    // The owner drives the selected index and motion. The highlight spans all columns so it can slide freely.
    internal static GlassSurface SegmentTrack(double width, int count, TranslateTransform shift, out Grid cells,
        CornerRadius? trackRadius = null, CornerRadius? thumbRadius = null)
    {
        cells = new Grid { Height = (double)Resources["GlassInlineHeight"] };
        for (int index = 0; index < count; index++)
            cells.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });
        var thumb = new Border {
            Width = width, CornerRadius = thumbRadius ?? (CornerRadius)Resources["GlassSegmentRadius"],
            HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false, RenderTransform = shift,
            BorderThickness = new Thickness(.8)
        };
        thumb.SetResourceReference(Border.BackgroundProperty, "GlassPresentationSelected");
        thumb.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationEdge");
        Grid.SetColumnSpan(thumb, count);
        cells.Children.Add(thumb);
        return Pill(cells, trackRadius);
    }

    internal static GlassSurface Pill(UIElement child, CornerRadius? radius = null)
    {
        var track = new GlassSurface {
            Child = child, CornerRadius = radius ?? (CornerRadius)Resources["GlassSegmentTrackRadius"],
            Padding = (Thickness)Resources["GlassSegmentInset"], BorderThickness = new Thickness(.8),
            BlurRadius = 24, TintOpacity = 1, HighlightOpacity = 0
        };
        track.SetResourceReference(Border.BackgroundProperty, "GlassPresentationFill");
        track.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationEdge");
        return track;
    }

    internal static Button Close(string label, double size, double glyphSize, Action? invoke = null)
    {
        var cross = new Path {
            Data = (Geometry)Resources["GlassCloseGlyph"], Stretch = Stretch.Uniform,
            Width = glyphSize, Height = glyphSize, StrokeThickness = 1.5,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
        };
        var button = Icon(cross, label, size, invoke);
        cross.SetBinding(Path.StrokeProperty, new System.Windows.Data.Binding(nameof(Button.Foreground)) { Source = button });
        return button;
    }
}

// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Path = System.Windows.Shapes.Path;

namespace PCLLF.Wpf.Glass;

public partial class GlassLauncherView
{
    readonly Grid _launchTrim = new() { IsHitTestVisible = false };
    readonly Grid _launchBeats = new() { IsHitTestVisible = false };

    void InitializeNeuroButtons()
    {
        // The launch progress fill is a local value. Clearing it at the end of
        // a launch restores this style without replacing the input template.
        var style = new Style(typeof(Button), LaunchButton.Style);
        style.Setters.Add(new Setter(BackgroundProperty, new DynamicResourceExtension("NeuroLaunchFace")));
        LaunchButton.Style = style;
        LaunchButton.Padding = new Thickness();
        LaunchButton.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        LaunchButton.VerticalContentAlignment = VerticalAlignment.Stretch;
        var caption = (StackPanel)LaunchButton.Content;
        LaunchButton.Content = null;
        caption.HorizontalAlignment = HorizontalAlignment.Center;
        caption.VerticalAlignment = VerticalAlignment.Center;
        LaunchButtonText.TextTrimming = TextTrimming.CharacterEllipsis;
        LaunchButtonText.MaxWidth = 164;
        LaunchGlyph.Margin = new Thickness(0, 0, 8, 0);
        var rim = new LinearGradientBrush(Color.FromArgb(138, 255, 255, 255), Color.FromArgb(38, 83, 30, 68), 90);
        rim.Freeze();
        _launchTrim.Children.Add(new Border { CornerRadius = new CornerRadius(11), Margin = new Thickness(1),
            BorderBrush = rim, BorderThickness = new Thickness(1) });
        var beat = Geometry.Parse("F0 M1,8 A7,7 0 1 1 15,8 A7,7 0 1 1 1,8 Z " +
            "M2.4,8 A5.6,5.6 0 1 1 13.6,8 A5.6,5.6 0 1 1 2.4,8 Z " +
            "M8,4 Q8.5,7.5 11.6,8 Q8.5,8.5 8,12 Q7.5,8.5 4.4,8 Q7.5,7.5 8,4 Z " +
            "M19,8 A2,2 0 1 1 23,8 A2,2 0 1 1 19,8 Z M27,8 A1,1 0 1 1 29,8 A1,1 0 1 1 27,8 Z");
        beat.Freeze();
        foreach (var side in new[] { HorizontalAlignment.Left, HorizontalAlignment.Right }) {
            var mark = new Path { Data = beat, Width = 30, Height = 16, Margin = new Thickness(13, 0, 13, 0),
                HorizontalAlignment = side, VerticalAlignment = VerticalAlignment.Center, Opacity = .76 };
            mark.SetResourceReference(Path.FillProperty, "GlassAccentTextBrush");
            if (side == HorizontalAlignment.Right) {
                mark.RenderTransformOrigin = new Point(.5, .5);
                mark.RenderTransform = new ScaleTransform(-1, 1);
            }
            _launchBeats.Children.Add(mark);
        }
        _launchTrim.Children.Add(_launchBeats);
        LaunchButton.Content = new Grid { Children = { _launchTrim, caption } };
        // A long translated command gets first claim on the available width.
        void Fit(object sender, SizeChangedEventArgs args) =>
            _launchBeats.Visibility = LaunchButton.ActualWidth - caption.ActualWidth >= 96 ? Visibility.Visible : Visibility.Collapsed;
        caption.SizeChanged += Fit;
        LaunchButton.SizeChanged += Fit;

        RecentWorldPlay.CornerRadius = new CornerRadius(10);
        RecentWorldPlay.BorderThickness = new Thickness(1);
        RecentWorldPlay.Padding = new Thickness(10, 0, 11, 0);
        RecentEnterGlyph.Width = 14;
        RecentEnterGlyph.Height = 11;
        RecentEnterGlyph.Data = Geometry.Parse("M0,0 H3.6 L8,5.5 3.6,11 H0 L4.4,5.5 Z M6,0 H9.6 L14,5.5 9.6,11 H6 L10.4,5.5 Z");
    }

    static Geometry HeartGear()
    {
        var teeth = new StreamGeometry();
        using (var dc = teeth.Open()) {
            for (int i = 0; i < 128; i++) {
                double angle = Math.Tau * i / 128;
                double radius = 10.7 + 1.3 * Math.Tanh(2.8 * Math.Cos(8 * angle));
                var pt = new Point(12 + radius * Math.Cos(angle), 12 + radius * Math.Sin(angle));
                if (i == 0) dc.BeginFigure(pt, true, true);
                else dc.LineTo(pt, true, true);
            }
        }
        var outline = new GeometryGroup { FillRule = FillRule.EvenOdd };
        outline.Children.Add(teeth);
        outline.Children.Add(Geometry.Parse("M12,18.3 C9,15.7 5.7,13.2 5.7,10.1 C5.7,6.4 9.7,5.5 12,8.4 C14.3,5.5 18.3,6.4 18.3,10.1 C18.3,13.2 15,15.7 12,18.3 Z"));
        outline.Freeze();
        return outline;
    }

    static readonly Lazy<Geometry> LaunchHeartGear = new(HeartGear);

    void UpdateNeuroLaunchMark()
    {
        bool themed = !_state.IsLaunching && !SystemParameters.HighContrast;
        _launchTrim.Visibility = themed ? Visibility.Visible : Visibility.Collapsed;
        LaunchGlyph.Width = themed ? 21 : 13;
        LaunchGlyph.Height = themed ? 21 : 14;
        LaunchGlyph.Data = themed ? LaunchHeartGear.Value : _state.IsLaunching ? StopGlyph : (Geometry)Resources["IconPlay"];
    }

    void SetNeuroEnterHover(bool active) =>
        RecentWorldPlay.SetResourceReference(Border.BackgroundProperty, active ? "NeuroEnterHot" : "NeuroEnterFace");

    void ApplyNeuroButtons(bool light)
    {
        static Brush Wash(uint first, uint last)
        {
            static Color Ink(uint c) => Color.FromRgb((byte)(c >> 16), (byte)((c >> 8) & 255), (byte)(c & 255));
            var brush = new LinearGradientBrush(Ink(first), Ink(last), 20);
            brush.Freeze();
            return brush;
        }
        bool contrast = SystemParameters.HighContrast;
        Resources["NeuroLaunchFace"] = contrast ? SystemColors.HighlightBrush :
            light ? Wash(0xB02D62, 0x9A386D) : Wash(0xFFB6C6, 0xF49CC0);
        Resources["NeuroEnterFace"] = contrast ? SystemColors.HighlightBrush :
            light ? Wash(0xC9F9F2, 0x95DCF8) : Wash(0xB7F1ED, 0x8DD3FA);
        Resources["NeuroEnterHot"] = contrast ? SystemColors.HighlightBrush : Wash(0xEDFFFC, 0xC6EFFF);
        RecentWorldPlay.BorderBrush = contrast ? SystemColors.HighlightTextBrush : Brushes.White;
        RecentEnterText.Foreground = RecentEnterGlyph.Fill = contrast ? SystemColors.HighlightTextBrush :
            new SolidColorBrush(Color.FromRgb(27, 60, 84));
        if (contrast) LaunchButton.ClearValue(BackgroundProperty);
        SetNeuroEnterHover(RecentWorldButton.IsMouseOver);
        UpdateNeuroLaunchMark();
    }
}

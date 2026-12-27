// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace PCL;

/// <summary>Shared branding for the About and Update pages. Only Update owns the progress halo.</summary>
internal static class NeuroUpdateArt
{
    static readonly Lazy<BitmapSource?> Neuro = new(() => Portrait(false));
    static readonly Lazy<BitmapSource?> Evil = new(() => Portrait(true));

    static BitmapSource? Portrait(bool evil)
    {
        // The two 2560 × 1377 exports are mostly transparent. Keep the flyaway
        // hair, ribbons and shoulders inside a common frame at any decode scale.
        var image = NeuroPostcards.UpdatePortrait(evil);
        if (image == null) return null;
        int x = image.PixelWidth * 790 / 2560, y = image.PixelHeight * 75 / 1377;
        var portrait = new CroppedBitmap(image, new Int32Rect(x, y, image.PixelWidth - 2 * x, image.PixelHeight - y));
        portrait.Freeze();
        return portrait;
    }

    internal static Grid Banner(StackPanel center)
    {
        var banner = new Grid { Margin = new Thickness(-14, -10, -14, -22) };
        banner.ColumnDefinitions.Add(new ColumnDefinition());
        banner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.55, GridUnitType.Star), MinWidth = 266, MaxWidth = 376 });
        banner.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(center, 1);
        center.VerticalAlignment = VerticalAlignment.Center;
        center.Margin = new Thickness(0, 10, 0, 22);
        banner.Children.Add(center);
        AddPortrait(Neuro.Value, 0, "Neuro.Update.Neuro");
        AddPortrait(Evil.Value, 2, "Neuro.Update.Evil");
        return banner;

        void AddPortrait(ImageSource? source, int column, string id)
        {
            if (source == null || SystemParameters.HighContrast) return;
            var image = new Image {
                Source = source, Stretch = Stretch.Uniform, MaxHeight = 302,
                VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false
            };
            Grid.SetColumn(image, column);
            AutomationProperties.SetAutomationId(image, id);
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            banner.Children.Add(image);
        }
    }

    internal static void PairMarks(Grid halo, ContentControl logo, Ellipse track)
    {
        // Keep the arc's original square coordinate space. The enclosing halo
        // remains the single clickable region, including the Neuro-sama logo.
        var orbit = new Grid { Width = halo.Width, Height = halo.Height };
        while (halo.Children.Count > 0) {
            var item = halo.Children[0];
            halo.Children.RemoveAt(0);
            orbit.Children.Add(item);
        }
        track.Opacity = .22;
        track.StrokeThickness = 2;
        logo.Width = logo.Height = 118;
        logo.Content = LauncherMark(logo.Width, "Neuro.Update");
        var orbitBox = new Viewbox { Width = 100, Height = 100, Child = orbit };
        halo.Width = 255;
        halo.Height = 100;
        halo.Children.Add(Pair(orbitBox, 124, "Neuro.Update", crossInset: 5));
    }

    internal static FrameworkElement LogMarks() =>
        Pair(LauncherMark(94, "Neuro.Log.Intro"), 176, "Neuro.Log.Intro", crossInset: 16);

    internal static FrameworkElement GuideMarks() =>
        Pair(LauncherMark(56, "Neuro.Guide"), 111, "Neuro.Guide", crossInset: 12);

    internal static BitmapSource? GuidePortrait(bool evil) => (evil ? Evil : Neuro).Value;

    internal static FrameworkElement AboutMarks()
    {
        var pair = Pair(LauncherMark(56, "Neuro.About"), 104, "Neuro.About", crossInset: 11);
        return new Viewbox { Child = pair, StretchDirection = StretchDirection.DownOnly,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
    }

    static Border LauncherMark(double size, string prefix)
    {
        var launcher = new Border {
            Width = size, Height = size, OpacityMask = new ImageBrush(NeuroIntroVisual.Load("PCLLogo", 288))
        };
        launcher.SetResourceReference(Border.BackgroundProperty, "GlassPresentationText");
        AutomationProperties.SetAutomationId(launcher, prefix + ".PCL");
        return launcher;
    }

    static StackPanel Pair(FrameworkElement launcher, double width, string prefix, double crossInset)
    {
        var pair = new StackPanel { Orientation = Orientation.Horizontal, IsHitTestVisible = false };
        pair.Children.Add(launcher);
        var cross = new System.Windows.Shapes.Path {
            Width = 12, Height = 12, Data = Geometry.Parse("M1,1 L11,11 M1,11 L11,1"),
            StrokeThickness = 1.7, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(crossInset, 0, 14, 0), Opacity = .75
        };
        cross.SetResourceReference(Shape.StrokeProperty, "GlassPresentationSecondary");
        pair.Children.Add(cross);

        pair.Children.Add(Wordmark(width, prefix));
        return pair;
    }

    internal static Grid Wordmark(double width, string prefix)
    {
        // Follow the theme foreground on the pale lower line and retain the
        // wordmark silhouette without putting a dark plate behind the logos.
        var source = NeuroIntroVisual.Load("NeuroLogo", 400);
        var wordmark = new Grid {
            Width = width, Height = width * source.Height / source.Width,
            VerticalAlignment = VerticalAlignment.Center, OpacityMask = new ImageBrush(source)
        };
        AutomationProperties.SetAutomationId(wordmark, prefix + ".Wordmark");
        wordmark.SetResourceReference(Panel.BackgroundProperty, "GlassPresentationText");
        var top = new Border { VerticalAlignment = VerticalAlignment.Top, Height = wordmark.Height * .55 };
        top.SetResourceReference(Border.BackgroundProperty, "GlassPresentationAccent");
        wordmark.Children.Add(top);
        return wordmark;
    }
}

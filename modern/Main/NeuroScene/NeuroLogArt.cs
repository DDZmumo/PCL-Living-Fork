// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using PCLLF.Wpf.Motion;
using System.Windows.Media.Imaging;

namespace PCL;

// Only a frozen, local still is shared with a log window. No reference to
// the launcher, its video decoder, animated drawing group or wallpaper HWND.
internal static class NeuroLogArt
{
    private static readonly Lazy<BitmapSource?> Composition = new(() => Read("composition.jpg"));
    private static readonly Lazy<BitmapSource?> Machine = new(() => Read("machine-love.jpg"));
    internal static int? SelectedPreset()
    {
        if (!NeuroSceneOptions.Enabled || !string.IsNullOrWhiteSpace(GlassShellIntegration.ReadSelectedWallpaper()))
            return null;
        return Settings.Get<int>(Settings.NeuroPresetKey) == 1 ? 1 : 0;
    }

    internal static BitmapSource? Poster(int preset) => (preset == 1 ? Machine : Composition).Value;

    private static BitmapSource? Read(string name)
    {
        try {
            using var stream = NeuroSceneOptions.OpenRead(Path.Combine(NeuroSceneOptions.Assets, "Presets", name));
            if (stream.Length is < 16 or > 4194304) return null;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.DecodePixelWidth = 640;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FileFormatException or
            ArgumentException or InvalidOperationException or NotSupportedException) { return null; }
    }

    internal static FrameworkElement Watermark() => new Mark();

    // Share the window's entrance timeline. This layer remains underneath
    // the output after the splash is gone and never moves with the scroll viewer.
    internal static void FadeIn(FrameworkElement? mark, TimeSpan start)
    {
        if (mark == null || SystemParameters.HighContrast || !MotionPreferences.AllowsAnimation) return;
        var fade = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(start)));
        fade.KeyFrames.Add(new EasingDoubleKeyFrame(mark.Opacity, KeyTime.FromTimeSpan(start + TimeSpan.FromMilliseconds(520)),
            new CubicEase { EasingMode = EasingMode.EaseOut }));
        mark.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    private sealed class Mark : Decorator
    {
        internal Mark()
        {
            IsHitTestVisible = false;
            Focusable = false;
            Opacity = .145;
            AutomationProperties.SetAutomationId(this, "Neuro.Log.Watermark");
            if (SystemParameters.HighContrast) { Visibility = Visibility.Collapsed; return; }
            Child = new Viewbox {
                Child = NeuroUpdateArt.Wordmark(224, "Neuro.Log"), Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
        }

        protected override Size MeasureOverride(Size constraint)
        {
            Child?.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return default;
        }

        protected override Size ArrangeOverride(Size size)
        {
            // Use the scrolling body's actual bounds, excluding the header and filters.
            // Do not impose a minimum size on the log itself.
            if (Child is { } element) {
                double w = Math.Min(244, Math.Min(size.Width * .32, size.Height * .72));
                double h = w * element.DesiredSize.Height / Math.Max(1, element.DesiredSize.Width);
                element.Arrange(new Rect((size.Width - w) / 2, (size.Height - h) / 2, w, h));
            }
            return size;
        }
    }
}

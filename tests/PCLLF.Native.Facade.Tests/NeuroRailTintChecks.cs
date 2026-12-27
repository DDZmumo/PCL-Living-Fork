// SPDX-License-Identifier: MPL-2.0
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PCL;
using PCLLF.Wpf.Glass;

namespace PCLLF.Native.Facade.Tests;

internal static partial class GlassWindowIntegrationChecks
{
    private static void CheckNeuroRailTint(GlassLauncherView view, Action<string> log)
    {
        var rail = Part<FrameworkElement>(view, "NavigationSurface");
        var floating = (Panel)NeuroSceneOptions.FloatingContent!;
        var host = (FrameworkElement)VisualTreeHelper.GetParent(floating);
        var front = floating.Children.OfType<Border>().Single(b => b.OpacityMask is null);
        var tint = floating.Children.OfType<Border>().Single(b => b.OpacityMask != null);
        var glass = Part<Grid>(view, "NavigationRailContent").Children.OfType<Border>()
            .Single(b => b.Background is DrawingBrush && b.Effect is System.Windows.Media.Effects.BlurEffect);
        var color = ((SolidColorBrush)tint.Background).Color;
        Native.Check(tint.Opacity > .99 && color.R < 80 && color.B < 80, "Rail tint probe needs the dark settings page.");
        // Upper bound for white artwork composited with the actual dark reading
        // tint. Allow for partial coverage and rounding at the edges.
        double maximum = 255 - (255 - (color.R + color.G + color.B) / 3d) * color.A / 255d + 22;
        Rect crop = rail.TransformToVisual(host).TransformBounds(new Rect(rail.RenderSize));
        crop.Inflate(-10, -10);

        void Measure(string phase, FrameworkElement visual, Rect region)
        {
            // Read the live WPF presentation, excluding the navigation buttons.
            // Use premultiplied sums so depth opacity does not affect brightness.
            var layer = new DrawingVisual();
            using (var dc = layer.RenderOpen()) {
                var brush = new VisualBrush(visual) {
                    ViewboxUnits = BrushMappingMode.Absolute, Viewbox = region, Stretch = Stretch.Fill
                };
                dc.DrawRectangle(brush, null, new Rect(region.Size));
            }
            var bitmap = new RenderTargetBitmap((int)region.Width, (int)region.Height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(layer);
            var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
            bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
            long rgb = 0, alpha = 0;
            int clear = 0;
            for (int i = 0; i < pixels.Length; i += 4) {
                if (pixels[i + 3] == 0) clear++;
                rgb += pixels[i] + pixels[i + 1] + pixels[i + 2];
                alpha += pixels[i + 3];
            }
            double light = 255d * rgb / (3 * Math.Max(1, alpha));
            log($"Dark rail {phase}: brightness={light:F1}, limit={maximum:F1}, area={alpha / 255d:F1}, front={front.Opacity:F2}.");
            Native.Check(alpha > 255 && clear > bitmap.PixelWidth * bitmap.PixelHeight / 3,
                $"Missing or unmasked wallpaper on rail {phase}.");
            Native.Check(light <= maximum, $"Bright wallpaper flash on rail {phase}.");
        }

        Measure("rest", host, crop);
        foreach (bool entering in new[] { true, false }) {
            rail.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) {
                RoutedEvent = entering ? Mouse.MouseEnterEvent : Mouse.MouseLeaveEvent
            });
            VisualAssetChecks.Pump(() => front.IsVisible && front.Opacity is > .25 and < .9,
                "intermediate rail fade in dark mode", 650);
            Measure(entering ? "enter" : "leave", host, crop);
            VisualAssetChecks.Pump(() => !front.IsVisible, "dark rail fade endpoint", 650);
            if (entering) Measure("under the buttons", glass, new Rect(glass.RenderSize));
        }
        Measure("restored", host, crop);
    }
}

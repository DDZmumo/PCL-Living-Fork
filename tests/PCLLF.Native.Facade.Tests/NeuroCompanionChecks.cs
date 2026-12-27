// SPDX-License-Identifier: MPL-2.0
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PCL;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;

namespace PCLLF.Native.Facade.Tests;

internal static partial class GlassWindowIntegrationChecks
{
    // Runs only in the isolated scene fixture, and only when the sprite packs are present.
    private sealed class CompanionProbe(FormMain window, GlassLauncherView view, Action<string> log)
    {
        private const string Setting = "UiNeuroCompanions";
        private readonly object shell = Native.Get(window, "glassShell")!;
        private readonly FrameworkElement surface = (FrameworkElement)window.Content;
        private Canvas? Current => Native.Get(shell, "_companions") as Canvas;
        private static bool Flag(Canvas layer, string name) =>
            (bool)Native.Property(layer.GetType(), name).GetValue(layer)!;
        private static bool Ready(UIElement child) =>
            child is Image { IsVisible: true, ActualWidth: > 0, ActualHeight: > 0, Source: BitmapSource };

        internal Canvas CheckHome()
        {
            VisualAssetChecks.Pump(() => Current is { IsVisible: true, Children.Count: >= 2 } c &&
                !Flag(c, "Hugging") && Ready(c.Children[0]) && Ready(c.Children[1]) &&
                (!MotionPreferences.AllowsAnimation || Flag(c, "IsAnimating")), "companion sprites on home");
            window.UpdateLayout();
            var layer = Current!;
            var card = Part<GlassSurface>(view, "SecondarySurface");
            var protectedArea = card.TransformToAncestor(surface).TransformBounds(new Rect(card.RenderSize));
            Native.Check(ReferenceEquals(VisualTreeHelper.GetParent(layer), Part<Grid>(view, "MainColumn")) &&
                Window.GetWindow(layer) == window && (!MotionPreferences.AllowsAnimation || layer.IsHitTestVisible), "Companions left the interactive home layer.");
            foreach (var sprite in layer.Children.OfType<Image>().Where(i => i.IsVisible)) {
                var bounds = sprite.TransformToAncestor(surface).TransformBounds(new Rect(sprite.RenderSize));
                Native.Check(!protectedArea.IntersectsWith(bounds), $"Companion overlaps the launch card: {bounds}.");
            }
            return layer;
        }

        // Resolve hit points from this pose's actual pixels. TranslatePoint also accounts
        // for sprites facing in the opposite direction and for the panel's transforms.
        private void CheckHit(Canvas layer, Image sprite)
        {
            var source = (BitmapSource)sprite.Source;
            if (source.Format != PixelFormats.Pbgra32)
                source = new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
            int w = source.PixelWidth, h = source.PixelHeight;
            var pixels = new byte[w * h * 4];
            source.CopyPixels(pixels, w * 4, 0);
            bool opaque = false, through = false;
            for (int y = 3; y < h - 3 && !(opaque && through); y += 5)
                for (int x = 3; x < w - 3 && !(opaque && through); x += 5) {
                    int alpha = pixels[(w * y + x) * 4 + 3];
                    if (alpha == 0 ? through : alpha < 245 || opaque) continue;
                    var local = new Point((x + .5) * sprite.ActualWidth / w, (y + .5) * sprite.ActualHeight / h);
                    var hit = surface.InputHitTest(sprite.TranslatePoint(local, surface)) as DependencyObject;
                    if (alpha == 0)
                        through = hit == null || (hit != layer && !layer.IsAncestorOf(hit));
                    else
                        opaque = hit == sprite;
                }
            Native.Check(opaque && through, $"{sprite.Name} hits: opaque={opaque}, transparent passed through={through}.");
        }

        private void CheckSeated(Canvas layer, Action<string> capture, params Image[] sprites)
        {
            var seated = sprites.Select(s => (bool)Native.Get(s, "Seated")!).ToArray();
            var waits = sprites.Select(s => (double)Native.Get(s, "Wait")!).ToArray();
            try {
                foreach (var sprite in sprites) {
                    Native.Set(sprite, "Seated", true);
                    Native.Set(sprite, "Wait", 5d);
                    Native.Set(sprite, "ReactFor", 0d);
                }
                Native.Call(layer.GetType(), "Paint", layer);
                window.UpdateLayout();
                foreach (var sprite in sprites) {
                    var frame = (BitmapSource)sprite.Source;
                    byte[] rgba = new byte[frame.PixelWidth * frame.PixelHeight * 4];
                    frame.CopyPixels(rgba, frame.PixelWidth * 4, 0);
                    int bottom = -1;
                    for (int k = rgba.Length - 1; k >= 3; k -= 4)
                        if (rgba[k] >= 48) { bottom = k / 4 / frame.PixelWidth; break; }
                    double feet = sprite.TranslatePoint(new Point(sprite.ActualWidth / 2,
                        sprite.ActualHeight * (bottom + 1) / frame.PixelHeight), layer).Y;
                    double floor = (double)Native.Get(layer, "floor")!;
                    log($"{sprite.Name} sitting: last visible row={bottom}/{frame.PixelHeight}, foot={feet:F2}, floor={floor:F2}.");
                    Native.Check(bottom > 0 && bottom < frame.PixelHeight - 1 && feet < layer.ActualHeight &&
                        Math.Abs(feet - floor) <= 1, "The seated sprite was cropped or floating.");
                }
                capture("neuro-seated");
            } finally {
                for (int i = 0; i < sprites.Length; i++) {
                    Native.Set(sprites[i], "Seated", seated[i]);
                    Native.Set(sprites[i], "Wait", waits[i]);
                }
                Native.Call(layer.GetType(), "Paint", layer);
            }
        }

        internal void CheckInteractions(Action<string> capture)
        {
            var layer = CheckHome();
            var neuro = (Image)layer.Children[0];
            var evil = (Image)layer.Children[1];
            Native.Check(neuro.Name == "Neuron" && evil.Name == "Eviling", "Wrong companion pair.");
            capture("neuro-companions");
            CheckSeated(layer, capture, neuro, evil);
            if (MotionPreferences.AllowsAnimation) {
                CheckHit(layer, neuro);
                CheckHit(layer, evil);
                var before = neuro.Source;
                Native.Call(layer.GetType(), "React", layer, 0);
                VisualAssetChecks.Pump(() => neuro.Source != before, "Neuro reaction frame", 1800);
                VisualAssetChecks.Observe(430);
                capture("neuro-companion-heart");
                var start = neuro.TranslatePoint(new Point(neuro.ActualWidth / 2, neuro.ActualHeight / 2), layer);
                Native.Call(layer.GetType(), "DropCompanion", layer, 0, new Point(start.X, start.Y - 135));
                VisualAssetChecks.Observe(100);
                double CenterY() => neuro.TranslatePoint(new Point(neuro.ActualWidth / 2, neuro.ActualHeight / 2), layer).Y;
                Native.Check(CenterY() < start.Y - 45, "The lifted sprite snapped to the ground.");
                VisualAssetChecks.Pump(() => Math.Abs(CenterY() - start.Y) < 2, "companion returning to the floor");
                var target = evil.TranslatePoint(new Point(evil.ActualWidth / 2, evil.ActualHeight / 2), layer);
                Native.Call(layer.GetType(), "DropCompanion", layer, 0, target);
                VisualAssetChecks.Pump(() => Flag(layer, "Hugging") && Ready(neuro) && !evil.IsVisible,
                    "dropping the twins together");
                // Wait for the embrace itself, not its opening, side-by-side pose.
                var poses = new HashSet<ImageSource>();
                VisualAssetChecks.Pump(() => {
                    if (!Flag(layer, "Hugging")) return true;
                    if (neuro.Source is { } frame) poses.Add(frame);
                    return poses.Count >= 6;
                }, "moving through the hug sequence");
                Native.Check(poses.Count >= 6 && Flag(layer, "Hugging"), "The hug did not play its sprite frames.");
                capture("neuro-hug");
                CheckHome();
                log("PASS companion opaque/transparent hit tests, reaction, hug and separation.");
            }

            // Only update the fixture cache. Never persist preview preferences.
            bool enabled = Settings.Get<bool>(Setting);
            Native.Check(enabled, "Companions should be enabled by default.");
            try {
                Native.Cache(Setting, false);
                Refresh(window);
                VisualAssetChecks.Pump(() => !layer.IsVisible && !Flag(layer, "IsAnimating"), "disable companions");
                CheckHidden();
            } finally {
                Native.Cache(Setting, enabled);
                Refresh(window);
            }
            CheckHome();
            log("PASS home companions, card bounds and preference round trip.");
        }

        internal void CheckPaused()
        {
            Native.Check(Current is not { } layer || !Flag(layer, "IsAnimating"), "Companions kept animating.");
        }

        internal void CheckHidden()
        {
            Native.Check(Current?.IsVisible != true, "Companions stayed visible away from the home page.");
            CheckPaused();
        }

        internal void CheckModal()
        {
            Native.Check(Current is { IsVisible: true, IsHitTestVisible: false }, "Modal did not isolate companions.");
            CheckPaused();
        }

        internal void VerifyCleanupOnClose()
        {
            var layer = CheckHome();
            window.Closed += (_, _) => Native.Check(!Flag(layer, "IsAnimating"), "Companion clock survived its window.");
        }
    }
}

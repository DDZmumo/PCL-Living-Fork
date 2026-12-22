// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using PCLLF.Wpf.Glass;

namespace PCLLF.Modern.Wpf.Tests;

internal static class GlassPixelChecks {
    private static byte[] Paint(FrameworkElement layer, double scale) {
        VisualTreeHelper.SetRootDpi(layer, new DpiScale(scale, scale));
        layer.Measure(new Size(layer.Width, layer.Height));
        layer.Arrange(new Rect(0, 0, layer.Width, layer.Height));
        layer.UpdateLayout();
        int width = (int)Math.Round(layer.Width * scale), height = (int)Math.Round(layer.Height * scale);
        var raster = new RenderTargetBitmap(width, height, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        raster.Render(layer);
        var pixels = new byte[width * height * 4];
        raster.CopyPixels(pixels, width * 4, 0);
        return pixels;
    }

    internal static void Run() {
        CheckReportEdge();
        if (!UiEffects.Available || !UiEffects.HardwareEligible || UiEffects.ForceCpu) return;
        if (GlassCompositeEffect.Shader.Value == null) throw new InvalidOperationException("Embedded GlassComposite failed verification.");
        CheckClassicWater();
        CheckModalGaussian();
        CheckTide();
        CheckTransitions();
        CheckTone();
        CheckGeometry();
    }

    private static void CheckModalGaussian() {
        if (SceneBlurEffect.Shader.Value == null) throw new InvalidOperationException("SceneBlur bytecode verification failed.");
        foreach (double scale in new[] { 1d, 1.25, 1.5, 1.75, 2 }) {
            const int side = 112;
            var horizontal = new SceneBlurEffect();
            var vertical = new SceneBlurEffect();
            var content = new Grid { Background = Brushes.Black, Effect = horizontal };
            content.Children.Add(new Border { Background = Brushes.White, Width = 2 / scale, Height = 2 / scale });
            var body = new Border { Width = side, Height = side, Child = content, Effect = vertical };
            var dpi = new DpiScale(scale, scale);
            horizontal.SetAxis(new Size(side, side), dpi, 6, true);
            vertical.SetAxis(new Size(side, side), dpi, 6, false);
            byte[] pixels = Paint(body, scale);
            int width = (int)(side * scale), center = width / 2;
            int Luma(int x, int y) => pixels[4 * ((center + y) * width + center + x)];
            if (Luma(0, 0) is < 6 or > 32 || Luma(6, 0) < 1 || Luma(0, 6) < 1 || Luma(12, 0) > 0)
                throw new InvalidOperationException($"Unexpected Gaussian spread at {scale}: {Luma(0,0)}, {Luma(6,0)}, {Luma(0,6)}.");
            for (int i = 1; i <= 10; i++)
                if (Luma(i, 0) > Luma(i - 1, 0) + 1 || Luma(0, i) > Luma(0, i - 1) + 1 ||
                    Math.Abs(Luma(i, 0) - Luma(0, i)) > 1 || Math.Abs(Luma(i, 0) - Luma(-1 - i, 0)) > 1)
                    throw new InvalidOperationException($"Gaussian halo or asymmetric sample at {scale}, offset {i}.");
        }
        Console.WriteLine("PASS modal Gaussian: symmetric, single peak from 100% to 200% DPI.");
    }

    // RenderTargetBitmap runs the shader through WPF's software rasterizer.
    // This tests coverage and premultiplied color, not hardware throughput.
    internal static void CheckStaticPlane() {
        var pixels = Enumerable.Range(0, 128 * 80).Select(i => i % 128 < 64 ? -65536 : -16776961).ToArray();
        var source = BitmapSource.Create(128, 80, 96, 96, PixelFormats.Pbgra32, null, pixels, 512);
        source.Freeze();
        var host = new Border();
        host.Arrange(new Rect(0, 0, 128, 80));
        if (!WallpaperBlurCache.TryStaticPlane(host, source, Stretch.Fill, 24, out var frame) ||
            !WallpaperBlurCache.TryStaticPlane(host, source, Stretch.Fill, 24, out var second) ||
            !ReferenceEquals(frame.Source, second.Source) || frame.Padding != 48)
            throw new InvalidOperationException("Static plane was not shared.");
        var image = frame.Source;
        var panel = new Grid { RenderTransform = new TranslateTransform(3, 4) };
        host.Child = panel;
        host.Measure(new Size(128, 80));
        host.Arrange(new Rect(0, 0, 128, 80));
        var bounds = new Rect(host.RenderSize);
        if (GlassBackdropSampling.ViewportBounds(panel, host, bounds) != panel.TransformToVisual(host).TransformBounds(bounds) ||
            GlassBackdropSampling.VisibleContentBounds(panel, host) != host.TransformToVisual(panel).TransformBounds(bounds))
            throw new InvalidOperationException("Scroll viewport coordinates drifted.");
        var layer = new Border { Width = 224, Height = 176, Background = new ImageBrush(image) };
        var result = Paint(layer, 1);
        int Channel(int x, int c) => result[(88 * 224 + x) * 4 + c];
        if (Channel(48, 2) < 245 || Channel(175, 0) < 245 || Channel(112, 0) < 45 ||
            Channel(112, 2) < 45 || Channel(48, 3) != 255 || Channel(175, 3) != 255)
            throw new InvalidOperationException($"Static blur edge/seam mismatch: {Channel(48,2)}, {Channel(175,0)}, {Channel(112,0)}, {Channel(112,2)}.");
        Console.WriteLine("PASS cached static plane, opaque edges and blurred seam.");
        if (!DevComposition.StaticRequested) return;
        var card = new GlassSurface { WallpaperSource = source, BlurRadius = 24 };
        var window = new Window { Content = card, Width = 240, Height = 160, ShowActivated = false };
        try {
            UiEffects.SetBackend(window, 1);
            window.Show();
            foreach (int mode in new[] { 1, 2, 1 }) {
                UiEffects.SetBackend(window, mode);
                window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                var material = VisualTreeHelper.GetChild(card, 0);
                var plane = VisualTreeHelper.GetChild(material, 0);
                var field = plane.GetType().GetField("Frame", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                bool enabled = UiEffects.Supports(card, UiShader.Blur);
                if (field?.GetValue(plane) is not WallpaperBlurCache.Frame sample || sample.Padding <= 0 ||
                    (sample.Source is DrawingImage) != enabled)
                    throw new InvalidOperationException($"Wrong static wallpaper for backend {mode}.");
                Console.WriteLine($"PASS static backend={mode} cachedPlane={enabled}");
            }
        } finally { window.Close(); }
    }

    internal static void CheckSpectrum() {
        foreach (bool line in new[] { false, true }) {
            var effect = new SpectrumBarsEffect(line);
            var layer = new Border { Width = 200, Height = 80, Background = Brushes.Transparent, Effect = effect };
            byte[] Frame(double level, Color ink) {
                if (line) {
                    var points = Enumerable.Range(0, 6).Select(i => new Point(i * 40, 78 - level * 72)).ToArray();
                    effect.SetLine(points, 1, ink, 200, 80, 74, 1);
                } else effect.SetBars(Enumerable.Repeat(level, 20).ToArray(), 1, ink, 200, 80, 5, 1);
                return Paint(layer, 1);
            }
            var high = Frame(.8, Colors.White);
            var low = Frame(.2, Colors.White);
            var tint = Frame(.2, Colors.Red);
            var restored = Frame(.8, Colors.White);
            static int Coverage(byte[] bytes) => bytes.Where((_, i) => i % 4 == 3).Count(v => v > 8);
            if (Coverage(low) < 500 || Coverage(high) <= Coverage(low) * 2 || low.AsSpan().SequenceEqual(tint) ||
                Coverage(tint) != Coverage(low) || !restored.AsSpan().SequenceEqual(high))
                throw new InvalidOperationException($"Spectrum sampler or ink failed to update, line={line}.");
            Console.WriteLine($"PASS retained spectrum pixels line={line} high={Coverage(high)} low={Coverage(low)}");
        }
    }

    private static void CheckClassicWater() {
        if (ClassicWaterEffect.Shader.Value == null) throw new InvalidOperationException("Missing classic water shader.");
        var effect = new ClassicWaterEffect();
        var layer = new Border { Width = 320, Height = 200, Background = Brushes.White, Effect = effect };
        foreach (double dpi in new[] { 1d, 1.25, 2 }) {
            effect.Update(new Size(320, 200), 180, 200, .6, true, dpi);
            var pixels = Paint(layer, dpi);
            int Alpha(int x, int y) => pixels[((int)(y*dpi)*(int)(320*dpi)+(int)(x*dpi))*4+3];
            if (Alpha(2, 2) != 0 || Alpha(318, 198) < 35 || Alpha(160, 100) < 8 ||
                Alpha(318, 198) > 50) throw new InvalidOperationException("Classic water direction or depth failed.");
            effect.Update(new Size(320, 200), 180, 200, 1.25, true, dpi);
            if (pixels.AsSpan().SequenceEqual(Paint(layer, dpi)))
                throw new InvalidOperationException("Classic ripple phase did not advance.");
        }
        Console.WriteLine("PASS classic water and ripples: transparent corner, two layers, depth and movement.");
    }

    private static void CheckTide() {
        if (TideEffect.Shader.Value == null) throw new InvalidOperationException("Missing water shader.");
        var effect = new TideEffect();
        var layer = new Border { Width = 224, Height = 120, Background = Brushes.White, Effect = effect };
        foreach (double dpi in new[] { 1d, 1.25, 1.5, 2 }) {
            int w = (int)(224*dpi), h = (int)(120*dpi);
            foreach (double phase in new[] { 0, .75, 4.9, 86400 * 2.7 }) {
                effect.Update(120, 60, phase, dpi);
                var pixels = Paint(layer, dpi);
                for (int x = 0; x < w; x += 7) {
                    double t = (double)x / w;
                    double y = 60 + 6 * Math.Sin(phase + t * 2 * Math.PI) + 3 * Math.Sin(1.7 * phase + t * 4 * Math.PI);
                    int edge = 0;
                    while (edge < h && pixels[(edge*w+x)*4+3] < 128) edge++;
                    if (Math.Abs(edge - y*dpi) > 1.6)
                        throw new InvalidOperationException($"Tide edge at {x}, {dpi}x: {edge}, expected {y*dpi:F1}.");
                }
            }
            effect.Update(120, -10, .75, dpi);
            var full = Paint(layer, dpi);
            if (full.Where((_, i) => i % 4 == 3).Any(a => a < 254))
                throw new InvalidOperationException("Tide did not fill at completion.");
        }
        Console.WriteLine("PASS Tide: two waves, long playback, full level, four DPI scales.");
    }

    private static void CheckTransitions() {
        if (MotionFadeEffect.Shader.Value == null || BubbleDissolveEffect.Shader.Value == null)
            throw new InvalidOperationException("Transition shaders unavailable.");
        var layer = new Border { Width = 320, Height = 180, Background = Brushes.White };
        var fade = new MotionFadeEffect();
        layer.Effect = fade;
        foreach (double scale in new[] { 1d, 1.25, 2 }) {
            fade.Update(layer, .5, .45);
            var pixels = Paint(layer, scale);
            int stride = (int)(320 * scale);
            int Alpha(int x, int y) => pixels[((int)(y * scale) * stride + (int)(x * scale))*4+3];
            if (Alpha(160,90) < 250 || Alpha(160,10) - Alpha(160,170) < 15)
                throw new InvalidOperationException("Depth fade lost alpha or direction.");
            var bubbles = new BubbleDissolveEffect();
            layer.Effect = bubbles;
            foreach (bool closing in new[] { false, true }) {
                bubbles.Update(layer.RenderSize, .52, .6, .46, closing, true);
                pixels = Paint(layer, scale);
                if ((Alpha(160,90) > 128) != closing || (Alpha(10,10) > 128) == closing)
                    throw new InvalidOperationException("Bubble transition direction changed.");
                bubbles.Update(layer.RenderSize, 1.1, .6, .46, closing, true);
                pixels = Paint(layer, scale);
                if (pixels.Where((_, i) => i % 4 == 3).Any(a => a != 0))
                    throw new InvalidOperationException("Bubble mask kept visible pixels at the end.");
            }
            layer.Effect = fade;
        }
        Console.WriteLine("PASS GPU motion shader bytecode: alpha, direction and bubble endpoints at three DPI scales.");
    }

    internal static void CheckReveal() {
        if (RailRevealEffect.Shader.Value == null) throw new InvalidOperationException("Missing RailReveal bytecode.");
        var effect = new RailRevealEffect();
        var fill = new SolidColorBrush(Color.FromArgb(128, 200, 120, 80));
        var layer = new Border { Width = 176, Height = 128, Background = fill, Effect = effect };
        int frames = 0;
        foreach (double scale in new[] { 1, 1.25, 1.5, 1.75, 2 }) {
            effect.SetOutline(12 * scale, 2 * scale, Brushes.White);
            foreach (int width in new[] { 64, 120, 168, 96, 64 }) {
                int height = 64 + (width - 64) / 2;
                effect.Resize(new Size(176, 128), new Size(width, height), scale);
                var pixels = Paint(layer, scale);
                int stride = (int)(176 * scale);
                int At(int x, int y, int c) => pixels[((int)(y * scale) * stride + (int)(x * scale)) * 4 + c];
                if (At(0, 0, 3) != 0 || At(width + 2, 20, 3) != 0 || At(20, height + 2, 3) != 0 ||
                    At(width - 1, 25, 3) < 245 || At(25, height - 1, 3) < 245 ||
                    Math.Abs(At(20, 20, 3) - 128) > 2 || Math.Abs(At(20, 20, 2) - 100) > 2)
                    throw new InvalidOperationException($"Rail coverage or tint mismatch {width}x{height} at {scale}x.");
                frames++;
            }
        }
        Console.WriteLine($"PASS RailReveal {frames} frames at five DPI scales, clipped rim and alpha.");
    }

    private static void CheckTone() {
        int samples = 0, peak = 0;
        long start = Stopwatch.GetTimestamp();
        var shader = new GlassCompositeEffect();
        var layer = new Border { Width = 96, Height = 64, Effect = shader };
        shader.SetGeometry(new Size(96, 64), 1, new CornerRadius(), 0, 0);
        foreach (var tone in new[] { GlassTone.Neutral, new GlassTone(.09, .65, 1.2), new GlassTone(-.08, 1.2, .7),
            new GlassTone(.04, 0, 1.12) }) {
            shader.SetInk(default, null, tone);
            foreach (var color in new[] { Colors.Red, Colors.Blue, Colors.Black, Colors.White, Colors.Gray, Colors.Chartreuse }) {
                foreach (byte alpha in new byte[] { 0, 47, 128, 255 }) {
                    var input = Color.FromArgb(alpha, color.R, color.G, color.B);
                    layer.Background = new SolidColorBrush(input);
                    var output = Paint(layer, 1);
                    var expected = tone.Apply(input);
                    var reference = new[] { expected.B, expected.G, expected.R, (byte)255 };
                    for (int channel = 0; channel < 4; ++channel) {
                        int actual = output[(96 * 32 + 48) * 4 + channel];
                        int target = (int)Math.Round(reference[channel] * alpha / 255d);
                        peak = Math.Max(peak, Math.Abs(actual - target));
                        if (peak > 3 || actual > alpha + 1 || (alpha == 0 && actual != 0))
                            throw new InvalidOperationException($"Tone {tone}, input {input}, channel {channel}: {actual} vs {target}.");
                    }
                    samples++;
                }
            }
        }
        Console.WriteLine($"PASS TONE swatches={samples} maxError={peak} renderAndReadbackMs={Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1}");
    }

    private static void CheckGeometry() {
        bool failed = false;
        foreach (double scale in new[] { 1, 1.25, 1.5, 1.75, 2 }) {
            int w = (int)(168 * scale), h = (int)(112 * scale);
            int total = 0, mismatches = 0, interior = 0, outer = 0;
            foreach (CornerRadius radius in new[] { new CornerRadius(0), new CornerRadius(12), new CornerRadius(12, 0, 24, 8),
                new CornerRadius(250, 12, 8, 300) }) {
                foreach (var fill in new[] { Brushes.White, Brushes.DarkSlateBlue }) {
                    var shader = new GlassCompositeEffect();
                    var layer = new Border { Width = 168, Height = 112, Background = fill, Effect = shader };
                    shader.SetGeometry(new Size(168, 112), scale, radius, 1, 0);
                    var edge = fill == Brushes.White ? Brushes.Black : Brushes.White;
                    shader.SetInk(default, edge, GlassTone.Neutral);
                    var pixels = Paint(layer, scale);
                    double Limit(double v) => Math.Min(56, v);
                    var reference = Paint(new Border { Width = 168, Height = 112, Background = fill, BorderBrush = edge,
                        BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(Limit(radius.TopLeft),
                            Limit(radius.TopRight), Limit(radius.BottomRight), Limit(radius.BottomLeft)) }, scale);
                    for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) {
                        int index = (y * w + x) * 4;
                        double r = Limit(y < h / 2 ? (x < w / 2 ? radius.TopLeft : radius.TopRight)
                            : (x < w / 2 ? radius.BottomLeft : radius.BottomRight)) * scale;
                        double dx = r - Math.Min(x + .5, w - x - .5), dy = r - Math.Min(y + .5, h - y - .5);
                        double d = Math.Sqrt(Math.Pow(Math.Max(dx, 0), 2) + Math.Pow(Math.Max(dy, 0), 2))
                            + Math.Min(Math.Max(dx, dy), 0) - r;
                        int a = pixels[index + 3];
                        if ((d < -1.1 && a < 250 || d > 1.1 && a > 5) && interior + outer < 5)
                            Console.WriteLine($"MISMATCH r={r} at {x},{y} expectedDistance={d:F3} alpha={a}");
                        if (d < -1.1 && a < 250) interior++;
                        if (d > 1.1 && a > 5) outer++;
                        if (Math.Abs(a - reference[index + 3]) > 80) mismatches++;
                        total++;
                    }
                    int mid = w / 2 * 4;
                    if (pixels[mid + 3] < 250 || Math.Abs(pixels[mid] - edge.Color.B) > 35)
                        throw new InvalidOperationException($"Missing top border at {scale}, B={pixels[mid]}, alpha={pixels[mid + 3]}.");
                }
            }
            Console.WriteLine($"SDF scale={scale} pixels={total} interiorHoles={interior} exteriorLeaks={outer} edgeDelta={mismatches}");
            if (interior + outer != 0 || mismatches > total / 100)
                failed = true;
        }
        if (failed) throw new InvalidOperationException("Incorrect corner coverage.");
    }

    // An alpha fade of the original and fixed blur keeps a sharp component at mid-transition.
    private static void CheckReportEdge() {
        var target = new Grid { Width = 240, Height = 112, Background = Brushes.Black };
        target.Children.Add(new Border { Width = 120, HorizontalAlignment = HorizontalAlignment.Left, Background = Brushes.White });
        var original = Paint(target, 1);
        target.Effect = new BlurEffect { Radius = 3, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance };
        var animated = Paint(target, 1);
        target.Effect = new BlurEffect { Radius = 6, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance };
        var steady = Paint(target, 1);
        int Edge(byte[] pixels) => pixels[(56 * 240 + 119) * 4] - pixels[(56 * 240 + 120) * 4];
        double fade = .5 * (Edge(original) + Edge(steady));
        Console.WriteLine($"REPORT half-fade edge={fade:F1} dynamic-radius edge={Edge(animated)}");
        if (Edge(original) != 255 || fade <= Edge(animated)) throw new InvalidOperationException("Unexpected report blur edge.");
    }
}

using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using PCLLF.Wpf.Glass;

namespace PCLLF.Modern.Wpf.Tests;

internal static class WallpaperBlurChecks {
    private static void CheckSceneVideoConversion() {
        // Non-aligned widths exercise both the vector loop and its scalar tail.
        foreach (int width in new[] { 2, 8, 18, 1762 }) {
            const int height = 6;
            int count = width * height;
            var bytes = new byte[count * 3 / 2];
            new Random(width).NextBytes(bytes);
            bytes[0] = 16; bytes[1] = 235;
            bytes[count] = bytes[count + 1] = 128;
            var result = new byte[count * 4];
            MediaFoundationVideoReader.ConvertScene709(bytes, result, width, height);
            for (int i = 0; i < count; i++) {
                int chroma = count + i / width / 2 * width + (i % width & ~1);
                double y = (bytes[i] - 16) * 255.0 / 219;
                double u = (bytes[chroma] - 128) * 255.0 / 224;
                double v = (bytes[chroma + 1] - 128) * 255.0 / 224;
                static bool Near(byte channel, double value) => Math.Abs(channel - Math.Clamp(value, 0, 255)) <= 1.1;
                if (!Near(result[i * 4], y + 1.8556 * u) || !Near(result[i * 4 + 1], y - .187324 * u - .468124 * v) ||
                    !Near(result[i * 4 + 2], y + 1.5748 * v) || result[i * 4 + 3] != 255)
                    throw new InvalidOperationException($"BT.709 frame conversion mismatch at {width}/{i}");
            }
        }
        Console.WriteLine("PASS BT.709 NV12 to BGRA conversion and scalar tail.");
    }

    internal static void Run() {
        CheckSceneVideoConversion();
        CheckVideoSampling();
        CheckRasterOwnership();
        CheckGameBackgroundTrim();
        CheckTransformReaders();
        CheckRetainedOpacity();
        CheckComposite();
        foreach (var (width, height) in new[] { (1, 9), (3, 1), (3, 13), (16, 2), (17, 11), (320, 180) }) {
            var actual = new byte[width * height * 4];
            new Random(width * height).NextBytes(actual);
            byte[] expected = actual;
            // The three box radii for sigma 2 are [1, 1, 2]; for sigma 3 they are [2, 2, 3].
            for (int pass = 0; pass < 3; pass++) {
                expected = ReferencePass(expected, width, height, pass < 2 ? 1 : 2, vertical: false);
                expected = ReferencePass(expected, width, height, pass < 2 ? 2 : 3, vertical: true);
            }
            WallpaperBlurCache.BlurPbgra32(actual, width, height, 2, 3);
            if (!actual.AsSpan().SequenceEqual(expected))
                throw new InvalidOperationException($"Wallpaper blur differs from the reference at {width}x{height}.");
        }
        // The cleared private-capture path always uses sliding sums. Compare
        // against it across both fast-path cutoffs, including a non-vector tail.
        foreach (int width in new[] { 7, 8, 9, 15, 23, 319, 1024, 1025 })
        foreach (double sigma in new[] { 0d, 1d, 2.5, 4d, 6d, 7d, 8d, 12d }) {
            const int height = 13;
            var actual = new byte[width * height * 4 + 32];
            new Random(width).NextBytes(actual);
            actual.AsSpan(0, width * 4).Fill(255);
            var expected = (byte[])actual.Clone();
            WallpaperBlurCache.BlurPbgra32(expected, width, height, sigma, 8 - sigma / 2, clear: true);
            WallpaperBlurCache.BlurPbgra32(actual, width, height, sigma, 8 - sigma / 2);
            if (!actual.AsSpan().SequenceEqual(expected))
                throw new InvalidOperationException($"Small-kernel blur differs at width {width}, sigma {sigma}.");
        }
        Console.WriteLine("PASS exact wallpaper blur across vector blocks, scalar tails and clamped edges.");
    }

    private static void CheckTransformReaders() {
        var host = new Border();
        string seen = "";
        bool nested = false;
        GlassSurface.TransformWatch second = default, late = default;
        Action repeated = () => seen += "R";
        var first = new GlassSurface.TransformWatch(host, () => {
            seen += "A";
            if (nested) return;
            nested = true;
            second.Dispose();
            late = new GlassSurface.TransformWatch(host, () => seen += "C");
            host.RenderTransformOrigin = new Point(.5, .5);
        });
        var earlier = new GlassSurface.TransformWatch(host, repeated);
        second = new GlassSurface.TransformWatch(host, () => seen += "B");
        var later = new GlassSurface.TransformWatch(host, repeated);
        later.Dispose();
        host.RenderTransform = new TranslateTransform(1, 1);
        if (seen != "AARCRB") throw new InvalidOperationException($"Transform reader snapshot or order changed: {seen}");
        first.Dispose(); earlier.Dispose(); late.Dispose();
        host.RenderTransform = Transform.Identity;
        if (seen != "AARCRB") throw new InvalidOperationException("Detached transform reader received a notification.");

        var readers = new GlassSurface.TransformWatch[512];
        for (int i = 0; i < readers.Length; ++i) readers[i] = new GlassSurface.TransformWatch(host, repeated);
        long start = GC.GetAllocatedBytesForCurrentThread();
        foreach (var reader in readers) reader.Dispose();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        if (allocated > 32 * 1024) throw new InvalidOperationException($"Transform readers copied the entire list on removal: {allocated} B.");
        Console.WriteLine($"PASS transform readers retain order under reentry and duplicates, 512 removals allocated {allocated} B.");
    }

    private static void CheckRetainedOpacity() {
        var source = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Pbgra32, null, new[] { -1, -1, -1, -1 }, 8);
        source.Freeze();
        var host = new Border();
        var card = new GlassSurface {
            WallpaperHost = host, WallpaperSource = source, BlurRadius = 24,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0)
        };
        GlassMaterial.SetFallbackBrush(card, Brushes.Black);
        var window = new Window {
            Content = new Grid { Children = { host, card } }, ShowActivated = false, ShowInTaskbar = false,
            Left = -30000, Top = -30000, Width = 128, Height = 96, WindowStyle = WindowStyle.None
        };
        try {
            UiEffects.SetBackend(window, 0);
            window.Show();
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            var layer = VisualTreeHelper.GetChild(card, 0);
            var image = (UIElement)VisualTreeHelper.GetChild(layer, 0);
            var finish = (UIElement)VisualTreeHelper.GetChild(layer, 1);
            long built = WallpaperBlurCache.BuildCount;
            foreach (double opacity in new[] { .25, 0, .5, 1 }) {
                host.Opacity = opacity;
                if (!image.IsArrangeValid || !finish.IsArrangeValid)
                    throw new InvalidOperationException("An opacity-only fade invalidated the retained wallpaper or tint.");
                var result = new RenderTargetBitmap(128, 96, 96, 96, PixelFormats.Pbgra32);
                result.Render(card);
                var pixel = new byte[4];
                result.CopyPixels(new Int32Rect(64, 48, 1, 1), pixel, 4, 0);
                if (pixel[3] != 255 || Math.Abs(pixel[0] - opacity * 255) > 2 ||
                    WallpaperBlurCache.BuildCount != built)
                    throw new InvalidOperationException($"Wallpaper fade lost the opaque fallback or resampled the blur at {opacity}.");
            }
            Console.WriteLine("PASS retained wallpaper opacity, unchanged blur and opaque fallback.");
        } finally { window.Close(); }
    }

    private static void CheckComposite() {
        var backdrop = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Pbgra32, null, new int[] { -1, -1, -1, -1 }, 8);
        backdrop.Freeze();
        var card = new GlassSurface {
            Background = Brushes.Navy, TintOpacity = .5, BorderBrush = Brushes.Red,
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12, 0, 24, 6),
            BlurRadius = 24, Width = 168, Height = 112, WallpaperSource = backdrop, HighlightOpacity = 0,
            Child = new TextBlock { Text = "sharp", HorizontalAlignment = HorizontalAlignment.Left }
        };
        var window = new Window { Content = card, ShowActivated = false, ShowInTaskbar = false, Left = -30000, Top = -30000,
            Width = 168, Height = 112, ResizeMode = ResizeMode.NoResize, WindowStyle = WindowStyle.None };
        try {
            window.Show(); window.UpdateLayout();
            var layer = VisualTreeHelper.GetChild(card, 0);
            var plane = (FrameworkElement)VisualTreeHelper.GetChild(layer, 0);
            byte[] Render(int mode) {
                UiEffects.SetBackend(window, mode);
                window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                window.UpdateLayout();
                var image = new RenderTargetBitmap(168, 112, 96, 96, PixelFormats.Pbgra32);
                image.Render(card);
                var bytes = new byte[168*112*4];
                image.CopyPixels(bytes, 168*4, 0);
                return bytes;
            }
            var reference = Render(0);
            if (plane.Effect != null) throw new InvalidOperationException("Auto mode enabled an unqualified shader.");
            var actual = Render(1);
            if (UiEffects.CanUseShader(card)) {
                if (plane.Effect is not GlassCompositeEffect || card.Child.Effect != null || card.Effect != null)
                    throw new InvalidOperationException("Composite was not isolated on the wallpaper plane.");
                int center = (56*168 + 84)*4;
                for (int i = 0; i < 4; i++)
                    if (Math.Abs(reference[center+i] - actual[center+i]) > 2)
                        throw new InvalidOperationException($"Tint channel {i} differs: CPU {reference[center+i]}, shader {actual[center+i]}.");
                if (actual[3] > 5 || actual[167*4+3] < 250 || actual[center+3] != 255)
                    throw new InvalidOperationException($"Independent corner or opaque coverage failed: {actual[3]}, {actual[167*4+3]}, {actual[center+3]} vs {reference[3]}, {reference[167*4+3]}, {reference[center+3]}.");
                GlassMaterial.SetMinimumBackdropOpacity(card, .9);
                Render(1);
                if (plane.Effect != null) throw new InvalidOperationException("Shader bypassed the minimum readable opacity.");
                GlassMaterial.SetFallbackBrush(card, Brushes.Black);
                var protectedColor = Render(1);
                if (plane.Effect is not GlassCompositeEffect)
                    throw new InvalidOperationException("A frozen neutral background lost its composite.");
                var fallback = Render(0);
                for (int channel = 0; channel < 4; ++channel)
                    if (Math.Abs(protectedColor[center+channel] - fallback[center+channel]) > 2)
                        throw new InvalidOperationException("Shader weakened the text protection layer.");
                card.ClearValue(GlassMaterial.FallbackBrushProperty);
                GlassMaterial.SetMinimumBackdropOpacity(card, 0);
            } else if (plane.Effect != null) throw new InvalidOperationException("Missing capability did not fall back.");
            var forced = Render(2);
            if (plane.Effect != null || !reference.AsSpan().SequenceEqual(forced))
                throw new InvalidOperationException("CPU fallback did not restore original pixels.");
            var scene = new Image { Source = backdrop };
            var blur = new BlurEffect { Radius = 6 };
            var bars = new Border { Background = System.Windows.Media.Brushes.Transparent };
            bars.Measure(new Size(200, 80));
            bars.Arrange(new Rect(0, 0, 200, 80));
            var levels = new double[20];
            Array.Fill(levels, .8);
            foreach (int mode in new[] { 1, 2, 0 }) {
                UiEffects.SetBackend(scene, mode);
                UiEffects.SetBackend(bars, mode);
                UiEffects.UpdateSnapshot(scene, blur);
                bool active = UiEffects.UpdateBars(bars, levels, 1, Colors.White, 80, 5);
                if (UiEffects.CanUseShader(scene)) {
                    if (scene.Effect is not SceneBlurEffect || !active || bars.Effect is not SpectrumBarsEffect)
                        throw new InvalidOperationException("Shader policy did not reach the scene and spectrum.");
                    var bitmap = new RenderTargetBitmap(200, 80, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(bars);
                    var data = new byte[200*80*4];
                    bitmap.CopyPixels(data, 800, 0);
                    int columns = 0;
                    for (int x = 0; x < 200; x++)
                        if (data[(70*200+x)*4+3] > 32) columns++;
                    if (columns < 70 || columns > 130) throw new InvalidOperationException($"Wrong spectrum coverage: {columns}");
                } else if (!ReferenceEquals(mode == 2 ? null : blur, scene.Effect) || active || bars.Effect != null)
                    throw new InvalidOperationException("Fallback retained a custom composition layer.");
            }
            Console.WriteLine($"PASS glass composite isolation and fallback, embedded={UiEffects.Available}, tier={RenderCapability.Tier >> 16}.");
        } finally { window.Close(); }
    }

    private static void CheckVideoSampling() {
        var random = new Random(42);
        static uint Reference(uint a, uint b, uint c, uint d) {
            uint result = 0xff000000;
            for (int bits = 0; bits < 24; bits += 8) {
                uint sum = ((a >> bits) & 255) + ((b >> bits) & 255) + ((c >> bits) & 255) + ((d >> bits) & 255);
                result |= ((sum + 2) / 4) << bits;
            }
            return result;
        }
        // Cover every possible channel sum, including carry boundaries, and
        // independently varying channels and unused high bytes.
        uint Pixel(int value) => (uint)Math.Clamp(value, 0, 255) * 0x01010101u;
        for (int sum = 0; sum <= 1020; sum++) {
            var actual = VideoWallpaperPlayback.AverageBgr32(Pixel(sum), Pixel(sum-255), Pixel(sum-510), Pixel(sum-765));
            if (actual != (0xff000000 | Pixel((sum+2)/4))) throw new InvalidOperationException("Video averaging lost rounding.");
        }
        uint Next() => (uint)random.NextInt64(1L << 32);
        for (int i = 0; i < 100_000; ++i) {
            uint a = Next(), b = Next(), c = Next(), d = Next();
            if (VideoWallpaperPlayback.AverageBgr32(a, b, c, d) != Reference(a, b, c, d))
                throw new InvalidOperationException("Video wallpaper sampling changed a channel.");
        }
        Console.WriteLine("PASS video frost matches all 1021 sums and 100000 random four-pixel samples.");
    }

    private static void CheckRasterOwnership() {
        static Border Host(int width, int height) {
            var border = new Border();
            border.Measure(new Size(width, height));
            border.Arrange(new Rect(0, 0, width, height));
            return border;
        }
        var source = new WriteableBitmap(4, 4, 96, 96, PixelFormats.Pbgra32, null);
        var host = Host(256, 160);
        var popup = Host(256, 160);
        var first = WallpaperBlurCache.GetOrCreate(host, source, Stretch.Fill, 24);
        WallpaperBlurCache.ShareHostCache(popup, host);
        var second = WallpaperBlurCache.GetOrCreate(popup, source, Stretch.Fill, 24);
        if (first.Padding <= 0 || !ReferenceEquals(first.Source, second.Source))
            throw new InvalidOperationException("A popup rebuilt an identical raster.");
        WallpaperBlurCache.ShareHostCache(popup, null);
        WallpaperBlurCache.RemoveSource(popup, source);
        if (!WallpaperBlurCache.TryGet(host, source, Stretch.Fill, 24, out _))
            throw new InvalidOperationException("Closing a popup evicted the original owner's raster.");
        source.WritePixels(new Int32Rect(0, 0, 4, 4), new int[16], 16, 0);
        var replacement = WallpaperBlurCache.GetOrCreate(host, source, Stretch.Fill, 24);
        if (ReferenceEquals(first.Source, replacement.Source) || WallpaperBlurCache.Statistics(host).Count != 1)
            throw new InvalidOperationException("Mutable wallpaper revision did not replace obsolete pixels.");
        for (int i = 0; i < 8; i++)
            WallpaperBlurCache.GetOrCreate(host, source, Stretch.Fill, 30 + i);
        var stats = WallpaperBlurCache.Statistics(host);
        if (stats.Count != 6 || stats.Evictions != 3 || stats.Bytes <= 0)
            throw new InvalidOperationException("Invalid LRU accounting.");
        WallpaperBlurCache.RemoveSource(host, source);
        if (WallpaperBlurCache.Statistics(host).Bytes != 0) throw new InvalidOperationException("Source is still retained.");
        // Three large low-radius rasters exceed the byte cap before the six-slot cap.
        var large = Host(1920, 1440);
        for (int radius = 1; radius <= 3; radius++)
            WallpaperBlurCache.GetOrCreate(large, source, Stretch.Fill, radius);
        var retained = WallpaperBlurCache.Statistics(large);
        if (retained.Count is < 1 or > 2 || retained.Bytes > 32_000_000)
            throw new InvalidOperationException("Host retained more than one maximum-size image budget.");
        Console.WriteLine($"PASS shared raster lifetime, revision and budget: {retained.Count} large entries, {retained.Bytes} bytes.");
    }

    private static void CheckGameBackgroundTrim() {
        static Window Owner(FrameworkElement content) => new() {
            Content = content, ShowActivated = false, ShowInTaskbar = false, Left = -30000, Top = -30000,
            Width = 220, Height = 130, ResizeMode = ResizeMode.NoResize, WindowStyle = WindowStyle.None
        };
        var host = new Border();
        var planeHost = new Border();
        var other = new Border();
        var window = Owner(new Grid { Children = { host, planeHost } });
        var second = Owner(other);
        var source = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Pbgra32, null, new int[] { -1, -1, -1, -1 }, 8);
        source.Freeze();
        try {
            window.Show(); window.UpdateLayout();
            second.Show(); second.UpdateLayout();
            var untouched = WallpaperBlurCache.GetOrCreate(other, source, Stretch.Fill, 22);
            WallpaperBlurCache.GetOrCreate(host, source, Stretch.Fill, 18);
            WallpaperBlurCache.GetOrCreate(host, source, Stretch.Fill, 20);
            var displayed = WallpaperBlurCache.GetOrCreate(host, source, Stretch.Fill, 22);
            if (!WallpaperBlurCache.TryStaticPlane(planeHost, source, Stretch.Fill, 22, out var plane))
                throw new InvalidOperationException("Could not prepare the plane-only host.");
            var before = WallpaperBlurCache.Statistics(host);
            long idle = UiEffects.TrimBackgroundCache(window);
            var kept = WallpaperBlurCache.Statistics(host);
            if (kept.Count != 2 || idle <= 0 || idle + kept.Bytes != before.Bytes || UiEffects.TrimGameBackgroundCache(window) != 0 ||
                !WallpaperBlurCache.TryStaticPlane(planeHost, source, Stretch.Fill, 22, out var active) ||
                !ReferenceEquals(active.Source, plane.Source))
                throw new InvalidOperationException("A light background pass dropped current glass material.");

            window.Hide();
            bool published = false;
            using var pending = WallpaperBlurCache.PrepareResize(host, source, Stretch.Fill, 24, _ => published = true);
            if (pending == null || UiEffects.TrimGameBackgroundCache(window) != kept.Bytes ||
                UiEffects.TrimGameBackgroundCache(window) != 0 || WallpaperBlurCache.Statistics(host).Count != 0 ||
                WallpaperBlurCache.IsCurrentResize(pending, host, source, Stretch.Fill, 24))
                throw new InvalidOperationException("Deep trim retained raster storage or a stale resize.");
            if (!WallpaperBlurCache.TryGet(other, source, Stretch.Fill, 22, out var retained) ||
                !ReferenceEquals(retained.Source, untouched.Source))
                throw new InvalidOperationException("The game window dropped a different window's cache.");

            window.Show(); window.UpdateLayout();
            var rebuilt = WallpaperBlurCache.GetOrCreate(host, source, Stretch.Fill, 22);
            if (published || rebuilt.Padding <= 0 || ReferenceEquals(displayed.Source, rebuilt.Source) ||
                !WallpaperBlurCache.TryStaticPlane(planeHost, source, Stretch.Fill, 22, out var fresh) ||
                ReferenceEquals(plane.Source, fresh.Source))
                throw new InvalidOperationException("A recovered window reused stale glass frames.");
            var activity = PCLCS.LauncherActivity.For(window);
            var visibleBytes = WallpaperBlurCache.Statistics(host).Bytes;
            activity.SetSleeping(true);
            try {
                if (window.IsActive || !window.IsVisible || visibleBytes <= 0 ||
                    UiEffects.TrimGameBackgroundCache(window) != visibleBytes ||
                    WallpaperBlurCache.TryGet(host, source, Stretch.Fill, 22, out _) ||
                    rebuilt.Source is not BitmapSource { PixelWidth: > 0 })
                    throw new InvalidOperationException("Visible game sleep failed to evict the cache while preserving the displayed frame.");
            } finally { activity.SetSleeping(false); }
            var awake = WallpaperBlurCache.GetOrCreate(host, source, Stretch.Fill, 22);
            if (awake.Padding <= 0 || ReferenceEquals(awake.Source, rebuilt.Source) || UiEffects.TrimGameBackgroundCache(window) != 0)
                throw new InvalidOperationException("A stale game trim disturbed a restored window.");
            Console.WriteLine($"PASS game background trim: {kept.Bytes} cached raster bytes, visible game sleep, plane-only host, canceled resize, isolated recovery.");
        } finally { second.Close(); window.Close(); }
    }

    private static byte[] ReferencePass(byte[] source, int width, int height, int radius, bool vertical) {
        int bound = vertical ? height : width;
        radius = Math.Min(radius, bound - 1);
        if (radius == 0) return source;
        int kernel = radius * 2 + 1;
        var output = new byte[source.Length];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                for (int channel = 0; channel < 4; channel++) {
                    int sum = 0;
                    for (int offset = -radius; offset <= radius; offset++) {
                        int column = vertical ? x : Math.Clamp(x + offset, 0, width - 1);
                        int row = vertical ? Math.Clamp(y + offset, 0, height - 1) : y;
                        sum += source[(row * width + column) * 4 + channel];
                    }
                    output[(y * width + x) * 4 + channel] = (byte)((sum + radius) / kernel);
                }
        return output;
    }
}

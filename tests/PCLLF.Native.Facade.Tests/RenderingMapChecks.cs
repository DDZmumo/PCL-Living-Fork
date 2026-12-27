// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PCL;
using PCLLF.Wpf.Glass;

namespace PCLLF.Native.Facade.Tests;

// Opt-in, isolated WPF replay. Times are synchronous work on this dispatcher, not GPU frame times.
internal static class RenderingMapChecks {
    internal static void VerifyCpuOnly() {
        var assembly = typeof(UiEffects).Assembly;
        var policy = assembly.GetType("PCLLF.Wpf.Glass.UiEffects", true)!;
        Native.Check((bool)Native.Property(policy, "ForceCpu").GetValue(null)!, "CPU startup argument ignored.");
        foreach (string type in new[] { "GlassCompositeEffect", "SceneBlurEffect", "SpectrumBarsEffect", "GlowEffect" }) {
            var shader = assembly.GetType("PCLLF.Wpf.Glass." + type, true)!;
            var lazies = shader.GetFields(Native.Flags).Where(f => f.FieldType == typeof(Lazy<System.Windows.Media.Effects.PixelShader>));
            Native.Check(lazies.Any() && lazies.All(f => !((Lazy<System.Windows.Media.Effects.PixelShader>)f.GetValue(null)!).IsValueCreated),
                "An effect loaded bytecode in CPU mode.");
        }
        using var current = Process.GetCurrentProcess();
        Native.Check(current.Modules.Cast<ProcessModule>().All(m => !string.Equals(m.ModuleName, "ui_effects.dll", StringComparison.OrdinalIgnoreCase)),
            "CPU mode loaded the native probe.");
        Console.WriteLine("PASS CPU process override for the WPF assembly, no shader or native UI probe loaded.");
    }

    internal static void Run(string mode) {
        if (mode is "bundle" or "bundle-plain") {
            RenderingBundleChecks.Run(mode == "bundle");
            return;
        }
        bool baseline = mode == "A";
        AppContext.SetSwitch("PCLLF.Rendering.FullSizeSnapshot", baseline);
        AppContext.SetSwitch("PCLLF.Rendering.ImmediateReport", baseline || mode == "immediate");
        AppContext.SetSwitch("PCLLF.Rendering.SmallSnapshot", mode == "small");
        AppContext.SetSwitch("PCLLF.Rendering.DisablePaletteCache", baseline);
        var root = new Grid { Width = 1200, Height = 720, Background = Brushes.Black };
        var window = new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            ShowActivated = false, ShowInTaskbar = false, Left = -30000, Top = -30000,
            Width = 1200, Height = 720, Content = root };
        if (mode == "stress" && Environment.GetEnvironmentVariable("PCLLF_PROFILE_ONSCREEN") == "1") {
            var work = SystemParameters.WorkArea;
            window.Left = work.Left + Math.Max(0, (work.Width - window.Width) / 2);
            window.Top = work.Top + Math.Max(0, (work.Height - window.Height) / 2);
        }
        var pixels = new byte[1200 * 720 * 4];
        for (int i = 0; i < pixels.Length; i += 4) {
            int x = i / 4 % 1200, y = i / 4800;
            pixels[i + (x < 600 ? 2 : 0)] = 255;
            pixels[i + 1] = (byte)(y / 48 % 2 * 160);
            pixels[i + 3] = 255;
        }
        var picture = BitmapSource.Create(1200, 720, 96, 96, PixelFormats.Bgra32, null, pixels, 4800);
        picture.Freeze();
        try {
            window.Show();
            VisualAssetChecks.Drain();
            if (mode == "page") {
                RailAllocationChecks.Page(root, picture);
                return;
            }
            if (mode == "alloc") {
                RailAllocationChecks.Run(root, picture);
                return;
            }
            if (mode == "faults") {
                RenderingSceneChecks.Faults(window, root, picture);
                return;
            }
            if (mode == "stress") {
                RenderingProfile.Run(window, root, picture);
                return;
            }
            if (mode == "decor") {
                DecorationChecks.Run(root, window);
                return;
            }
            if (mode == "audio-device") {
                RenderingAudioChecks.Device(root);
                return;
            }
            if (mode == "audio") {
                RenderingAudioChecks.Run(root);
                return;
            }
            if (mode == "palette") {
                var palette = new GlassSidebarPalette();
                Measure("palette-extract", () => _ = palette.Read(picture, false));
                var latest = palette.Read(picture, false);
                var tone = latest[0];
                Measure("theme-tone-10000", () => {
                    for (int i = 0; i < 10000; i++) tone = GlassLauncherView.TonalTint(latest[0], i % 2 == 0, 220);
                });
                var card = new GlassSurface { Width = 400, Height = 300, WallpaperSource = picture,
                    Background = Brushes.Navy, BlurRadius = 24, TintOpacity = .65 };
                root.Children.Add(card);
                root.UpdateLayout();
                VisualAssetChecks.Drain();
                var cache = typeof(GlassSurface).Assembly.GetType("PCLLF.Wpf.Glass.WallpaperBlurCache", true)!;
                long Count() => (long)Native.Property(cache, "BuildCount").GetValue(null)!;
                long start = Count();
                foreach (int backend in new[] { 0, 1, 2 }) {
                    UiEffects.SetBackend(window, backend);
                    int tick = 0;
                    Measure($"opacity-{backend}", () => {
                        GlassMaterial.SetOpacityMultiplier(card, tick++ / 31d);
                        card.TintOpacity = tick / 31d;
                    });
                    VisualAssetChecks.Drain();
                    Measure($"render-{backend}", () => {
                        var raster = new RenderTargetBitmap(400, 300, 96, 96, PixelFormats.Pbgra32);
                        raster.Render(card);
                    });
                }
                VisualAssetChecks.Drain();
                Native.Check(Count() == start && ReferenceEquals(latest, palette.Read(picture, false)),
                    "Opacity changes forced a new blur or palette.");
                Console.WriteLine($"PASS palette opacity changes=93 rebuilds={Count()-start} active={tone}");
                return;
            }
            if (mode == "scene") {
                RenderingSceneChecks.Check(root, picture);
                return;
            }
            if (mode == "resize") {
                Resize(root, picture);
                return;
            }
            if (mode == "shader") {
                CheckShaderSwitch(window, root, picture);
                return;
            }
            Console.WriteLine($"Rendering {mode}, {VisualTreeHelper.GetDpi(root).PixelsPerInchX} DPI");
            Measure("palette", () => GlassSidebarPalette.Sample(picture));
            foreach (int count in new[] { 1, 10, 50 }) {
                ModernCards(root, picture, count);
                Reset(root);
            }
            Modal(root, picture);
        } finally { window.Close(); VisualAssetChecks.Drain(); }
    }

    private static void Resize(Grid root, BitmapSource picture) {
        var cache = typeof(GlassMaterial)
            .Assembly.GetType("PCLLF.Wpf.Glass.WallpaperBlurCache", true)!;
        long Builds() => (long)Native.Property(cache, "BuildCount").GetValue(null)!;
        var host = new Grid { Width = 1100, Height = 670, Background = new ImageBrush(picture) { Stretch = Stretch.Fill } };
        root.Resources["ColorBrushBackground"] = Brushes.Black;
        root.Children.Add(host);
        var stack = new System.Windows.Controls.Primitives.UniformGrid { Rows = 5, Columns = 10 };
        root.Children.Add(stack);
        _ = Stats(cache, host);
        var start = Builds();
        for (int i = 0; i < 50; ++i) {
            var item = new GlassSurface { WallpaperSource = picture, WallpaperHost = host, BlurRadius = 24,
                    Background = Brushes.Gray, TintOpacity = .2, CornerRadius = new CornerRadius(9) };
            item.Margin = new Thickness(4);
            stack.Children.Add(item);
        }
        root.UpdateLayout();
        VisualAssetChecks.Drain();
        Native.Check(Builds() == start + 1, "Resize fixture did not start with one shared image.");
        BitmapSource? Current(UIElement item) {
            var plane = VisualTreeHelper.GetChild(VisualTreeHelper.GetChild(item, 0), 0);
            var frame = Native.Get(plane, "Frame");
            return frame == null ? null : Native.Property(frame.GetType(), "Source").GetValue(frame) as BitmapSource;
        }
        double area = stack.Children.Cast<FrameworkElement>().Sum(card => card.ActualWidth * card.ActualHeight);
        var first = Current(stack.Children[0]);
        Native.Check(first != null, "First frame missing.");
        for (int change = 0; change < 21; ++change) {
            host.Width = 1000 - change;
            root.UpdateLayout();
            if (change == 10) stack.Children.RemoveRange(10, 9);
            ((GlassSurface)stack.Children[0]).TintOpacity = .1 + change * .01;
        }
        Native.Check(Current(stack.Children[0]) == first, "Resize removed the previous blur before the replacement arrived.");
        VisualAssetChecks.Pump(() => Current(stack.Children[0]) is { } next && next != first, "coalesced CPU resize");
        VisualAssetChecks.Drain();
        var last = Current(stack.Children[0]);
        Native.Check(Builds() == start + 2 && last!.IsFrozen && Math.Abs(last.Width - (host.ActualWidth + 96)) < .01 &&
            stack.Children.Cast<UIElement>().All(item => ReferenceEquals(Current(item), last)),
            $"Resize fan-out failed:, builds={Builds()-start}, host={host.ActualWidth}, raster={last?.Width}.");
        // Keep both pixel workers occupied so the dispatcher can drain without racing a completed
        // blur. Presentation-only changes must leave the original job (and its capture) intact.
        using (var resume = new ManualResetEventSlim()) {
            Task<bool> Block() => PCLCS.UiComputation.RunAsync(_ => resume.Wait(TimeSpan.FromSeconds(10)), CancellationToken.None);
            var workers = Task.WhenAll(Block(), Block());
            try {
                host.Width -= 1;
                root.UpdateLayout();
                VisualAssetChecks.Drain();
                var hosts = Native.Field(cache, "Hosts").GetValue(null)!;
                object?[] args = [host, null];
                Native.Check((bool)Native.Call(hosts.GetType(), "TryGetValue", hosts, args)!, "Missing host cache.");
                var jobs = (System.Collections.IList)Native.Get(args[1]!, "Pending")!;
                Native.Check(jobs.Count == 1, $"Expected one pending blur, got {jobs.Count}.");
                var original = jobs[0];
                for (int i = 0; i < 8; ++i) {
                    host.Opacity = .8 + i * .02;
                    VisualAssetChecks.Drain();
                    Native.Check(jobs.Count == 1 && ReferenceEquals(original, jobs[0]) && Current(stack.Children[0]) == last,
                        $"Opacity animation restarted or dropped the resize blur.");
                }
                host.Width -= 1;
                root.UpdateLayout();
                VisualAssetChecks.Drain();
                Native.Check(jobs.Count == 1 && !ReferenceEquals(original, jobs[0]), "New bounds retained a stale resize job.");
            } finally {
                resume.Set();
                Native.Check(workers.GetAwaiter().GetResult().All(done => done), "Resize fixture workers timed out.");
            }
        }
        VisualAssetChecks.Pump(() => Current(stack.Children[0]) != last, "latest size after opacity animation");
        last = Current(stack.Children[0]);
        Native.Check(Builds() == start + 3 && last != null && Math.Abs(last.Width - (host.ActualWidth + 96)) < .01 &&
            stack.Children.Cast<UIElement>().All(item => ReferenceEquals(Current(item), last)), "Obsolete blur was published.");
        Console.WriteLine($"PASS resize opacity updates=8 restarts=0 staleReplaced=True");
        // A physical size change creates a fresh key. Evict old sizes while staying within both limits.
        for (int i = 0; i < 7; ++i) {
            host.Width -= 1;
            root.UpdateLayout();
            VisualAssetChecks.Pump(() => Current(stack.Children[0]) != last, "new resize result");
            last = Current(stack.Children[0]);
        }
        long before = Builds();
        host.Width -= 10;
        root.UpdateLayout();
        stack.Children.Clear();
        VisualAssetChecks.Drain();
        var stats = Stats(cache, host);
        Native.Check(stats.Evictions >= 3 && stats.Count <= 6 && stats.Bytes <= 32_000_000 && Builds() == before,
            "Blur pool exceeded its cap or published after the last card detached.");
        Console.WriteLine($"PASS resize layers=50 areaDip2={area:F1} changes=21 replacements=1 " +
            $"hits={stats.Hits} evictions={stats.Evictions} bytes={stats.Bytes} entries={stats.Count}");
    }

    private static void CheckShaderSwitch(Window window, Grid root, BitmapSource source) {
        Native.Check(UiEffects.Available,
            "Build the WPF assembly with EnableUiEffectsPrototype=true for this test.");
        var card = new GlassSurface { WallpaperSource = source, BlurRadius = 24, Background = Brushes.Navy,
            Width = 280, Height = 120, TintOpacity = .5, Child = new TextBlock { Text = "UI" } };
        var glow = new LauncherUpdateCardBackground { Width = 320, Height = 140 };
        var ui = new StackPanel { Children = { card, glow } };
        root.Children.Add(ui);
        root.UpdateLayout();
        VisualAssetChecks.Drain();
        static bool Shading(DependencyObject control) =>
            ((UIElement)VisualTreeHelper.GetChild(VisualTreeHelper.GetChild(control, 0), 0)).Effect?.GetType().Name == "GlassCompositeEffect";
        foreach (int mode in new[] { 0, 1, 2, 1, 2 }) {
            UiEffects.SetBackend(window, mode);
            ModTheme.RefreshDecorations();
            VisualAssetChecks.Drain();
            bool expected = UiEffects.CanUseShader(card);
            Native.Check(Shading(card) == expected && card.Child.Effect == null,
                "Glass effect missed a backend change or affected foreground.");
            bool enabled = expected && PCLLF.Wpf.Motion.MotionPreferences.AllowsAnimation;
            Native.Check((glow.Children[0].Effect != null) == enabled &&
                (glow.Children[1].Visibility == Visibility.Collapsed) == enabled,
                "Glow fallback left a duplicate or missing layer.");
            Console.WriteLine($"SHADER mode={mode} hardwareEligible={expected} modern={Shading(card)}");
        }
        root.Children.Clear();
        VisualAssetChecks.Drain();
        Native.Check(!(bool)Native.Get(glow, "moving")!, "Detached glow kept animating.");
    }

    private static void Reset(Grid root) {
        root.Children.Clear();
        root.UpdateLayout();
        VisualAssetChecks.Drain();
    }

    private static void Measure(string name, Action sample) {
        double[] ms = new double[31];
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < ms.Length; i++) {
            long start = Stopwatch.GetTimestamp();
            sample();
            ms[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Array.Sort(ms, 1, 30);
        Console.WriteLine($"BENCH {name} cold={ms[0]:F3} median={ms[15]:F3} p95={ms[29]:F3} ms allocated={bytes}");
    }

    private static (long Hits, long Evictions, long Bytes, int Count) Stats(Type type, FrameworkElement host) =>
        ((long, long, long, int))Native.Call(type, "Statistics", null, host)!;

    private static void ModernCards(Grid root, BitmapSource picture, int count) {
        var cache = typeof(GlassSurface).Assembly.GetType("PCLLF.Wpf.Glass.WallpaperBlurCache", true)!;
        long Builds() => (long)Native.Property(cache, "BuildCount").GetValue(null)!;
        var backdrop = new Image { Source = picture, Stretch = Stretch.Fill };
        _ = Stats(cache, backdrop);
        var stack = new StackPanel { MinHeight = 756 };
        for (int i = 0; i < count; i++) stack.Children.Add(new GlassSurface {
            Height = 64, Margin = new Thickness(20, 4, 20, 4), CornerRadius = new CornerRadius(8),
            Background = Brushes.Transparent, BlurRadius = 24, HighlightOpacity = 0,
            WallpaperSource = picture, WallpaperHost = backdrop
        });
        var scroll = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden };
        long before = Builds();
        root.Children.Add(backdrop);
        root.Children.Add(scroll);
        root.UpdateLayout();
        VisualAssetChecks.Drain();
        long prepared = Builds();
        var raster = new RenderTargetBitmap(1200, 720, 96, 96, PixelFormats.Pbgra32);
        int offset = 0;
        Measure($"modern{count}", () => {
            scroll.ScrollToVerticalOffset(count == 50 ? offset : offset % 72);
            offset += 36;
            root.UpdateLayout();
            raster.Render(root);
        });
        VisualAssetChecks.Drain();
        var stats = Stats(cache, backdrop);
        Console.WriteLine($"CACHE modern n={count} built={prepared-before} scrollRebuilds={Builds()-prepared} hits={stats.Hits} bytes={stats.Bytes} entries={stats.Count}");
        Native.Check(prepared - before == 1 && Builds() == prepared && stats.Count == 1 && stats.Hits >= count - 1,
            "Modern cards did not share the same frozen blur.");
        var sample = new byte[4];
        raster.CopyPixels(new Int32Rect(599, 36, 1, 1), sample, 4, 0);
        Native.Check(sample[0] > 40 && sample[2] > 40, "Modern cards lost one side of the wallpaper seam.");
        // Queue a second radius for all cards, then detach one and revert another
        // before dispatch. Neither can cancel a sibling's pending work.
        foreach (GlassSurface card in stack.Children) card.BlurRadius = 36;
        if (count > 1) {
            stack.Children.RemoveAt(0);
            ((GlassSurface)stack.Children[0]).BlurRadius = 24;
        }
        VisualAssetChecks.Drain();
        Native.Check(Builds() == prepared + 1 && Stats(cache, backdrop).Count == 2, "Radius changes missed or duplicated work.");
    }

    private static void Modal(Grid root, BitmapSource picture) {
        var body = new Grid { Background = new ImageBrush(picture) };
        for (int i = 0; i < 24; i++) body.Children.Add(new TextBlock {
            Text = "Minecraft   1.21.1   Fabric   Mod   资源管理", FontSize = 18,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(30, 28 * i, 0, 0)
        });
        var still = new Image { Stretch = Stretch.Fill };
        var scrim = new Border();
        var dialog = new Border { Width = 500, Height = 300, Background = Brushes.Black };
        root.Children.Add(body); root.Children.Add(still); root.Children.Add(scrim); root.Children.Add(dialog);
        root.UpdateLayout();
        using var effects = new GlassModalEffects(root, body, body, scrim, dialog, null, still) { UseWorkspaceMaterial = true };
        using var report = new GlassMessageDialog(new ModMain.MyMsgBoxConverter {
            Title = "Minecraft 出现错误", Text = "fixture", Button1 = "确定"
        }, () => { }, _ => { });
        var motion = (PCLLF.Wpf.Motion.SpringMotion)Native.Get(effects, "_motion")!;
        var stages = new Dictionary<string, List<double>>();
        effects.MeasureStage = (name, duration) => {
            if (!stages.TryGetValue(name, out var measurements)) stages.Add(name, measurements = []);
            measurements.Add(duration);
        };
        void Cycle(object message) {
            effects.SetMessage(message);
            Native.Check(!body.IsHitTestVisible && dialog.IsHitTestVisible && scrim.IsHitTestVisible, "Modal input was not seized.");
            motion.Snap(1);
            if (message == report) {
                VisualAssetChecks.Drain();
                Native.Check(still.Source is BitmapSource frame && Math.Abs(frame.Width - root.ActualWidth) <= 1,
                    "Modal capture missing or changed logical width.");
            }
            effects.SetMessage(null);
            motion.Snap(0);
            Native.Check(still.Source == null && body.IsHitTestVisible && !scrim.IsHitTestVisible, "Stale modal snapshot or input.");
        }
        Measure("workspace", () => Cycle(new object()));
        Native.Check(!stages.ContainsKey("capture"), "Workspace dialogs should reuse the existing material.");
        stages.Clear();
        Measure("report", () => Cycle(report));
        foreach (var (name, measurements) in stages) {
            var values = measurements.Skip(1).Order().ToArray();
            Console.WriteLine($"STAGE {name} n={measurements.Count} median={values[values.Length/2]:F3} p95={values[(int)(values.Length*.95)]:F3}");
        }
        Native.Check(stages["capture"].Count == 31, "Expected one capture per static report.");
        effects.SetMessage(report);
        VisualAssetChecks.Drain();
        var snapshot = (BitmapSource)still.Source;
        effects.RefreshSnapshot();
        VisualAssetChecks.Drain();
        Native.Check(ReferenceEquals(snapshot, still.Source), "Stable modal recaptured identical content.");
        Console.WriteLine($"SNAP {snapshot.PixelWidth}x{snapshot.PixelHeight} logical={snapshot.Width:F1}x{snapshot.Height:F1}");
        int before = stages["capture"].Count;
        for (int i = 0; i < 10; ++i) effects.InvalidateBackdrop();
        VisualAssetChecks.Drain();
        Native.Check(stages["capture"].Count == before + 1 && !ReferenceEquals(snapshot, still.Source),
            "Wallpaper changes were ignored or recaptured each intermediate revision.");
        // A report can be superseded while a refresh is queued. Restore the body before
        // measuring the next dialog; no pixels from the first one can return afterwards.
        effects.InvalidateBackdrop();
        effects.SetMessage(new object());
        VisualAssetChecks.Drain();
        Native.Check(still.Source == null && body.Opacity == 1 && stages["capture"].Count == before + 1,
            "An old report won the race with a replacement.");
        effects.SetMessage(report);
        VisualAssetChecks.Drain();
        var raw = still.Source;
        UiEffects.SetBackend(root, 2);
        VisualAssetChecks.Pump(() => still.Source is BitmapSource { IsFrozen: true } && still.Source != raw, "CPU report publication");
        Native.Check(still.Effect == null && body.Opacity == 0 && GlassMaterial.GetWallpaperSource(dialog) == raw,
            "CPU mode retained GPU effects or replaced the original dialog sampling source.");
        UiEffects.SetBackend(root, 0);
        Native.Check(still.Source == raw && still.Effect != null, "Returning to WPF lost the original report.");
        effects.SetMessage(null);
        motion.Snap(0);
        // Reverse before the first deferred capture. Repeat with an active video plane.
        var live = new Image { Source = picture };
        root.Children.Add(live);
        for (int i = 0; i < 30; i++) {
            effects.SetMessage(report);
            effects.SetMessage(null);
            effects.SetMessage(new object());
            effects.SetVideoBackdrop(live, picture);
            effects.SetMessage(report);
            Native.Check(ReferenceEquals(GlassMaterial.GetWallpaperSource(dialog), picture) && still.Source == null &&
                !body.IsHitTestVisible && dialog.IsHitTestVisible, "Video did not replace the previous report.");
            effects.SetMessage(null);
            effects.SetVideoBackdrop(null, null);
            motion.Snap(0);
            VisualAssetChecks.Drain();
            Native.Check(still.Source == null && body.IsHitTestVisible && body.Opacity == 1 &&
                GlassMaterial.GetWallpaperSource(dialog) == null && !scrim.IsHitTestVisible,
                "A superseded report republished after dismissal.");
        }
        Console.WriteLine("PASS coalesced wallpaper refresh, replacement, live CPU switch and 30 modal reversals.");
    }
}

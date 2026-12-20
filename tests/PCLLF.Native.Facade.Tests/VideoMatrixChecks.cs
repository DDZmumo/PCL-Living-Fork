// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PCL;
using PCLLF.Wpf.Glass;

namespace PCLLF.Native.Facade.Tests;

internal static partial class VideoSoakChecks {
    // MediaPlayer exposes a playback position, not per-decoder-frame counters. Measure its
    // own timeline and UI callback gaps separately from the paired Media Foundation reader.
    internal static void MeasureCompatible(MediaPlayer player, Stopwatch clock, double opened) {
        double paletteReady = clock.Elapsed.TotalMilliseconds;
        double last = -1;
        var gaps = new List<double>();
        var positions = new HashSet<long>();
        int stalls = 0;
        void Tick(object? _, EventArgs args) {
            double now = clock.Elapsed.TotalMilliseconds;
            if (last >= 0) gaps.Add(now - last);
            last = now;
            if (player.IsBuffering) stalls++;
            positions.Add(player.Position.Ticks);
        }
        CompositionTarget.Rendering += Tick;
        try { Wait(TimeSpan.FromSeconds(3)); }
        finally { CompositionTarget.Rendering -= Tick; }
        gaps.Sort();
        Native.Check(gaps.Count > 0 && positions.Count > 1, "The compatible player timeline did not advance.");
        Console.WriteLine($"COMPAT openAndTimeoutMs={opened:F1} firstPaletteMs={paletteReady:F1} callbacks={gaps.Count + 1} " +
            $"positionChanges={positions.Count} bufferingTicks={stalls} callbackP95Ms={gaps[(int)(gaps.Count*.95)]:F2}");
    }

    internal static void Matrix(FormMain window, GlassLauncherView view, Image image, VideoWallpaperPlayback playback) {
        var rate = Native.Property(typeof(VideoWallpaperPlayback), "TestRateLimit");
        var sample = Native.Property(typeof(VideoWallpaperPlayback), "SampleCount");
        int Samples() => (int)sample.GetValue(playback)!;
        var submit = Native.Property(typeof(VideoWallpaperPlayback), "FrameSubmitted");
        var history = new List<(double Queued, double Dispatch, int Depth)>();
        long last = -1;
        int errors = 0;
        void Submitted(long id, long index, double queued, double dispatch, int depth) {
            if (id <= last || depth < 1 || depth > 2) ++errors;
            last = id;
            history.Add((queued, dispatch, depth));
        }
        submit.SetValue(playback, (Action<long, long, double, double, int>)Submitted);
        using var process = Process.GetCurrentProcess();
        try {
            foreach (int limit in new[] { 30, 20, 15 }) {
                rate.SetValue(playback, limit);
                Wait(TimeSpan.FromMilliseconds(500));
                history.Clear();
                var cpu = process.TotalProcessorTime;
                var elapsed = Stopwatch.StartNew();
                Wait(TimeSpan.FromSeconds(5));
                var frames = history.Count;
                double seconds = elapsed.Elapsed.TotalSeconds;
                double fps = frames / seconds;
                Native.Check(fps <= limit + 1 && fps > Math.Min(24, limit) - 3 && errors == 0,
                    $"Video cadence failed: {fps:F2} at a limit of {limit}; errors={errors}.");
                double p95 = history.Select(f => f.Dispatch).Order().ElementAt((int)(frames*.95));
                Console.WriteLine($"VIDEO-RATE limit={limit} fps={fps:F2} processCpuMs={(process.TotalProcessorTime - cpu).TotalMilliseconds:F2} " +
                    $"queueMax={history.Max(f => f.Depth)} dispatchP95Ms={p95:F3}");
            }
            rate.SetValue(playback, 0);
            playback.SetFrostNeeded(false);
            GlassVideoWallpaper.SetFrostViewport(image.ActualWidth, image.ActualHeight, false, 0);
            Wait(TimeSpan.FromMilliseconds(400));
            int prepared = Samples(), submitted = history.Count;
            Wait(TimeSpan.FromMilliseconds(1300));
            int hidden = history.Count - submitted;
            Native.Check(Samples() == prepared && hidden > 0 &&
                playback.FrostedSource is DrawingImage { Drawing: ImageDrawing { ImageSource: null } },
                $"Unused blur restarted or picture stopped. Samples {prepared}->{Samples()}, submissions {hidden}.");
            playback.SetFrostNeeded(true);
            VisualAssetChecks.Pump(() => playback.FrostedSource is DrawingImage { Drawing: ImageDrawing { ImageSource: BitmapSource } },
                "reopen only on the next paired submission");
            Console.WriteLine($"PASS skipped frost for {hidden} frames with no material reader, reacquired a complete pair.");
            Composite(window, view, image, playback, history, process);
            Native.Check(errors == 0, "Video ordering error during combined replay.");
        } finally {
            rate.SetValue(playback, 0);
            playback.SetFrostNeeded(true);
            submit.SetValue(playback, null);
        }
    }

    private static void Composite(FormMain window, GlassLauncherView view, Image image, VideoWallpaperPlayback playback,
        List<(double Queued, double Dispatch, int Depth)> history, Process process) {
        var host = (Panel)view.FindName("BodyBackdropLayer");
        var overlay = new Grid { IsHitTestVisible = false };
        var cards = new System.Windows.Controls.Primitives.UniformGrid { Rows = 5, Columns = 10 };
        var move = new TranslateTransform();
        cards.RenderTransform = move;
        for (int i = 0; i < 50; ++i) cards.Children.Add(new GlassSurface {
            WallpaperHost = image, WallpaperSource = playback.FrostedSource, BlurRadius = i < 48 ? 24 : 36,
            Background = Brushes.Navy, TintOpacity = .33, Margin = new Thickness(2),
            Child = new TextBlock { Text = "Preview", Foreground = Brushes.White }
        });
        var audio = new GlassAudioVisualizer();
        var warning = new Border { Background = Brushes.Transparent, Width = 350, Height = 200 };
        var scrim = new Border();
        overlay.Children.Add(cards);
        overlay.Children.Add(audio);
        overlay.Children.Add(scrim);
        overlay.Children.Add(warning);
        host.Children.Add(overlay);
        var logWindow = new MinecraftLaunchLogWindow(window, "Local replay") {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -30000, Top = -30000, ShowInTaskbar = false
        };
        using var dialog = new GlassModalEffects(overlay, cards, scrim, warning) { UseWorkspaceMaterial = true };
        var cache = typeof(GlassMaterial).Assembly.GetType("PCLLF.Wpf.Glass.WallpaperBlurCache", true)!;
        long Builds() => (long)Native.Property(cache, "BuildCount").GetValue(null)!;
        int picture = 0, frost = 0, mismatch = 0;
        void Clear(object? _, EventArgs args) => picture++;
        void Blurred(object? _, EventArgs args) => frost++;
        void Observe(object? _, EventArgs args) { if (picture != frost) ++mismatch; }
        try {
            logWindow.Show();
            dialog.SetVideoBackdrop(image, playback.FrostedSource);
            dialog.SetMessage(new object());
            RootReady();
            audio.Update(true, true, GlassAudioVisualizer.SpectrumStyle.Bars);
            var tap = ModMusic.MusicSamples;
            int generation = (int)Native.Call(tap.GetType(), "Reset", tap, 48000)!;
            var write = Native.Method(tap.GetType(), "Write").CreateDelegate<Action<int, float[], int, int, int>>(tap);
            var signal = Enumerable.Range(0, 24000).Select(i => (float)Math.Sin(i * .044)).ToArray();
            var log = (PCLCS.MinecraftLaunchLog)Native.Get(logWindow, "_log")!;
            var shift = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            int tick = 0;
            shift.Tick += (_, _) => {
                move.X = Math.Sin(.3 * ++tick) * 12;
                write(generation, signal, 0, signal.Length, 1);
                log.Write("Replay " + tick);
            };
            var clock = Stopwatch.StartNew();
            history.Clear();
            long rasterStart = Builds();
            playback.Source.Changed += Clear;
            playback.FrostedSource.Changed += Blurred;
            CompositionTarget.Rendering += Observe;
            shift.Start();
            try {
                for (int i = 0; i < 12; ++i) {
                    view.SetRailExpanded(i % 2 == 0, immediate: false);
                    Wait(TimeSpan.FromSeconds(5));
                    Sample("composite", clock.Elapsed.TotalSeconds, process, null);
                    Native.Check(ReferenceEquals(image.Source, playback.Source) && dialog.HasActiveMessage && logWindow.IsVisible,
                        "Material, foreground or log dropped during replay.");
                }
            } finally {
                shift.Stop();
                playback.Source.Changed -= Clear;
                playback.FrostedSource.Changed -= Blurred;
                CompositionTarget.Rendering -= Observe;
            }
            Console.WriteLine($"MIXED elapsed={clock.Elapsed.TotalSeconds:F1} pairs={history.Count} visibleChanges={picture}/{frost} unmatched={mismatch} " +
                $"tick={tick} builds={Builds()-rasterStart} depth={history.Max(s => s.Depth)}");
            Native.Check(picture == frost && mismatch == 0 && history.Count > 600 && tick > 100 && Builds() == rasterStart,
                "Composite video replay regressed.");
        } finally {
            audio.Update(false, false, GlassAudioVisualizer.SpectrumStyle.Bars);
            dialog.SetMessage(null);
            host.Children.Remove(overlay);
            logWindow.Close();
            VisualAssetChecks.Drain();
        }

        void RootReady() {
            overlay.UpdateLayout();
            VisualAssetChecks.Drain();
            Native.Check(cards.Children.Count == 50 && cards.IsVisible && audio.IsLoaded, "Composite replay failed to attach.");
        }
    }
}

// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;

namespace PCLLF.Modern.Wpf.Tests;

internal static class UiEffectSessionChecks {
    private static void Check(bool passed, string message) {
        if (!passed) throw new InvalidOperationException(message);
    }
    private static void Drain() => Dispatcher.CurrentDispatcher.Invoke(() => {}, DispatcherPriority.ApplicationIdle);
    private sealed class MemoryPressureBitmap : BitmapSource {
        internal int Reads;
        public override PixelFormat Format => PixelFormats.Pbgra32;
        public override int PixelWidth => 240;
        public override int PixelHeight => 160;
        public override double DpiX => 96;
        public override double DpiY => 96;
        protected override Freezable CreateInstanceCore() => new MemoryPressureBitmap();
        protected override bool FreezeCore(bool isChecking) => true;
        public override void CopyPixels(Array pixels, int stride, int offset) {
            Interlocked.Increment(ref Reads);
            throw new OutOfMemoryException("Synthetic allocation refusal");
        }
    }

    private static void CheckWorkerBudget() {
        using var started = new CountdownEvent(2);
        using var resume = new ManualResetEventSlim();
        using var cancel = new CancellationTokenSource();
        Task<int> Block() => PCLCS.UiComputation.RunAsync(ct => {
            started.Signal();
            if (!resume.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
            return 1;
        }, CancellationToken.None);
        var first = Block();
        var second = Block();
        try {
            Check(started.Wait(TimeSpan.FromSeconds(3)), "Pixel workers did not start.");
            var queued = PCLCS.UiComputation.RunAsync(_ => 3, cancel.Token);
            cancel.Cancel();
            try { queued.GetAwaiter().GetResult(); throw new InvalidOperationException("Work escaped the two-slot cap."); }
            catch (OperationCanceledException) { }
            Drain();
        } finally { resume.Set(); }
        Task.WhenAll(first, second).GetAwaiter().GetResult();

        var source = new MemoryPressureBitmap();
        source.Freeze();
        var image = new Image { Source = source };
        var effect = new BlurEffect { Radius = 6 };
        UiEffects.SetBackend(image, 2);
        UiEffects.UpdateSnapshot(image, effect);
        Check(SpinWait.SpinUntil(() => Volatile.Read(ref source.Reads) == 1, 2000), "No simulated CPU failure.");
        for (int i = 0; i < 60; ++i) UiEffects.UpdateSnapshot(image, effect);
        Drain();
        Check(source.Reads == 1 && image.Effect == null && image.Source == source, "A failed CPU snapshot retried or removed the base.");
        UiEffects.ReleaseSnapshot(image);
        Console.WriteLine("PASS two-worker limit, cancellation and allocation-refusal fallback without a retry storm.");
    }

    private static void CheckSnapshot(Image image, BlurEffect original) {
        foreach (double scale in new[] { 1, 1.25, 1.5, 2, 3 }) {
            foreach (var size in new[] { new Size(901, 601), new Size(3840, 2160), new Size(22000, 150) }) {
                foreach (var factor in new[] { 1, .5, .35 }) {
                    var (w, h) = GlassBackdropSampling.CaptureSize(size, new DpiScale(scale, scale), factor);
                    Check(w <= 4096 && h <= 4096 && w * h <= 2_000_000, "Rounded capture exceeded the pixel budget.");
                }
            }
        }
        var panel = new Grid { Background = Brushes.Blue, Width = 880, Height = 540 };
        panel.Children.Add(new Border { Width = 440, HorizontalAlignment = HorizontalAlignment.Left, Background = Brushes.Red });
        panel.Measure(new Size(880, 540));
        panel.Arrange(new Rect(0, 0, 880, 540));
        var source = GlassBackdropSampling.Capture(panel);
        image.Source = source;
        UiEffects.UpdateSnapshot(image, original);
        UiEffects.ReleaseSnapshot(image);
        panel.Background = Brushes.Green;
        panel.UpdateLayout();
        var current = GlassBackdropSampling.Capture(panel);
        image.Source = current;
        UiEffects.UpdateSnapshot(image, original);
        var timeout = System.Diagnostics.Stopwatch.StartNew();
        while (ReferenceEquals(current, image.Source) && timeout.ElapsedMilliseconds < 3000) {
            Drain();
            System.Threading.Thread.Sleep(1);
        }
        var result = (BitmapSource)image.Source;
        Check(result.IsFrozen && result.Width == current.Width && result.Height == current.Height && image.Effect == null &&
            !ReferenceEquals(result, current), "CPU image did not replace the raw report.");
        var sample = new byte[4];
        result.CopyPixels(new Int32Rect(result.PixelWidth / 2, result.PixelHeight / 2, 1, 1), sample, 4, 0);
        Console.WriteLine($"CPU snapshot center={string.Join(',', sample)} size={result.PixelWidth}x{result.PixelHeight} dpi={result.DpiX}/{result.DpiY}");
        Check(sample[0] == 0 && sample[1] > 0 && sample[2] > 0 && sample[3] == 255, "Stale frame or missing CPU convolution.");
        UiEffects.UpdateSnapshot(image, original);
        Drain();
        Check(image.Source == result, "A stable report started a second blur.");
        UiEffects.ReleaseSnapshot(image);
        Drain();
        Check(image.Source == null && image.Effect == null, "A dismissed report retained a pending CPU frame.");
        Console.WriteLine("PASS CPU frozen report cancellation, replacement, cache and 45 size budgets.");
    }

    private static void CheckIsolatedFailures() {
        var scene = new Image { Source = BitmapSource.Create(8, 8, 96, 96, PixelFormats.Pbgra32, null, new int[64], 32) };
        scene.Source.Freeze();
        var original = new BlurEffect { Radius = 3 };
        UiEffects.UpdateSnapshot(scene, original);
        var spectrum = new Border { Height = 70, Width = 120 };
        var host = new Window { ShowInTaskbar = false, ShowActivated = false, Left = -30000, Top = -30000,
            Width = 240, Height = 160, Content = new Grid { Children = { scene, spectrum } } };
        var logs = new List<string>();
        using var session = new UiEffectSession(host, () => {}, logs.Add);
        try {
            host.Show();
            session.Request(1);
            Drain();
            bool Bars() => UiEffects.UpdateBars(spectrum, new[] { .1, .2, .3 }, .9, Colors.White, 46, 3);
            Check(scene.Effect is SceneBlurEffect && Bars(), "Expected both effects before injecting local errors.");
            var error = new InvalidOperationException("private path omitted");
            for (int i = 0; i < 50; i++) UiEffectSession.Fail(scene, UiEffectFailure.Glass, error);
            UiEffectSession.Fail(spectrum, UiEffectFailure.Bars, error);
            Drain();
            Check(scene.Effect is SceneBlurEffect && spectrum.Effect == null && !Bars() &&
                UiEffects.Supports(scene, UiShader.Line) && !UiEffects.Supports(scene, UiShader.Glass) &&
                UiEffects.GetBackend(host) == 1 && logs.Count == 1 && !logs[0].Contains("private"),
                "A local shader failure invalidated the wrong family or escaped coalescing.");
            var generation = session.Generation;
            UiEffectSession.Fail(scene, UiEffectFailure.Glass, error);
            Drain();
            Check(session.Generation == generation, "Disabled effect scheduled redundant work.");
            UiEffectSession.Fail(scene, UiEffectFailure.Frost, error);
            Drain();
            Check(scene.Effect == original && UiEffects.Supports(scene, UiShader.Glow) &&
                UiEffects.GetStatus(host).Contains("背景模糊"), "Shared blur failure lost the WPF material or disabled glow.");
            session.Request(2);
            session.Request(1);
            Drain();
            Check(scene.Effect == original && !Bars(), "Changing mode retried a broken local configuration.");
            session.Dispose();
            using var next = new UiEffectSession(host, () => {}, logs.Add);
            next.Request(1);
            Drain();
            Check(scene.Effect is SceneBlurEffect && Bars(), "Session closure left an inherited shader restriction.");
            UiEffectSession.Fail(scene, UiEffectFailure.Frost, error);
            UiEffectSession.Fail(scene, UiEffectFailure.Glass, new OutOfMemoryException());
            Drain();
            Check(UiEffects.IsCpu(scene) && scene.Effect == null && spectrum.Effect == null,
                "A queued local failure hid a subsequent device-wide failure.");
            Console.WriteLine("PASS effect-specific isolation, mixed error bursts, safe fallback and new-session recovery.");
        } finally {
            UiEffects.ReleaseSnapshot(scene);
            host.Close();
        }
    }

    internal static void Run(bool forced) {
        Check(UiEffects.ForceCpu == forced, "Session startup override not parsed.");
        CheckWorkerBudget();
        var failure = new System.IO.IOException(@"X:\private\sample.mp4 / user content");
        var report = UiEffectDiagnostics.Format(UiEffectFailure.Player, failure, 1000);
        Check(report != null && report.Contains(failure.HResult.ToString("X8")) && !report.Contains("private") &&
            !report.Contains("user content") && UiEffectDiagnostics.Format(UiEffectFailure.Player, failure, 60999) == null &&
            UiEffectDiagnostics.Format(UiEffectFailure.Player, failure, 61000) != null, "Unbounded or sensitive render log.");
        var text = new TextBlock();
        UiEffects.BindStatus(text);
        var scene = new Image { Source = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Pbgra32, null, new int[4], 8) };
        scene.Source.Freeze();
        var original = new BlurEffect { Radius = 5 };
        UiEffects.UpdateSnapshot(scene, original);
        var host = new Window { ShowInTaskbar = false, ShowActivated = false, Left = -30000, Top = -30000,
            Width = 240, Height = 160, Content = new Grid { Children = { scene, text } } };
        int changes = 0;
        var logs = new List<string>();
        using var session = new UiEffectSession(host, () => changes++, logs.Add);
        bool previous = MotionPreferences.Suppressed;
        try {
            MotionPreferences.Suppressed = false;
            session.Request(1);
            Check(UiEffects.GetBackend(host) != 1, "GPU requested before base view.");
            host.Show();
            session.Request(2);
            Drain();
            Check(UiEffects.GetBackend(host) == 2 && scene.Effect == null && text.Text.Contains("CPU"),
                "Late activation replaced explicit CPU or lost status text.");
            session.Request(-1);
            Drain();
            Check(UiEffects.GetBackend(host) == (forced ? 2 : 0), "Invalid mode ignored automatic/safe fallback.");
            session.Request(1);
            Drain();
            bool capable = !forced && UiEffects.Available && UiEffects.HardwareEligible && !SystemParameters.HighContrast;
            if (capable) {
                Check(UiEffects.GetBackend(host) == 1 && scene.Effect is SceneBlurEffect && text.Text.Contains("GPU"),
                    "The already open scene did not pick up the new window setting.");
                MotionPreferences.Suppressed = true;
                Check(scene.Effect == original, "Performance mode retained a shader.");
                MotionPreferences.Suppressed = false;
                Drain();
                Check(scene.Effect is SceneBlurEffect, "Lost GPU preference after performance mode.");
                CheckIsolatedFailures();
                Check(scene.Effect is SceneBlurEffect, "An unrelated window lost its shader.");
                UiEffectSession.Fail(scene, UiEffectFailure.Glass, new InvalidOperationException("obsolete generation"));
                session.Request(0);
                session.Request(1);
                Drain();
                Check(scene.Effect is SceneBlurEffect && logs.Count == 0, "A queued error disabled a newer request.");
                long previousGeneration = session.Generation;
                for (int i = 0; i < 50; i++) UiEffectSession.Fail(scene, UiEffectFailure.Glass, new OutOfMemoryException("fixture"));
                Drain();
                Check(session.Generation > previousGeneration && scene.Effect == null && UiEffects.IsCpu(scene),
                    "Hot failure did not retire the scene.");
                session.Request(1);
                Drain();
                Check(scene.Effect is SceneBlurEffect, "Single explicit retry did not reattach.");
                session.RejectShader();
                for (int i = 0; i < 5; ++i) { session.Request(1); session.RejectShader(); }
                Drain();
                Check(scene.Effect == null && UiEffects.GetBackend(host) == 2 && text.Text.Contains("停止重试"),
                    "Repeated faults did not lock the window to CPU.");
                Check(logs.Count == 1 && logs[0].Contains("WpfInvalidPixelShader") && !logs[0].Contains('\\'),
                    "Fallback logging leaked a path or repeated.");
            } else {
                Check(scene.Effect == (UiEffects.IsCpu(scene) ? null : original) && UiEffects.GetBackend(host) != 1, "Unqualified GPU path was enabled.");
                if (forced) Check(!SceneBlurEffect.Shader.IsValueCreated && !GlassCompositeEffect.Shader.IsValueCreated &&
                    !SpectrumBarsEffect.Shader.IsValueCreated && !SpectrumBarsEffect.LineShader.IsValueCreated && !GlowEffect.Shader.IsValueCreated,
                    "Forced CPU touched a lazy shader.");
            }
            session.Request(2);
            CheckSnapshot(scene, original);
            host.Close();
            var closed = changes;
            session.Request(1);
            session.Dispose();
            MotionPreferences.Suppressed = !MotionPreferences.Suppressed;
            Drain();
            Check(changes == closed, "Effect subscription survived close.");
            Console.WriteLine($"PASS shader session forced={forced} capable={capable} transitions={changes} reports={logs.Count}");
        } finally {
            MotionPreferences.Suppressed = previous;
            if (host.IsVisible) host.Close();
        }
    }
}

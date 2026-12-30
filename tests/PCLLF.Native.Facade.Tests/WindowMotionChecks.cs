// SPDX-License-Identifier: MPL-2.0
extern alias classic;
extern alias classicWpf;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PCL;
using Application = System.Windows.Application;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;
using Classic = classic::PCLLF.Classic.ClassicFrontend;
using ClassicWindow = classic::PCL.FormMain;

namespace PCLLF.Native.Facade.Tests;

// Replay compiled controls and real Dispatcher timing. No launcher update, login or game processes.
internal static class WindowMotionChecks {
    private sealed class Recording(string mode) {
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly List<(string Stage, double Time, double Progress, double Cost)> _events = [];
        internal void Add(string stage, double progress, double cost) => _events.Add((stage, _clock.Elapsed.TotalMilliseconds, progress, cost));
        internal int Count(string stage) => _events.Count(e => e.Stage == stage);
        internal void Report() {
            foreach (var group in _events.GroupBy(e => e.Stage)) {
                var data = group.ToArray();
                var costs = data.Select(e => e.Cost).Order().ToArray();
                var frames = data.Zip(data.Skip(1), (a, b) => b.Time - a.Time).Order().ToArray();
                double p95 = frames.Length > 0 ? frames[(int)(frames.Length*.95)] : 0;
                Console.WriteLine(FormattableString.Invariant($"MOTION,{mode},{group.Key},{data.Length},{data[0].Time:F2},{data[^1].Time:F2},{p95:F3},{costs[(int)(costs.Length*.95)]:F4}"));
            }
        }
    }

    internal static void Run() {
        CheckFigures();
        CheckFirstFrame();
        int timerCalls = 0;
        var deadline = new WindowMotion();
        deadline.Arm(Application.Current.Dispatcher, .01, () => timerCalls += 100);
        deadline.Arm(Application.Current.Dispatcher, .03, () => timerCalls++);
        VisualAssetChecks.Pump(() => timerCalls > 0, "UI fallback without a rendering tick");
        deadline.Stop();
        VisualAssetChecks.Observe(80);
        Native.Check(timerCalls == 1 && !deadline.Armed, "Cancelled timer or duplicate callback.");
        double last = double.NaN;
        Native.Check(WindowMotion.Step(1, ref last) == 0 && WindowMotion.Step(60, ref last) == .025 &&
            WindowMotion.Step(59, ref last) == 0 && WindowMotion.LoadingProgress(false, false, true) == .25 &&
            WindowMotion.LoadingProgress(true, false, true) == .5 && WindowMotion.LoadingProgress(true, true, true) == 1,
            "Transition timing skipped a step.");
        if (!MotionPreferences.AllowsStartupAnimation) {
            Console.WriteLine("SKIP motion replay: OS animation disabled.");
            return;
        }
        var figure = new WindowMotion.Figure();
        int figures = 0;
        for (int i = 0; i < 240; ++i) if (figure.Changed(i / 240d, i / 240d)) figures++;
        Native.Check(figures <= 61 && figures >= 59 && figure.Changed(1, 1) && !figure.Changed(1, 2),
            "High-refresh figure deduplication dropped completion or retained redundant updates.");
        var old = Application.Current.MainWindow;
        var retired = new List<WeakReference>();
        try {
            foreach (var mode in new[] { "normal", "skip", "performance", "reduced", "stalled", "interrupt", "guide", "guide-motion" })
                retired.Add(Modern(mode));
            foreach (var mode in new[] { "normal", "pack", "pack-performance", "slow", "stalled", "interrupt", "cancel" }) {
                var recording = new Recording("classic-" + mode);
                classic::PCL.WindowMotion.Trace = recording.Add;
                try {
                    retired.Add(ShellSwitchMemoryChecks.CheckClassicRelease(false, window => {
                        var splash = ClassicReplay(window, mode, recording);
                        retired.Add(splash);
                    }));
                    if (mode == "cancel") Native.Check(recording.Count("start-cancel") == 1, "Classic close missed splash cancellation.");
                } finally {
                    classic::PCL.WindowMotion.Trace = null;
                    recording.Report();
                }
            }
        } finally {
            Application.Current.MainWindow = old;
        }
        VisualAssetChecks.Observe(1400);
        Collect();
        Native.Check(retired.All(r => !r.IsAlive), "Detached window or scene survived: " +
            string.Join(',', retired.Select(r => r.Target?.GetType().Name).Where(n => n != null)));
        Console.WriteLine("PASS animation replay, deadline, startup interruption, cancellation and collection.");
    }

    private static void CheckFirstFrame() {
        foreach (int fail in new[] { 0, 1, 2 }) {
            var replacement = new Window { WindowStyle = WindowStyle.None, Content = new Border(), Width = 300, Height = 200,
                ShowActivated = false, ShowInTaskbar = false, Left = -30000, Top = -30000 };
            int selected = 0, rendered = 0;
            replacement.ContentRendered += (_, _) => rendered++;
            try {
                var outcome = PCLLF.Wpf.Shared.WpfShellHost.ShowReplacement(replacement, () => fail != 1, () => {
                    ++selected;
                    if (fail == 2) replacement.Close();
                });
                VisualAssetChecks.Pump(() => outcome.IsCompleted, "replacement first frame");
                if (fail == 0) Native.Check(outcome.IsCompletedSuccessfully && selected == 1 && rendered >= 1, "Switched before render.");
                else Native.Check(outcome.Exception?.GetBaseException() is InvalidOperationException && selected == (fail == 1 ? 0 : 1),
                    "Invalid replacement committed or lost its failure result.");
            } finally {
                if (replacement.IsVisible) replacement.Close();
                VisualAssetChecks.Drain();
            }
        }
        Console.WriteLine("PASS replacement frame wait, rejected unready host and early close before commit.");
    }

    private static void CheckFigures() {
        var layer = new DrawingVisual();
        var face = new Typeface(new FontFamily("Segoe UI Variable Display, Bahnschrift, Segoe UI"),
            FontStyles.Normal, FontWeights.Bold, FontStretches.SemiCondensed);
        double largest = 0;
        foreach (double dpi in new[] { 1d, 1.25, 1.5, 1.75, 2d }) {
            VisualTreeHelper.SetRootDpi(layer, new DpiScale(dpi, dpi));
            foreach (var classic in new[] { false, true }) foreach (string name in new[] { "0.00", "1.11", "45.63", "99.99", "100.00", "4/64" }) {
                int split = name.IndexOfAny(['.', '/']);
                string prefix = name[..split], suffix = name[split..], unit = name.Contains('/') ? "" : "%";
                FormattedText Format(string text, int size) => new(text, System.Globalization.CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, face, size, Brushes.Black, dpi);
                var digits = Format(prefix, classic ? 150 : 40);
                var decimals = Format(suffix, classic ? 96 : 26);
                double x = digits.WidthIncludingTrailingWhitespace + (classic ? 3 : 1);
                var reference = digits.BuildGeometry(new Point()).Bounds;
                reference.Union(decimals.BuildGeometry(new Point(x, digits.Baseline - decimals.Baseline)).Bounds);
                if (unit.Length != 0) {
                    var mark = Format(unit, classic ? 58 : 16);
                    reference.Union(mark.BuildGeometry(new Point(x + decimals.WidthIncludingTrailingWhitespace + (classic ? 6 : 2),
                        digits.Baseline - mark.Baseline - (classic ? digits.Baseline * .46 : 1))).Bounds);
                }
                var actual = WindowFigure.Create(layer, prefix, suffix, unit, classic);
                var bounds = actual.Bounds;
                double diff = Math.Max(Math.Abs(reference.Width - bounds.Width), Math.Abs(reference.Height - bounds.Height)) * dpi;
                largest = Math.Max(largest, diff);
                Native.Check(Math.Abs(bounds.X) < .01 && Math.Abs(bounds.Y) < .01 && actual.IsFrozen && diff <= 1,
                    $"Cached figure moved glyphs at {dpi} {classic} {name}: {reference} vs {bounds}.");
            }
        }
        Console.WriteLine($"PASS 60 cached poster and thread count geometries, maximum extent delta={largest:F4} px.");
    }

    private static void Collect() {
        for (int i = 0; i < 2; ++i) {
            VisualAssetChecks.Drain();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Modern(string mode) {
        var recording = new Recording("modern-" + mode);
        var perf = mode == "performance";
        var suppressed = MotionPreferences.Suppressed;
        var view = new GlassLauncherView { Width = 1120, Height = 720 };
        var window = new Window { Width = 1120, Height = 720, Content = new Canvas { Children = { view } },
            Left = -30000, Top = -30000, ShowInTaskbar = false, ShowActivated = false,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize };
        try {
            MotionPreferences.Suppressed = perf;
            view.SetPerformanceMode(perf);
            view.SetState(GlassShellChecks.State(new DrawingImage(), reduceMotion: mode == "reduced"));
            UiEffects.SetBackend(window, 2);
            WindowMotion.Trace = recording.Add;
            int shown = 0;
            view.SplashFinished += (_, _) => shown++;
            var guide = mode is "guide" or "guide-motion";
            if (guide) {
                view.SplashHold = () => true;
                view.SplashHeld += (_, _) => view.ShowSplashPage(new Button { Content = "Continue" }, 0);
            }
            view.BeginSplash(mode == "skip" || guide);
            view.SplashProgress = 1;
            view.CompleteSplash();
            window.Show();
            window.UpdateLayout();
            if (mode == "reduced") {
                Native.Check(!view.IsSplashing && !view.HoldsBackdrop && view.Opacity > 0 && recording.Count("start-skip") == 1,
                    "Suppressed motion hid the workspace.");
            } else {
                var deadline = (WindowMotion)Native.Get(view, "_splashDeadline")!;
                if (guide) {
                    VisualAssetChecks.Pump(() => view.IsSplashHeld, "guide replaces the loader", 9000);
                    int count = recording.Count("start-frame");
                    if (mode == "guide-motion") deadline.ReviewAccessibility(true, true);
                    VisualAssetChecks.Observe(520);
                    Native.Check(view.IsSplashHeld && shown == 0 && count == recording.Count("start-frame") &&
                        Native.Get(view, "_splashTide") is { } tide && !(bool)Native.Get(tide, "_rendering")!,
                        "Held guide kept hidden animations or exited early.");
                    view.ReleaseSplash();
                    view.ReleaseSplash();
                }
                if (mode == "interrupt") {
                    deadline.ReviewAccessibility(true, false);
                    Native.Check(deadline.Armed, "Unrelated setting interrupted startup.");
                    deadline.ReviewAccessibility(false, false);
                }
                if (mode == "stalled") Native.Call(typeof(GlassLauncherView), "EnsureSplashCompletes", view);
                VisualAssetChecks.Pump(() => shown == 1, "modern handoff " + mode, 18000);
                Native.Check(!view.IsSplashing && !view.HoldsBackdrop && view.Opacity > 0 &&
                    (mode is "stalled" or "interrupt" or "guide-motion" || recording.Count("start-handoff") == 1), "Modern did not reach the visible workspace.");
                Native.Check(!((WindowMotion)Native.Get(view, "_splashDeadline")!).Armed, "Modern splash timer leaked.");
            }
            if (mode == "interrupt") {
                int completed = 0;
                view.PrepareShellSwitchEnter();
                view.PlayShellSwitch(true, () => completed++);
                ((WindowMotion)Native.Get(view, "_depthDeadline")!).ReviewAccessibility(false, false);
                Native.Check(completed == 1 && view.IsHitTestVisible && !view.IsSwitchingShell, "Interrupted switch blocked input.");
                Native.Check(view.BeginFarewell(() => completed++), "No interruptible exit.");
                var close = (WindowMotion)Native.Get(view, "_closeDeadline")!;
                close.ReviewAccessibility(true, true);
                close.ReviewAccessibility(false, false);
                VisualAssetChecks.Drain();
                view.CancelFarewell();
                Native.Check(completed == 2 && view.Opacity == 1 && recording.Count("motion-suppressed") == 3 &&
                    !close.Armed && view.IsHitTestVisible, "Repeated accessibility changes left a blocked or invisible shell.");
            }
            if (mode == "normal") {
                view.PrepareShellSwitchEnter();
                int switched = 0;
                view.PlayShellSwitch(true, () => ++switched);
                VisualAssetChecks.Pump(() => switched == 1, "modern switch in");
                view.PlayShellSwitch(false, () => ++switched);
                view.ResetShellSwitch();
                Native.Check(switched == 2 && view.IsHitTestVisible && !view.IsSwitchingShell, "Modern reset lost switch completion.");
                int done = 0;
                Native.Check(view.BeginFarewell(() => ++done), "Modern farewell could not start.");
                view.CancelFarewell();
                VisualAssetChecks.Drain();
                Native.Check(done == 0 && !view.IsClosing && view.IsHitTestVisible, "Cancelled close fired completion.");
                Native.Check(view.BeginFarewell(() => ++done) && view.BeginFarewell(() => done += 100), "Modern close retry was refused.");
                VisualAssetChecks.Pump(() => done > 0, "modern farewell", 4500);
                Native.Check(done == 1 && recording.Count("close-finish") == 1, "Modern close required timeout or fired twice.");
            }
            if (mode == "stalled") {
                int completed = 0;
                view.BeginFarewell(() => completed++);
                Native.Call(typeof(GlassLauncherView), "CompleteFarewell", view, true);
                Native.Call(typeof(GlassLauncherView), "CompleteFarewell", view, true);
                VisualAssetChecks.Pump(() => completed > 0, "modern stalled close");
                view.CancelFarewell();
                Native.Check(completed == 1 && view.IsHitTestVisible && view.Opacity == 1, "Stalled close left a hidden window.");
            }
            return new WeakReference(view);
        } finally {
            WindowMotion.Trace = null;
            MotionPreferences.Suppressed = suppressed;
            window.Close();
            view.Dispose();
            recording.Report();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference ClassicReplay(ClassicWindow window, string mode, Recording recording) {
        var panel = (Grid)window.FindName("PanForm");
        int baseline = panel.Children.Count;
        var clock = Stopwatch.StartNew();
        bool minimal = mode == "pack-performance";
        if (minimal) classicWpf::PCLLF.Wpf.Motion.MotionPreferences.SetProfile(PCLCS.VisualProfile.Performance);
        var splash = new classic::PCL.ClassicStartupSplash(window, () => (true, mode != "slow" || clock.ElapsedMilliseconds > 3000, window.IsLoaded));
        var token = new WeakReference(splash);
        if (mode == "pack" || minimal) {
            window.PreparingPack = true;
            window.StartupInstaller = new classic::PCL.ModLoader.LoaderCombo<string>("整合包安装", [
                new classic::PCL.ModLoader.LoaderTask<string, int>("读取整合包配置", _ => { }) { State = classic::PCL.ModBase.LoadState.Finished },
                new classic::PCL.ModLoader.LoaderTask<string, int>("下载游戏资源", _ => { }) { State = classic::PCL.ModBase.LoadState.Loading, Progress = .6 },
                new classic::PCL.ModLoader.LoaderTask<string, int>("应用整合包设置", _ => { }),
                new classic::PCL.ModLoader.LoaderTask<string, int>("整理实例文件", _ => { })
            ]) { State = classic::PCL.ModBase.LoadState.Loading };
        }
        window.Show();
        window.UpdateLayout();
        if (mode == "pack" || minimal) {
            VisualAssetChecks.Observe(Environment.GetEnvironmentVariable("PCLLF_PACK_LONG_WAIT") == "1" ? 15100 : 1100);
            var timeline = (FrameworkElement)Native.Get(splash, "_timeline")!;
            var logo = (Image)Native.Get(splash, "_logo")!;
            Native.Check(timeline.IsVisible && logo.TranslatePoint(new Point(logo.ActualWidth, 0), window).X <
                timeline.TranslatePoint(default, window).X && recording.Count("start-handoff") == 0,
                "The classic splash skipped the bundled installer.");
            if (Environment.GetEnvironmentVariable("PCLLF_TASK_PREVIEW") is { Length: > 0 } folder) {
                var image = new System.Windows.Media.Imaging.RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                image.Render(window);
                VisualAssetChecks.Save(image, System.IO.Path.Combine(folder, "classic-preparation.png"));
            }
            window.StartupInstaller = null;
            window.PreparingPack = false;
            Native.Call(splash.GetType(), "OnDeadline", splash);
            Native.Check(recording.Count("start-finish") == 0, "An expired startup deadline skipped the pack handoff.");
        }
        if (mode == "normal" && Environment.GetEnvironmentVariable("PCLLF_TEST_TRANSITIONS_GPU") == "1") {
            classicWpf::PCLLF.Wpf.Glass.UiEffects.SetBackend(window, 1);
            var water = (FrameworkElement)Native.Get(splash, "_waterBack")!;
            VisualAssetChecks.Pump(() => water.Effect?.GetType().Name == "ClassicWaterEffect", "Classic GPU water");
            Native.Check(((System.Windows.Shapes.Path)Native.Get(splash, "_waterFront")!).Data == null,
                "Classic water still drew a separate front layer.");
            Console.WriteLine("PASS classic startup single-pass water.");
        }
        if (mode == "cancel") return token;
        if (mode == "interrupt")
            ((classic::PCL.WindowMotion)Native.Get(splash, "_deadline")!).ReviewAccessibility(true, true);
        if (mode == "stalled") Native.Call(splash.GetType(), "Finish", splash, false);
        VisualAssetChecks.Pump(() => recording.Count("start-finish") == 1, "classic handoff " + mode, 18000);
        Native.Check(panel.Children.Count == baseline && !((classic::PCL.WindowMotion)Native.Get(splash, "_deadline")!).Armed &&
            (mode is "stalled" or "interrupt" || recording.Count("start-handoff") == 1), "Classic splash retained a layer or missed a transition.");
        if (minimal) Native.Check(recording.Count("bubbles") == 0 && recording.Count("water") == 0 &&
            recording.Count("fireworks") == 0 && recording.Count("start-timeout") == 0,
            "Performance mode continued drawing startup decoration or skipped the installer.");
        if (mode == "pack") Native.Check(recording.Count("bubbles") > 1 && recording.Count("start-timeout") == 0,
            "The pack splash closed without animating into the main window.");
        if (mode == "normal") {
            Classic.PrepareSwitchEnter(window);
            var enter = Classic.PlaySwitch(window, true);
            VisualAssetChecks.Pump(() => enter.IsCompletedSuccessfully, "classic switch in");
            var leave = Classic.PlaySwitch(window, false);
            Classic.ResetSwitch(window);
            Native.Check(leave.IsCompleted && window.IsHitTestVisible, "Classic cancellation left a switch waiter.");
        }
        if (mode is "normal" or "stalled" or "interrupt") {
            int done = 0;
            var farewell = classic::PCL.ClassicFarewell.TryPlay(window, () => done++)!;
            Native.Check(farewell != null, "Classic farewell missing.");
            if (mode == "interrupt")
                ((classic::PCL.WindowMotion)Native.Get(farewell!, "_deadline")!).ReviewAccessibility(false, false);
            if (mode == "stalled") {
                var handler = Native.Method(farewell!.GetType(), "OnFrame").CreateDelegate<EventHandler>(farewell);
                CompositionTarget.Rendering -= handler;
            }
            VisualAssetChecks.Pump(() => done == 1, "classic end without duplicate completion", 4500);
            Native.Check(recording.Count(mode == "stalled" ? "close-timeout" : "close-finish") == 1,
                "Classic farewell took the wrong path.");
        }
        return token;
    }
}

// SPDX-License-Identifier: MPL-2.0
extern alias classic;
using System.Collections;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PCL;
using PCLCS;
using PCLLF.Presentation.Shell;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;

namespace PCLLF.Native.Facade.Tests;

// Opt-in replay on offscreen launcher windows. Never change process priority, the user's
// settings or the system's focus. The game watcher is fed synthetic state transitions.
internal static class LauncherBackgroundChecks {
    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint handle);

    // Run the same real, inactive WPF window before and after a change. Never force
    // collection in the measurement: report private commit separately from residency.
    internal static void RunMemory(FormMain window, GlassLauncherView view, string wallpaper, string scenario) {
        Native.Check(scenario is "visible" or "hidden" or "busy" or "sustained", "Unknown game-memory scenario.");
        var host = Native.Field(typeof(ModWatcher), "Host").GetValue(null)!;
        var notify = (Action<bool>)Native.Get(host, "WriteHasRunningMinecraft")!;
        var old = ModWatcher.HasRunningMinecraft;
        var path = Settings.Get<string>("UiGlassWallpaperPath");
        var image = (Image)view.FindName("WallpaperImage");
        using var process = Process.GetCurrentProcess();
        var transfer = scenario == "busy" ? new ModLoader.LoaderTask<int, int>("Isolated pending transfer", _ => { }) : null;
        void Sample(string phase) {
            process.Refresh();
            var gc = GC.GetGCMemoryInfo();
            Console.WriteLine(FormattableString.Invariant(
                $"MEMORY,{scenario},{phase},{process.WorkingSet64},{process.PrivateMemorySize64},{GC.GetTotalMemory(false)},{gc.TotalCommittedBytes},{GC.CollectionCount(2)},{process.HandleCount},{process.TotalProcessorTime.TotalMilliseconds:F0}"));
        }
        void Wait(int millis) => VideoSoakChecks.Wait(TimeSpan.FromMilliseconds(millis));
        try {
            Native.Check(!window.IsActive && !old, "Expected isolated inactive launcher.");
            Native.Cache("UiGlassWallpaperPath", wallpaper);
            Native.Call(typeof(FormMain), "RefreshGlassShell", window);
            VisualAssetChecks.Pump(() => image.Source != null && !view.IsTransitioning, "Static wallpaper ready.");
            Wait(1500);
            var content = view.PageContentHost.Content;
            Sample("ready");
            if (scenario == "hidden") window.Hide();
            if (scenario == "hidden") Wait(300);
            if (transfer != null) {
                transfer.State = ModBase.LoadState.Loading;
                ModLoader.LoaderTaskbar.Add(transfer);
            }
            notify(true);
            VisualAssetChecks.Pump(() => window.IsBackgroundSleeping, "Game sleep starts.");
            for (int i = 0; i < 32; i++) notify(true);
            Wait(2500); Sample("game-early");
            if (transfer != null) {
                Native.Check((long)Native.Get(window, "_lastGameReclaim")! == 0 && transfer.State == ModBase.LoadState.Loading,
                    "A background transfer was interrupted or trimmed mid-request.");
                ModLoader.LoaderTaskbar.Remove(transfer);
            }
            Wait(6000); Sample("game");
            Native.Check((long)Native.Get(window, "_lastGameReclaim")! > 0, "The game-only cleanup did not run.");
            if (scenario == "sustained") {
                var lastPass = Native.Get(window, "_lastGameReclaim");
                Wait(23500); Sample("game-steady");
                Native.Check(Equals(lastPass, Native.Get(window, "_lastGameReclaim")), "An idle game repeatedly trimmed the working set.");
            }
            if (scenario != "hidden") Native.Check(image.Source != null, "Background window lost its visible frame.");
            Native.Check(window.IsBackgroundSleeping && ReferenceEquals(content, view.PageContentHost.Content),
                "The active page was released or woken by the game.");
            var watch = Stopwatch.StartNew();
            notify(false);
            if (!window.IsVisible) window.Show();
            VisualAssetChecks.Pump(() => !window.IsBackgroundSleeping && image.Source != null &&
                view.PageContentHost.IsVisible, "The game window did not return to the original page.");
            Console.WriteLine(FormattableString.Invariant($"RESUME,{scenario},{watch.Elapsed.TotalMilliseconds:F1}"));
            Wait(900); Sample("awake");
            Native.Check(ReferenceEquals(content, view.PageContentHost.Content), "Wake rebuilt the active page.");
            notify(true);
            VisualAssetChecks.Pump(() => window.IsBackgroundSleeping, "Second game sleep.");
            notify(false);
            VisualAssetChecks.Pump(() => !window.IsBackgroundSleeping, "Rapid return.");
            Wait(2600);
            Native.Check(!window.IsBackgroundSleeping && image.Source != null && Native.Get(window, "_gameIdle") == null &&
                (long)Native.Get(window, "_lastGameReclaim")! == 0, "Late sleep damaged a reactivated window.");
        } finally {
            if (transfer != null) ModLoader.LoaderTaskbar.Remove(transfer);
            notify(old);
            Native.Cache("UiGlassWallpaperPath", path);
        }
    }

    internal static void Run(FormMain window, GlassLauncherView view, string video) {
        for (int bits = 0; bits < 16; bits++) {
            bool visible = (bits & 1) != 0, minimized = (bits & 2) != 0;
            bool focused = (bits & 4) != 0, playing = (bits & 8) != 0;
            bool awake = visible && !minimized && (focused || !playing);
            Native.Check(LauncherActivity.ShouldSleep(visible, minimized, focused, playing) != awake,
                $"Wrong background policy at {bits}.");
        }
        CheckTimer(window);
        bool measure = Environment.GetEnvironmentVariable("PCLLF_BACKGROUND_BENCH") == "1";
        if (measure) AppContext.SetSwitch("PCLLF.Rendering.MeasureVideo", true);
        var state = LauncherActivity.For(window);
        var timer = (DispatcherTimer)Native.Get(Native.Get(window, "glassShell")!, "_refreshTimer")!;
        var runtime = Native.Field(typeof(ModMain), "NativeTimers").GetValue(null)!;
        var original = ModWatcher.HasRunningMinecraft;
        var host = Native.Field(typeof(ModWatcher), "Host").GetValue(null)!;
        var notify = (Action<bool>)Native.Get(host, "WriteHasRunningMinecraft")!;
        var wallpaper = Settings.Get<string>("UiGlassWallpaperPath");
        var image = (Image)view.FindName("WallpaperImage");
        VideoWallpaperPlayback? activeVideo = null;
        var log = new MinecraftLaunchLogWindow(window, "Local sleep test") {
            ShowInTaskbar = false, ShowActivated = false, Left = -30000, Top = -30000
        };
        var logTimer = (DispatcherTimer)Native.Get(log, "_timer")!;
        var sink = (MinecraftLaunchLog)Native.Get(log, "_log")!;
        int changes = 0;
        var handle = new WindowInteropHelper(window).Handle;
        void Transition(bool sleeping) {
            changes++;
            if (measure && changes <= 4)
                Console.WriteLine($"TRANSITION sleeping={sleeping} active={window.IsActive} visible={window.IsVisible} game={ModWatcher.HasRunningMinecraft}");
        }
        void WaitState(bool minimized) {
            long stable = 0;
            VisualAssetChecks.Pump(() => {
                if (!window.IsVisible || IsIconic(handle) != minimized ||
                    (window.WindowState == WindowState.Minimized) != minimized || state.Sleeping != minimized) {
                    stable = 0;
                    return false;
                }
                if (stable == 0) stable = Environment.TickCount64;
                return Environment.TickCount64 - stable >= 250;
            }, "stable native minimize or restore", 6000);
            Console.WriteLine($"STATE wpf={window.WindowState} iconic={IsIconic(handle)} suspended={state.Sleeping} refresh={timer.IsEnabled}");
        }
        state.Changed += Transition;
        void Verify(bool asleep, string name) {
            VisualAssetChecks.Pump(() => window.IsBackgroundSleeping == asleep && state.Sleeping == asleep &&
                timer.IsEnabled != asleep && (bool)Native.Get(runtime, "sleeping")! == asleep, name, 3000);
        }
        try {
            Native.Check(Path.IsPathFullyQualified(video) && File.Exists(video), "Expected the local video sample.");
            Native.Cache("UiGlassWallpaperPath", video);
            Native.Call(typeof(FormMain), "RefreshGlassShell", window);
            VisualAssetChecks.Pump(() => image.Source is DrawingImage { Drawing: ImageDrawing { ImageSource: BitmapSource } },
                "video ready before sleep", 13000);
            var decoder = (VideoWallpaperPlayback)Native.Field(Native.Type("PCL.GlassVideoWallpaper"), "_synchronized").GetValue(null)!;
            activeVideo = decoder;
            int frames = 0;
            void Changed(object? sender, EventArgs args) => frames++;
            void Sample(string name, bool asleep) {
                if (!measure) return;
                using var app = Process.GetCurrentProcess();
                long allocated = GC.GetTotalAllocatedBytes();
                var start = app.TotalProcessorTime;
                int at = frames;
                var elapsed = Stopwatch.StartNew();
                VideoSoakChecks.Wait(TimeSpan.FromSeconds(5));
                double wall = elapsed.Elapsed.TotalMilliseconds;
                app.Refresh();
                double cpuMs = (app.TotalProcessorTime - start).TotalMilliseconds;
                int produced = frames - at;
                var staging = Native.Get(decoder, "_colorBuffers")!;
                var free = (ICollection)Native.Get(staging, "_free")!;
                int queue;
                lock (Native.Get(decoder, "_gate")!) queue = ((ICollection)Native.Get(decoder, "_buffer")!).Count;
                int pooled;
                lock (Native.Get(staging, "_gate")!) pooled = free.Count;
                Console.WriteLine(FormattableString.Invariant($"POWER,{name},{wall:F1},{cpuMs:F2},{app.WorkingSet64},{app.PrivateMemorySize64},{GC.GetTotalMemory(false)},{GC.GetTotalAllocatedBytes()-allocated},{produced},{queue},{pooled},{app.HandleCount}"));
                Native.Check(state.Sleeping == asleep && (name != "minimized" || IsIconic(handle)) &&
                    (asleep ? produced == 0 && queue == 0 && pooled == 0 : produced > 8),
                    $"Background sample {name}: frames={produced} queued={queue} pooled={pooled} wpf={window.WindowState} active={window.IsActive} game={ModWatcher.HasRunningMinecraft} " +
                    $"iconic={IsIconic(handle)} sleeping={state.Sleeping} paused={Native.Get(decoder, "_paused")}.");
            }
            decoder.Source.Changed += Changed;
            try {
                if (measure) {
                    VideoSoakChecks.Wait(TimeSpan.FromSeconds(2));
                    Sample("playing", false);
                }
                log.Show();
                VisualAssetChecks.Pump(() => logTimer.IsEnabled, "independent log ready");
                log.Hide();
                sink.Write("line-while-hidden");
                Native.Check(!logTimer.IsEnabled && sink.HasOutput, "Hidden log discarded input or continued polling.");
                log.Show();
                VisualAssetChecks.Pump(() => !sink.HasOutput && logTimer.IsEnabled, "log catches up without activating");
                Verify(false, "visible without game");
                Native.Check(!window.IsActive, "Test requires an inactive offscreen window.");
                notify(true);
                Verify(true, "game running, inactive shell");
                Native.Check(logTimer.IsEnabled && !LauncherActivity.For(log).Sleeping, "Launcher sleep disabled the independent log.");
                int count = changes;
                for (int i = 0; i < 50; i++) notify(true);
                VisualAssetChecks.Drain();
                Native.Check(changes == count, "Repeated game notifications rebuilt the page.");
                log.Hide();
                if (measure) {
                    VideoSoakChecks.Wait(TimeSpan.FromSeconds(7));
                    Sample("game-unfocused", true);
                }
                window.Hide();
                notify(false);
                Verify(true, "last game ended while hidden");
                if (!measure) VideoSoakChecks.Wait(TimeSpan.FromMilliseconds(6300));
                Sample("hidden", true);
                var queue = (ICollection)Native.Get(decoder, "_buffer")!;
                int stopped = frames;
                using var process = Process.GetCurrentProcess();
                long allocated = GC.GetTotalAllocatedBytes();
                var cpu = process.TotalProcessorTime;
                VideoSoakChecks.Wait(TimeSpan.FromMilliseconds(2100));
                process.Refresh();
                Native.Check(frames == stopped && queue.Count == 0 && Native.Get(decoder, "_pending") == null &&
                    (bool)Native.Get(decoder, "_paused")! && !timer.IsEnabled && !logTimer.IsEnabled,
                    $"Idle decoder continued producing or retained frames: queue={queue.Count}, frames={frames-stopped}.");
                Console.WriteLine($"SLEEP hidden=2.1 cpuMs={(process.TotalProcessorTime-cpu).TotalMilliseconds:F2} " +
                    $"alloc={GC.GetTotalAllocatedBytes()-allocated} private={process.PrivateMemorySize64} ws={process.WorkingSet64} queue={queue.Count} frames={frames-stopped}");
                window.Show();
                Verify(false, "visible after game exit");
                VisualAssetChecks.Pump(() => frames >= stopped + 7 && decoder.FrostedSource.Width > 0,
                    "fresh video and frost after recovery", 12000);
                Sample("woken", false);
                for (int i = 0; i < 12; ++i) {
                    window.Hide(); Verify(true, "hidden");
                    window.Show(); Verify(false, "visible");
                }
                // Show/Hide can leave native restore messages behind the WPF property
                // changes. Sample the sleep interval only after both sides have settled.
                WaitState(false);
                window.WindowState = WindowState.Minimized;
                WaitState(true);
                Verify(true, "minimized without game");
                if (measure) {
                    VideoSoakChecks.Wait(TimeSpan.FromSeconds(7));
                    Sample("minimized", true);
                }
                window.WindowState = WindowState.Normal;
                WaitState(false);
                Verify(false, "restore without game");
                int resumed = frames;
                VisualAssetChecks.Pump(() => frames > resumed + 4 && image.Source == decoder.Source, "playback after repeated changes", 8000);
                Console.WriteLine($"PASS background policy 16 states, game burst, hidden exit, 12 wake cycles, minimize, independent log, video recovery. changes={changes}");
            } finally { decoder.Source.Changed -= Changed; }
        } finally {
            state.Changed -= Transition;
            log.Close();
            notify(original);
            Native.Cache("UiGlassWallpaperPath", wallpaper);
            Native.Call(typeof(FormMain), "RefreshGlassShell", window);
            if (activeVideo != null) {
                VisualAssetChecks.Pump(() => activeVideo.Source.Width == 0 &&
                    (bool)Native.Get(activeVideo, "_presenterFinished")!, "retire the last wallpaper presenter", 6000);
                var id = (int)Native.Property(typeof(VideoWallpaperPlayback), "WorkerProcessId").GetValue(activeVideo)!;
                if (id > 0 && id != Environment.ProcessId) {
                    try {
                        using var worker = Process.GetProcessById(id);
                        VisualAssetChecks.Pump(() => worker.HasExited, "stop the last owned reader", 6000);
                    } catch (ArgumentException) { /* already exited */ }
                }
            }
        }

        ShellSwitchMemoryChecks.CheckClassicRelease(false, classicWindow => {
            classic::PCL.ModMain.FrmMain = classicWindow;
            var old = classic::PCL.ModWatcher.HasRunningMinecraft;
            try {
                bool visible = false;
                classicWindow.ContentRendered += (_, _) => visible = true;
                classicWindow.Show();
                VisualAssetChecks.Pump(() => visible, "first classic frame after stopping the video");
                var classicState = LauncherActivity.For(classicWindow);
                classicWindow.Hide();
                Native.Check(classicState.Sleeping, "Classic hidden window remained active.");
                classicWindow.Show();
                Native.Check(!classicState.Sleeping, "Classic window did not resume.");
                classic::PCL.ModWatcher.HasRunningMinecraft = true;
                Native.Call(classicWindow.GetType(), "UpdateGameSleep", classicWindow);
                Native.Check(!classicWindow.IsActive && classicState.Sleeping, "Inactive classic window ignored game start.");
                if (measure) {
                    VideoSoakChecks.Wait(TimeSpan.FromSeconds(3));
                    Native.Check((long)Native.Get(classicWindow, "_lastGameReclaim")! > 0,
                        "Classic did not start the deep memory pass.");
                    using var app = Process.GetCurrentProcess();
                    Console.WriteLine($"CLASSIC-GAME ws={app.WorkingSet64} private={app.PrivateMemorySize64} managed={GC.GetTotalMemory(false)}");
                }
                classic::PCL.ModWatcher.HasRunningMinecraft = false;
                Native.Call(classicWindow.GetType(), "UpdateGameSleep", classicWindow);
                Native.Check(!classicState.Sleeping, "Classic window ignored final game exit.");
                Console.WriteLine("PASS classic automatic suspension, hidden window and game activity.");
            } finally { classic::PCL.ModWatcher.HasRunningMinecraft = old; }
        });
    }

    private static void CheckTimer(Window window) {
        int ticks = 0, drag = 0, feedback = 0, dragging = 1;
        Task? thread = null;
        var host = new MainTimerHost {
            StartThread = (work, _) => thread = Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default),
            UiWait = work => window.Dispatcher.Invoke(work),
            HasBackgroundWork = () => Volatile.Read(ref feedback) != 0,
            HasActiveDrag = () => Volatile.Read(ref dragging) != 0,
            DragTick = () => ++drag, TaskbarRefresh = () => ++ticks, HintTick = () => {},
            MessageTick = () => Interlocked.Exchange(ref feedback, 0), AprilYear = () => DateTime.Now.Year
        };
        var timer = new MainTimerRuntime(host);
        try {
            timer.Start();
            VisualAssetChecks.Pump(() => ticks >= 3, "timer warmup");
            Volatile.Write(ref dragging, 0);
            VisualAssetChecks.Observe(220);
            int idle = ticks;
            VideoSoakChecks.Wait(TimeSpan.FromMilliseconds(1300));
            Native.Check(ticks == idle, "An idle main timer kept dispatching foreground work.");
            var awake = Stopwatch.StartNew();
            Volatile.Write(ref feedback, 1);
            timer.SignalMessage();
            VisualAssetChecks.Pump(() => ticks > idle && feedback == 0, "immediate foreground feedback", 400);
            Console.WriteLine($"PASS idle timer 0 unnecessary foreground UI ticks, messageMs={awake.Elapsed.TotalMilliseconds:F2}");
            timer.SetBackgroundSleep(true);
            VisualAssetChecks.Observe(250);
            int count = ticks, old = drag;
            VisualAssetChecks.Observe(1350);
            Native.Check(ticks == count && drag == old, "Dormant timer posted work to the UI.");
            var start = Stopwatch.StartNew();
            Volatile.Write(ref feedback, 1);
            timer.SignalMessage();
            VisualAssetChecks.Pump(() => feedback == 0 && ticks > count, "background request", 800);
            double elapsed = start.Elapsed.TotalMilliseconds;
            Native.Check(drag == old, "A notification restarted background drag polling.");
            Volatile.Write(ref dragging, 1);
            timer.SetBackgroundSleep(false);
            VisualAssetChecks.Pump(() => drag > old, "foreground timer", 800);
            Console.WriteLine($"PASS dormant timer 0 UI ticks, notificationMs={elapsed:F2}, immediate foreground recovery.");
        } finally {
            timer.Stop();
            VisualAssetChecks.Pump(() => thread?.IsCompleted == true, "timer stopped");
        }
    }
}

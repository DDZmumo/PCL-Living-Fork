// SPDX-License-Identifier: MPL-2.0
extern alias classic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NAudio.Wave;
using PCL;
using PCLCS.Applications;
using PCLLF.Wpf.Glass;
using Classic = classic::PCLLF.Classic.ClassicFrontend;

namespace PCLLF.Native.Facade.Tests;

// Exercise the real handoff and both compiled window templates without changing the
// configured shell or launching an update lookup, game, login or system dialog.
internal static class WindowPairChecks {
    internal static void Run(FormMain window, GlassLauncherView view, string wallpaper, string video) {
        Native.Check(Path.IsPathFullyQualified(video) && File.Exists(video), "Expected a local synthetic movie.");
        classic::PCL.LauncherApplicationServices.BindSession(LauncherApplicationServices.Session);
        var saved = Settings.Get<string>("UiGlassWallpaperPath");
        var log = new MinecraftLaunchLogWindow(window, "Local switching") {
            ShowActivated = false, ShowInTaskbar = false, Left = -30000, Top = -30000
        };
        using var wave = new WaveOutEvent();
        using var process = Process.GetCurrentProcess();
        var retired = new List<WeakReference>();
        int startup = 0, closing = 0, switches = 0;
        void Trace(string stage, double progress, double milliseconds) {
            if (stage == "start-request") ++startup;
            if (stage == "close-start") ++closing;
            if (stage == "switch-finish") ++switches;
        }
        void Wait(Task task, string name) {
            VisualAssetChecks.Pump(() => task.IsCompleted, name, 9000);
            task.GetAwaiter().GetResult();
        }
        int cycles = Environment.GetEnvironmentVariable("PCLLF_RENDER_HANDOFF_SHORT") == "1" ? 2 : 30;
        WindowMotion.Trace = Trace;
        classic::PCL.WindowMotion.Trace = Trace;
        try {
            log.Show();
            wave.Init(new RenderingAudioChecks.SilentProvider((_,_) => {}));
            wave.Play();
            var picture = (Image)view.FindName("WallpaperImage");
            for (int cycle = 0; cycle < cycles; ++cycle) {
                bool play = (cycle & 1) != 0;
                Native.Cache("UiGlassWallpaperPath", play ? video : wallpaper);
                Native.Call(typeof(FormMain), "RefreshGlassShell", window);
                VisualAssetChecks.Pump(() => play
                    ? picture.Source is DrawingImage { Drawing: ImageDrawing { ImageSource: BitmapSource } }
                    : picture.Source is BitmapSource, $"handoff sample before switching, cycle {cycle}, play={play}", 12000);
                long heard = wave.GetPosition();
                var source = play ? (BitmapSource)((ImageDrawing)((DrawingImage)picture.Source).Drawing).ImageSource
                    : (BitmapSource)picture.Source;
                // A frozen handoff still can cross window ownership; never pass a live
                // player or a mutable control into the other shell.
                var still = source.IsFrozen ? source : source.CloneCurrentValue();
                still.Freeze();
                var timer = Stopwatch.StartNew();
                retired.Add(ShellSwitchMemoryChecks.CheckClassicRelease(false, target => {
                    var background = (Panel)target.FindName("ImgBack");
                    background.Background = new ImageBrush(still) { Stretch = Stretch.UniformToFill };
                    Classic.PrepareSwitchEnter(target);
                    Classic.PrepareSwitchPage(target);
                    Wait(PCLLF.Wpf.Shared.WpfShellHost.ShowReplacement(target, () => target.IsLoaded, () => {}), "classic first frame");
                    Native.Check(target.PageRight is classic::PCL.PageSetupUI { IsLoaded: true } settings &&
                        settings.Child.IsVisible && !classic::PCL.ModMain.FrmLaunchRight.IsLoaded,
                        "The replacement prepared an unused homepage or did not restore personalization.");
                    Wait(PCLLF.Wpf.Shared.WpfShellHost.PlayHandoff(window.PlayShellSwitch, enter => Classic.PlaySwitch(target, enter), false), "modern to classic");
                    Native.Check(target.IsHitTestVisible && target.IsLoaded && log.IsVisible, "Classic lost input or the log closed.");
                    window.PrepareShellSwitchEnter();
                    Wait(PCLLF.Wpf.Shared.WpfShellHost.PlayHandoff(enter => Classic.PlaySwitch(target, enter), window.PlayShellSwitch, true), "classic to modern");
                }));
                VisualAssetChecks.Drain();
                process.Refresh();
                Native.Check(!view.IsSwitchingShell && view.IsHitTestVisible && !view.IsSplashing && !view.IsClosing &&
                    log.IsVisible && wave.GetPosition() > heard && !log.IsActive && startup == 0 && closing == 0,
                    "Handoff restarted a lifecycle or lost playback/input/log availability.");
                Console.WriteLine(FormattableString.Invariant($"SWITCH,{cycle+1},{play},{timer.Elapsed.TotalMilliseconds:F1},{process.WorkingSet64},{process.PrivateMemorySize64},{process.HandleCount},{switches}"));
            }
            Native.Check(switches >= cycles, "No animated handoff recorded.");
            retired.Add(CheckRunningGame(window, Path.GetDirectoryName(wallpaper)!));
            VisualAssetChecks.Observe(1000);
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
            VisualAssetChecks.Drain();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
            int retained = retired.Count(reference => reference.IsAlive);
            Native.Check(retained == 0, $"Handoff kept {retained}/{retired.Count} classic windows alive.");
            Console.WriteLine($"PASS {cycles} round trips, alternating still/movie, independent log and silent output, zero retained classic windows.");
        } finally {
            WindowMotion.Trace = null;
            classic::PCL.WindowMotion.Trace = null;
            log.Close();
            Native.Cache("UiGlassWallpaperPath", saved);
            Native.Call(typeof(FormMain), "RefreshGlassShell", window);
            wave.Stop();
        }
    }

    private static WeakReference CheckRunningGame(FormMain window, string fixture) {
        var session = LauncherApplicationServices.Session;
        Native.Check(session.ActiveShell == ShellKind.Modern && !session.HasRunningGames &&
            ReferenceEquals(session, classic::PCL.LauncherApplicationServices.Session) &&
            ReferenceEquals(LocalGameData.Gate, classic::PCL.LocalGameData.Gate),
            "Expected one idle host session and one profile write gate.");
        string directory = Path.Combine(fixture, "game-switch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var host = (ModWatcher.DesktopWatcherHost)Native.Field(typeof(ModWatcher), "Host").GetValue(null)!;
        var music = host.MusicStop;
        var resume = host.MusicResume;
        var visible = host.LauncherVisibility;
        var restore = host.RestoreLauncher;
        int modern = 0, classicCount = 0, resumed = 0, restored = 0;
        void ModernActivity() => modern++;
        void ClassicActivity() => classicCount++;
        using var cancel = new CancellationTokenSource();
        Task<GameProcessResult>? run = null;
        var lifetime = session.TryBeginLaunch(new(directory, directory))!;
        try {
            host.MusicStop = () => true;
            host.MusicResume = () => { resumed++; return true; };
            host.LauncherVisibility = () => 3;
            host.RestoreLauncher = () => restored++;
            ModWatcher.GameActivityChanged += ModernActivity;
            classic::PCL.ModWatcher.GameActivityChanged += ClassicActivity;
            return ShellSwitchMemoryChecks.CheckClassicRelease(false, target => {
                using (var handoff = session.TrySwitch(ShellKind.Classic)!) {
                    Classic.PrepareSwitchEnter(target);
                    Classic.PrepareSwitchPage(target);
                    target.Show();
                    VisualAssetChecks.Pump(() => target.IsLoaded, "classic game controls mounted");
                    var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe")) {
                        WorkingDirectory = directory, RedirectStandardInput = true, UseShellExecute = false,
                        CreateNoWindow = true, Arguments = "/d /q /c \"echo Found animation info&set /p game=\""
                    };
                    run = GameProcessRunner.RunAsync(lifetime, start, cancel.Token);
                    VisualAssetChecks.Pump(() => session.Games.SingleOrDefault()?.Ready == true || run.IsCompleted,
                        "controlled game readiness");
                    Native.Check(!run.IsCompleted && session.Instances.IsLocked(directory) &&
                        modern == 0 && classicCount == 0, "A preparing shell acted on a live game.");
                    handoff.Commit();
                }
                VisualAssetChecks.Pump(() => classicCount == 1, "classic game activity");
                Native.Check(modern == 0 && target.BtnExtraShutdown_ShowCheck() &&
                    classic::PCL.ModWatcher.HasRunningMinecraft && ModWatcher.HasRunningMinecraft &&
                    classic::PCL.LauncherApplicationServices.Launch.ReadSnapshot().ProcessId == session.Games.Single().ProcessId,
                    "The target failed to adopt the original game, PID or stop button.");
                using (var rollback = session.TrySwitch(ShellKind.Modern)!) {
                    session.GameNotifications.Post(new GameNotice.Activity());
                    VisualAssetChecks.Drain();
                    Native.Check(classicCount == 1 && modern == 0, "A blocked handoff stole an activity event.");
                }
                VisualAssetChecks.Pump(() => classicCount == 2, "rollback returned activity to classic");
                using (var handoff = session.TrySwitch(ShellKind.Modern)!) {
                    classic::PCL.ModWatcher.StopActions().Single()();
                    VisualAssetChecks.Pump(() => run.IsCompleted, "original process stopped from classic");
                    var result = run.GetAwaiter().GetResult();
                    Native.Check(result.Ready && !session.HasRunningGames && !session.Instances.IsLocked(directory) &&
                        modern == 0 && classicCount == 2 && restored == 0 && resumed == 0,
                        "The canceled game stayed live or its exit ran on a switching window.");
                    handoff.Commit();
                }
                VisualAssetChecks.Pump(() => modern == 1 && resumed == 1 && restored == 1, "one active-shell restore");
                Native.Check(!window.BtnExtraShutdown_ShowCheck() && !target.BtnExtraShutdown_ShowCheck() &&
                    classicCount == 2 && !session.TryTakeGameNotice(ShellKind.Modern, out _),
                    "Stale stop state or duplicate activity survived the return trip.");
            });
        } finally {
            cancel.Cancel();
            if (run is { IsCompleted: false }) VisualAssetChecks.Pump(() => run.IsCompleted, "owned game fixture cleanup");
            lifetime.EndLaunch();
            ModWatcher.GameActivityChanged -= ModernActivity;
            classic::PCL.ModWatcher.GameActivityChanged -= ClassicActivity;
            host.MusicStop = music;
            host.MusicResume = resume;
            host.LauncherVisibility = visible;
            host.RestoreLauncher = restore;
            if (!session.IsSwitching && session.ActiveShell != ShellKind.Modern) session.InitializeShell(ShellKind.Modern);
            Directory.Delete(directory);
        }
    }
}

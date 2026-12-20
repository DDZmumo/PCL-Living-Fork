// SPDX-License-Identifier: MPL-2.0
extern alias classic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NAudio.Wave;
using PCL;
using PCLLF.Wpf.Glass;
using Classic = classic::PCLLF.Classic.ClassicFrontend;

namespace PCLLF.Native.Facade.Tests;

// Exercise the real handoff and both compiled window templates without changing the
// configured shell or launching an update lookup, game, login or system dialog.
internal static class WindowPairChecks {
    internal static void Run(FormMain window, GlassLauncherView view, string wallpaper, string video) {
        Native.Check(Path.IsPathFullyQualified(video) && File.Exists(video), "Expected a local synthetic movie.");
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
                    Wait(LauncherShellSession.ShowReplacement(target, () => target.IsLoaded, () => {}), "classic first frame");
                    Native.Check(target.PageRight is classic::PCL.PageSetupUI { IsLoaded: true } settings &&
                        settings.Child.IsVisible && !classic::PCL.ModMain.FrmLaunchRight.IsLoaded,
                        "The replacement prepared an unused homepage or did not restore personalization.");
                    Wait(LauncherShellSession.PlayHandoff(window, target, false), "modern to classic");
                    Native.Check(target.IsHitTestVisible && target.IsLoaded && log.IsVisible, "Classic lost input or the log closed.");
                    window.PrepareShellSwitchEnter();
                    Wait(LauncherShellSession.PlayHandoff(target, window, true), "classic to modern");
                }));
                VisualAssetChecks.Drain();
                process.Refresh();
                Native.Check(!view.IsSwitchingShell && view.IsHitTestVisible && !view.IsSplashing && !view.IsClosing &&
                    log.IsVisible && wave.GetPosition() > heard && !log.IsActive && startup == 0 && closing == 0,
                    "Handoff restarted a lifecycle or lost playback/input/log availability.");
                Console.WriteLine(FormattableString.Invariant($"SWITCH,{cycle+1},{play},{timer.Elapsed.TotalMilliseconds:F1},{process.WorkingSet64},{process.PrivateMemorySize64},{process.HandleCount},{switches}"));
            }
            Native.Check(switches >= cycles, "No animated handoff recorded.");
            VisualAssetChecks.Observe(1000);
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
            VisualAssetChecks.Drain();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
            int retained = retired.Count(reference => reference.IsAlive);
            Native.Check(retained == 0, $"Handoff kept {retained}/{cycles} classic windows alive.");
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
}

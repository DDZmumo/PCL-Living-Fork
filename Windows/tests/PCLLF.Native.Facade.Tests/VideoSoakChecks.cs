// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PCLLF.Wpf.Glass;

namespace PCLLF.Native.Facade.Tests;

// Opt-in only. The isolated child writes measurements to its captured stdout,
// never to the wallpaper directory. Do not force a GC or trim the working set.
internal static partial class VideoSoakChecks {
    private static int WorkerId(VideoWallpaperPlayback video) =>
        (int)Native.Property(typeof(VideoWallpaperPlayback), "WorkerProcessId").GetValue(video)!;

    private static void Sample(string stage, double elapsed, Process main, Process? worker) {
        main.Refresh();
        long workerWs = 0, workerPrivate = 0;
        double workerCpu = 0;
        if (worker != null && !worker.HasExited) {
            worker.Refresh();
            workerWs = worker.WorkingSet64;
            workerPrivate = worker.PrivateMemorySize64;
            workerCpu = worker.TotalProcessorTime.TotalMilliseconds;
        }
        Console.WriteLine(FormattableString.Invariant($"MEM,{stage},{elapsed:F3},{main.WorkingSet64},{main.PrivateMemorySize64},{workerWs},{workerPrivate},{GC.GetTotalMemory(false)},{main.TotalProcessorTime.TotalMilliseconds:F1},{workerCpu:F1},{main.HandleCount}"));
    }

    internal static void CheckRecoveryWorker(VideoWallpaperPlayback video) {
        int id = WorkerId(video);
        Native.Check(id > 0 && id != Environment.ProcessId, "Software recovery did not identify its isolated worker.");
        using var worker = Process.GetProcessById(id);
        using var main = Process.GetCurrentProcess();
        Sample("recovered", 0, main, worker);
        video.Dispose();
        VisualAssetChecks.Pump(() => worker.HasExited, "retire the software worker after disposal", 4000);
    }

    internal static void Wait(TimeSpan duration) {
        // One wakeup per sample instead of a 5 ms probe throughout the idle test.
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = duration };
        timer.Tick += (_, _) => frame.Continue = false;
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
    }

    internal static void Run(string mode, VideoWallpaperPlayback decoder, Image image, Action restore) {
        var service = Native.Type("PCL.GlassVideoWallpaper");
        bool Stopped() => Native.Field(service, "_synchronized").GetValue(null) == null &&
            Native.Field(service, "_player").GetValue(null) == null;
        using var main = Process.GetCurrentProcess();
        VisualAssetChecks.Pump(() => ReferenceEquals(image.Source, decoder.Source) && decoder.Source.Width > 0,
            "paired wallpaper before soak", 10000);
        int id = WorkerId(decoder);
        using var worker = id > 0 ? Process.GetProcessById(id) : null;
        var observer = Native.Property(typeof(VideoWallpaperPlayback), "FrameSubmitted");
        var clock = Stopwatch.StartNew();
        int sharp = 0, blurred = 0, unmatched = 0, both = 0;
        long lastSequence = 0, lastSubmission = 0;
        var frames = new List<(long Id, long Submitted, double Queue, double Dispatcher, int Depth)>();
        void Submitted(long sequence, long submitted, double queue, double dispatcher, int depth) {
            Native.Check(sequence > lastSequence && (lastSubmission == 0 || submitted == lastSubmission + 1) &&
                queue >= 0 && dispatcher >= 0 && depth is 1 or 2, "Invalid frame order or unbounded video queue.");
            lastSequence = sequence;
            lastSubmission = submitted;
            frames.Add((sequence, submitted, queue, dispatcher, depth));
        }
        void Picture(object? sender, EventArgs args) => sharp++;
        void Frost(object? sender, EventArgs args) => blurred++;
        int prev = 0;
        void Render(object? sender, EventArgs args) {
            if (sharp != blurred) unmatched++;
            if (sharp != prev && sharp == blurred) both++;
            prev = sharp;
        }
        observer.SetValue(decoder, (Action<long,long,double,double,int>)Submitted);
        decoder.Source.Changed += Picture;
        decoder.FrostedSource.Changed += Frost;
        CompositionTarget.Rendering += Render;
        try {
            Console.WriteLine($"VIDEO window budget={Native.Get(decoder, "_windowRate")} source={decoder.Source.Width}x{decoder.Source.Height}");
            Sample("play", 0, main, worker);
            int seconds = mode == "loop" ? 300 : 10;
            while (clock.Elapsed.TotalSeconds < seconds) {
                int count = frames.Count;
                Wait(TimeSpan.FromSeconds(2));
                Sample("play", clock.Elapsed.TotalSeconds, main, worker);
                Native.Check(frames.Count > count && ReferenceEquals(image.Source, decoder.Source) &&
                    (worker == null || !worker.HasExited), "Video stalled, worker stopped or backend switched during playback.");
            }
            Native.Check(sharp == blurred && sharp == frames.Count && both > 0 && unmatched == 0,
                $"Video/frost mismatch: {sharp}/{blurred}, submitted {frames.Count}, unpaired render ticks {unmatched}.");
            Console.WriteLine($"PLAYBACK {mode} pairedTicks={both} unmatched={unmatched} " +
                Native.Property(typeof(VideoWallpaperPlayback), "TimingReport").GetValue(decoder));
        } finally {
            CompositionTarget.Rendering -= Render;
            decoder.Source.Changed -= Picture;
            decoder.FrostedSource.Changed -= Frost;
            observer.SetValue(decoder, null);
        }
        restore();
        VisualAssetChecks.Pump(() => image.Source is BitmapSource && Stopped() && (worker == null || worker.HasExited),
            "release both players and the recovery process");
        Native.Check(decoder.Source is DrawingImage { Drawing: ImageDrawing { ImageSource: null } } &&
            decoder.FrostedSource is DrawingImage { Drawing: ImageDrawing { ImageSource: null } }, "Stale video textures.");
        clock.Restart();
        Sample("still", 0, main, worker);
        Wait(TimeSpan.FromSeconds(5));
        Sample("still", clock.Elapsed.TotalSeconds, main, worker);
        if (mode == "idle") {
            for (int seconds = 30; seconds <= 1800; seconds += 30) {
                TimeSpan delay = TimeSpan.FromSeconds(seconds) - clock.Elapsed;
                if (delay > TimeSpan.Zero) Wait(delay);
                Native.Check(Stopped() && image.Source is BitmapSource, "Unexpected player restart on a still image.");
                Sample("still", clock.Elapsed.TotalSeconds, main, worker);
            }
        }
        foreach (var f in frames)
            Console.WriteLine(FormattableString.Invariant($"FRAME,{f.Id},{f.Submitted},{f.Queue:F3},{f.Dispatcher:F3},{f.Depth}"));
        Console.WriteLine($"PASS {mode} video replay, {frames.Count} paired submissions.");
    }
}

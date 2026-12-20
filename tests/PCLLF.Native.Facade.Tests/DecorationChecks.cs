// SPDX-License-Identifier: MPL-2.0
extern alias classic;
extern alias classicWpf;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PCL;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;

namespace PCLLF.Native.Facade.Tests;

internal static class DecorationChecks {
    internal static void Run(Grid root, Window window) {
        var policy = ModAnimation.AniControlEnabled;
        var oldPolicy = classic::PCL.ModAnimation.AniControlEnabled;
        bool suppressed = MotionPreferences.Suppressed;
        try {
            ModAnimation.AniControlEnabled = 0;
            classic::PCL.ModAnimation.AniControlEnabled = 0;
            MotionPreferences.Suppressed = false;
            foreach (int count in new[] { 0, 12, 16, 256 }) Compare(root, count);
            var modern = new UpdateAmbience { Width = 560, Height = 250 };
            var legacy = new classic::PCL.UpdateAmbience { Width = 560, Height = 250 };
            root.Children.Add(modern);
            root.Children.Add(legacy);
            root.UpdateLayout();
            VisualAssetChecks.Drain();
            bool running = MotionPreferences.AllowsAnimation;
            Native.Check(DecorationClock.Active == running && classic::PCL.DecorationClock.Active == running,
                "Missing visible ambient subscription.");
            if (running) {
                window.WindowState = WindowState.Minimized;
                VisualAssetChecks.Drain();
                Native.Check(!DecorationClock.Active && !classic::PCL.DecorationClock.Active, "Minimized window kept the ambient clock.");
                window.WindowState = WindowState.Normal;
                VisualAssetChecks.Drain();
                Native.Check(DecorationClock.Active && classic::PCL.DecorationClock.Active, "Restore did not restart visible ambience.");
                MotionPreferences.Suppressed = true;
                ModTheme.RefreshDecorations();
                VisualAssetChecks.Drain();
                Native.Check(!DecorationClock.Active && classic::PCL.DecorationClock.Active, "Performance mode affected a foreign dispatcher owner.");
                MotionPreferences.Suppressed = false;
                ModTheme.RefreshDecorations();
                VisualAssetChecks.Drain();
                Native.Check(DecorationClock.Active, "Did not recover after suppression.");
                int Level() => (int)Native.Get(modern, "_quality")!;
                for (int n = 0; n < 21; ++n) modern.RecordBudget(.1);
                Native.Check(Level() == 1, "Overload did not reduce particle count.");
                for (int n = 0; n < 310; ++n) modern.RecordBudget(.034);
                Native.Check(Level() == 0, "Healthy rendering did not restore particle count.");
                for (int n = 0; n < 42; ++n) modern.RecordBudget(.1);
                Native.Check(Level() == 2, "Severe overload did not limit refresh rate.");
                for (int n = 0; n < 21; ++n) modern.RecordBudget(.1);
                Native.Check(Level() == 3 && !DecorationClock.Active, "Static fallback kept waking up.");
                modern.Visibility = Visibility.Collapsed;
                modern.Visibility = Visibility.Visible;
                VisualAssetChecks.Drain();
                Native.Check(Level() == 0 && DecorationClock.Active, "Reopening did not reset the visual time base.");
            }
            root.Children.Clear();
            VisualAssetChecks.Drain();
            Native.Check(!DecorationClock.Active && !classic::PCL.DecorationClock.Active, "A shell retained a detached decoration.");
            foreach (int rate in new[] { 15, 30, 60 }) {
                var clock = new DecorationCadence();
                int count = 0;
                for (int frame = 0; frame < 144; ++frame) {
                    var now = TimeSpan.FromSeconds(frame / 144d);
                    if (clock.Take(now, rate, out _)) count++;
                    Native.Check(!clock.Take(now, rate, out _), "Repeated timestamp was accepted.");
                }
                Native.Check(count == rate, $"Unexpected {rate} Hz cadence {count}.");
            }
            Console.WriteLine($"PASS decor clocks animated={running} minimize, restore, overload, suppression, detach, 15/30/60 Hz.");
        } finally {
            MotionPreferences.Suppressed = suppressed;
            ModAnimation.AniControlEnabled = policy;
            classic::PCL.ModAnimation.AniControlEnabled = oldPolicy;
        }
    }

    private static void Compare(Grid root, int count) {
        long before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        var stars = new ThemeStarfield(count, new Random(207)) { Width = 700, Height = 300 };
        var init = Stopwatch.GetElapsedTime(start);
        long allocation = GC.GetAllocatedBytesForCurrentThread() - before;
        root.Children.Add(stars);
        root.UpdateLayout();
        VisualAssetChecks.Drain();
        Native.Check(stars.Children.Count == count && !stars.IsHitTestVisible, "Unexpected star count or hit testing.");
        if (!ModTheme.IsDarkTheme || count == 0)
            Native.Check(!(bool)Native.Get(stars, "moving")!, "Unused starfield animated.");
        root.Children.Clear();
        VisualAssetChecks.Drain();
        Native.Check(!(bool)Native.Get(stars, "moving")! &&
            ((System.Collections.ICollection)Native.Get(stars, "clocks")!).Count == 0 &&
            stars.Children.Cast<UIElement>().All(star => !star.HasAnimatedProperties),
            "Detached stars retained animation clocks.");

        // Build the real shared drawing pass with exactly the requested particle count.
        var ambience = new UpdateAmbience { Width = 700, Height = 300, Circuits = false, Density = (count + 1) / 44d };
        var draws = new List<double>();
        ambience.MeasureDraw = draws.Add;
        root.Children.Add(ambience);
        root.UpdateLayout();
        VisualAssetChecks.Drain();
        var field = Native.Method(typeof(UpdateAmbience), "OnFrame").CreateDelegate<Action<TimeSpan>>(ambience);
        for (int step = 0; step < 144; step++) {
            field(TimeSpan.FromSeconds(120 + step / 144d));
            ambience.UpdateLayout();
        }
        if (count == 0) Native.Check(!DecorationClock.Active && draws.Count <= 3, "Empty decoration still has a render clock.");
        var total = ((Array)Native.Get(ambience, "_stars")!).Length + ((Array)Native.Get(ambience, "_dust")!).Length;
        Native.Check(!ambience.IsHitTestVisible && Math.Abs(total-count) <= 1, "Drawing layer changed particle density or input.");
        Console.WriteLine($"DECOR n={count} sparseInitMs={init.TotalMilliseconds:F2} sparseBytes={allocation} " +
            $"drawCount={total} renders={draws.Count} medianDrawUs={draws.Order().ElementAtOrDefault(draws.Count/2)*1000:F2}");
        root.Children.Clear();
        VisualAssetChecks.Drain();
    }
}

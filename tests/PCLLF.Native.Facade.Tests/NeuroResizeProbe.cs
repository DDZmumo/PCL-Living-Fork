// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using PCL;
using PCLLF.Presentation.Controls;

namespace PCLLF.Native.Facade.Tests;

internal static partial class GlassWindowIntegrationChecks
{
    // Compare the actual visuals in physical pixels at each step, independent of
    // the reported logical bounds. Do not accept a second HWND that happens to align.
    static double CheckScreenAlignment(FrameworkElement viewport, FrameworkElement floating)
    {
        if (!NeuroSceneOptions.FloatingVisible || !ReferenceEquals(NeuroSceneOptions.FloatingContent, floating) ||
            !floating.IsVisible || floating.IsHitTestVisible || floating.Opacity <= 0 ||
            Window.GetWindow(floating) is not { IsVisible: true, Opacity: > 0 } owner ||
            !ReferenceEquals(owner, Window.GetWindow(viewport)) ||
            PresentationSource.FromVisual(viewport) is not HwndSource source || !IsWindowVisible(source.Handle) ||
            !ReferenceEquals(PresentationSource.FromVisual(floating), source))
            throw new InvalidOperationException("A non-interactive floating layer must remain visible in the workbench HWND.");
        static Point Center(FrameworkElement e) => e.PointToScreen(new Point(e.ActualWidth / 2, e.ActualHeight / 2));
        var actual = Center(floating);
        var expected = Center(viewport);
        double offset = (actual - expected).Length;
        if (!double.IsFinite(offset) || offset > 3)
            throw new InvalidOperationException($"Floating content drifted {offset:F2}px; actual={actual}, expected={expected}.");
        return offset;
    }

    static void CheckSceneMove(FormMain window, Action<string> log)
    {
        var viewport = Part<FrameworkElement>(window.GlassView, "WallpaperViewport");
        var floating = NeuroSceneOptions.FloatingContent ?? throw new InvalidOperationException("Missing scene overlay.");
        window.Left = window.Top = -8000;
        window.UpdateLayout();
        VisualAssetChecks.Observe(220);
        var initial = viewport.PointToScreen(new Point());
        var size = viewport.RenderSize;
        double maxOffset = 0, travel = 0;
        for (int n = 1; n <= 12; n++) {
            window.Left = -8000 + 23 * n;
            window.Top = -8000 - 9 * n;
            VisualAssetChecks.Observe(35);
            maxOffset = Math.Max(maxOffset, CheckScreenAlignment(viewport, floating));
            travel = (viewport.PointToScreen(new Point()) - initial).Length;
            Native.Check(viewport.RenderSize == size, "A move-only sample resized the viewport.");
        }
        Native.Check(travel > 100, "The move-only replay did not move the real HWND.");
        log($"PASS 12 move-only samples: travel={travel:F1}px, maximum center error={maxOffset:F2}px.");
    }

    // A virtual top-left grip replay on the offscreen HWND. No cursor movement, hooks or UI automation.
    static void MeasureSceneResize(FormMain window, WindowResizer resizer, Action<string> log, Action? captureHeld)
    {
        // Leave room to grow left and up. Windows clamps -30000 DIPs to
        // -32768 physical pixels at 125% DPI, preventing native corner drags.
        window.Left = window.Top = -8000;
        window.UpdateLayout();
        VisualAssetChecks.Observe(220);
        var hwnd = (HwndSource)PresentationSource.FromVisual(window);
        Native.Check(GetWindowRect(hwnd.Handle, out var initial), "Missing resize target.");
        var viewport = Part<FrameworkElement>(window.GlassView, "WallpaperViewport");
        var floating = NeuroSceneOptions.FloatingContent ?? throw new InvalidOperationException("Missing scene overlay.");
        double maxOffset = 0;
        var tile = ((Panel)floating).Children.OfType<Panel>().SelectMany(p => p.Children.OfType<Image>()).First(i => i.RenderTransform is TranslateTransform);
        // Normalize by scene scale so merely resizing a frozen frame cannot pass.
        Point Pose() {
            var shift = (TranslateTransform)tile.RenderTransform;
            return new Point(shift.X / tile.Width, shift.Y / tile.Width);
        }
        var type = typeof(WindowResizer);
        void Set(string name, object? value) => Native.Field(type, name).SetValue(resizer, value);
        object Data(string name, params (string, int)[] values) {
            var nested = type.GetNestedType(name, Native.Flags)!;
            object result = Activator.CreateInstance(nested)!;
            foreach (var (key, value) in values) nested.GetField(key, Native.Flags)!.SetValue(result, value);
            return result;
        }
        double scale = hwnd.CompositionTarget.TransformToDevice.M11;
        var before = Data("RectangleData", ("Left", initial.Left), ("Top", initial.Top), ("Right", initial.Right), ("Bottom", initial.Bottom));
        var change = Native.Field(type, "liveResizeChanged").GetValue(resizer) as Action<bool>
            ?? throw new InvalidOperationException("Scene preview is not using the frame-driven resizer.");
        object[] points = Enumerable.Range(0, 120).Select(i => {
            double phase = i * 2 * Math.PI / 30;
            return Data("PointData", ("X", (int)Math.Round(scale * 115 * Math.Sin(phase))),
                ("Y", (int)Math.Round(scale * 74 * Math.Sin(phase))));
        }).ToArray();
        using var process = Process.GetCurrentProcess();
        var gaps = new List<double>();
        var clock = Stopwatch.StartNew();
        var last = 0d;
        long peak = 0;
        int n = 0, motionSamples = 0;
        var pose = Pose();
        bool applying = false;
        var previous = TimeSpan.MinValue;
        Exception? failure = null;
        void Tick(object? sender, EventArgs args) {
            if (applying || n >= points.Length || failure != null || args is not RenderingEventArgs tick || tick.RenderingTime == previous) return;
            applying = true;
            previous = tick.RenderingTime;
            double now = clock.Elapsed.TotalMilliseconds;
            if (n > 0) gaps.Add(now - last);
            last = now;
            try {
                if ((n % 10) == 0) {
                    process.Refresh();
                    peak = Math.Max(peak, process.PrivateMemorySize64);
                    if (AvailableCommit() < 1200) throw new InvalidOperationException("Stopped resize replay due to system commit pressure.");
                }
                // Inspect the previous sample after layout but before applying another size.
                maxOffset = Math.Max(maxOffset, CheckScreenAlignment(viewport, floating));
                var next = Pose();
                if ((next - pose).LengthSquared > 1e-14) motionSamples++;
                pose = next;
                Native.Call(type, "ResizeToCursor", resizer, points[n]);
                n++;
            } catch (Exception ex) { failure = ex; }
            finally { applying = false; }
        }
        Set("initialBounds", before);
        Set("currentBounds", before);
        Set("initialCursor", Data("PointData"));
        Set("resizeSource", hwnd);
        Set("resizeLeft", true);
        Set("resizeUp", true);
        int start = NeuroSceneOptions.Frames, end = start;
        log($"Resize replay (render callback): frameBound=true, privateMiB={process.PrivateMemorySize64 >> 20}, availableCommitMiB={AvailableCommit()}");
        try {
            change(true);
            CompositionTarget.Rendering += Tick;
            VisualAssetChecks.Pump(() => n >= points.Length || failure != null, "120 live resize samples", 26000);
            // Count frames that arrived during the actual resize only.
            end = NeuroSceneOptions.Frames;
            if (failure == null) {
                // Keep the grip held through the last layout, outside the benchmark.
                VisualAssetChecks.Observe(80);
                maxOffset = Math.Max(maxOffset, CheckScreenAlignment(viewport, floating));
                captureHeld?.Invoke();
            }
        } finally {
            CompositionTarget.Rendering -= Tick;
            Set("resizeLeft", false);
            Set("resizeUp", false);
            Set("resizeSource", null);
            change(false);
        }
        if (failure != null) throw failure;
        log($"Floating surface followed {n} grip samples, maximum center error={maxOffset:F2}px.");
        log($"Live during resize: accepted video frames={end - start}, moving tile samples={motionSamples}.");
        Native.Check(end - start >= 2 && motionSamples >= 2, "The wallpaper or tile motion froze during resize.");
        Native.Check(GetWindowRect(hwnd.Handle, out var final), "No final native bounds.");
        log($"Bounds from {initial.Left},{initial.Top}..{initial.Right},{initial.Bottom} to {final.Left},{final.Top}..{final.Right},{final.Bottom} at scale {scale}");
        Native.Check(final.Right == initial.Right && final.Bottom == initial.Bottom &&
            final.Left != initial.Left && final.Top != initial.Top, "Top-left resize did not hold the anchored corner.");
        gaps.Sort();
        log(FormattableString.Invariant($"samples={n} elapsedMs={last:F1} medianMs={gaps[gaps.Count / 2]:F1} p95Ms={gaps[(int)(gaps.Count * .95)]:F1} maxMs={gaps[^1]:F1} over50ms={gaps.Count(g => g > 50)} wallpaperFrames={end - start} peakPrivateMiB={peak >> 20}"));
        int released = NeuroSceneOptions.Frames;
        VisualAssetChecks.Pump(() => NeuroSceneOptions.Frames > released + 5 && NeuroSceneOptions.FloatingVisible,
            "scene playback after resize", 5500);
        log($"PASS resize recovery, availableCommitMiB={AvailableCommit()}");
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ProbeMemory {
        public uint Length, Load;
        public ulong Memory, Free, Commit, Available, Virtual, FreeVirtual, Extended;
    }
    [DllImport("kernel32.dll")]
    static extern bool GlobalMemoryStatusEx(ref ProbeMemory memory);
    static ulong AvailableCommit() {
        var memory=new ProbeMemory { Length=(uint)Marshal.SizeOf<ProbeMemory>() };
        return GlobalMemoryStatusEx(ref memory) ? memory.Available >> 20 : 0;
    }
}

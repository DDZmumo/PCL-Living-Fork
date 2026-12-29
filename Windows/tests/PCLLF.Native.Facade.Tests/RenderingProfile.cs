// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PCL;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;

namespace PCLLF.Native.Facade.Tests;

// Opt-in, local-only stress run. PDH is sampled at phase boundaries; no idle sampling loop.
internal static class RenderingProfile {
    [DllImport("kernel32.dll")] private static extern nint GetCurrentThread();
    [DllImport("kernel32.dll")] private static extern bool GetThreadTimes(nint handle, out long created,
        out long exited, out long kernel, out long user);
    private static long ThreadTime() => GetThreadTimes(GetCurrentThread(), out _, out _, out long k, out long u) ? k+u : 0;
    [StructLayout(LayoutKind.Sequential)]
    private struct Memory {
        public uint Size, PageFaults;
        public nuint PeakWorkingSet, WorkingSet, PeakPagedPool, PagedPool, PeakNonPagedPool, NonPagedPool,
            Pagefile, PeakPagefile, Private;
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool K32GetProcessMemoryInfo(nint process, out Memory counters, uint size);

    private sealed class Counts : Decorator {
        internal int Measured, Arranged;
        protected override Size MeasureOverride(Size size) { Measured++; return base.MeasureOverride(size); }
        protected override Size ArrangeOverride(Size size) { Arranged++; return base.ArrangeOverride(size); }
    }

    private sealed class Counters : IDisposable {
        [DllImport("pdh.dll")] private static extern uint PdhOpenQueryW(nint source, nint user, out nint query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhAddEnglishCounterW(
            nint query, string path, nint user, out nint counter);
        [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(nint query);
        [DllImport("pdh.dll")] private static extern uint PdhGetRawCounterArrayW(nint counter, ref uint length,
            ref uint count, nint data);
        [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(nint query);
        // PDH_RAW_COUNTER_ITEM_W, native x64 alignment including padding before FirstValue.
        [StructLayout(LayoutKind.Sequential)]
        private struct Counter {
            public nint Name;
            public uint Status, LowTime, HighTime;
            public long Value, Second;
            public uint Samples;
        }
        private readonly nint _query;
        private readonly (nint Counter, string Kind)[] _metrics;
        private readonly string _self = $"pid_{Environment.ProcessId}_";
        private readonly HashSet<string> _desktop = [];
        internal Counters() {
            if (PdhOpenQueryW(0,0,out _query) != 0) return;
            using var self = Process.GetCurrentProcess();
            foreach (var compositor in Process.GetProcessesByName("dwm")) {
                using (compositor) if (compositor.SessionId == self.SessionId) _desktop.Add($"pid_{compositor.Id}_");
            }
            _metrics = new[] {
                Add(@"\GPU Engine(*)\Running Time", "busy"),
                Add(@"\GPU Process Memory(*)\Dedicated Usage", "dedicated"),
                Add(@"\GPU Process Memory(*)\Shared Usage", "shared")
            };
        }
        private (nint, string) Add(string path, string kind) =>
            PdhAddEnglishCounterW(_query, path, 0, out nint counter) == 0 ? (counter, kind) : (0, kind);
        internal Dictionary<string,long> Sample() {
            var values = new Dictionary<string,long>();
            if (_query == 0 || _metrics == null || PdhCollectQueryData(_query) != 0) return values;
            foreach (var (counter, kind) in _metrics) {
                if (counter == 0) continue;
                uint bytes = 0, count = 0;
                PdhGetRawCounterArrayW(counter, ref bytes, ref count, 0);
                if (bytes is 0 or > 16777216) continue;
                var pointer = Marshal.AllocHGlobal((int)bytes);
                try {
                    if (PdhGetRawCounterArrayW(counter, ref bytes, ref count, pointer) != 0) continue;
                    int size = Marshal.SizeOf<Counter>();
                    if ((long)count*size > bytes) continue;
                    for (int i = 0; i < count; ++i) {
                        var entry = Marshal.PtrToStructure<Counter>(pointer + i*size);
                        if (entry.Status > 1 || entry.Name == 0) continue;
                        string name = Marshal.PtrToStringUni(entry.Name)!.ToLowerInvariant();
                        var id = name.IndexOf("_luid_", StringComparison.Ordinal);
                        if (id < 1) continue;
                        string prefix = name[..(id+1)];
                        if (prefix != _self && !_desktop.Contains(prefix)) continue;
                        values[$"{(prefix == _self ? "app" : "dwm")},{kind},{name[(id+1)..]}"] = entry.Value;
                    }
                } finally { Marshal.FreeHGlobal(pointer); }
            }
            return values;
        }
        public void Dispose() { if (_query != 0) PdhCloseQuery(_query); }
    }

    internal static void Run(Window window, Grid root, BitmapSource picture) {
        string mode = Environment.GetEnvironmentVariable("PCLLF_PROFILE_MODE") ?? "C";
        Native.Check(mode is "A" or "B" or "C" or "D" or "Q", "Invalid profile mode.");
        bool fixedSteps = Environment.GetEnvironmentVariable("PCLLF_PROFILE_FIXED") == "1";
        bool quick = fixedSteps || Environment.GetEnvironmentVariable("PCLLF_PROFILE_SHORT") == "1";
        using var process = Process.GetCurrentProcess();
        Memory ReadMemory() {
            if (!K32GetProcessMemoryInfo(process.Handle, out var data, (uint)Marshal.SizeOf<Memory>()))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            return data;
        }
        using var counters = new Counters();
        var previousProfile = MotionPreferences.Profile;
        bool suppressed = MotionPreferences.Suppressed;
        bool oldPerf = GlassPerformance.Enabled;
        using var view = new GlassLauncherView();
        string? clip = Environment.GetEnvironmentVariable("PCLLF_PROFILE_VIDEO");
        Exception? videoError = null;
        using var video = clip == null ? null : new VideoWallpaperPlayback(clip, window.Dispatcher, false,
            (_, error) => videoError = error);
        var page = new StackPanel();
        for (int i = 0; i < 50; ++i) {
            page.Children.Add(new GlassSurface { Height = 78, Margin = new Thickness(0, 4, 0, 4),
                BorderThickness = new Thickness(1), BorderBrush = Brushes.LightSlateGray, Background = Brushes.White,
                TintOpacity = .4, BlurRadius = 24, CornerRadius = new CornerRadius(11),
                Child = new TextBlock { Text = "Local scenario " + i, Foreground = Brushes.Black, Margin = new Thickness(18) } });
        }
        var scroll = new ScrollViewer { Content = page, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var second = new GlassSurface { Background = Brushes.WhiteSmoke, TintOpacity = .45, Child = new TextBlock { Text = "Second view" } };
        var layout = new Counts { Child = view };
        var cache = typeof(GlassMaterial).Assembly.GetType("PCLLF.Wpf.Glass.WallpaperBlurCache", true)!;
        long Builds() => (long)Native.Property(cache, "BuildCount").GetValue(null)!;
        try {
            MotionPreferences.SetProfile(mode switch {
                "Q" => PCLCS.VisualProfile.Quality, "D" => PCLCS.VisualProfile.Performance, _ => PCLCS.VisualProfile.Balanced
            });
            video?.SetWindowActivity(true, false, RenderCapability.Tier == 0 || mode == "B", MotionPreferences.Profile);
            GlassPerformance.Enabled = mode == "D";
            view.SetPerformanceMode(mode == "D");
            UiEffects.SetBackend(window, mode switch { "C" => 1, "B" => 2, _ => 0 });
            view.SetState(GlassShellChecks.State(picture, reduceMotion: mode == "D", home: false, pageTitle: "Profile"));
            view.SetSidebar([new GlassSidebarItem { Label = "UI", IsSelected = true }]);
            view.SetPageContent(scroll);
            view.SetWallpaper(picture);
            view.SetRailExpansionAvailable(true);
            view.SetLeftExpansionAllowance(110);
            root.Children.Add(layout);
            window.UpdateLayout();
            Wait(quick ? 1500 : 10000);
            Native.Check(scroll.ScrollableHeight > 200 && view.IsLoaded, "Invalid profile fixture.");
            // An unrelated shell shader or a requested backend of 1 doesn't establish
            // that the 50-card workload is actually being composited by the shader.
            int ShaderPlanes(DependencyObject element) => GlassFeedbackChecks.Visuals(element)
                .OfType<UIElement>().Count(v => v.Effect?.GetType().Name == "GlassCompositeEffect");
            int shaders = ShaderPlanes(root);
            int cardPlanes = ShaderPlanes(page);
            Console.WriteLine($"PROFILE {mode} pid={Environment.ProcessId} planes={shaders} backend={UiEffects.GetBackend(window)} " +
                $"DPI={VisualTreeHelper.GetDpi(view).PixelsPerInchX} viewport={view.RenderSize} items={page.Children.Count} extent={scroll.ScrollableHeight:F1} " +
                $"cardPlanes={cardPlanes} available={UiEffects.Available} tier={RenderCapability.Tier >> 16} eligible={UiEffects.CanUseShader(window)} " +
                $"position={window.Left},{window.Top}");
            if (mode == "C")
                Native.Check(UiEffects.CanUseShader(window) && cardPlanes > 0,
                    "GPU profile requires active GlassComposite on the test cards. Check the experimental build, hardware and fallback settings.");
            else Native.Check(shaders == 0, "Unexpected glass shader in a baseline profile.");
            if (video != null) {
                string? requested = Environment.GetEnvironmentVariable("PCLLF_D3D");
                if (string.IsNullOrWhiteSpace(requested)) requested = "default";
                Native.Check(requested is "default" or "all" or "off" or "video" or "page" or "both" &&
                    DevComposition.VideoRequested == (requested is "default" or "all" or "video" or "both") &&
                    DevComposition.RetainedPages == (requested == "default") &&
                    DevComposition.PageRequested == (requested is "all" or "page" or "both"),
                    "Composition switches do not match the requested test. Check the Dev component.");
                video.SetFrostViewport(root.Width, root.Height, false, 0);
                video.RefreshComposition(window);
                VisualAssetChecks.Pump(() => videoError != null || video.Source.Width > 0,
                    "wait for the first video frame", 10000);
                if (videoError != null) throw videoError;
                view.SetWallpaperDisplay(video.Source, video.FrostedSource, view.WallpaperColors);
                Wait(quick ? 1500 : 5000);
                Console.WriteLine($"COMPOSITION warmup {Environment.GetEnvironmentVariable("PCLLF_D3D")} {video.CompositionReport}");
                Native.Check(!DevComposition.VideoRequested || video.GpuPresented > 0, "Video experiment fell back during startup.");
            }
            if (fixedSteps) {
                // Touch each real route before measuring, including the first WPF render
                // of the alternate page. Leave the fixture on the same page and offset.
                var initial = ReadMemory();
                view.SetRailExpanded(true); Wait(350);
                view.SetRailExpanded(false); Wait(350);
                view.SetRailExpanded(false, immediate: true);
                scroll.ScrollToVerticalOffset(scroll.ScrollableHeight * .5); Wait(80);
                scroll.ScrollToTop(); Wait(80);
                view.SetPageContent(second); Wait(420);
                view.SetPageContent(scroll); Wait(550);
                VisualAssetChecks.Drain();
                var warm = ReadMemory();
                Console.WriteLine($"WARM,{mode},{initial.Private},{initial.PeakPagefile},{warm.Private},{warm.PeakPagefile}");
            }
            if (video == null) Phase("idle", quick ? 1800 : 60000, 0, null);
            Phase("rail", quick ? 2200 : 32000, 500, (step, _) => view.SetRailExpanded(step % 2 == 0));
            view.SetRailExpanded(false, immediate: true);
            Phase("scroll", quick ? 2000 : 30000, 16, (step, t) =>
                scroll.ScrollToVerticalOffset(scroll.ScrollableHeight * (.5 - .5 * Math.Cos(Math.PI * (fixedSteps ? (step + 1) / 48d : t / 2)))));
            if (fixedSteps) Native.Check(Math.Abs(scroll.VerticalOffset - scroll.ScrollableHeight) < 1, "Fixed scroll did not reach the end.");
            if (mode == "C")
                Native.Check(UiEffects.CanUseShader(window) && ShaderPlanes(page) > 0, "GPU profile lost card shaders during interaction.");
            int beforeVideo = video?.GpuPresented ?? 0;
            int beforeImport = video?.ImportedFrames ?? 0;
            int beforePages = view.CompositionCount;
            int beforeEntries = view.RetainedEntrances, beforeExits = view.RetainedExits;
            Phase("pages", quick ? 2400 : 30000, 500, (step, _) => view.SetPageContent(step % 2 == 0 ? second : scroll));
            int submitted = view.CompositionCount - beforePages;
            int entries = view.RetainedEntrances - beforeEntries, exits = view.RetainedExits - beforeExits;
            if (mode == "C" && DevComposition.RetainedPages)
                Native.Check(entries > 0 && exits > 0 && submitted == 0 && view.CompositionCaptureMs == 0,
                    "Normal GPU transitions should retain both layers without capturing the page.");
            Console.WriteLine($"COMPOSITION pages={submitted} retainedIn={entries} retainedOut={exits} captureMs={view.CompositionCaptureMs:F2} {video?.CompositionReport}");
            if (video != null) {
                if (videoError != null) throw videoError;
                Native.Check(DevComposition.PageRequested ? submitted > 0 : submitted == 0, "Unexpected page composition path.");
                Native.Check(DevComposition.VideoRequested ? video.GpuPresented > beforeVideo : video.GpuPresented == 0,
                    "Unexpected video composition path.");
                if (DevComposition.VideoRequested && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PCLLF_D3D")) &&
                    Environment.GetEnvironmentVariable("PCLLF_D3D_DECODE") != "upload")
                    Native.Check(video.ImportedFrames > beforeImport, "No DXGI frames during page transitions. Run the upload control separately.");
                // Reverse an in-flight exit. No stale snapshot or disabled input may survive.
                view.SetPageContent(scroll);
                Wait(550);
                view.BeginPageExit();
                Wait(30);
                view.SetPageContent(scroll);
                Wait(750);
                Native.Check(view.PageContentHost.Content == scroll && view.PageContentHost.IsHitTestVisible &&
                    view.PageContentHost.Opacity > .99 && view.PageContentHost.Effect == null && Native.Get(view, "_composedExit") == null, "Interrupted exit did not restore input.");
                video.SetPaused(true);
            }
            window.WindowState = WindowState.Minimized;
            VisualAssetChecks.Drain();
            Phase("minimized", quick ? 1000 : 10000, 0, null);
        } finally {
            root.Children.Clear();
            layout.Child = null;
            MotionPreferences.SetProfile(previousProfile);
            MotionPreferences.Suppressed = suppressed;
            GlassPerformance.Enabled = oldPerf;
            UiEffects.SetBackend(window, 0);
        }

        void Phase(string name, int length, int period, Action<int, double>? change) {
            VisualAssetChecks.Drain();
            int required = fixedSteps ? name switch { "scroll" => 48, "rail" or "pages" => 4, _ => 0 } : 0;
            DispatcherFrame? untilDone = required > 0 ? new DispatcherFrame() : null;
            var initial = fixedSteps ? ReadMemory() : default;
            long sampled = (long)initial.Private;
            var frames = new List<double>(length / 3 + 1);
            var pdh = counters.Sample();
            var startCpu = process.TotalProcessorTime;
            long ui = ThreadTime(), allocated = GC.GetAllocatedBytesForCurrentThread(), builds = Builds();
            var pauses = GC.GetTotalPauseDuration();
            int measures = layout.Measured, arrangements = layout.Arranged;
            var watch = Stopwatch.StartNew();
            int actions = 0;
            var timer = new DispatcherTimer(DispatcherPriority.Input, window.Dispatcher);
            TimeSpan? lastRender = null;
            void Frame(object? _, EventArgs args) {
                if (args is RenderingEventArgs rendering) {
                    if (lastRender == rendering.RenderingTime) return;
                    lastRender = rendering.RenderingTime;
                }
                frames.Add(watch.Elapsed.TotalMilliseconds);
            }
            if (change != null) {
                timer.Interval = TimeSpan.FromMilliseconds(period);
                timer.Tick += (_, _) => {
                    change(actions++, watch.Elapsed.TotalSeconds);
                    if (untilDone != null) {
                        sampled = Math.Max(sampled, (long)ReadMemory().Private);
                        if (actions == required) {
                            timer.Stop();
                            untilDone.Continue = false;
                        }
                    } else if (name == "rail" && actions == 60) timer.Stop();
                };
                CompositionTarget.Rendering += Frame;
                timer.Start();
            }
            try {
                if (untilDone == null) Wait(length);
                else {
                    Dispatcher.PushFrame(untilDone);
                    Native.Check(actions == required, "Incorrect fixed action count.");
                    Wait(name == "scroll" ? 100 : 450);
                }
            }
            finally { timer.Stop(); if (change != null) CompositionTarget.Rendering -= Frame; }
            double elapsed = watch.Elapsed.TotalMilliseconds;
            long bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
            double uiMs = (ThreadTime()-ui)/10000d, cpu = (process.TotalProcessorTime - startCpu).TotalMilliseconds;
            double gc = (GC.GetTotalPauseDuration() - pauses).TotalMilliseconds;
            var last = fixedSteps ? ReadMemory() : default;
            process.Refresh();
            var end = counters.Sample();
            var intervals = frames.Zip(frames.Skip(1), (a,b) => b-a).Order().ToArray();
            double Q(double quantile) => intervals.Length > 0 ? intervals[(int)((intervals.Length-1)*quantile)] : 0;
            var rebuilt = Builds()-builds;
            if (intervals.Length > 0) {
                double Over(double hz) => intervals.Count(t => t > 1000 / hz) * 100d / intervals.Length;
                Console.WriteLine(FormattableString.Invariant($"WPF-GAPS {name} over60={Over(60):F2}% over120={Over(120):F2}% over144={Over(144):F2}%"));
            }
            Console.WriteLine(FormattableString.Invariant($"STRESS,{mode},{name},{elapsed:F3},{cpu:F3},{uiMs:F3},{bytes},{gc:F3},{process.WorkingSet64},{process.PrivateMemorySize64},{process.HandleCount},{actions},{frames.Count},{Q(.5):F3},{Q(.95):F3},{Q(.99):F3},{Q(1):F3},{rebuilt},{layout.Measured-measures},{layout.Arranged-arrangements}"));
            if (fixedSteps) {
                // Private / lifetime commit figures are bytes. Phase samples are at
                // the boundaries and each input, lifetime high-water includes warmup.
                Console.WriteLine(FormattableString.Invariant($"FIXED,{mode},{name},{elapsed:F3},{actions},{initial.Private},{last.Private},{Math.Max(sampled,(long)last.Private)},{initial.PeakPagefile},{last.PeakPagefile},{GC.GetTotalMemory(false)},{GC.GetGCMemoryInfo().TotalCommittedBytes},{GC.CollectionCount(2)},{scroll.VerticalOffset:F2},{scroll.ScrollableHeight:F2}"));
            }
            foreach (var (key,value) in end) {
                if (!pdh.TryGetValue(key, out var old)) continue;
                var metric = key.Contains(",busy,") ? value - old : value;
                if (metric >= 0) Console.WriteLine($"ENGINE,{mode},{name},{key},{metric}");
            }
            if (frames.Count > 0)
                Console.WriteLine($"TICKS,{mode},{name}," + string.Join(',',frames.Select(t => t.ToString("F3", CultureInfo.InvariantCulture))));
            if (name is "idle" or "minimized") Native.Check(rebuilt == 0 && !DecorationClock.Active, "Idle redraws.");
            if (name == "rail" && !quick) Native.Check(actions == 60, "Did not finish 30 pairs of rail transitions.");
            if (change != null) Native.Check(actions > 0 && frames.Count > 0, "No interactive frames recorded.");
        }
    }
    private static void Wait(int milliseconds) {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => frame.Continue = false;
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
    }
}

// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PCL;
using PCLLF.Wpf.Glass;

namespace PCLLF.Native.Facade.Tests;

internal static class WindowIdleChecks {
    internal static void Run(FormMain window, GlassLauncherView view, object shell, string wallpaper, Action<bool> palette) {
        var refresh = (DispatcherTimer)Native.Get(shell, "_refreshTimer")!;
        int ticks = 0, released = 0;
        void Tick(object? _, EventArgs args) => ticks++;
        void Detached(UIElement _) => released++;
        refresh.Tick += Tick;
        view.PageContentReleased += Detached;
        using var process = Process.GetCurrentProcess();
        var old = Settings.Get<string>("UiGlassWallpaperPath");
        var opacity = Settings.Get<int>("UiPanelOpacity");
        void Open(FormMain.PageSubType section) {
            window.PageChange(FormMain.PageType.Setup, section);
            Native.Call(typeof(FormMain), "RefreshGlassShell", window);
            window.UpdateLayout();
        }
        void Measure(string stage, double seconds) {
            int initial = ticks;
            long bytes = GC.GetTotalAllocatedBytes();
            var cpu = process.TotalProcessorTime;
            var stopwatch = Stopwatch.StartNew();
            VideoSoakChecks.Wait(TimeSpan.FromSeconds(seconds));
            process.Refresh();
            var ms = (process.TotalProcessorTime - cpu).TotalMilliseconds;
            Console.WriteLine(FormattableString.Invariant($"IDLE,{stage},{stopwatch.Elapsed.TotalMilliseconds:F1},{ms:F2},{GC.GetTotalAllocatedBytes()-bytes},{GC.GetTotalMemory(false)},{process.WorkingSet64},{process.PrivateMemorySize64},{process.HandleCount},{ticks-initial},{refresh.Interval.TotalMilliseconds}"));
            Console.WriteLine($"HEAP,{stage},{GC.GetGCMemoryInfo().TotalCommittedBytes},{GC.CollectionCount(2)}");
        }
        try {
            Native.Cache("UiGlassWallpaperPath", wallpaper);
            Native.Cache("UiPanelOpacity", 405);
            palette(true);
            Open(FormMain.PageSubType.SetupExperiments);
            VisualAssetChecks.Pump(() => view.PageContentHost.Content is GlassExperimentsPage { IsLoaded: true } &&
                ((Image)view.FindName("WallpaperImage")).Source != null && !view.IsTransitioning, "settle the experiment page");
            string? sample = Environment.GetEnvironmentVariable("PCLLF_RENDER_SAMPLES");
            if (sample is "1" or "only") {
                var folder = Path.Combine(Environment.GetEnvironmentVariable("PCL_NATIVE_REPOSITORY_ROOT")!, "artifacts", "ui-rendering-local", "phase2");
                Directory.CreateDirectory(folder);
                foreach (bool light in new[] { true, false }) {
                    palette(light);
                    VideoSoakChecks.Wait(TimeSpan.FromMilliseconds(700));
                    GlassWindowIntegrationChecks.CheckExperimentForeground(view.PageContentHost);
                    var dpi = VisualTreeHelper.GetDpi(view);
                    var bitmap = new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth*dpi.DpiScaleX),
                        (int)Math.Ceiling(view.ActualHeight*dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                    bitmap.Render(view);
                    VisualAssetChecks.Save(bitmap, Path.Combine(folder, light ? "experiments-light.png" : "experiments-dark.png"));
                }
            }
            if (sample == "only") return;
            Measure("baseline", 3);
            var sections = new[] { FormMain.PageSubType.SetupSystem, FormMain.PageSubType.SetupUI,
                FormMain.PageSubType.SetupDownload, FormMain.PageSubType.SetupExperiments };
            int bursts = Environment.GetEnvironmentVariable("PCLLF_IDLE_REPEAT") == "1" ? 3 : 1;
            for (int round = 1; round <= bursts; round++) {
                int previousReleased = released;
                var clock = Stopwatch.StartNew();
                var startCpu = process.TotalProcessorTime;
                var startBytes = GC.GetTotalAllocatedBytes();
                for (int i = 0; i < 32; ++i) {
                    Open(sections[i % sections.Length]);
                    VideoSoakChecks.Wait(TimeSpan.FromMilliseconds(i % 4 == 0 ? 125 : 410));
                }
                VisualAssetChecks.Pump(() => !view.IsTransitioning && view.PageContentHost.Content is GlassExperimentsPage,
                    "final settings page");
                Native.Check(released - previousReleased >= 24, "Outgoing content remained attached.");
                Console.WriteLine(FormattableString.Invariant($"PAGES,32,{released - previousReleased},{clock.Elapsed.TotalMilliseconds:F1},{(process.TotalProcessorTime-startCpu).TotalMilliseconds:F2},{GC.GetTotalAllocatedBytes()-startBytes}"));
                if (round == bursts) break;
                window.QueueIdleCleanup();
                Measure($"round{round}", 11);
                CheckIdleTimer(allowCooldown: true);
            }

            // Only add sentinels to an isolated, detached page. The current page must
            // survive the same idle pass, without a forced GC or OS working-set trim.
            var logs = new GlassLogsPage();
            Native.Set(shell, "_logs", logs);
            var rows = (StackPanel)Native.Get(logs, "_stack")!;
            rows.Children.Add(new TextBlock { Text = "synthetic entry" });
            var retired = new GlassInstanceSelectionPage(window);
            Native.Set(shell, "_instanceSelection", retired);
            var icons = (Dictionary<string, ImageSource>)Native.Get(retired, "_packIcons")!;
            icons.Add("test", new DrawingImage());
            window.QueueIdleCleanup();
            Measure("settling", 18);
            Native.Check(rows.Children.Count == 0 && icons.Count == 0 && view.PageContentHost.Content is GlassExperimentsPage,
                "Detached data remained or the active page was released.");
            CheckIdleTimer(allowCooldown: true);
            Native.Check(refresh.Interval.TotalMilliseconds >= 1500, "Idle poll did not settle.");
            Measure("idle", 60);
            CheckIdleTimer(allowCooldown: false);
            window.Hide();
            Native.Check(window.IsBackgroundSleeping && !refresh.IsEnabled, "Hidden poll still active.");
            Measure("hidden", 10);
            window.Show();
            VisualAssetChecks.Pump(() => !window.IsBackgroundSleeping && refresh.IsEnabled, "resume after idle");
            CheckBusyRetry(window);
            Console.WriteLine($"PASS actual workspace, {32 * bursts} page changes, idle reclamation, 60 s static and 10 s hidden.");
            void CheckIdleTimer(bool allowCooldown)
            {
                var timer = (DispatcherTimer)Native.Get(window, "_cleanup")!;
                Native.Check(!timer.IsEnabled || allowCooldown && Native.Get(window, "_memoryOnlyRetry") is true &&
                    timer.Interval > TimeSpan.Zero &&
                    timer.Interval <= TimeSpan.FromMinutes(1), "Unexpected repeating cleanup or missing idle pass.");
            }
        } finally {
            refresh.Tick -= Tick;
            view.PageContentReleased -= Detached;
            Native.Cache("UiPanelOpacity", opacity);
            Native.Cache("UiGlassWallpaperPath", old);
        }
    }

    private static void CheckBusyRetry(FormMain window)
    {
        var transfer = new ModLoader.LoaderTask<int, int>("Pending transfer", _ => { });
        transfer.State = ModBase.LoadState.Loading;
        ModLoader.LoaderTaskbar.Add(transfer);
        try {
            window.QueueIdleCleanup();
            Native.Set(window, "_lastInput", Environment.TickCount64 - 9000);
            Native.Set(window, "_allocatedAtLastPass", GC.GetTotalAllocatedBytes() - 96L * 1024 * 1024);
            // Use a live buffer to reliably cross the idle threshold on small heaps.
            var data = new byte[16 * 1024 * 1024];
            Native.Call(typeof(FormMain), "ReleaseIdleResources", window, null, EventArgs.Empty);
            var timer = (DispatcherTimer)Native.Get(window, "_cleanup")!;
            Native.Check(timer.IsEnabled && Native.Get(window, "_memoryOnlyRetry") is true &&
                timer.Interval == TimeSpan.FromSeconds(30), "An active transfer lost the deferred idle pass.");
            GC.KeepAlive(data);
            transfer.State = ModBase.LoadState.Finished;
            Native.Set(window, "_allocatedAtLastPass", GC.GetTotalAllocatedBytes());
            Native.Call(typeof(FormMain), "ReleaseIdleResources", window, null, EventArgs.Empty);
            Native.Check(!timer.IsEnabled && Native.Get(window, "_memoryOnlyRetry") is false,
                "Idle cleanup continued polling after the memory pressure passed.");
        } finally { ModLoader.LoaderTaskbar.Remove(transfer); }
    }
}

// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using PCL;
using PCLCS;
using PCLLF.Wpf.Glass;
using Sub = PCL.FormMain.PageSubType;

namespace PCLLF.Native.Facade.Tests;

internal static partial class ModFavoriteChecks {
    // Identical cached results isolate the UI cost from provider and network latency.
    internal static void ResourceSwitch(FixtureEnvironment environment) {
        using var scope = new Scope(environment);
        using var view = new GlassLauncherView();
        var window = new Window { Content = view, Width = 1200, Height = 760, WindowStyle = WindowStyle.None,
            Left = -28000, Top = -28000, ShowActivated = false, ShowInTaskbar = false };
        var pages = new Dictionary<Sub, GlassResourceBrowserPage>();
        var originals = new Dictionary<Sub, UIElement[]>();
        var routes = new[] { Sub.DownloadResourcePack, Sub.DownloadDataPack, Sub.DownloadMap, Sub.DownloadPack };
        var projects = routes.ToDictionary(key => key, key => Enumerable.Range(0, 15)
            .Select(i => Project($"Clip{(int)key}Row{i}", ResourceBrowserCatalog.Find(key)!.Type)).ToArray());
        var icon = new DrawingImage();
        GlassResourceBrowserPage? current = null;
        try {
            view.SetState(GlassShellChecks.State(icon, reduceMotion: false, home: false, resourceList: true));
            window.Show();
            Drain();
            if (Environment.GetEnvironmentVariable("PCLLF_TEST_RESOURCE_HOVER") == "1") {
                var time = Stopwatch.StartNew();
                var prep = LauncherShellSession.PrepareResourcePages();
                Wait(() => prep.IsCompleted);
                prep.GetAwaiter().GetResult();
                Console.WriteLine($"Preparation {time.ElapsedMilliseconds}ms");
            }
            foreach (var key in routes.Concat(routes).Concat(routes.Reverse().Skip(1))) {
                var category = ResourceBrowserCatalog.Find(key)!;
                long bytes = GC.GetAllocatedBytesForCurrentThread();
                var clock = Stopwatch.StartNew();
                double last = 0, longest = 0, ready = -1;
                void Frame(object? sender, EventArgs e) {
                    double now = clock.Elapsed.TotalMilliseconds;
                    longest = Math.Max(longest, now - last);
                    last = now;
                }
                CompositionTarget.Rendering += Frame;
                try {
                    view.BeginPageExit();
                    current?.Leave();
                    bool cold = !pages.TryGetValue(key, out var page);
                    if (cold) {
                        page = new GlassResourceBrowserPage(null!, category);
                        pages.Add(key, page);
                        var search = (LauncherResourceBrowser)Native.Get(page, "_search")!;
                        var request = new ResourceSearcher.SearchRequest(category.Type, new(), 15) { PresentationPageSize = 15 };
                        Native.Call(search.GetType(), "Publish", search,
                            new ResourceSearchSnapshot(request, projects[key], 0, false, false, null, null));
                    }
                    double created = clock.Elapsed.TotalMilliseconds;
                    current = page!;
                    current.Open(category, null);
                    double opened = clock.Elapsed.TotalMilliseconds;
                    view.SetPageContent(current);
                    double sync = clock.Elapsed.TotalMilliseconds;
                    var panel = (StackPanel)Native.Get(current, "_rows")!;
                    var timer = (DispatcherTimer)Native.Get(current, "_viewportTimer")!;
                    int Count() => panel.Children.Cast<Grid>().Count(item => item.Children[0] is GlassResourceProjectRow);
                    Wait(() => {
                        if (ready < 0 && Count() >= 9) ready = clock.Elapsed.TotalMilliseconds;
                        return ready >= 0 && !view.IsTransitioning && !timer.IsEnabled && last > 0;
                    });
                    Native.Check(panel.Children.Cast<Grid>().Take(9).All(slot => slot.IsVisible && slot.Opacity == 1 &&
                        slot.Children[0] is GlassResourceProjectRow row && projects[key].Contains(row.Project)),
                        "The active list retained stale rows or hidden content.");
                    var live = panel.Children.Cast<Grid>().Select(slot => slot.Children[0]).OfType<GlassResourceProjectRow>().ToArray();
                    int reused = cold ? 0 : live.Count(row => originals[key].Contains(row));
                    if (cold) originals.Add(key, live);
                    else Native.Check(reused is >= 9 and <= 16, "A quick return rebuilt the viewport or retained too many rows.");
                    Console.WriteLine($"switch {category.Type} cold={cold} reused={reused} create={created:F2} open={opened-created:F2} sync={sync:F2} ready={ready:F2} maxGap={longest:F2} alloc={(GC.GetAllocatedBytesForCurrentThread()-bytes)/1024}KB");
                } finally { CompositionTarget.Rendering -= Frame; }
            }
            foreach (var page in pages.Values) {
                page.ReleaseInactiveRows();
                var panel = (StackPanel)Native.Get(page, "_rows")!;
                Native.Check(panel.Children.Cast<Grid>().Any(slot => slot.Children[0] is GlassResourceProjectRow ||
                    Native.Property(slot.GetType(), "CachedRow").GetValue(slot) != null) == (page == current),
                    "Idle cleanup kept detached rows or discarded the active list.");
            }
        } finally {
            current?.Leave();
            window.Close();
            foreach (var page in pages.Values) page.Dispose();
        }
    }
}

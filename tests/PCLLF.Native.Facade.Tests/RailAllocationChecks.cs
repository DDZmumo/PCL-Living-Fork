// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PCLLF.Wpf.Glass;

namespace PCLLF.Native.Facade.Tests;

// Only used in the isolated test process. Never attach diagnostics to unrelated programs.
internal static class RailAllocationChecks {
    private sealed class AllocationTypes : EventListener {
        private readonly Dictionary<string, long> _samples = new();
        internal volatile bool Capture;
        protected override void OnEventSourceCreated(EventSource source) {
            if (source.Name == "Microsoft-Windows-DotNETRuntime") EnableEvents(source, EventLevel.Verbose, (EventKeywords)1);
        }
        protected override void OnEventWritten(EventWrittenEventArgs evt) {
            if (!Capture || evt.EventId != 10 || evt.PayloadNames == null || evt.Payload == null) return;
            int index = evt.PayloadNames.IndexOf("TypeName");
            if (index < 0 || evt.Payload[index] is not string name) return;
            lock (_samples) _samples[name] = _samples.GetValueOrDefault(name) + 1;
        }
        internal void Print() {
            lock (_samples)
                foreach (var entry in _samples.OrderByDescending(p => p.Value).Take(20))
                    Console.WriteLine($"ALLOC {entry.Value} {entry.Key}");
        }
    }

    // Same cards, origin, curve and page host. Compare the old three-step transforms
    // against the live PageSlot at the same 80 positions in alternating order.
    internal static void Page(Grid root, ImageSource picture) {
        using var view = new GlassLauncherView();
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Rows = 10, Columns = 5 };
        for (int i = 0; i < 50; i++) grid.Children.Add(new GlassSurface {
            Margin = new Thickness(2), TintOpacity = .6, Background = Brushes.White,
            Child = new TextBlock { Text = i.ToString() }
        });
        view.SetState(GlassShellChecks.State(picture, home: false, reduceMotion: true, pageTitle: "Page"));
        view.SetWallpaper(picture);
        root.Children.Add(view);
        view.SetPageContent(grid);
        root.UpdateLayout();
        VisualAssetChecks.Drain();
        var host = view.PageContentHost;
        var slot = Native.Get(view, "_currentPage")!;
        var apply = Native.Method(slot.GetType(), "Apply");
        var type = apply.GetParameters()[0].ParameterType;
        var steps = Enumerable.Range(1, 80).Select(i => {
            double t = Math.Abs(40 - i) / 40d;
            double zoom = .94 + .06 * t, travel = 28 * (1 - t);
            return (zoom, travel, t, args: new[] { Activator.CreateInstance(type, Native.Flags, null, [t, zoom, travel], null) });
        }).ToArray();
        var matrix = host.RenderTransform;
        var scale = new ScaleTransform(1, 1);
        var offset = new TranslateTransform();
        var prior = new TransformGroup { Children = { scale, offset } };
        var card = (GlassSurface)grid.Children[11];
        var plane = Native.Get(Native.Get(card, "_material")!, "_wallpaper")!;
        ImageBrush Sample() => (ImageBrush)Native.Get(plane, "_brush")!;
        var viewports = new Rect[steps.Length];
        using var types = new AllocationTypes();
        types.Capture = true;
        int changes = 0;
        void Observe(object? sender, EventArgs args) => changes++;
        matrix.Changed += Observe;
        prior.Changed += Observe;
        try {
            foreach (int mode in new[] { 0, 1, 2 }) {
                UiEffects.SetBackend(view, mode);
                for (int round = 0; round < 6; round++) {
                    foreach (bool current in new[] { round % 2 != 0, round % 2 == 0 }) {
                        host.RenderTransform = current ? matrix : prior;
                        root.UpdateLayout();
                        VisualAssetChecks.Drain();
                        changes = 0;
                        var brush = Sample();
                        Native.Check(brush != null && brush.ImageSource != null, "Missing live card wallpaper.");
                        long start = Stopwatch.GetTimestamp();
                        long before = GC.GetAllocatedBytesForCurrentThread();
                        for (int i = 0; i < steps.Length; ++i) {
                            var step = steps[i];
                            if (current) apply.Invoke(slot, step.args);
                            else {
                                host.Opacity = step.t;
                                scale.ScaleX = scale.ScaleY = step.zoom;
                                offset.Y = step.travel;
                            }
                            root.UpdateLayout();
                            var transform = host.RenderTransform.Value;
                            Native.Check(transform == new Matrix(step.zoom, 0, 0, step.zoom, 0, step.travel) &&
                                host.Opacity == step.t, "Page pose changed at the same animation position.");
                            if (!current) viewports[i] = brush!.Viewport;
                            else Native.Check(viewports[i] == brush!.Viewport, "A card lost its wallpaper coordinates.");
                        }
                        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                        double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                        Native.Check(changes == (current ? 80 : 240) && viewports[0] != viewports[39],
                            $"Page update fan-out was unexpected: current={current} changes={changes}.");
                        Console.WriteLine(FormattableString.Invariant($"PAGE,{mode},{round},{current},{elapsed:F3},{allocated},{changes}"));
                    }
                }
            }
            types.Capture = false;
            types.Print();
        } finally {
            host.RenderTransform = matrix;
            matrix.Changed -= Observe;
            prior.Changed -= Observe;
            root.Children.Clear();
        }
    }

    internal static void Run(Grid root, ImageSource picture) {
        using var view = new GlassLauncherView();
        using var types = new AllocationTypes();
        view.SetLeftExpansionAllowance(GlassLauncherView.RailExpandDelta + GlassLauncherView.RailOvershootHeadroom);
        view.SetState(GlassShellChecks.State(picture, home: false, pageTitle: "Local"));
        view.SetWallpaper(picture);
        root.Children.Add(view);
        var stack = new StackPanel();
        var scroll = new ScrollViewer { Content = stack };
        view.SetPageContent(scroll);
        view.SetRailExpansionAvailable(true);
        root.UpdateLayout();
        VisualAssetChecks.Drain();
        var change = Native.Method(typeof(GlassLauncherView),"ApplyRailExpansion").CreateDelegate<Action<double>>(view);
        var rail = (FrameworkElement)view.FindName("NavigationSurface");
        var account = (FrameworkElement)view.FindName("AccountCardSurface");
        var body = (FrameworkElement)view.FindName("BodyFrame");
        var avatar = (FrameworkElement)view.FindName("AccountAvatarHost");
        var name = (TextBlock)view.FindName("AccountNameText");
        var reflows = 0;
        var bodyReflows = 0;
        account.SizeChanged += (_,_) => ++reflows;
        body.SizeChanged += (_,_) => ++bodyReflows;
        int notifications = 0;
        view.RegionsChanged += (_,_) => ++notifications;
        Rect Bounds(FrameworkElement element) => element.TransformToAncestor(view).TransformBounds(new Rect(element.RenderSize));
        var initial = Bounds(rail);
        var button = (Button)view.FindName("AccountButton");
        var toggle = (Button)view.FindName("RailToggleButton");
        static bool Target(IInputElement? hit, Button control) {
            for (var child = hit as DependencyObject; child is Visual; child = VisualTreeHelper.GetParent(child))
                if (child == control) return true;
            return false;
        }
        var captures = Environment.GetEnvironmentVariable("PCLLF_RENDER_SAMPLES") == "1";
        string? output = null;
        if (captures) {
            output = Path.Combine(Environment.GetEnvironmentVariable("PCL_NATIVE_REPOSITORY_ROOT")!, "artifacts", "ui-rendering-local", "phase2");
            Directory.CreateDirectory(output);
        }
        foreach (int count in new[] { 0, 50 }) {
            if (count > 0)
                for (int i=0; i<count; ++i)
                    stack.Children.Add(new GlassSurface { Height=74, Margin = new Thickness(2), Background=Brushes.White,
                        TintOpacity=.6, BlurRadius=24, Child = new TextBlock { Text = i.ToString() } });
            root.UpdateLayout();
            VisualAssetChecks.Drain();
            types.Capture = count != 0;
            for (int loop = 0; loop < 6; ++loop) {
                long apply = 0, layout = 0, applyTime = 0, layoutTime = 0;
                reflows = bodyReflows = notifications = 0;
                for (int dir = 0; dir < 2; ++dir) {
                    Native.Set(view, "_railExpanded", dir == 0);
                    for (int f = 1; f <= 40; ++f) {
                        double progress = dir == 0 ? f/40d : 1 - f/40d;
                        long bytes = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
                        change(progress);
                        long elapsed = Stopwatch.GetTimestamp();
                        long after = GC.GetAllocatedBytesForCurrentThread();
                        root.UpdateLayout();
                        layoutTime += Stopwatch.GetTimestamp() - elapsed;
                        layout += GC.GetAllocatedBytesForCurrentThread() - after;
                        apply += after - bytes;
                        applyTime += elapsed - start;
                        var surfaces = view.GetSurfaceRegions();
                        var region = surfaces[0].Bounds;
                        var card = surfaces[GlassLauncherView.AccountRegionIndex].Bounds;
                        Native.Check(Math.Abs(region.Right-initial.Right) < 1.1 && Math.Abs(card.Right-region.Right)<1.1 &&
                            Math.Abs(card.Width-region.Width)<1.1 && Math.Abs(card.Top-region.Bottom-12)<1.3,
                            $"Rail/card shapes diverged at {progress:F2}: {region}, {card}.");
                        var head = Bounds(avatar);
                        Native.Check(head.Left >= card.Left - 1 && head.Right <= card.Right + 1 &&
                            head.Top >= card.Top - 1 && head.Bottom <= card.Bottom + 1 && Math.Abs(head.Width-head.Height) < 1.5,
                            $"Account picture stretched or escaped the surface: {head} vs {card}.");
                        if (loop == 0 && count == 0) {
                            Native.Check(Target(view.InputHitTest(new Point(head.X+head.Width/2, head.Y+head.Height/2)), button) &&
                                !Target(view.InputHitTest(new Point(card.Left - 2, head.Y+head.Height/2)), button) &&
                                !Target(view.InputHitTest(new Point(card.Right + 2, head.Y+head.Height/2)), button),
                                $"Account input clipped at {progress:F2}.");
                            Native.Check(Target(view.InputHitTest(new Point(region.Left+28, region.Bottom-24)), toggle) &&
                                !Target(view.InputHitTest(new Point(region.Left+28, region.Bottom+4)), toggle),
                                $"Toggle input did not follow clip at {progress:F2}.");
                            if (output != null && f % 10 == 0) {
                                var bitmap = new RenderTargetBitmap(1500, 900, 120, 120, PixelFormats.Pbgra32);
                                bitmap.Render(view);
                                var crop = new CroppedBitmap(bitmap, new Int32Rect(0,0,280,900));
                                var encoder = new PngBitmapEncoder();
                                encoder.Frames.Add(BitmapFrame.Create(crop));
                                using var file = File.Create(Path.Combine(output, $"rail-{dir}-{f}.png"));
                                encoder.Save(file);
                            }
                        }
                        if (progress == 1) Native.Check(name.Visibility == Visibility.Visible && name.ActualWidth > 5,
                            "Open account label not visible.");
                    }
                }
                Native.Check(reflows <= 4 && bodyReflows == 0 && notifications == 80,
                    $"Rail reflow regression: account={reflows}, body={bodyReflows}, notifications={notifications}.");
                Console.WriteLine(FormattableString.Invariant($"RAIL,{count},{loop},{apply},{layout},{applyTime*1000d/Stopwatch.Frequency:F3},{layoutTime*1000d/Stopwatch.Frequency:F3},{reflows},{bodyReflows},{notifications}"));
            }
            types.Capture = false;
        }
        types.Print();
        root.Children.Remove(view);
        VisualAssetChecks.Drain();
    }
}

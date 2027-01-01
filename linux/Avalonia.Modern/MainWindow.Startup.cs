// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PCL;
using PCLCS;
using PCLCS.Startup;

namespace PCLLF.Modern;

public sealed partial class MainWindow
{
    internal bool Starting { get; private set; }

    internal async Task OpenWorkspaceAsync(Workbench vm)
    {
        if (!OperatingSystem.IsWindows()) { await vm.InitializeAsync(); return; }
        var token = vm.Lifetime.Token;
        // Do not insert a fixed delay. Even if a Java probe is slow, expose
        // the rest of the workbench after the WPF splash timeout.
        bool animate = vm.Data.Motion && !vm.Data.SkipWindowAnimations && vm.Data.VisualMode != 2;
        var pane = new Grid { Background = Brushes.Transparent };
        pane.Bind(BackgroundProperty, new DynamicResourceExtension("StartupBase"));
        // The original splash replaces the nav and avatar in place, keeping
        // the window caption available while the profile is being prepared.
        var tide = new LaunchTide { Startup = true, Opacity = .2 };
        tide.Bind(LaunchTide.FillProperty, new DynamicResourceExtension("Action"));
        var digits = new TextBlock { FontSize = 34, FontWeight = FontWeight.Bold,
            FontFamily = new FontFamily("Segoe UI Variable Display, Bahnschrift, Segoe UI"),
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        var rotate = new LayoutTransformControl { LayoutTransform = new RotateTransform(-90), Child = digits,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        var railLogo = new BrandMark { Width = 32, Height = 32, Margin = new Thickness(0, 15, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
        var wall = new Border { CornerRadius = new CornerRadius(12), ClipToBounds = true,
            Child = new Grid { Children = { tide, rotate, railLogo } }, ZIndex = 88 };
        wall.Bind(Border.BackgroundProperty, new DynamicResourceExtension("StartupBase"));
        var small = new KeybindingLoader();
        var identity = new Border { CornerRadius = new CornerRadius(12), ZIndex = 88,
            Child = new Viewbox { Width = 26, Height = 26, Child = small } };
        identity.Bind(Border.BackgroundProperty, new DynamicResourceExtension("StartupBase"));
        Grid.SetRow(identity, 1);
        Rail.Children.AddRange([wall, identity]);
        small.Start(animate);
        var intro = new StackPanel { Spacing = 0, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18) };
        var emblem = new Grid { Width = 96, Height = 96 };
        var ring = new StartupRing(emblem, animate);
        pane.Children.Add(ring);
        emblem.Children.Add(new BrandMark { Width = 96, Height = 96, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center });
        var title = new TextBlock { Text = "PCL Living Fork", FontSize = 26, FontWeight = FontWeight.SemiBold,
            FontFamily = new FontFamily("Segoe UI Variable Display, Microsoft YaHei UI, Segoe UI"),
            Margin = new Thickness(0, 22, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center };
        var status = new TextBlock { FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, Opacity = .9 };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var loader = new KeybindingLoader();
        intro.Children.AddRange([emblem, title, new Viewbox { Width = 40, Height = 40, Child = loader,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 30, 0, 14) }, status]);
        pane.Children.Add(intro);
        pane.PointerPressed += Drag;
        StartupSlot.Content = pane;
        StartupSlot.Opacity = 1;
        StartupSlot.IsVisible = true;
        StartupSlot.IsHitTestVisible = true;
        Rail.IsHitTestVisible = false;
        Starting = true;
        loader.Start(animate);
        var sweep = new Motion(ring, 0, .32, .94, value => ring.SetProgress(Motion.Unit(value)));
        void Progress(bool folders, bool selection, bool ready)
        {
            if (!Starting || token.IsCancellationRequested) return;
            status.Text = LauncherText.Get(!folders ? "正在查找游戏文件夹" : !selection ? "正在读取本地游戏实例" :
                !ready ? "正在检查本机 Java" : "正在进入主界面");
            var value = LauncherStartupProgress.Fraction(folders, selection, ready);
            sweep.To(value, !animate || ready);
            tide.Level = value;
            digits.Text = PCLLF.Desktop.Backend.LaunchProgress.Format(value);
        }
        void Remove()
        {
            if (!ReferenceEquals(StartupSlot.Content, pane)) return;
            StartupSlot.IsVisible = false;
            StartupSlot.Content = null;
            Rail.Children.Remove(wall);
            Rail.Children.Remove(identity);
            pane.PointerPressed -= Drag;
        }
        void Dismiss()
        {
            if (!Starting) return;
            Starting = false;
            Rail.IsHitTestVisible = true;
            StartupSlot.IsHitTestVisible = false;
            loader.Stop();
            ring.Finish();
            small.Stop();
            if (token.IsCancellationRequested || !IsVisible || !animate || !vm.Data.Motion ||
                vm.Data.SkipWindowAnimations || vm.Data.VisualMode == 2)
            {
                Remove();
                return;
            }
            var exit = new ScaleTransform();
            intro.RenderTransform = exit;
            var fade = new Motion(pane, 1, .29, 1, value =>
            {
                StartupSlot.Opacity = wall.Opacity = identity.Opacity = Motion.Unit(value);
                exit.ScaleX = exit.ScaleY = 1 + .055 * (1 - Motion.Unit(value));
                if (value <= .005) Remove();
            });
            fade.To(0);
            DispatcherTimer.RunOnce(Remove, TimeSpan.FromMilliseconds(430));
        }
        void OnClosed(object? sender, EventArgs e) => Dismiss();
        Closed += OnClosed;
        using var timeout = DispatcherTimer.RunOnce(Dismiss, TimeSpan.FromSeconds(6));
        try { await vm.InitializeAsync(Progress); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        finally
        {
            Closed -= OnClosed;
            Dismiss();
        }
        if (token.IsCancellationRequested || !IsVisible || !vm.IsHome || vm.Running || vm.Working) return;
        var progress = GuideProgress(vm);
        if (progress.Pending && (progress.Step != OnboardingStep.NotOffered ||
            vm.Versions.Count == 0 && !vm.Data.WpfImportOffered && !PackGuard.Locked(PackFeature.Create)))
            StartGuide(vm, false);
    }

    // One vector visual instead of an animated visual per point. No render
    // subscription remains once the splash has been detached.
    private sealed class StartupRing : Control
    {
        private readonly Control emblem;
        private readonly bool animate;
        private readonly StartupDecoration.Mote[] motes;
        private readonly System.Diagnostics.Stopwatch watch = new();
        private bool completed;
        private double progress;

        internal StartupRing(Control emblem, bool animate)
        {
            this.emblem = emblem;
            this.animate = animate;
            IsHitTestVisible = false;
            motes = animate ? Enumerable.Range(0, StartupDecoration.Count)
                .Select(_ => StartupDecoration.Create(Random.Shared)).ToArray() : [];
            Loaded += (_, _) =>
            {
                if (completed || !animate) return;
                watch.Start();
                TopLevel.GetTopLevel(this)?.RequestAnimationFrame(Frame);
            };
            DetachedFromVisualTree += (_, _) => Finish();
        }

        internal void Finish()
        {
            completed = true;
            watch.Stop();
        }

        private void Frame(TimeSpan time)
        {
            if (completed || TopLevel.GetTopLevel(this) is not { IsVisible: true } top) return;
            InvalidateVisual();
            top.RequestAnimationFrame(Frame);
        }

        internal void SetProgress(double value)
        {
            if (Math.Abs(value - progress) < .001) return;
            progress = value;
            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            if (emblem.TranslatePoint(new Point(48, 48), this) is not { } center) return;
            var ink = this.FindResource(ActualThemeVariant, "Ink") as ISolidColorBrush ?? Brushes.White;
            double seconds = watch.Elapsed.TotalSeconds;
            if (animate && this.FindResource(ActualThemeVariant, "StartupGlow") is IBrush halo)
            {
                double radius = StartupDecoration.HaloRadius * StartupDecoration.Scale(seconds, 1, 0);
                context.DrawEllipse(halo, null, center, radius, radius);
            }
            foreach (var mote in motes)
            {
                var point = StartupDecoration.Position(mote, Bounds.Width, Bounds.Height, seconds, 0);
                if (point.Opacity <= 0) continue;
                using var intensity = context.PushOpacity(point.Opacity);
                context.DrawEllipse(ink, null, new Point(point.Left, point.Top), mote.Diameter * .5, mote.Diameter * .5);
            }
            double r = StartupDecoration.RingRadius;
            using (context.PushOpacity(.14)) context.DrawEllipse(null, new Pen(ink, 1), center, r, r);
            if (progress <= 0) return;
            using var opacity = context.PushOpacity(.7);
            var pen = new Pen(ink, 2.2, lineCap: PenLineCap.Round);
            if (progress >= .999) { context.DrawEllipse(null, pen, center, r, r); return; }
            double angle = 2 * Math.PI * progress;
            var path = new StreamGeometry();
            using (var geometry = path.Open())
            {
                geometry.BeginFigure(new Point(center.X, center.Y - r), false);
                geometry.ArcTo(new Point(center.X + Math.Sin(angle) * r, center.Y - Math.Cos(angle) * r),
                    new Size(r, r), 0, progress > .5, SweepDirection.Clockwise);
                geometry.EndFigure(false);
            }
            context.DrawGeometry(null, pen, path);
        }
    }
}

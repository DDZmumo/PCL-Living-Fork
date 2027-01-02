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
using ShapePath = Avalonia.Controls.Shapes.Path;

namespace PCLLF.Modern;

// This binds the original offer, introduction and tour to the existing
// workbench. Sign-in and installation keep their own real account/job state.
public sealed partial class MainWindow
{
    private Guide? guide;

    private static OnboardingProgress GuideProgress(Workbench vm)
    {
        var step = (OnboardingStep)vm.Data.GuideStep;
        return new(Enum.IsDefined(step) ? step : OnboardingStep.NotOffered,
            vm.Data.GuideStop, vm.Data.GuideOnly);
    }

    internal void StartGuide(Workbench vm, bool replay)
    {
        if (guide != null || !IsVisible || closing || dismissDialog != null || vm.Lifetime.IsCancellationRequested) return;
        var progress = replay ? new OnboardingProgress(OnboardingStep.Introduction, 0, true) : GuideProgress(vm);
        if (!progress.Pending) return;
        guide = new Guide(this, vm, progress);
        guide.Open();
    }

    private bool HandleGuideKey(KeyEventArgs e)
    {
        if (Starting && e.Key is Key.Enter or Key.Escape or Key.F5) return e.Handled = true;
        if (guide is not { Modal: true } current) return false;
        if (e.Key == Key.Escape) current.Leave(false);
        else if (e.Key == Key.Left) current.Previous();
        else if (e.Key == Key.Right) current.Advance();
        else if (e.KeyModifiers != App.CommandModifier) return false;
        return e.Handled = true;
    }

    private sealed class Guide(MainWindow window, Workbench vm, OnboardingProgress position)
    {
        private readonly Grid layer = window.GuideLayer;
        private readonly Canvas overlay = new() { Background = Brushes.Transparent };
        private readonly ShapePath shade = new() { Fill = Brush.Parse("#94000000"), IsHitTestVisible = false };
        private readonly Border focus = new() { CornerRadius = new(12), BorderThickness = new(2),
            BorderBrush = Brushes.White, IsHitTestVisible = false };
        private OnboardingProgress progress = position;
        private Control? target;
        private GlassPanel? panel;
        private Rect lastFocus;
        private Size lastWindow, lastPanel;
        private int index;
        private Button? next;
        private bool closed;
        internal bool Modal { get; private set; }

        internal void Open()
        {
            window.Closed += Dispose;
            layer.SizeChanged += Resize;
            layer.IsVisible = true;
            Show(progress.Step, progress.TourIndex);
        }

        private void Save(OnboardingStep step, int stop)
        {
            progress = progress with { Step = step, TourIndex = stop };
            vm.Data.GuideStep = (int)step;
            vm.Data.GuideStop = stop;
            vm.Data.GuideOnly = progress.InterfaceTourOnly;
            vm.TrySave();
        }

        private static TextBlock Label(string message, double size, bool strong = false)
        {
            var label = new TextBlock { Text = LauncherText.Get(message), FontSize = size,
                FontWeight = strong ? FontWeight.SemiBold : FontWeight.Normal,
                TextWrapping = TextWrapping.Wrap, LineHeight = Math.Ceiling(size * 1.44) };
            label.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("Ink"));
            return label;
        }

        private Button Command(string id, string caption, Action click, bool primary = false)
        {
            var action = new Button { Content = LauncherText.Get(caption), MinHeight = 34,
                Padding = new Thickness(14, 6), Margin = new Thickness(2, 0) };
            if (primary) action.Classes.Add("primary");
            AutomationProperties.SetAutomationId(action, "Guide." + id);
            action.Click += (_, _) => { if (!closed && action.IsAttachedToVisualTree()) click(); };
            return action;
        }

        private (Route Page, Control Target) Destination(int key) => key switch
        {
            0 => (Route.Home, window.PrimaryCard),
            8 => (Route.Home, window.OptionsButton),
            1 => (Route.Home, window.SelectInstanceButton),
            2 => (Route.Home, window.HomeIdentity),
            3 => (Route.Install, window.NavigationRows.Children[1]),
            4 => (Route.Favorites, window.NavigationRows.Children[2]),
            5 => (Route.Link, window.NavigationRows.Children[3]),
            6 => (Route.Launch, window.NavigationRows.Children[4]),
            _ => (Route.Help, window.NavigationRows.Children[5])
        };

        private ModernGuide.Item[] Stops => ModernGuide.Stops.Where(s =>
        {
            var (page, _) = Destination(s.SavedIndex);
            return page == Route.Home || vm.VisibleDestination(page) != Route.Home;
        }).ToArray();

        private void Show(OnboardingStep step, int stop = 0)
        {
            if (closed || vm.Lifetime.IsCancellationRequested) return;
            overlay.Children.Clear();
            layer.Children.Clear();
            layer.Children.Add(overlay);
            Modal = true;
            window.WindowBody.IsHitTestVisible = false;
            target = null;
            lastWindow = default;
            var content = new StackPanel { Spacing = 10 };
            var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
            bool touring = step == OnboardingStep.Tour;
            panel = new GlassPanel { CornerRadius = new(20), Padding = new Thickness(24),
                Width = touring ? 354 : 540, Child = new ScrollViewer { Content = content } };
            AutomationProperties.SetAutomationId(panel, "Guide.Card");
            string proceed = "下一步";
            switch (step)
            {
                case OnboardingStep.NotOffered:
                    content.Children.Add(new BrandMark { Width = 68, Height = 68, HorizontalAlignment = HorizontalAlignment.Left });
                    content.Children.Add(Label("欢迎来到新界面", 26, true));
                    content.Children.Add(Label("第一次来到 PCL Living Fork 的工作台？跟着引导花一两分钟，把一切准备好。", 14));
                    content.Children.Add(Label("认识启动器  ·  登录账号  ·  装好游戏  ·  熟悉界面", 13));
                    proceed = "开始引导";
                    break;
                case OnboardingStep.Introduction:
                    content.Children.Add(Label("PCL Living Fork", 25, true));
                    foreach (var feature in ModernGuide.Features)
                    {
                        content.Children.Add(Label(feature.Title, 16, true));
                        content.Children.Add(Label(feature.Text, 13));
                    }
                    if (progress.InterfaceTourOnly) proceed = "开始界面导览";
                    break;
                case OnboardingStep.SignIn:
                    content.Children.Add(Label("登录账号", 23, true));
                    content.Children.Add(Label("正版、离线或外置", 14));
                    actions.Children.Add(Command("Accounts", "选择账号", () => UsePage(Route.Accounts)));
                    break;
                case OnboardingStep.Install:
                    content.Children.Add(Label("装好游戏", 23, true));
                    content.Children.Add(Label("版本、模组加载器或整合包", 14));
                    if (!vm.IsPageHidden(Route.Install))
                        actions.Children.Add(Command("Install", "安装游戏", () => UsePage(Route.Install)));
                    if (!vm.IsPageHidden(Route.Modpack))
                        actions.Children.Add(Command("Pack", "整合包", () => UsePage(Route.Modpack)));
                    break;
                case OnboardingStep.Tour:
                    var stops = Stops;
                    index = Math.Max(0, Array.FindIndex(stops, s => s.SavedIndex == stop));
                    var item = stops[index];
                    stop = item.SavedIndex;
                    var to = Destination(stop);
                    vm.Go(vm.VisibleDestination(to.Page));
                    target = to.Target;
                    content.Children.Add(Label(LauncherText.Format("熟悉界面 · {0} / {1}", index + 1, stops.Length), 12));
                    content.Children.Add(Label(item.Title, 20, true));
                    content.Children.Add(Label(item.Text, 14));
                    var dots = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
                    for (int i = 0; i < stops.Length; i++)
                    {
                        var dot = new Border { Width = i == index ? 19 : 6, Height = 6, CornerRadius = new(3),
                            Opacity = i == index ? 1 : i < index ? .65 : .23 };
                        dot.Bind(Border.BackgroundProperty, new DynamicResourceExtension("Ink"));
                        dots.Children.Add(dot);
                    }
                    content.Children.Add(dots);
                    if (index > 0) actions.Children.Add(Command("Previous", "上一步", Previous));
                    if (index == stops.Length - 1) proceed = "完成";
                    break;
                case OnboardingStep.Farewell:
                    vm.Home();
                    content.Children.Add(Label(LauncherText.Format("欢迎，{0}！", vm.Player), 25, true));
                    content.Children.Add(Label("欢迎使用 PCL-LF！", 14));
                    proceed = "进入主页";
                    break;
                default: Leave(step == OnboardingStep.Completed); return;
            }
            Save(step, stop);
            if (step != OnboardingStep.Farewell) actions.Children.Insert(0, Command("Skip", "跳过", () => Leave(false)));
            next = Command("Next", proceed, Advance, true);
            actions.Children.Add(next);
            content.Children.Add(actions);
            overlay.Children.Add(shade);
            if (target != null) overlay.Children.Add(focus);
            overlay.Children.Add(panel);
            Layout();
            var entry = new Pose(panel);
            var motion = new Motion(panel, 0, .29, .95, t =>
            {
                entry.Apply(Motion.Unit(t), (1 - t) * 12, .985 + .015 * t);
                Layout();
            });
            motion.To(1, !vm.Data.Motion || vm.Data.VisualMode == 2);
            var button = next;
            Dispatcher.UIThread.Post(() =>
            {
                if (closed || !Modal || next != button || !button.IsAttachedToVisualTree()) return;
                Layout();
                button.Focus(NavigationMethod.Tab);
            }, DispatcherPriority.Loaded);
        }

        private void UsePage(Route page)
        {
            Modal = false;
            overlay.Children.Clear();
            layer.Children.Clear();
            panel = null;
            window.WindowBody.IsHitTestVisible = true;
            vm.Go(page);
            var resume = Command("Resume", "继续引导", () =>
            {
                if (vm.CancelDeviceLogin != null || vm.Working || vm.Running)
                {
                    vm.Notify("请等待当前任务结束。");
                    return;
                }
                Advance();
            }, true);
            resume.HorizontalAlignment = HorizontalAlignment.Right;
            resume.VerticalAlignment = VerticalAlignment.Top;
            resume.Margin = new Thickness(0, 54, 24, 0);
            layer.Children.Add(resume);
        }

        internal void Previous()
        {
            if (progress.Step == OnboardingStep.Tour && index > 0) Show(OnboardingStep.Tour, Stops[index - 1].SavedIndex);
        }

        internal void Advance()
        {
            switch (progress.Step)
            {
                case OnboardingStep.NotOffered: Show(OnboardingStep.Introduction); break;
                case OnboardingStep.Introduction: Show(progress.StepAfterIntroduction); break;
                case OnboardingStep.SignIn: Show(OnboardingStep.Install); break;
                case OnboardingStep.Install: Show(OnboardingStep.Tour); break;
                case OnboardingStep.Tour:
                    var items = Stops;
                    if (index + 1 < items.Length) Show(OnboardingStep.Tour, items[index + 1].SavedIndex);
                    else Show(OnboardingStep.Farewell);
                    break;
                case OnboardingStep.Farewell: Leave(true); break;
            }
        }

        private void Resize(object? sender, SizeChangedEventArgs e) => Layout();
        private void Layout()
        {
            if (closed || !Modal || panel == null || layer.Bounds.Width < 80 || layer.Bounds.Height < 100) return;
            var size = layer.Bounds.Size;
            var point = target?.TranslatePoint(default, layer);
            var box = target != null && point.HasValue ? new Rect(point.Value, target.Bounds.Size).Inflate(6)
                .Intersect(new Rect(size)) : default;
            panel.Width = Math.Max(1, Math.Min(size.Width - 40, target == null ? 540 : 354));
            panel.MaxHeight = Math.Max(80, size.Height - 112);
            panel.Measure(size);
            if (lastWindow == size && box == lastFocus && panel.DesiredSize == lastPanel) return;
            (lastWindow, lastFocus, lastPanel) = (size, box, panel.DesiredSize);
            var outline = new GeometryGroup { FillRule = FillRule.EvenOdd };
            outline.Children.Add(new RectangleGeometry(new Rect(size)));
            bool highlight = box.Width > 0 && box.Height > 0;
            if (highlight)
            {
                outline.Children.Add(new RectangleGeometry { Rect = box, RadiusX = 12, RadiusY = 12 });
                focus.Width = box.Width;
                focus.Height = box.Height;
                Canvas.SetLeft(focus, box.X);
                Canvas.SetTop(focus, box.Y);
            }
            focus.IsVisible = highlight;
            shade.Data = outline;
            double x = highlight ? box.Right + 26 : (size.Width - lastPanel.Width) / 2;
            double y = (highlight ? box.Center.Y : size.Height / 2) - lastPanel.Height / 2;
            Canvas.SetLeft(panel, Math.Clamp(x, 16, Math.Max(16, size.Width - lastPanel.Width - 16)));
            Canvas.SetTop(panel, Math.Clamp(y, 54, Math.Max(54, size.Height - lastPanel.Height - 16)));
        }

        internal void Leave(bool completed)
        {
            if (closed) return;
            Save(completed ? OnboardingStep.Completed : OnboardingStep.Skipped, 0);
            Dispose(null, EventArgs.Empty);
            vm.Home();
            window.LaunchButton.Focus();
        }

        private void Dispose(object? sender, EventArgs e)
        {
            closed = true;
            window.Closed -= Dispose;
            layer.SizeChanged -= Resize;
            layer.Children.Clear();
            layer.IsVisible = false;
            window.WindowBody.IsHitTestVisible = true;
            window.guide = null;
        }
    }
}

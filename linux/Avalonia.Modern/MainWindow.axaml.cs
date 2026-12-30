using Avalonia.Controls;
using Avalonia;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Media;
using Avalonia.LogicalTree;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using PCLLF.Desktop.Platform;

namespace PCLLF.Modern;

public sealed partial class MainWindow : Window
{
    private readonly Cursor diagonalLeft = new(StandardCursorType.TopLeftCorner);
    private readonly Cursor diagonalRight = new(StandardCursorType.TopRightCorner);
    private readonly Cursor horizontal = new(StandardCursorType.SizeWestEast);
    private readonly Cursor vertical = new(StandardCursorType.SizeNorthSouth);

    public MainWindow()
    {
        InitializeComponent();
        Title = "PCL Living Fork · " + DesktopTarget.Current.Label;
        AddHandler(PointerPressedEvent, Resize, RoutingStrategies.Tunnel);
        PointerMoved += (_, e) => Cursor = Edge(e.GetPosition(this)) switch
        {
            WindowEdge.NorthWest or WindowEdge.SouthEast => diagonalLeft,
            WindowEdge.NorthEast or WindowEdge.SouthWest => diagonalRight,
            WindowEdge.West or WindowEdge.East => horizontal,
            WindowEdge.North or WindowEdge.South => vertical,
            _ => null
        };
    }

    public void Bind(Workbench vm)
    {
        DataContext = vm;
        PrimaryIcon.Child = Host.InstanceIcon(vm.Selected, 64);
        ConfigureMotion(vm);
        vm.Confirm = (title, message) => WorkspaceHost.ConfirmAsync(this, title, message);
        vm.ConfirmDemo = () => WorkspaceHost.ConfirmDemoAsync(this);
        Window? output = null;
        vm.GameLogRequested += () =>
        {
            if (output != null) { output.Activate(); return; }
            var content = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
                VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Top, FontSize = 13 };
            Avalonia.Controls.ScrollViewer.SetVerticalScrollBarVisibility(content, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
            content.Bind(TextBox.TextProperty, new Avalonia.Data.ReflectionBinding(nameof(vm.Log)) { Mode = Avalonia.Data.BindingMode.OneWay });
            content.TextChanged += (_, _) =>
            {
                if (content.SelectionStart == content.SelectionEnd) content.CaretIndex = content.Text?.Length ?? 0;
            };
            output = new Window { Title = "启动日志 · PCL Living Fork", Width = 730, Height = 450,
                MinWidth = 360, MinHeight = 200, Content = content, DataContext = vm,
                WindowStartupLocation = WindowStartupLocation.CenterOwner };
            output.Closed += (_, _) => output = null;
            output.Show(this);
        };
        vm.LauncherSize = () => ((int)Bounds.Width, (int)Bounds.Height);
        vm.VisibilityRequested += (started, mode) =>
        {
            if (started && mode == 3) WindowState = WindowState.Minimized;
            else if (started) Hide();
            else if (mode == 1) Close();
            else { Show(); Activate(); }
        };
        LiveLog.TextChanged += (_, _) => {
            if (vm.LogVisible && LiveLog.SelectionStart == LiveLog.SelectionEnd)
                LiveLog.CaretIndex = LiveLog.Text?.Length ?? 0;
        };
        var held = new HashSet<Key>();
        Deactivated += (_, _) => held.Clear();
        Activated += (_, _) => {
            if (!vm.Scanning && !vm.Working && vm.Page is Route.Mods or Route.GameJava or Route.Instances)
                Host.Refresh();
        };
        AddHandler(KeyUpEvent, (_, e) => held.Remove(e.Key), RoutingStrategies.Tunnel, true);
        AddHandler(KeyDownEvent, async (_, e) =>
        {
            if (e.Key == Key.Left && e.KeyModifiers == KeyModifiers.Alt) { NavigateBack(vm, false); e.Handled = true; return; }
            if (!e.Handled && e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control && Host.FindVersion())
            {
                e.Handled = true;
                return;
            }
            if (e.Handled || e.Key is not (Key.Escape or Key.F5 or Key.F11 or Key.F12 or Key.Enter)) return;
            if (e.Source is Visual source && source.GetSelfAndVisualAncestors().OfType<ComboBox>().Any(c => c.IsDropDownOpen)) return;
            if (e.Key == Key.Enter && (!vm.IsHome || vm.Living || vm.LogVisible || vm.Running ||
                e.Source is TextBox || e.KeyModifiers != KeyModifiers.None)) return;
            e.Handled = true;
            if (!held.Add(e.Key)) return;
            switch (e.Key)
            {
                case Key.Escape when vm.IsHome && vm.Launching: await vm.StopAsync(); break;
                case Key.Escape: NavigateBack(vm, true); break;
                case Key.F5: Host.Refresh(); break;
                case Key.F11 when vm.Page == Route.Instances: Host.ToggleHidden(); break;
                case Key.F12:
                    vm.RevealHidden = !vm.RevealHidden;
                    vm.Notify(vm.RevealHidden ? "功能隐藏设置已暂时关闭！" : "功能隐藏设置已重新开启！");
                    if (vm.Page == Route.Instances) vm.Redraw();
                    break;
                case Key.Enter: await vm.StartAsync(); break;
            }
        }, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.PointerUpdateKind is not
                (PointerUpdateKind.XButton1Pressed or PointerUpdateKind.XButton2Pressed)) return;
            e.Handled = true;
            NavigateBack(vm, false);
        }, RoutingStrategies.Tunnel);
    }

    private void NavigateBack(Workbench vm, bool escape)
    {
        if (!vm.LogVisible && Host.ConsumeBack(escape)) return;
        bool account = ShellNavigation.IsAccount(vm.Page);
        vm.Back();
        if (account) AccountSwitch.Focus(NavigationMethod.Unspecified);
    }

    internal void SetAgentAvailable(bool enabled)
    {
        ModeSwitcher.IsVisible = enabled;
        if (!enabled) ((Workbench)DataContext!).Living = false;
    }
    private void ShowStart(object? sender, RoutedEventArgs e) => ((Workbench)DataContext!).Living = false;
    private void ShowLiving(object? sender, RoutedEventArgs e) => ((Workbench)DataContext!).Living = true;

    internal Grid WallpaperStage => Stage;
    private void ConfigureMotion(Workbench vm)
    {
        var shell = new Pose(WindowBody);
        var tools = new Pose(WindowTools);
        var appear = new Motion(this, 0, .45, .87, t =>
        {
            shell.Apply(Motion.Smooth(t / .78), 16 * (1 - t), .962 + .038 * t);
            tools.Apply(Motion.Smooth(t), -18 * (1 - t));
        });
        appear.To(0, true);
        Opened += (_, _) => appear.To(1, !vm.Data.Motion);
        bool closing = false, finished = false;
        Closing += (_, e) =>
        {
            if (finished || !vm.Data.Motion || vm.Working || vm.Running || !IsVisible || WindowState == WindowState.Minimized) return;
            e.Cancel = true;
            if (closing) return;
            closing = true;
            IsHitTestVisible = false;
            new Motion(this, 1, .28, .9, t =>
            {
                shell.Apply(t, 12 * (1 - t), .95 + .05 * t);
                tools.Apply(t, -8 * (1 - t));
                if (finished || t > .02) return;
                finished = true;
                Avalonia.Threading.Dispatcher.UIThread.Post(Close);
            }).To(0);
        };
        var plus = new RotateTransform();
        var chevron = new RotateTransform();
        PlusGlyph.RenderTransform = plus;
        RailChevron.RenderTransform = chevron;
        var labels = Rail.GetLogicalDescendants().OfType<TextBlock>().Where(t => t.Classes.Contains("railLabel"))
            .Select(t => new Pose(t)).ToList();
        var rail = new Motion(this, vm.Expanded ? 1 : 0, .4, .78, t =>
        {
            Rail.Width = Math.Clamp(64 + 104 * t, 60, 180);
            chevron.Angle = t * 180;
            for (int i = 0; i < labels.Count; i++)
            {
                double shown = Motion.Smooth((t - (vm.Expanded ? .045 * i : .48)) / .5);
                labels[i].Element.Opacity = shown;
                labels[i].Offset.X = -10 * (1 - shown);
            }
        });
        rail.To(vm.Expanded ? 1 : 0, true);
        var marker = new Motion(this, 0, .3, .82, y => ((TranslateTransform)RailIndicator.RenderTransform!).Y = y);
        var card = new Pose(HomeCard);
        var right = new Pose(HomeRight);
        var progress = new Pose(LaunchProgress);
        var tide = new Motion(this, 0, .35, .96, t =>
        {
            LaunchProgress.IsVisible = t > .001 || vm.Launching;
            LaunchProgress.IsHitTestVisible = vm.Launching;
            progress.Apply(t, 8 * (1 - t));
            LaunchSlot.Opacity = Motion.Unit(1 - t);
        });
        var home = new Motion(this, 1, .42, .8, t =>
        {
            HomeRight.IsVisible = t > .001 || vm.IsHome;
            HomeRight.IsHitTestVisible = HomeCard.IsHitTestVisible = vm.IsHome;
            right.Apply(Motion.Smooth((t - .32) / .68), 18 * (1 - t), .98 + .02 * t);
            HomeCard.IsVisible = t > .001 || vm.IsHome;
            card.Apply(Motion.Smooth((t - .28) / .72), 40 * (1 - t), .96 + .04 * t);
        });
        var mode = new Motion(this, 0, .34, .82, t => ((TranslateTransform)ModeMarker.RenderTransform!).X = t * 78);
        var conversation = new Pose(Conversation);
        ModeSwitcher.IsVisible = vm.Data.AgentEnabled;
        HomeRight.SizeChanged += (_, _) => ModeSwitcher.HorizontalAlignment = HomeRight.Bounds.Width < 316
            ? Avalonia.Layout.HorizontalAlignment.Left : Avalonia.Layout.HorizontalAlignment.Center;
        var chat = new Motion(this, 0, .38, .88, t =>
        {
            double visible = Motion.Unit((t - .22) / .78);
            Conversation.IsVisible = vm.Living || visible > .01;
            Conversation.IsHitTestVisible = vm.Living && t >= .5;
            conversation.Apply(visible, 0, 1 + .025 * (1 - t));
            if (visible > .01) Host.RefreshLivingBackdrop();
        });
        var dropdown = new Pose(OptionsFlyout);
        var primary = new Pose(PrimaryCard);
        double open = 0;
        void LayoutOptions()
        {
            double below = Math.Max(0, (LaunchSlot.Bounds.Height - PrimaryCard.Bounds.Height) * .5);
            double needed = Math.Max(0, OptionsFlyout.Bounds.Height + 16 - below);
            double scale = Math.Clamp(1 - Math.Max(0, needed - below) / Math.Max(1, PrimaryCard.Bounds.Height), .55, 1);
            primary.Apply(1, Math.Min(below, needed) * open, 1 - (1 - scale) * open);
        }
        LaunchSlot.SizeChanged += (_, _) => LayoutOptions();
        PrimaryCard.SizeChanged += (_, _) => LayoutOptions();
        OptionsFlyout.SizeChanged += (_, _) => LayoutOptions();
        var options = new Motion(this, 0, .37, .83, t =>
        {
            open = Motion.Unit(t);
            plus.Angle = open * 45;
            OptionsFlyout.IsVisible = open > .001 || vm.OptionsOpen && !vm.Running;
            OptionsFlyout.IsHitTestVisible = vm.OptionsOpen && !vm.Running;
            dropdown.Apply(open, -20 * (1 - open));
            LayoutOptions();
        });
        var toast = new Pose(ToastPanel);
        var notice = new Motion(this, 0, .35, .8, t =>
        {
            ToastPanel.IsVisible = t > .001 || vm.ToastVisible;
            toast.Apply(t, 18 * (1 - t), .96 + .04 * t);
        });
        var logs = new Pose(LogLayer);
        var log = new Motion(this, 0, .4, .86, t =>
        {
            LogLayer.IsVisible = t > .001 || vm.LogVisible;
            LogLayer.IsHitTestVisible = vm.LogVisible;
            logs.Apply(t, 22 * (1 - t), .97 + .03 * t);
        });
        vm.PropertyChanged += (_, e) =>
        {
            bool snap = !vm.Data.Motion;
            switch (e.PropertyName)
            {
                case nameof(vm.Expanded): rail.To(vm.Expanded ? 1 : 0, snap); break;
                case nameof(vm.Selected): PrimaryIcon.Child = Host.InstanceIcon(vm.Selected, 64); break;
                case nameof(vm.RailOffset): marker.To(vm.RailOffset, snap); break;
                case nameof(vm.IsHome): home.To(vm.IsHome ? 1 : 0, snap); break;
                case nameof(vm.Living):
                    if (vm.Living)
                    {
                        Conversation.IsVisible = true;
                        Conversation.Content ??= Host.CreateLivingPanel();
                    }
                    Host.PresentLiving(vm.Living);
                    mode.To(vm.Living ? 1 : 0, snap);
                    chat.To(vm.Living ? 1 : 0, snap);
                    break;
                case nameof(vm.Launching): tide.To(vm.Launching ? 1 : 0, snap); break;
                case nameof(vm.Running):
                case nameof(vm.OptionsOpen): options.To(vm.OptionsOpen && !vm.Running ? 1 : 0, snap); break;
                case nameof(vm.ToastVisible): notice.To(vm.ToastVisible ? 1 : 0, snap); break;
                case nameof(vm.LogVisible): log.To(vm.LogVisible ? 1 : 0, snap); break;
            }
        };
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        diagonalLeft.Dispose();
        diagonalRight.Dispose();
        horizontal.Dispose();
        vertical.Dispose();
    }

    private void Drag(object? sender, PointerPressedEventArgs e)
    {
        if (e.Handled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.ClickCount == 2)
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        else BeginMoveDrag(e);
    }

    private void Minimize(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void ExitWindow(object? sender, RoutedEventArgs e) => Close();

    private WindowEdge? Edge(Point p)
    {
        if (WindowState != WindowState.Normal) return null;
        bool left = p.X < 5, right = p.X > Bounds.Width - 5;
        if (p.Y < 5) return left ? WindowEdge.NorthWest : right ? WindowEdge.NorthEast : WindowEdge.North;
        if (p.Y > Bounds.Height - 5) return left ? WindowEdge.SouthWest : right ? WindowEdge.SouthEast : WindowEdge.South;
        return left ? WindowEdge.West : right ? WindowEdge.East : null;
    }

    private void Resize(object? sender, PointerPressedEventArgs e)
    {
        if (Edge(e.GetPosition(this)) is not { } side || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        e.Handled = true;
        BeginResizeDrag(side, e);
    }
}

internal sealed class Desktop(Window window) : IDesktopService
{
    public async Task<string?> PickFolderAsync()
    {
        var folders = await window.StorageProvider.OpenFolderPickerAsync(new() { Title = "选择 .minecraft 目录" });
        return folders.FirstOrDefault()?.TryGetLocalPath();
    }

    public async Task<string?> PickExecutableAsync()
    {
        var files = await window.StorageProvider.OpenFilePickerAsync(new() { Title = "选择 Java 的 bin/" + DesktopTarget.Current.JavaFile });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    public void OpenFolder(string path) => DesktopPaths.OpenFolder(path);
}

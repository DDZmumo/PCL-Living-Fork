using Avalonia.Controls;
using Avalonia;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Media;
using Avalonia.LogicalTree;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using PCLLF.Desktop.Platform;

namespace PCLLF.Modern;

public sealed partial class MainWindow : Window
{
    private readonly Cursor diagonalLeft = new(StandardCursorType.TopLeftCorner);
    private readonly Cursor diagonalRight = new(StandardCursorType.TopRightCorner);
    private readonly Cursor horizontal = new(StandardCursorType.SizeWestEast);
    private readonly Cursor vertical = new(StandardCursorType.SizeNorthSouth);

    internal DesktopServices Services { get; }

    public MainWindow() : this(new DesktopServices()) { }

    internal MainWindow(DesktopServices services)
    {
        Services = services;
        InitializeComponent();
        if (App.CommandModifier != KeyModifiers.Control)
            foreach (var binding in KeyBindings)
                if (binding.Gesture is { KeyModifiers: KeyModifiers.Control } gesture)
                    binding.Gesture = new KeyGesture(gesture.Key, App.CommandModifier);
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
        if (vm.Services.Bundle is { } bundle)
        {
            void SetTitle() => Title = $"{bundle.Name} · {(bundle.Enabled ? "整合包模式" : "随包启动器")} · PCL Living Fork";
            SetTitle();
            ObservePage(vm, SetTitle);
        }
        Wallpaper.Attach(this, vm);
        DataContext = vm;
        Host.Pages.Home.BindCustomHome(HomeContent, vm);
        Host.Pages.Media.AttachFloatingTools(FloatingTools, vm);
        Host.Pages.Media.AttachMedia(this, vm);
        PrimaryIcon.Child = Host.Pages.Instances.InstanceIcon(vm.Selected, 64);
        void MotionPolicy() => Classes.Set("reducedMotion", !vm.Data.Motion || vm.Data.VisualMode == 2);
        MotionPolicy();
        ObservePage(vm, MotionPolicy);
        ConfigureMotion(vm);
        ConfigureWindowSize(vm);
        ConfigureDesktopGlass();
        ObserveBackground(vm);
        vm.Confirm = (title, message) => WorkspacePage.ConfirmAsync(this, title, message);
        vm.ConfirmDemo = () => WorkspacePage.ConfirmDemoAsync(this);
        vm.ReviewLaunchMods = ReviewLaunchMods;
        vm.ReviewManagedLaunch = ReviewManagedLaunch;
        BindGameLog(vm);
        if (Services.Notifications is { } notifications)
        {
            void Finished(bool attention)
            {
                if (IsVisible && WindowState != WindowState.Minimized) return;
                _ = notifications.TryShowAsync(attention ? DesktopNotice.Attention : DesktopNotice.Completed,
                    vm.Data.Language == PCLCS.LauncherText.English, vm.Lifetime.Token);
            }
            vm.BackgroundJobsFinished += Finished;
            detachModel += () => vm.BackgroundJobsFinished -= Finished;
        }
        vm.LauncherSize = () =>
        {
            var pixels = PixelSize.FromSize(new Size(Math.Max(MinWidth, ClientSize.Width - NormalRailAllowance),
                ClientSize.Height), RenderScaling);
            return (pixels.Width, pixels.Height);
        };
        vm.VisibilityRequested += ApplyGameVisibility;
        detachModel += () => vm.VisibilityRequested -= ApplyGameVisibility;
        var held = new HashSet<Key>();
        Deactivated += (_, _) => held.Clear();
        Activated += (_, _) => {
            if (!DialogLayer.IsVisible && !vm.Scanning && !vm.Working && vm.Page is Route.Mods or Route.GameJava or Route.Instances)
                Host.Refresh();
        };
        AddHandler(KeyUpEvent, (_, e) => held.Remove(e.Key), RoutingStrategies.Tunnel, true);
        AddHandler(KeyDownEvent, async (_, e) =>
        {
            // The list can live in a separate popup root, outside the ComboBox's
            // visual ancestors. Its first Escape belongs to the dropdown.
            if (e.Source is Visual source && (source.GetSelfAndVisualAncestors().Any(v =>
                v is ComboBoxItem or ComboBox { IsDropDownOpen: true }) ||
                source is Control item && item.GetSelfAndLogicalAncestors().OfType<ComboBox>().Any(c => c.IsDropDownOpen))) return;
            if (DialogLayer.IsVisible)
            {
                if (e.Key == Key.Escape) { e.Handled = true; dismissDialog?.Invoke(); }
                else if (e.Key == Key.Enter && held.Contains(Key.Enter)) e.Handled = true;
                else if (e.KeyModifiers.HasFlag(App.CommandModifier) && e.Key is >= Key.D1 and <= Key.D7)
                    e.Handled = true;
                return;
            }
            if (HandleGuideKey(e)) return;
            if (e.Key == Key.Left && e.KeyModifiers == KeyModifiers.Alt) { NavigateBack(vm, false); e.Handled = true; return; }
            if (!e.Handled && Host.Pages.Worlds.InWorldPreview && e.Key == Key.Back && e.KeyModifiers == KeyModifiers.None &&
                e.Source is not TextBox && Host.Pages.Worlds.BackFromWorldPreview()) { e.Handled = true; return; }
            if (!e.Handled && e.Key == Key.F && e.KeyModifiers == App.CommandModifier && Host.FindVersion())
            {
                e.Handled = true;
                return;
            }
            if (e.Handled || e.Key is not (Key.Escape or Key.F5 or Key.F11 or Key.F12 or Key.Enter)) return;
            if (e.Key == Key.Enter && (!vm.IsHome || vm.Living || vm.Running ||
                e.Source is TextBox or Button or ComboBox || e.KeyModifiers != KeyModifiers.None)) return;
            e.Handled = true;
            if (!held.Add(e.Key)) return;
            switch (e.Key)
            {
                case Key.Escape when vm.IsHome && vm.Launching: await vm.StopAsync(); break;
                case Key.Escape when vm.IsHome && vm.OptionsOpen: vm.OptionsOpen = false; break;
                case Key.Escape: NavigateBack(vm, true); break;
                case Key.F5:
                    if (vm.IsHome && !vm.Living) Host.Pages.Home.RefreshCustomHome();
                    Host.Refresh();
                    break;
                case Key.F11 when vm.Page == Route.Instances: Host.ToggleHidden(); break;
                case Key.F12: vm.ToggleHiddenFeatures(); break;
                case Key.Enter: await vm.StartAsync(); break;
            }
        }, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.PointerUpdateKind is not
                (PointerUpdateKind.XButton1Pressed or PointerUpdateKind.XButton2Pressed)) return;
            e.Handled = true;
            if (DialogLayer.IsVisible) dismissDialog?.Invoke();
            else NavigateBack(vm, false);
        }, RoutingStrategies.Tunnel);
    }

    private void NavigateBack(Workbench vm, bool escape)
    {
        if (Host.ConsumeBack(escape)) return;
        bool account = ShellNavigation.IsAccount(vm.Page);
        vm.Back();
        if (account && IsActive) AccountSwitch.Focus(NavigationMethod.Unspecified);
    }

    internal void SetAgentAvailable(bool enabled)
    {
        var vm = (Workbench)DataContext!;
        ModeSwitcher.IsVisible = enabled && !vm.IsPageHidden(Route.Agent);
        if (!ModeSwitcher.IsVisible) vm.Living = false;
    }
    private void ShowStart(object? sender, RoutedEventArgs e) => ((Workbench)DataContext!).Living = false;
    private void ShowLiving(object? sender, RoutedEventArgs e) => ((Workbench)DataContext!).Living = true;

    internal Grid WallpaperStage => Stage;

    internal void ApplyGameVisibility(bool started, int mode)
    {
        if (started) restoreRequest++;
        if (started && mode == 0) Close();
        else if (started && mode == 3) WindowState = WindowState.Minimized;
        else if (started) Hide();
        else if (mode == 1) Close();
        else RestoreWindow();
    }

    private int restoreRequest;
    private Motion? windowTransition;
    private bool closing, finishing;
    private int closeAttempt;

    internal string? WorkbenchSwitchBlockReason
    {
        get
        {
            if (closing || finishing || restarting || Starting || DataContext is not Workbench vm)
                return "请等待启动器完成当前操作，再切换工作台。";
            if (!vm.SupportsWorkbenchPreview) return "当前整合包已锁定界面样式。";
            if (dismissDialog != null || guide is { Modal: true } || OwnedWindows.Any(window => window.IsVisible))
                return "请先完成当前对话，再切换工作台。";
            if (Host.Pages.Worlds.InWorldPreview) return "请先退出世界或投影预览，再切换工作台。";
            if (Host.Pages.Worlds.ReleasingWorldPreview) return "正在释放预览资源，请稍后再切换工作台。";
            if (!IsHitTestVisible || Host.Pages.Living.Busy || !vm.ReadyForRestart)
                return "请先结束游戏、任务、登录、对话或联机，再切换工作台。";
            return null;
        }
    }

    internal bool CanLeaveWorkbench => WorkbenchSwitchBlockReason == null;

    internal bool TryParkWorkbench()
    {
        // A dialog or a background operation can start while the companion loads.
        if (!CanLeaveWorkbench) return false;
        Host.Pages.Media.PausePreviewAudio();
        restoreRequest++;
        Hide();
        return true;
    }

    internal void RestoreWindow()
    {
        if (!IsVisible) Show();
        int request = ++restoreRequest;
        RestoreForActivation(this, () => request == restoreRequest && !closing);
    }

    internal static void RestoreForActivation(Window target, Func<bool> stillRequested)
    {
        if (target.WindowState == WindowState.Minimized)
        {
            target.WindowState = WindowState.Normal;
            // Native minimization can finish after the property has returned to Normal.
            DispatcherTimer.RunOnce(() =>
            {
                if (!stillRequested() || !target.IsVisible) return;
                if (target.WindowState == WindowState.Minimized) target.WindowState = WindowState.Normal;
                RestoreNativeWindow?.Invoke(target);
            }, TimeSpan.FromMilliseconds(250));
        }
        RestoreNativeWindow?.Invoke(target);
        target.Activate();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (dismissDialog != null && e.CloseReason is not (WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown))
        {
            e.Cancel = true;
            dismissDialog();
            return;
        }
        if (!e.IsProgrammatic && e.CloseReason == WindowCloseReason.WindowClosing && HideToDock())
        {
            e.Cancel = true;
            return;
        }
        // App can veto either close, including when a job starts during the exit animation.
        base.OnClosing(e);
        if (e.Cancel)
        {
            ++closeAttempt;
            closing = finishing = false;
            IsHitTestVisible = true;
            windowTransition?.To(1, true);
            if (!IsVisible || WindowState == WindowState.Minimized) RestoreWindow();
            return;
        }
        if (finishing || e.CloseReason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown ||
            !IsVisible || WindowState == WindowState.Minimized || windowTransition == null ||
            DataContext is not Workbench { Data.Motion: true, Data.SkipWindowAnimations: false }) return;
        e.Cancel = true;
        if (closing) return;
        closing = true;
        IsHitTestVisible = false;
        int attempt = ++closeAttempt;
        windowTransition.To(0);
        // Compositors may stop requesting frames for occluded windows.
        DispatcherTimer.RunOnce(() => FinishClose(attempt), TimeSpan.FromMilliseconds(550));
    }

    private void FinishClose(int attempt)
    {
        if (!closing || finishing || closeAttempt != attempt) return;
        finishing = true;
        Close();
    }

    private void ConfigureMotion(Workbench vm)
    {
        var shell = new Pose(WindowBody);
        var tools = new Pose(WindowTools);
        windowTransition = new Motion(this, 0, .4, .87, t =>
        {
            shell.Apply(Motion.Smooth(t / .78), 16 * (1 - t), .962 + .038 * t);
            tools.Apply(Motion.Smooth(t), -18 * (1 - t));
            GlassTransformChanged?.Invoke();
            if (closing && t <= .02)
            {
                int attempt = closeAttempt;
                Dispatcher.Post(() => FinishClose(attempt));
            }
        });
        windowTransition.To(0, true);
        ConfigureDisplays();
        Opened += (_, _) =>
        {
            if (closing) return;
            FitWorkingArea();
            windowTransition.To(1, !vm.Data.Motion || vm.Data.SkipWindowAnimations);
        };
        ConfigureAccountCard(vm);
        ConfigureWorldCard(vm);
        var plus = new RotateTransform();
        var chevron = new RotateTransform();
        PlusGlyph.RenderTransform = plus;
        RailChevron.RenderTransform = chevron;
        var labels = Rail.GetLogicalDescendants().OfType<TextBlock>().Where(t => t.Classes.Contains("railLabel"))
            .Select(t => new Pose(t)).ToList();
        var rail = new Motion(this, vm.Expanded ? 1 : 0, .4, .78, t =>
        {
            SetRailWidth(t);
            if (!vm.Expanded && t == 0) ReleaseRail();
            ApplyAccountCard(t, vm.Expanded);
            chevron.Angle = t * 180;
            for (int i = 0; i < labels.Count; i++)
            {
                double reveal = vm.Expanded ? (t - .14 - .045 * i) / .5 : (t - .5) / .4;
                double shown = 1 - Math.Pow(1 - Motion.Unit(reveal), 3);
                labels[i].Element.Opacity = shown;
                labels[i].Element.IsVisible = shown > .001;
                labels[i].Offset.X = 14 * (1 - shown);
            }
        });
        rail.To(vm.Expanded ? 1 : 0, true);
        ConfigureRailPlacement(vm, rail);
        ConfigureNavigation(vm);
        var card = new Pose(HomeCard);
        var right = new Pose(HomeRight);
        var progress = new Pose(LaunchProgress);
        var identity = new TranslateTransform();
        HomeIdentity.RenderTransform = identity;
        void PositionIdentity() => identity.X = Math.Max(0, (HomeCard.Bounds.Width - HomeIdentity.Bounds.Width) / 2 - 15) * HomeIdentityPlate.Opacity;
        HomeIdentity.SizeChanged += (_, _) => PositionIdentity();
        HomeCard.SizeChanged += (_, _) => PositionIdentity();
        var tide = new Motion(this, 0, .35, .96, t =>
        {
            LaunchProgress.IsVisible = t > .001 || vm.Launching;
            LaunchProgress.IsEnabled = LaunchProgress.IsHitTestVisible = vm.Launching;
            progress.Apply(t, 8 * (1 - t));
            HomeIdentityPlate.Opacity = Motion.Unit(t);
            HomeEyebrow.Height = 17 * Motion.Unit(t);
            HomeEyebrow.Opacity = Motion.Smooth((t - .4) / .6);
            identity.Y = 2 * t;
            PositionIdentity();
            LaunchSlot.Opacity = Motion.Unit(1 - t);
            LaunchSlot.IsVisible = !vm.Launching || t < .999;
        });
        var available = new Motion(this, 1, .32, 1, t =>
        {
            OptionsButton.IsVisible = !vm.Running || t > .001;
            OptionsButton.IsEnabled = !vm.Running;
            OptionsButton.Opacity = Motion.Unit(t);
        });
        var home = new Motion(this, 1, .42, .8, t =>
        {
            HomeRight.IsVisible = t > .001 || vm.IsHome;
            HomeRight.IsEnabled = HomeRight.IsHitTestVisible = HomeCard.IsEnabled = HomeCard.IsHitTestVisible = vm.IsHome;
            right.Apply(Motion.Smooth((t - .32) / .68), 18 * (1 - t), .98 + .02 * t);
            HomeCard.IsVisible = t > .001 || vm.IsHome;
            card.Apply(Motion.Smooth((t - .28) / .72), 40 * (1 - t), .96 + .04 * t);
        });
        var mode = new Motion(this, 0, .34, .82, t => ((TranslateTransform)ModeMarker.RenderTransform!).X = t * 78);
        var conversation = new Pose(Conversation);
        var homeContents = new Pose(HomeContent);
        HomeRight.SizeChanged += (_, _) => ModeSwitcher.HorizontalAlignment = HomeRight.Bounds.Width < 316
            ? Avalonia.Layout.HorizontalAlignment.Left : Avalonia.Layout.HorizontalAlignment.Center;
        var chat = new Motion(this, 0, .38, .88, t =>
        {
            double visible = Motion.Unit((t - .22) / .78);
            Conversation.IsVisible = vm.Living || visible > .01;
            Conversation.IsHitTestVisible = vm.Living && t >= .5;
            conversation.Apply(visible, 0, 1 + .025 * (1 - t));
            HomeContent.IsVisible = !vm.Living || t < .8;
            HomeContent.IsEnabled = HomeContent.IsHitTestVisible = !vm.Living;
            homeContents.Apply(1 - Motion.Smooth(t / .8), -10 * t, 1 - .025 * t);
            if (visible > .01) Host.Pages.Living.RefreshLivingBackdrop();
        });
        var dropdown = new Pose(OptionsFlyout);
        var primary = new Pose(PrimaryCard);
        double open = 0;
        void LayoutOptions()
        {
            double below = Math.Max(0, (LaunchSlot.Bounds.Height - PrimaryCard.Bounds.Height) * .5);
            double needed = Math.Max(0, OptionsFlyout.Bounds.Height + 16 - below);
            double scale = Math.Clamp(1 - Math.Max(0, needed - below) / Math.Max(1, PrimaryCard.Bounds.Height), 0, 1);
            primary.Apply(1, Math.Min(below, needed) * open, 1 - (1 - scale) * open);
        }
        LaunchSlot.SizeChanged += (_, _) =>
        {
            bool compact = LaunchSlot.Bounds.Height < 330;
            LaunchOptionsHeading.IsVisible = !compact;
            OptionsFlyout.Padding = compact ? new Thickness(14, 4) : new Thickness(14, 10);
            LayoutOptions();
        };
        PrimaryCard.SizeChanged += (_, _) => LayoutOptions();
        OptionsFlyout.SizeChanged += (_, _) => LayoutOptions();
        var options = new Motion(this, 0, .37, .83, t =>
        {
            open = Motion.Unit(t);
            plus.Angle = open * 45;
            OptionsFlyout.IsVisible = open > .001 || vm.OptionsOpen && !vm.Running;
            OptionsFlyout.IsEnabled = OptionsFlyout.IsHitTestVisible = vm.OptionsOpen && !vm.Running;
            dropdown.Apply(open, -20 * (1 - open));
            LayoutOptions();
        });
        var notices = new GlassToastHost(ToastPanel, Stage, vm);
        Closed += (_, _) => notices.Dispose();
        var lastInstance = vm.Selected;
        ObserveProperties(vm, (_, e) =>
        {
            bool snap = !vm.Data.Motion;
            switch (e.PropertyName)
            {
                case nameof(vm.Selected):
                    if (!ReferenceEquals(lastInstance, vm.Selected)) Host.Pages.Living.StopLiving();
                    lastInstance = vm.Selected;
                    PrimaryIcon.Child = Host.Pages.Instances.InstanceIcon(vm.Selected, 64);
                    break;
                case nameof(vm.IsHome):
                    home.To(vm.IsHome ? 1 : 0, snap);
                    if (vm.Launching) Water.Refresh();
                    break;
                case nameof(vm.Living):
                    if (vm.Living)
                    {
                        Conversation.IsVisible = true;
                        Conversation.Content ??= Host.Pages.Living.CreateLivingPanel();
                    }
                    Host.Pages.Living.PresentLiving(vm.Living);
                    mode.To(vm.Living ? 1 : 0, snap);
                    chat.To(vm.Living ? 1 : 0, snap);
                    break;
                case nameof(vm.Launching):
                    tide.To(vm.Launching ? 1 : 0, snap || !IsVisible);
                    Water.Refresh();
                    break;
                case nameof(vm.Running):
                    available.To(vm.Running ? 0 : 1, snap || !IsVisible);
                    goto case nameof(vm.OptionsOpen);
                case nameof(vm.OptionsOpen): options.To(vm.OptionsOpen && !vm.Running ? 1 : 0, snap); break;
                case nameof(vm.ToastVisible) when !vm.ToastVisible: notices.Clear(); break;
            }
        });
        // Hide() while launching can interrupt any of the current frame callbacks.
        Opened += (_, _) =>
        {
            mode.To(vm.Living ? 1 : 0, true);
            chat.To(vm.Living ? 1 : 0, true);
            tide.To(vm.Launching ? 1 : 0, true);
            available.To(vm.Running ? 0 : 1, true);
            options.To(vm.OptionsOpen && !vm.Running ? 1 : 0, true);
            home.To(vm.IsHome ? 1 : 0, true);
            Water.Refresh();
        };
    }

    protected override void OnClosed(EventArgs e)
    {
        dismissDialog?.Invoke();
        closing = false;
        ++closeAttempt;
        detachModel?.Invoke();
        detachModel = null;
        Host.ReleasePage();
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
        else
        {
            changingBounds = true;
            try { BeginMoveDrag(e); }
            finally { changingBounds = false; QueueWorkAreaCheck(); }
        }
    }

    private void Minimize(object? sender, RoutedEventArgs e)
    {
        restoreRequest++;
        WindowState = WindowState.Minimized;
    }
    private void ExitWindow(object? sender, RoutedEventArgs e)
    {
        if (!HideToDock()) Close();
    }

    private WindowEdge? Edge(Point p) => ResizeEdge(this, p);

    private void Resize(object? sender, PointerPressedEventArgs e)
    {
        if (Edge(e.GetPosition(this)) is not { } side || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        e.Handled = true;
        changingBounds = true;
        try { BeginResizeDrag(side, e); }
        finally { changingBounds = false; QueueWorkAreaCheck(); }
    }
}

internal sealed class Desktop(Window window, DesktopFiles files) : IDesktopService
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

    public void OpenFolder(string path) => files.OpenFolder(path);
}

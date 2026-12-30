// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using PCLCS;
using PCLCS.Applications;
using PCLCS.Startup;
using PCLLF.Wpf.Shared;
using Page = PCL.FormMain.PageType;
using Section = PCL.FormMain.PageSubType;
using Screen = System.Windows.Forms.Screen;

namespace PCL;

public partial class FormMain : IShellFocusTarget {
    internal bool NavigationReleased { get; set; }

    // The two frontends have distinct XAML names and separate page name scopes.
    // Only the stable navigation ID or a control name travels with the snapshot.
    internal string? CaptureFocusName(FrameworkElement? focus) {
        if (focus == null || Window.GetWindow(focus) != this) return null;
        foreach (var (key, button) in ShellNavigationButtons())
            if (focus == button) return key;
        return string.IsNullOrEmpty(focus.Name) ? null : focus.Name;
    }

    UIElement? IShellFocusTarget.FindFocusTarget(string name) {
        foreach (var (key, button) in ShellNavigationButtons())
            if (name == key) return button;
        return ShellPage?.FindName(name) as UIElement;
    }
}

/// <summary>Compiled into each shell. Only the value snapshot crosses a window boundary.</summary>
internal static partial class ShellNavigation {
    internal static ShellSnapshot Capture(FormMain window) {
        window.Dispatcher.VerifyAccess();
        var bounds = window.ShellSwitchBounds;
        var handle = new WindowInteropHelper(window).Handle;
        var page = window.PageCurrent.Page;
        var section = window.PageCurrentSub;
        var route = ShellRoutes.Describe((LegacyMainPage)page, (int)section);
        var scroll = route.HasValue ? window.ShellPageScroll : null;
        var focus = Keyboard.FocusedElement as FrameworkElement;
        if (focus == null || Window.GetWindow(focus) != window)
            focus = FocusManager.GetFocusedElement(window) as FrameworkElement;
        return new ShellSnapshot {
            Kind = Kind,
            RouteId = route?.RouteId ?? "home",
            SubPage = route?.SubPage,
            InstancePath = ModMinecraft.McInstanceSelected?.PathVersion,
            SettingsInstancePath = window.ShellEditorPath,
            ScrollAnchor = scroll is { IsLoaded: true, ScrollableHeight: > 0 }
                ? Math.Clamp(scroll.VerticalOffset / scroll.ScrollableHeight, 0, 1) : null,
            Left = bounds.Left, Top = bounds.Top, Width = bounds.Width, Height = bounds.Height,
            Maximized = window.WindowState == WindowState.Maximized,
            MonitorId = handle != 0 ? Screen.FromHandle(handle).DeviceName : null,
            // Copy only the focused element's name. Never read text, tags or a binding source.
            FocusName = route.HasValue ? window.CaptureFocusName(focus) : null
        };
    }

    internal static bool IsPageMounted(FormMain window) => window.IsLoaded &&
        window.ShellPage is { IsLoaded: true } page && Window.GetWindow(page) == window;

    internal static void Restore(FormMain window, ShellSnapshot snapshot) {
        window.Dispatcher.VerifyAccess();
        if (!window.IsLoaded || PresentationSource.FromVisual(window) == null)
            throw new InvalidOperationException("恢复界面前必须先挂载目标窗口。");

        // The session has already supplied the latest launch selection. Reassigning the saved
        // path here would overwrite newer choices and replay login and persistence side effects.
        var destination = ShellRoutes.Resolve(snapshot, Kind);
        var page = (Page)(destination?.Page ?? LegacyMainPage.Launch);
        var section = (Section)(destination?.SubPage ?? 0);
        if (!Available(page, section) || page == Page.InstanceSetup && !RestoreEditor(snapshot.SettingsInstancePath)) {
            page = Page.Launch;
            section = Section.Default;
            destination = null;
        }

        window.RestoreShellPage(page, section);
        // A replacement may initially display a preloaded appearance page. It is never a
        // back-stack entry for an incoming task manager, version list or editor.
        if (window.PageStack.Count > 0) {
            window.PageStack.Clear();
            window.PageStack.Add(Page.Launch);
        }
        if (destination.HasValue && window.PageCurrent.Page == page && window.PageCurrentSub == section &&
            snapshot.ScrollAnchor is >= 0 and <= 1 && window.ShellPageScroll is { } scroll)
            RestoreScroll(window, scroll, snapshot.ScrollAnchor.Value);
    }

    // Called after the native window has closed, including failed handoffs. The launch selection,
    // running jobs and loaders belong to the session. Only release the views and their observers.
    internal static void Release(FormMain window) {
        window.Dispatcher.VerifyAccess();
        if (window.NavigationReleased) return;
        window.NavigationReleased = true;
        window.PageStack.Clear();
        if (ModMain.FrmMain is { } active && !ReferenceEquals(active, window)) return;

        Drop(ref ModMain.FrmDownloadInstall);
        Drop(ref ModMain.FrmSetupSystem);
        Drop(ref ModMain.FrmSetupPersonal);
        Drop(ref ModMain.FrmOtherTest);
        Drop(ref ModMain.FrmInstanceOverall);
        Drop(ref ModMain.FrmInstanceMod);
        Drop(ref ModMain.FrmInstanceModDisabled);
        Drop(ref ModMain.FrmInstanceExport);
        Drop(ref ModMain.FrmDownloadModify);
        ModModpackMode.ReleaseSettingsPage();
        ReleaseLocalPages();
    }

    private static void Drop<T>(ref T? slot) where T : FrameworkElement {
        var page = slot;
        slot = null;
        if (page == null) return;
        try { ReleaseBindings(page); }
        catch (Exception error) { MeloongCore.Logger.Warn(error, "解除页面加载器订阅失败"); }
    }

    static partial void ReleaseBindings(FrameworkElement page);
    static partial void ReleaseLocalPages();

    private static bool RestoreEditor(string? path) {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var instance = LauncherApplicationServices.ResolveSettingsInstance(path);
        if (instance == null || ModMinecraft.McInstanceLock.BlocksNavigation(instance)) return false;
        SetEditor(instance);
        return true;
    }

    private static bool Available(Page page, Section section) {
        if (ModModpackMode.BlocksRoute(page, (int)section)) return false;
        return page switch {
            Page.Download => !Hidden("UiHiddenPageDownload"),
            Page.Favorites => !Hidden("UiHiddenPageFavorites"),
            Page.Link => !Hidden("UiHiddenPageLink"),
            Page.Setup => ModModpackMode.Enabled && section == Section.SetupSystem ||
                !Hidden("UiHiddenPageSetup") && !LauncherVisibility.Hidden(LauncherVisibility.Setup, (int)section, Hidden),
            Page.Other => !Hidden("UiHiddenPageOther") && !LauncherVisibility.Hidden(LauncherVisibility.More, (int)section, Hidden),
            Page.InstanceSelect => !Hidden("UiHiddenFunctionSelect"),
            Page.InstanceSetup => !Hidden("UiHiddenFunctionSelect") &&
                (section != Section.InstanceModify || !Hidden("UiHiddenFunctionInstanceModify")),
            _ => true
        };
    }

    // Page entry can reset the scroll position and loaders can populate their rows later.
    // Wait for a real range, then apply once. Stop if the user navigates or interacts first.
    private static void RestoreScroll(FormMain window, ScrollViewer scroll, double position) {
        bool pending = true;
        void Detach(object? sender, EventArgs args) {
            pending = false;
            scroll.Unloaded -= Detach;
            scroll.Loaded -= OnLoaded;
            scroll.IsVisibleChanged -= OnVisible;
            scroll.ScrollChanged -= OnChanged;
            window.Closed -= Detach;
            window.PreviewMouseDown -= Detach;
            window.PreviewMouseWheel -= Detach;
            window.PreviewKeyDown -= Detach;
        }
        void Apply() {
            if (!pending || !scroll.IsLoaded || !scroll.IsVisible || scroll.ScrollableHeight <= 0) return;
            Detach(null, EventArgs.Empty);
            if (IsPageMounted(window) && window.ShellPageScroll == scroll)
                scroll.ScrollToVerticalOffset(position * scroll.ScrollableHeight);
        }
        void OnLoaded(object sender, RoutedEventArgs args) => Apply();
        void OnVisible(object sender, DependencyPropertyChangedEventArgs args) => Apply();
        void OnChanged(object sender, ScrollChangedEventArgs args) {
            if (args.OriginalSource == scroll) Apply();
        }
        scroll.Unloaded += Detach;
        window.Closed += Detach;
        window.PreviewMouseDown += Detach;
        window.PreviewMouseWheel += Detach;
        window.PreviewKeyDown += Detach;
        window.Dispatcher.InvokeAsync(() => {
            if (!pending) return;
            scroll.Loaded += OnLoaded;
            scroll.IsVisibleChanged += OnVisible;
            scroll.ScrollChanged += OnChanged;
            Apply();
        }, DispatcherPriority.ContextIdle);
    }
}

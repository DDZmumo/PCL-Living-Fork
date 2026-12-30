// SPDX-License-Identifier: MPL-2.0
extern alias classic;
extern alias classicPresentation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PCL;
using PCLCS.Applications;
using PCLLF.Wpf.Shared;
using ClassicNavigation = classic::PCL.ShellNavigation;
using ClassicMain = classic::PCL.ModMain;
using ClassicLoader = classic::PCL.ModLoader;

namespace PCLLF.Native.Facade.Tests;

/// <summary>Exercise the genuine navigators, layouts and scroll controls in the isolated facade child.</summary>
internal static class ShellNavigationChecks {
    internal static void Run(FixtureEnvironment environment) {
        CheckWorkAreas();
        ShellSnapshot? modern = null;
        FormMain? oldWorkbench = null;
        GlassWindowIntegrationChecks.Run(environment, instanceCheck: (window, view, _, preview) => {
            oldWorkbench = window;
            view.SetLeftExpansionAllowance(GlassShellIntegration.LeftOverhangAllowance);
            preview((int)FormMain.PageType.Setup);
            ShellNavigation.Restore(window, new ShellSnapshot {
                Kind = ShellKind.Classic, RouteId = "settings", SubPage = "appearance", ScrollAnchor = .375
            });
            VisualAssetChecks.Pump(() => ShellNavigation.IsPageMounted(window) &&
                view.PageContentHost.Content is GlassPersonalizationPage page && At(page.Scroll, .375),
                "workbench loaded appearance and restored the scroll range");
            FocusManager.SetFocusedElement(window, (Button)view.FindName("NavSettings"));
            modern = ShellNavigation.Capture(window);
            var frame = window.ShellSwitchBounds;
            Native.Check(modern.Kind == ShellKind.Modern && modern.RouteId == "settings" && modern.SubPage == "appearance" &&
                modern.Width == frame.Width && modern.Height == frame.Height && modern.Left == frame.Left &&
                modern.Top == frame.Top && !string.IsNullOrEmpty(modern.MonitorId) && modern.FocusName == "NavSettings" &&
                view.LeftExpansionAllowance > 0 && Math.Abs(modern.Left - window.Left - view.LeftExpansionAllowance) < .01 &&
                Math.Abs(modern.Width + view.LeftExpansionAllowance - window.ActualWidth) < .01,
                "workbench frame, route, focus or monitor identity was lost");
            Native.Check(ReferenceEquals(((IShellFocusTarget)window).FindFocusTarget(modern.FocusName!),
                view.FindName("NavSettings")), "workbench did not resolve its nested navigation name scope");
            var selected = ModMinecraft.McInstanceSelected;
            ShellNavigation.Restore(window, modern with { SubPage = "general", ScrollAnchor = null });
            VisualAssetChecks.Pump(() => ShellNavigation.IsPageMounted(window) &&
                ModMain.FrmSetupSystem != null && view.PageContentHost.Content == ModMain.FrmSetupSystem,
                "workbench cached settings page");
            preview((int)FormMain.PageType.Launch);
            ShellNavigation.Restore(window, modern with { RouteId = "unavailable", InstancePath = "not-an-instance" });
            VisualAssetChecks.Pump(() => ShellNavigation.IsPageMounted(window) && window.PageCurrent == FormMain.PageType.Launch,
                "unknown workbench route returned to the homepage");
            Native.Check(ReferenceEquals(selected, ModMinecraft.McInstanceSelected) && window.PageStack.Count == 0,
                "unknown route replaced the active selection or carried a stale page stack");
            CheckMaximized(window, view.LeftExpansionAllowance, () => ShellNavigation.Capture(window));
        });

        ShellNavigation.Release(oldWorkbench!);
        Native.Check(ModMain.FrmSetupSystem == null, "workbench retained a settings page");
        Native.Check(modern?.ScrollAnchor is > 0 and < 1, "missing workbench scroll anchor");
        using var scope = new VisualAssetChecks.Scope(environment, "shell-navigation-classic");
        classic::PCL.FormMain? oldClassic = null;
        classic::PCL.PageSetupLeft? previous = null;
        ShellSwitchMemoryChecks.CheckClassicRelease(false, window => {
            oldClassic = window;
            CheckPageLoaderLifetime();
            CheckDownloadRoutes();
            bool rejected = false;
            try { ClassicNavigation.Restore(window, modern!); }
            catch (InvalidOperationException) { rejected = true; }
            Native.Check(rejected && !ClassicNavigation.IsPageMounted(window), "restoration ran before Show");

            // The fixture detaches the original launch panels to prevent profile and login startup.
            // Mount empty peers only for the departure. Real page creation follows the production route.
            ((Border)window.FindName("PanMainLeft")).Child = window.PageLeft = new classic::PCL.MyPageLeft();
            ((Border)window.FindName("PanMainRight")).Child = window.PageRight = new classic::PCL.MyPageRight { Child = new Border() };
            window.Show();
            VisualAssetChecks.Pump(() => ClassicNavigation.IsPageMounted(window), "classic window mount");
            ClassicNavigation.Restore(window, modern!);
            VisualAssetChecks.Pump(() => ClassicNavigation.IsPageMounted(window) &&
                window.PageRight is classic::PCL.PageSetupUI page && At((ScrollViewer)page.FindName("PanBack"), .375),
                "classic loaded the workbench destination and translated its scroll range");
            Native.Check(!window.IsSizeSaveable, "uncommitted replacement persisted window dimensions");
            var button = (FrameworkElement)window.FindName("BtnTitleSelect3");
            Native.Check(ReferenceEquals(((IShellFocusTarget)window).FindFocusTarget(modern!.FocusName!), button) &&
                window.CaptureFocusName(button) == modern.FocusName &&
                ReferenceEquals(((IShellFocusTarget)window).FindFocusTarget("PanBack"), window.PageRight.FindName("PanBack")),
                "classic missed the navigation alias or matched a control in the wrong name scope");
            previous = ClassicMain.FrmSetupLeft;
            Native.Check(previous != null && ClassicMain.FrmSetupUI != null, "classic fixture has no pages to release");
            var snapshot = ClassicNavigation.Capture(window);
            Native.Check(snapshot.Kind == ShellKind.Classic && snapshot.RouteId == modern!.RouteId &&
                snapshot.SubPage == modern.SubPage && snapshot.ScrollAnchor is > .37 and < .38 &&
                snapshot.Width == window.ActualWidth && snapshot.Height == window.ActualHeight &&
                !string.IsNullOrEmpty(snapshot.MonitorId), "classic frame, route or anchor failed to round-trip");
            CheckMaximized(window, 0, () => ClassicNavigation.Capture(window));
        });
        ClassicNavigation.Release(oldClassic!);
        Native.Check(ClassicMain.FrmSetupUI == null && ClassicMain.FrmSetupLeft == null && ClassicMain.FrmDownloadLeft == null,
            "classic retained a settings page or navigator");
        // A second close notification must never erase pages owned by the next window.
        ClassicMain.FrmSetupLeft = previous;
        try {
            ClassicNavigation.Release(oldClassic!);
            Native.Check(ReferenceEquals(ClassicMain.FrmSetupLeft, previous), "stale cleanup erased a newer page");
        } finally { ClassicMain.FrmSetupLeft = null; }
        environment.AssertNoForbiddenIo();
    }

    private static void CheckWorkAreas() {
        var work = new Rect(-1536, -120, 1536, 864);
        var normal = new Rect(-1400.25, 12.5, 1041.5, 680.25);
        var minimum = new Size(980, 560);
        Native.Check(ShellWindowPlacement.FitToWorkArea(normal, work, minimum) == normal,
            "negative display origin or fractional logical size changed");
        Native.Check(ShellWindowPlacement.FitToWorkArea(new Rect(2000, 999, 1080, 620), work, minimum) ==
            new Rect(-1080, 124, 1080, 620), "removed monitor left the window offscreen");
        Native.Check(ShellWindowPlacement.FitToWorkArea(new Rect(-2000, -300, 2400, 1200), work, minimum) == work,
            "work area not respected after a resolution change");
        Native.Check(ShellWindowPlacement.FitToWorkArea(new Rect(0, 0, 500, 400), new Rect(0, 0, 820, 480), minimum) ==
            new Rect(0, 0, 980, 560), "compact monitor displaced the title bar or ignored the shell minimum");
    }

    private static void CheckMaximized(Window window, double inset, Func<ShellSnapshot> capture) {
        // Keep the real launcher off the desktop. Drive the same size notification it receives
        // when the host applies maximization, after the HWND has a normal placement.
        window.Hide();
        window.WindowState = WindowState.Maximized;
        Native.Call(window.GetType(), "FormMain_SizeChanged", window);
        var bounds = window.RestoreBounds;
        var snapshot = capture();
        Native.Check(window.WindowState == WindowState.Maximized && snapshot.Maximized && !bounds.IsEmpty &&
            Math.Abs(snapshot.Left - bounds.Left - inset) < .01 && Math.Abs(snapshot.Width + inset - bounds.Width) < .01 &&
            snapshot.Height == bounds.Height && snapshot.Top == bounds.Top,
            "maximization was reverted or the maximized client area replaced the normal frame");
        window.WindowState = WindowState.Normal;
    }

    private static void CheckDownloadRoutes() {
        // The sidebar puts maps before data packs. Persisted route numbers must not index visual rows.
        ClassicMain.FrmDownloadLeft = new classic::PCL.PageDownloadLeft();
        var port = (classicPresentation::PCLLF.Presentation.Windowing.LegacyMainLeftPage)Native.Call(
            typeof(classic::PCL.FormMain), "LeftPagePort", null, (int)classic::PCL.FormMain.PageType.Download)!;
        foreach (var code in new[] { 0, 2, 3, 4, 5, 6, 7 })
            Native.Check(Convert.ToInt32(port.Item(code).Tag) == code, "classic download category " + code);
    }

    private static void CheckPageLoaderLifetime() {
        var page = new classic::PCL.MyPageRight();
        var loader = new ClassicLoader.LoaderTask<int, int>("shell-navigation", _ =>
            throw new InvalidOperationException("Page observation started a loader."));
        string[] signals = ["PreviewFinish", "OnStateChangedUi", "LoadingStateChanged", "ProgressChanged"];
        int Listeners(string signal) =>
            (Native.Field(typeof(ClassicLoader.LoaderBase), signal).GetValue(loader) as Delegate)?.GetInvocationList().Length ?? 0;
        var before = signals.Select(Listeners).ToArray();
        var initial = loader.State;
        page.PageLoaderInit(new classic::PCL.MyLoading(), new Border(), new Border(), null, loader, _ => { }, AutoRun: false);
        Native.Check(signals.Select(Listeners).SequenceEqual(before.Select(count => count + 1)), "missing loader observers");
        page.ReleaseLoaderBindings();
        page.ReleaseLoaderBindings();
        Native.Check(signals.Select(Listeners).SequenceEqual(before) && loader.State == initial,
            "retiring a page kept a listener or changed its loader state");
    }

    private static bool At(ScrollViewer scroll, double position) => scroll.IsLoaded && scroll.ScrollableHeight > 0 &&
        Math.Abs(scroll.VerticalOffset - scroll.ScrollableHeight * position) < 2;
}

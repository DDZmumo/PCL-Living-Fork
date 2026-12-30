// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PCLLF.Wpf.Glass;

namespace PCL;

internal sealed partial class GlassShellIntegration {
    private string _navigationSignature = "";
    private IReadOnlyList<GlassSidebarItem>? _instanceSidebarItems;
    private (FormMain.PageType Route, FormMain.PageSubType Selection)? _staticSidebar;
    private ModMinecraft.McInstance? _sidebarInstance;
    private GlassAccountWorkspace? _accountWorkspace;
    private GlassHomePage HomePage => _homePage ??= new GlassHomePage();
    private GlassHomePage? _homePage;
    private GlassTaskManagerPage TaskManager => _taskManager ??= new GlassTaskManagerPage(LauncherApplicationServices.TaskManager);
    private GlassTaskManagerPage? _taskManager;
    private StartupPackTimeline? _startupTasks;
    private GlassTerracottaPage TerracottaPage => _terracottaPage ??= new GlassTerracottaPage(_owner, QueuePageRefresh);
    private GlassTerracottaPage? _terracottaPage;
    private GlassLauncherUpdatePage UpdatePage => _updatePage ??= new GlassLauncherUpdatePage();
    private GlassLauncherUpdatePage? _updatePage;
    private GlassPersonalizationPage PersonalizationPage => _personalizationPage ??= new GlassPersonalizationPage(
        ChooseWallpaper, ClearWallpaper, ReadWallpaperStatus, () => View.WallpaperColors);
    private GlassPersonalizationPage? _personalizationPage;
    private (FormMain.PageType Page, FormMain.PageSubType SubPage)? _directPage;

    internal bool OwnsPage(FormMain.PageStackData target, FormMain.PageSubType subPage) {
        var page = target.Page;
        return page is FormMain.PageType.Launch or FormMain.PageType.TaskManager or FormMain.PageType.Link or FormMain.PageType.ResourceDetail or FormMain.PageType.InstanceSelect ||
            IsBrowserRoute(page, subPage) || IsLocalResourceRoute(page, subPage) || IsJavaRoute(page, subPage, target.Additional) || IsWorkspaceRoute(page, subPage) ||
            page == FormMain.PageType.HelpDetail && target.Additional is object[] { Length: > 0 } args && args[0] is ModMain.HelpEntry ||
            page == FormMain.PageType.Other && subPage is FormMain.PageSubType.OtherHelp or FormMain.PageSubType.OtherAbout or FormMain.PageSubType.OtherSchematics or FormMain.PageSubType.OtherWorldExplorer or FormMain.PageSubType.OtherLogs or FormMain.PageSubType.OtherAgent or FormMain.PageSubType.OtherLinks ||
            page == FormMain.PageType.Setup && subPage is FormMain.PageSubType.SetupUpdate or FormMain.PageSubType.SetupUI;
    }
    internal void CloseMultiplayer() => _terracottaPage?.Dispose();
    internal void CheckLauncherUpdates() => UpdatePage.CheckNow();
    internal void ResetPersonalization() => PersonalizationPage.Reset();
    internal void InvalidateHomepageSettings() => _homePage?.Loader.InvalidateSettings();
    internal void RefreshHomepage() => HomePage.Loader.ForceRefresh();
    internal void ClearLaunchLog() => HomePage.ClearLaunchLog();
    internal void AppendLaunchLog(string text) => HomePage.AppendLaunchLog(text);
    internal void OpenAgentCrashDiagnosis(string crashReportText, PCLLF.Agent.Core.Bridges.ILauncherRepairSession? repair = null) {
        if (!GlassHomePage.AgentAvailable) return;
        _owner.PageChange(FormMain.PageType.Launch);
        HomePage.OpenCrashDiagnosis(crashReportText, repair);
    }
    internal void RefreshRecentWorlds() => _runtime?.RequestRecentWorldRefresh();
    internal bool HandleHomepageException(Exception error) =>
        _directPage?.Page == FormMain.PageType.Launch && _homePage?.Loader.HandleDispatcherException(error) == true;
    internal bool CanRefreshDirectPage => _owner.IsDirectHomepage ||
        _directPage?.Page == _owner.PageCurrent.Page &&
        (_activeResourceBrowser is not null || _activeResourceDetail is not null || _activeLocalResources is not null ||
            _helpDetail is not null || _directPage?.Page == FormMain.PageType.InstanceSelect ||
            _directPage is (FormMain.PageType.Other, FormMain.PageSubType.OtherHelp or FormMain.PageSubType.OtherSchematics or FormMain.PageSubType.OtherLogs) ||
            _activeJava is GlassJavaManagementPage or GlassInstanceJavaPage || _activeWorkspacePage is IRefreshable);
    internal bool TryRefreshDirectPage() {
        if (!CanRefreshDirectPage) return false;
        if (_owner.IsDirectHomepage) RefreshHomepage();
        else if (_directPage?.Page == FormMain.PageType.InstanceSelect) _instanceSelection?.Reload(force: true);
        else if (_activeLocalResources is { } local) local.Refresh();
        else if (_directPage is (FormMain.PageType.Other, FormMain.PageSubType.OtherSchematics)) _schematicManager?.Refresh();
        else if (_directPage is (FormMain.PageType.Other, FormMain.PageSubType.OtherHelp)) _help?.Reload();
        else if (_directPage is (FormMain.PageType.Other, FormMain.PageSubType.OtherLogs)) _logs?.Reload();
        else if (_helpDetail is not null) _helpDetail.Reload();
        else if (_activeJava is GlassJavaManagementPage) ModJava.ManuallySearchJava();
        else if (_activeJava is GlassInstanceJavaPage instance) instance.Reload();
        else if (_activeWorkspacePage is IRefreshable workspace) workspace.Refresh();
        else if (_activeResourceBrowser is { } browser) browser.Reload();
        else _activeResourceDetail?.Reload();
        return true;
    }
    internal bool CloseSchematicPreview() => _owner.PageCurrent.Page == _directPage?.Page &&
        (_activeLocalResources?.CloseSchematicPreview() == true ||
         _directPage is (FormMain.PageType.Other, FormMain.PageSubType.OtherSchematics) && _schematicManager?.ClosePreview() == true);
    internal bool IsMultiplayerBusy => _terracottaPage is { } lobby && !lobby.Controller.CanChangeComponent;
    internal void RefreshPersonalization() => _personalizationPage?.Refresh();

    private bool ShowDirectPage((FormMain.PageType Page, FormMain.PageSubType SubPage) route) {
        GlassWorkspacePage? workspacePage = IsWorkspaceRoute(route.Page, route.SubPage) ? GetWorkspacePage(route.Page, route.SubPage) : null;
        bool sameTarget = route.Page switch {
            FormMain.PageType.ResourceDetail => ReferenceEquals(_resourceDetailRoute, _owner.PageCurrent),
            FormMain.PageType.HelpDetail => ReferenceEquals(_helpDetailRoute, _owner.PageCurrent) || _activeJava is GlassJavaDownloadPage &&
                IsJavaRoute(route.Page, route.SubPage),
            _ => workspacePage is null || ReferenceEquals(_activeWorkspacePage, workspacePage)
        };
        if (_directPage == route && sameTarget) {
            if (route.Page == FormMain.PageType.Download && _owner.TakeResourceSearchTarget(route.SubPage) is { } target)
                _activeResourceBrowser?.Open(ResourceBrowserCatalog.Find(route.SubPage), target);
            if (route.Page == FormMain.PageType.Download && _activeWorkspacePage is PageDownloadInstall install)
                install.TrySelectWaitingVersion();
            if (View.IsAwaitingPageContent && View.PageContentHost.Content is UIElement current)
                View.SetPageContent(current);
            return false;
        }
        LeaveDirectPage();
        PruneResourceDetails();
        _directPage = route;
        if (route.Page == FormMain.PageType.Launch) {
            if (_owner.GlassPreviewState is null) HomePage.Open();
            View.SetPageContent(HomePage);
            _runtime?.RequestRecentWorldRefresh();
        } else if (route.Page == FormMain.PageType.TaskManager) {
            TaskManager.Open();
            View.SetPageContent(TaskManager);
            View.SetSidebarProgress(TaskManager.Metrics.HasActiveTasks ? TaskManager.Metrics.Progress : null);
        } else if (route.Page == FormMain.PageType.Link) {
            TerracottaPage.Open();
            View.SetPageContent(TerracottaPage);
        } else if (IsBrowserRoute(route.Page, route.SubPage)) {
            OpenResourceBrowser(route.Page, route.SubPage);
        } else if (route.Page == FormMain.PageType.ResourceDetail) {
            OpenResourceDetail();
        } else if (route.Page == FormMain.PageType.InstanceSelect) {
            OpenInstanceSelection();
        } else if (IsLocalResourceRoute(route.Page, route.SubPage)) {
            OpenLocalResources(route.SubPage);
        } else if (IsJavaRoute(route.Page, route.SubPage)) {
            OpenJava(route.Page);
        } else if (workspacePage is not null) {
            _activeWorkspacePage = workspacePage;
            RefreshWorkspacePalette();
            View.SetPageContent(workspacePage);
        } else if (route.Page is FormMain.PageType.Other or FormMain.PageType.HelpDetail) {
            OpenMorePage(route.Page, route.SubPage);
        } else if (route.SubPage == FormMain.PageSubType.SetupUpdate) {
            UpdatePage.Open();
            View.SetPageContent(UpdatePage);
        } else {
            PersonalizationPage.Open();
            View.SetPageContent(PersonalizationPage);
        }
        _owner.RefreshBackToTop();
        return true;
    }

    private void OnContentReleased(UIElement content) => _owner.QueueIdleCleanup();

    private static void PrepareResources(object sender, MouseEventArgs e) => _ = LauncherShellSession.PrepareResourcePages();

    internal void ReleaseDetachedPages() {
        if (_disposed || View.IsTransitioning || _owner.IsMouseCaptureWithin) return;
        _instanceSelection?.ReleaseInactiveRows();
        foreach (var browser in _downloadBrowsers.Values) browser.ReleaseInactiveRows();
        if (_directPage is not (FormMain.PageType.Other, FormMain.PageSubType.OtherLogs))
            _logs?.ReleaseInactiveCards();
        PruneResourceDetails();
    }

    private void LeaveDirectPage() {
        if (_directPage?.Page == FormMain.PageType.InstanceSelect) _instanceSelection?.Leave();
        _activeLocalResources?.Leave();
        _activeLocalResources = null;
        _activeWorkspacePage = null;
        if (_directPage is (FormMain.PageType.Other, FormMain.PageSubType.OtherHelp)) _help?.Leave();
        if (_directPage is (FormMain.PageType.Other, FormMain.PageSubType.OtherSchematics)) _schematicManager?.Leave();
        _worldExplorer?.Dispose();
        _worldExplorer = null;
        _helpDetail = null;
        _helpDetailRoute = null;
        LeaveJava();
        _activeResourceBrowser?.Leave();
        _activeResourceBrowser = null;
        _activeResourceDetail?.Leave();
        _activeResourceDetail = null;
        _resourceDetailRoute = null;
        if (_directPage?.Page == FormMain.PageType.Link) _terracottaPage?.Leave();
        if (_directPage is (FormMain.PageType.Setup, FormMain.PageSubType.SetupUpdate)) _updatePage?.Leave();
        if (_directPage is (FormMain.PageType.Setup, FormMain.PageSubType.SetupUI)) _personalizationPage?.Leave();
        _directPage = null;
    }

    private void RefreshTaskManager() {
        if (_owner.GlassPageCode != (int)FormMain.PageType.TaskManager) return;
        TaskManager.Refresh();
        View.SetSidebarProgress(TaskManager.Metrics.HasActiveTasks ? TaskManager.Metrics.Progress : null);
        if (!TaskManager.HasItems) _owner.PageBack();
    }

    private ScrollViewer? ActiveBackToTopScroll => _activeJava?.Scroll ?? ActiveWorkspaceScroll ?? (_directPage switch {
        (FormMain.PageType.Launch, _) => _homePage?.ActiveScroll,
        (FormMain.PageType.TaskManager, _) => _taskManager?.Scroll,
        (FormMain.PageType.Link, _) => _terracottaPage?.Scroll,
        (FormMain.PageType.Setup, FormMain.PageSubType.SetupUpdate) => _updatePage?.Scroll,
        (FormMain.PageType.Setup, FormMain.PageSubType.SetupUI) => _personalizationPage?.Scroll,
        (FormMain.PageType.Download or FormMain.PageType.Favorites, _) => _activeResourceBrowser?.Scroll,
        (FormMain.PageType.ResourceDetail, _) => _activeResourceDetail?.Scroll,
        (FormMain.PageType.InstanceSelect, _) => _instanceSelection?.Scroll,
        (FormMain.PageType.InstanceSetup, _) => _activeLocalResources?.ActiveScroll,
        (FormMain.PageType.Other, FormMain.PageSubType.OtherHelp) => _help?.Scroll,
        (FormMain.PageType.Other, FormMain.PageSubType.OtherAbout) => _about?.Scroll,
        (FormMain.PageType.Other, FormMain.PageSubType.OtherLinks) => _links?.Scroll,
        (FormMain.PageType.Other, FormMain.PageSubType.OtherSchematics) => _schematicManager?.Scroll,
        (FormMain.PageType.Other, FormMain.PageSubType.OtherLogs) => _logs?.Scroll,
        (FormMain.PageType.Other, FormMain.PageSubType.OtherAgent) => _agentSettings?.Scroll,
        (FormMain.PageType.HelpDetail, _) => _helpDetail?.Scroll,
        _ => null
    });

    internal bool? ProjectedBackShowCheck() =>
        ActiveBackToTopScroll is { } scroll ? scroll.IsVisible && scroll.VerticalOffset > 1 : null;

    internal void TryScrollProjectedPageToTop() => ActiveBackToTopScroll?.ScrollToTop();

    private void OnWorkspaceGutterWheel(object sender, MouseWheelEventArgs args)
    {
        if (!ReferenceEquals(args.OriginalSource, sender) || Keyboard.Modifiers != ModifierKeys.None ||
            ActiveBackToTopScroll is not { IsVisible: true, ScrollableHeight: > 0 } scroll ||
            !View.WorkspaceSurface.IsAncestorOf(scroll)) return;
        var wheel = new MouseWheelEventArgs(args.MouseDevice, args.Timestamp, args.Delta) {
            RoutedEvent = UIElement.PreviewMouseWheelEvent
        };
        scroll.RaiseEvent(wheel);
        if (!wheel.Handled) {
            wheel.RoutedEvent = UIElement.MouseWheelEvent;
            scroll.RaiseEvent(wheel);
        }
        args.Handled = wheel.Handled;
    }

    internal void BeginNavigation() {
        GlassVideoWallpaper.SetNavigationActive(true);
        if (!View.IsSplashing && !View.HoldsBackdrop) View.BeginPageExit();
        QueuePageRefresh();
    }

    private void RefreshNavigation() {
        RefreshHeaderVisibility();
        // A detail page (resource/help detail) keeps the sidebar of the page it was opened from.
        FormMain.PageType? origin = _owner.GlassContextOrigin;
        FormMain.PageType route = origin ?? _owner.PageCurrent.Page;
        bool settings = route == FormMain.PageType.Setup;
        bool resources = route is FormMain.PageType.Download or FormMain.PageType.Favorites;
        bool folders = route == FormMain.PageType.InstanceSelect;
        bool instance = route == FormMain.PageType.InstanceSetup;
        bool more = route == FormMain.PageType.Other;
        (FormMain.PageType, FormMain.PageSubType)? staticSidebar = route switch {
            FormMain.PageType.Launch or FormMain.PageType.TaskManager => (route, default),
            FormMain.PageType.Setup => (route, _owner.GlassSettingsSubPage),
            FormMain.PageType.Download => (route, _owner.GlassDownloadsSubPage),
            FormMain.PageType.Favorites => (route, _owner.GlassFavoritesSubPage),
            FormMain.PageType.Other => (route, _owner.GlassMoreSubPage),
            _ => null
        };
        // Header changes also invalidate the menu. Task metrics refresh independently of the rows.
        if (staticSidebar.HasValue && staticSidebar == _staticSidebar) return;
        bool taskPage = _owner.PageCurrent.Page == FormMain.PageType.TaskManager;
        View.SetSidebarCustom(taskPage ? TaskManager.Sidebar : null);
        if (!taskPage) View.SetSidebarProgress(null);
        IReadOnlyList<GlassSidebarItem> items = settings ? GlassSettingsSidebar.Build(_owner) :
            resources ? ResourceSidebar(route) :
            folders ? GameFolderSidebar() :
            instance ? _owner.GlassInstanceNavigation.Sidebar() :
            more ? MoreSidebar() :
            _owner.GlassPageCode == (int)FormMain.PageType.Link ? TerracottaPage.SidebarItems() :
            Array.Empty<GlassSidebarItem>();
        var sidebarInstance = instance ? LauncherInstanceContext.Instance : null;
        if (instance && ReferenceEquals(_instanceSidebarItems, items) && ReferenceEquals(_sidebarInstance, sidebarInstance)) return;
        _instanceSidebarItems = instance ? items : null;
        string signature = instance ? "" : route + ":" + string.Join("|", items.Select(item =>
            item.Label + ":" + item.ToolTip + ":" + item.IsSelected + ":" + item.IsEnabled + ":" + item.IsHeader + ":" + item.Actions.Count));
        if (instance || !ReferenceEquals(_sidebarInstance, sidebarInstance) || signature != _navigationSignature) {
            View.SetSidebar(items);
            _sidebarInstance = sidebarInstance;
            _navigationSignature = signature;
        }
        _staticSidebar = staticSidebar;
    }

    private static readonly (string Name, FormMain.PageType Route, string Key)[] HeaderRoutes = [
            ("NavDownload", FormMain.PageType.Download, "UiHiddenPageDownload"), ("NavFavorites", FormMain.PageType.Favorites, "UiHiddenPageFavorites"),
            ("NavSettings", FormMain.PageType.Setup, "UiHiddenPageSetup"), ("NavOther", FormMain.PageType.Other, "UiHiddenPageOther"), ("NavLink", FormMain.PageType.Link, "UiHiddenPageLink")
    ];
    private (bool Pack, PCLCS.ModpackPolicy? Policy, int Visibility, bool Reveal, string Language)? _navigationPreferences;
    internal int HeaderRefreshCount { get; private set; }

    private void RefreshHeaderVisibility() {
        // Policy rechecks the file contents on every read, even for same-size replacements.
        // Keep that poll, but only re-evaluate every button and rebuild menus when the input changes.
        bool pack = ModModpackMode.Enabled;
        var preferences = (pack, pack ? ModModpackMode.Policy : null, LauncherAppearanceSettings.VisibilityRevision,
            LauncherAppearanceSettings.HiddenForceShow, LauncherText.Active);
        if (_navigationPreferences == preferences) return;
        bool changed = _navigationPreferences is null;
        _staticSidebar = null;
        View.SetPackMode(pack);
        View.PrimaryActions.Visibility = LauncherAppearanceSettings.Hidden("UiHiddenFunctionSelect")
            ? Visibility.Collapsed : Visibility.Visible;
        foreach (var (name, route, key) in HeaderRoutes) {
            if (View.FindName(name) is not FrameworkElement button) continue;
            bool hidden = !(route == FormMain.PageType.Setup && pack) &&
                PCLCS.LauncherVisibility.PageHidden(key, LauncherAppearanceSettings.Hidden);
            var visibility = hidden || ModModpackMode.BlocksPage(route) ? Visibility.Collapsed : Visibility.Visible;
            if (button.Visibility == visibility) continue;
            button.Visibility = visibility;
            changed = true;
        }
        if (changed) View.UpdateNavigationRows();
        _navigationPreferences = preferences;
        HeaderRefreshCount++;
    }

    private GlassAccountWorkspace AccountWorkspace() {
        if (_accountWorkspace is null) {
            _accountWorkspace = new GlassAccountWorkspace(View);
            View.SetAccountWorkspace(_accountWorkspace.Side, _accountWorkspace.Scene);
        }
        return _accountWorkspace;
    }
    private void OnAccountRequested(object? sender, EventArgs args) {
        if (View.IsAccountWorkspaceOpen) return;
        if (!AccountWorkspace().OpenFromLauncher() && args is System.ComponentModel.CancelEventArgs request)
            request.Cancel = true;
    }
    internal void OpenInstanceAccounts(ModLaunch.McLoginType method) {
        if (AccountWorkspace().ShowInstanceSelection(method)) View.SetAccountWorkspaceOpen(true);
    }
    internal void OpenExternalLogin(string address) {
        if (!InstanceLogin.AllowExternalServer(address)) return;
        if (!View.IsAccountWorkspaceOpen) AccountWorkspace().Open();
        if (!_accountWorkspace!.TryOpenDraggedSite(address)) {
            ModMain.Hint("请等当前外置登录操作结束后再添加验证服务器。", ModMain.HintType.Red);
            return;
        }
        View.SetAccountWorkspaceOpen(true);
    }
    internal void StartFromHome() {
        if (_owner.GlassInitialSelectionComplete) _runtime?.StartFromHome();
    }
}

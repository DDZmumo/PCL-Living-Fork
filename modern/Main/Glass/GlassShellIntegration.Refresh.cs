// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using MeloongCore;
using PCLLF.Wpf.Glass;

namespace PCL;

internal sealed partial class GlassShellIntegration {
    private readonly DispatcherTimer _refreshTimer;
    private double _lastOpacityMultiplier = double.NaN;
    private bool? _lastDarkTheme;
    private int _panelTintRevision;
    private (bool Dark, bool Contrast)? _toolTipMode;
    private ResourceDictionary? _appToolTipResources;
    private bool _hadOriginalAppToolTip;
    private object? _originalAppToolTip;
    private long _lastInteraction = Environment.TickCount64;

    internal void RequestPageRefresh() => QueuePageRefresh();
    private int _launchProgressQueued;
    internal void RequestLaunchProgress() {
        if (Interlocked.Exchange(ref _launchProgressQueued, 1) != 0) return;
        _owner.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => {
            Interlocked.Exchange(ref _launchProgressQueued, 0);
            if (_disposed || !CanRenderWindow || _windowResizing || View.IsClosing || View.IsSwitchingShell) return;
            try { _runtime?.RefreshLaunchProgress(); }
            catch (Exception error) { Logger.Warn(error, "刷新启动进度失败"); }
        }));
    }

    // Consume only notifications already pending when a refresh starts. A superseded
    // callback cannot take over a later request or jump ahead of intervening UI work.
    private PageRefreshRequest? _pendingPageRefresh;
    private bool _refreshAfterCurrent;

    private sealed class PageRefreshRequest(GlassShellIntegration shell) {
        internal void Run() {
            if (Interlocked.CompareExchange(ref shell._pendingPageRefresh, null, this) != this) return;
            // A nested dispatcher frame can deliver a request before the current pass returns.
            if (shell._refreshing) shell._refreshAfterCurrent = true;
            else shell.Refresh();
        }
    }

    private void QueuePageRefresh() {
        if (_disposed || Volatile.Read(ref _pendingPageRefresh) is not null) return;
        var request = new PageRefreshRequest(this);
        if (Interlocked.CompareExchange(ref _pendingPageRefresh, request, null) is null)
            _owner.Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(request.Run));
    }

    private void OnInteractiveInput(object? sender, System.Windows.Input.InputEventArgs args) {
        _lastInteraction = Environment.TickCount64;
        if (_refreshTimer.IsEnabled && _refreshTimer.Interval.TotalMilliseconds > 500)
            _refreshTimer.Interval = TimeSpan.FromMilliseconds(500);
    }

    private void OnRefreshTick(object? sender, EventArgs args) {
        if (View.IsSwitchingShell || View.IsClosing || _owner.IsBackgroundSleeping) return;
        Refresh();
        // Navigation, settings and launch notifications still refresh immediately. Only slow idle polling.
        bool active = View.IsSplashing || View.HoldsBackdrop || View.IsTransitioning || View.IsAccountWorkspaceOpen ||
            _directPage?.Page is FormMain.PageType.Link or FormMain.PageType.TaskManager ||
            _runtime is not null && LauncherApplicationServices.IsLaunchActive() || ModLoader.HasTaskbarWork ||
            ModMusic.MusicState == ModMusic.MusicStates.Play;
        long now = Environment.TickCount64;
        if (active) _lastInteraction = now;
        // User actions, launcher events and explicit preference changes still refresh
        // immediately. Back off only the safety poll after the page has settled.
        long idleMs = now - _lastInteraction;
        var interval = TimeSpan.FromMilliseconds(active ? 200 : idleMs >= 15000 ? (_owner.IsActive ? 1500 : 2500)
            : _owner.IsActive ? 500 : 1000);
        if (_refreshTimer.Interval != interval) _refreshTimer.Interval = interval;
    }

    internal void Refresh(bool forcePreferences = false) => RefreshCore(forcePreferences, restoring: false);

    private void RefreshCore(bool forcePreferences, bool restoring) {
        if (_disposed || _closingVisuals || !_attached || !_owner.IsLoaded || _refreshing ||
            ((!CanRenderWindow || _windowResizing || _owner.IsBackgroundSleeping && !View.IsSplashing) && !forcePreferences)) return;
        _refreshing = true;
        try {
            Interlocked.Exchange(ref _pendingPageRefresh, null);
            var (darkTheme, paletteChanged) = RefreshShellState(forcePreferences);
            RefreshNavigation();
            bool pageChanged = ShowDirectPage((_owner.PageCurrent.Page, _owner.PageCurrentSub));
            RefreshDownloadThreads();
            bool pagePending = View.IsAwaitingSection;
            bool motionBusy = View.IsTransitioning || PCLLF.Wpf.Motion.SmoothScroll.IsScrolling ||
                ActiveBackToTopScroll?.IsMouseCaptureWithin == true;
            GlassVideoWallpaper.SetNavigationActive(pagePending || motionBusy);
            RefreshModalState();
            bool updateDetails = !pageChanged && !motionBusy && !GlassModalEffects.IsCrashReport(_lastActiveModal);
            if (paletteChanged) RefreshPagePalette(pageChanged, updateDetails);
            if (View.IsAccountWorkspaceOpen) _accountWorkspace?.Refresh();
            RefreshFloatingActions(darkTheme, pageChanged || pagePending || motionBusy);
            RefreshPlayer(updateDetails, motionBusy);
            if (updateDetails) RefreshPageData();
            RefreshToasts();
            if (View.IsSplashing) RefreshStartupProgress();
            if (forcePreferences) RefreshRegions();
        } catch (Exception error) when (!restoring) {
            // Keep the shell alive during a page's transient replacement; original operation failures retain their own feedback.
            Logger.Warn(error, "刷新玻璃界面状态失败");
        } finally {
            _wallpaperFileInPass = null;
            _refreshing = false;
            if (_refreshAfterCurrent) {
                _refreshAfterCurrent = false;
                QueuePageRefresh();
            }
        }
    }

    private (bool DarkTheme, bool PaletteChanged) RefreshShellState(bool forcePreferences) {
        if (_owner.Opacity != 1) _owner.Opacity = 1;
        bool previousPerformance = _performance;
        ApplyVisualProfile();
        double opacityMultiplier = Math.Clamp(Settings.Get<int>("UiPanelOpacity") / 1000d, 0, 1);
        if (_lastOpacityMultiplier != opacityMultiplier) {
            _lastOpacityMultiplier = opacityMultiplier;
            GlassMaterial.SetOpacityMultiplier(_root, opacityMultiplier);
        }
        bool darkTheme = ModTheme.IsDarkTheme;
        bool paletteChanged = previousPerformance != _performance || _lastDarkTheme.HasValue && _lastDarkTheme != darkTheme;
        if (_lastDarkTheme != darkTheme) {
            _lastDarkTheme = darkTheme;
            _backdrop?.SetDarkTheme(darkTheme);
        }
        // Every plain tooltip in the shell and its pages is a frosted pane matching the theme.
        var toolTipMode = (darkTheme, SystemParameters.HighContrast);
        if (_toolTipMode != toolTipMode) {
            _toolTipMode = toolTipMode;
            paletteChanged = true;
            // Tooltips opened by ToolTipService have no logical parent, so they resolve implicit styles from the
            // application, not from this shell: replace the application-wide tooltip style while the shell is active.
            Style tipStyle = GlassCommandChrome.ToolTipStyle(!darkTheme);
            _root.Resources[typeof(ToolTip)] = tipStyle;
            if (Application.Current is { } app) {
                if (_appToolTipResources is null) {
                    _appToolTipResources = app.Resources;
                    _hadOriginalAppToolTip = app.Resources.Contains(typeof(ToolTip));
                    if (_hadOriginalAppToolTip) _originalAppToolTip = app.Resources[typeof(ToolTip)];
                }
                app.Resources[typeof(ToolTip)] = tipStyle;
            }
        }
        if (_owner.GlassPreviewState is not null) View.SetState(_owner.GlassPreviewState());
        else if (_runtime is not null) { _runtime.UseDarkText = !darkTheme; _runtime.Refresh(); }
        RefreshWallpaper(forcePreferences);
        // A new wallpaper or rail colour changes the slight tint of the body's panels: the pages repaint like on a
        // theme change.
        if (View.PanelTintRevision != _panelTintRevision) {
            _panelTintRevision = View.PanelTintRevision;
            SyncOverlayTint();
            paletteChanged = true;
        }
        return (darkTheme, paletteChanged);
    }

    private void RefreshDownloadThreads() {
        if (_directPage?.Page == FormMain.PageType.TaskManager && View.PageContentHost.Content is GlassTaskManagerPage &&
            !View.IsSplashing && !View.HoldsBackdrop) {
            var threads = TaskManagerApplicationService.ReadDownloadThreads();
            View.SetDownloadThreads(threads.Active, threads.Limit);
        } else View.SetDownloadThreads(0, 0);
    }

    private void RefreshPagePalette(bool pageChanged, bool updateDetails) {
        if (_directPage?.Page == FormMain.PageType.InstanceSelect) _instanceSelection?.RefreshPalette();
        _activeLocalResources?.PaletteChanged();
        _schematicManager?.RefreshPalette();
        _worldExplorer?.PaletteChanged();
        _about?.RefreshPalette();
        _links?.RefreshPalette();
        _help?.RefreshPalette();
        _helpDetail?.RefreshPalette();
        _agentSettings?.RefreshPalette();
        _accountWorkspace?.RefreshPalette();
        _directMessage?.RefreshPalette();
        if (!pageChanged) RefreshWorkspacePalette();
        if (!updateDetails || _activeJava is GlassJavaDownloadPage || _owner.GlassPreviewState is not null)
            _activeJava?.ApplyPalette();

        // Open and the regular data refresh already apply the palette. During a transition or
        // a crash dialog the page still needs its new colours without reading live task data.
        if (updateDetails) return;
        if (pageChanged) {
            // Preview mode skips Open on home and returns before loading browser data.
            if (_owner.GlassPreviewState is not null) {
                _activeResourceBrowser?.Refresh();
                if (_directPage?.Page == FormMain.PageType.Launch) _homePage?.RefreshAppearance();
            }
            return;
        }
        RefreshResourceOrHome();
        if (_directPage?.Page == FormMain.PageType.TaskManager) _taskManager?.RefreshPalette();
        if (_directPage?.Page == FormMain.PageType.Link) _terracottaPage?.RefreshPalette();
        if (_directPage is (FormMain.PageType.Setup, FormMain.PageSubType.SetupUpdate)) _updatePage?.RefreshPalette();
        if (_directPage is (FormMain.PageType.Setup, FormMain.PageSubType.SetupUI)) _personalizationPage?.RefreshPalette();
    }

    private void RefreshResourceOrHome() {
        _activeResourceBrowser?.Refresh();
        _activeResourceDetail?.Refresh();
        if (_directPage?.Page == FormMain.PageType.Launch) _homePage?.RefreshAppearance();
    }

    private void RefreshPageData() {
        RefreshJava();
        RefreshResourceOrHome();
        if (_directPage?.Page == FormMain.PageType.TaskManager) RefreshTaskManager();
        if (_directPage?.Page == FormMain.PageType.Link) _terracottaPage?.Refresh();
        if (_directPage is (FormMain.PageType.Setup, FormMain.PageSubType.SetupUpdate)) _updatePage?.Refresh();
        if (_directPage is (FormMain.PageType.Setup, FormMain.PageSubType.SetupUI)) _personalizationPage?.Refresh();
    }

    private void RefreshStartupProgress() {
        // Restoring a valid selection skips the full instance list scan. Wait for the launch page's
        // initial selection and its page; updates and custom homepage content can arrive later.
        bool selectionReady = _owner.GlassInitialSelectionComplete;
        bool workspaceReady = _directPage is not null;
        bool foldersReady = ModMinecraft.McFolderListLoader.State is not (ModBase.LoadState.Loading or ModBase.LoadState.Waiting);
        var preparation = _owner.StartupPack;
        var installer = preparation?.Installer;
        bool ready = preparation == null && selectionReady && workspaceReady;
        double progress = 0;
        if (installer != null) {
            _startupTasks ??= new StartupPackTimeline((Brush)View.FindResource("GlassTextBrush"),
                (Brush)View.FindResource("GlassMainBrush"),
                cancel => {
                    var button = GlassControls.Command(LauncherText.Get("取消"), cancel, size: GlassControls.Size.Inline);
                    // The splash lives outside the page palette. Use the same ink as the timeline.
                    button.SetResourceReference(Control.ForegroundProperty, "GlassTextBrush");
                    button.SetResourceReference(Control.BackgroundProperty, "GlassControlBrush");
                    button.SetResourceReference(Control.BorderBrushProperty, "GlassOutlineBrush");
                    return button;
                });
            progress = _startupTasks.Refresh(installer);
        } else _startupTasks = null;
        View.SetPackPreparation(preparation != null, _startupTasks);
        View.SplashProgress = preparation != null ? progress : WindowMotion.LoadingProgress(foldersReady, selectionReady, workspaceReady);
        View.SplashStageText = preparation != null ? LauncherText.Get("正在准备整合包") : !selectionReady
            ? foldersReady ? LauncherText.Get("正在读取本地游戏实例") : LauncherText.Get("正在查找游戏文件夹")
            : GlassStartupPreload.CheckingForUpdate ? LauncherText.Get("正在检查启动器更新") : LauncherText.Get("正在进入主界面");
        if (ready) View.CompleteSplash();
        if (View.IsSplashLoading) GlassStartupPreload.Step();
    }

    // ---------- Performance mode ----------

    private bool _performance;
    private PCLCS.VisualProfile? _profile;

    private void ApplyVisualProfile()
    {
        var profile = PCLCS.VisualProfiles.Normalize(Settings.Get<int>(PCLCS.VisualProfiles.Key));
        if (_profile == profile) return;
        bool first = _profile is null;
        _profile = profile;
        bool enabled = _performance = profile == PCLCS.VisualProfile.Performance;
        _nextWallpaperRefresh = 0;
        if (enabled && !first) PCLCS.PageMemoryScope.ScheduleTrim();
        PCLLF.Wpf.Motion.MotionPreferences.SetProfile(profile);
        ModTheme.RefreshDecorations();
        GlassPerformance.Enabled = enabled;
        _modalEffects?.BackendChanged();
        View.SetPerformanceMode(enabled);
        GlassVideoWallpaper.SetProfile(profile);
        _backdrop?.SetPresence(enabled ? 0 : _backdropPresence?.Value ?? _backdrop.Presence);
        UpdateBackdropState();
        RefreshSystemWallpaper();
        UpdateAmbientWallpaper();
        RefreshAudioVisualization();
        RefreshRegions();
        if (!first || enabled) Logger.Info($"视觉效果：{profile}");
    }
}

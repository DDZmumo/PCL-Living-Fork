// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PCLLF.Presentation.Controls;
using PCLLF.Wpf.Glass;

namespace PCL;

/// <summary>Hosts the launcher workspace and connects it to application services.</summary>
internal sealed partial class GlassShellIntegration : IDisposable {
    private readonly FormMain _owner;
    private readonly Grid _root = new();
    private readonly Grid _contentLayer = new();
    private readonly Canvas _resizeLayer = new();
    private readonly FrameworkElement[] _resizeParts = new FrameworkElement[8];
    private GlassShellRuntime? _runtime;
    private bool _attached, _disposed, _refreshing;
    private GlassWindowRegionClip? _windowRegion;
    private GlassWindowBackdrop? _backdrop;
    private bool _windowResizing;
    private bool _startupPreload;
    private GlassOnboardingFlow? _onboarding;
    internal bool OnboardingActive => _onboarding?.IsRunning == true;
    internal const double LeftOverhangAllowance = GlassLauncherView.RailExpandDelta + GlassLauncherView.RailOvershootHeadroom;
    private Rect _lastWorkArea = Rect.Empty;
    private Size _preferredMinimum;
    private DispatcherOperation? _workAreaCheck;
    private bool CanRenderWindow => _owner.IsVisible && _owner.WindowState != WindowState.Minimized;
    internal bool HasLeftExpansionOverhang => View.LeftExpansionAllowance > 0;
    internal GlassLauncherView View { get; } = new();

    internal GlassShellIntegration(FormMain owner) {
        _owner = owner;
        _refreshTimer = new DispatcherTimer(DispatcherPriority.Background, owner.Dispatcher) { Interval = TimeSpan.FromMilliseconds(200) };
        _refreshTimer.Tick += OnRefreshTick;
        // Background music starts only once the startup splash is over (released in the refresh below).
        if (!owner.IsShellReplacement) ModMusic.MusicHoldStart();
    }

    internal void Attach() {
        if (_attached) return;
        _attached = true;
        // Only cold product startup prepares the selected video before the window is shown.
        _startupPreload = !_owner.IsShellReplacement &&
            System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name == "LivingPCL" && _owner.GlassPreviewState is null;
        if (_startupPreload && !_owner.IsLoaded) PreloadSelectedVideoWallpaper();
        _contentLayer.Children.Add(View);
        _root.Children.Add(_contentLayer);
        Panel.SetZIndex(_modalScrim, 25); _root.Children.Add(_modalScrim);
        View.SetSurfaceMaskHost(_root);
        View.SetSidebarPalette(Settings.Get<string>(GlassSidebarPalette.SettingKey), Settings.Get<int>(GlassSidebarPalette.StrengthKey));
        GlassCommandChrome.SetToolTipScrollTracking(_root, true);
        _owner.Content = new Grid { Children = { _root, _resizeLayer } };
        _windowRegion = GlassWindowRegionClip.Attach(_owner);
        GlassMaterial.SetIsEnabled(_root, true);
        // Before anything animates: the startup splash and the shell switch already follow it.
        ApplyVisualProfile();
        _toasts = new GlassToastHost();
        _toasts.SizeChanged += OnToastObstacleSizeChanged;
        Panel.SetZIndex(_toasts, 20); _contentLayer.Children.Add(_toasts);
        InitializeModalLayer();
        InitializeFloatingActions();

        Cursor[] cursors = [Cursors.SizeNS, Cursors.SizeWE, Cursors.SizeNESW, Cursors.SizeNWSE,
            Cursors.SizeWE, Cursors.SizeNWSE, Cursors.SizeNESW, Cursors.SizeNS];
        for (int index = 0; index < _resizeParts.Length; index++) {
            var grip = new System.Windows.Shapes.Rectangle {
                Fill = new SolidColorBrush(Color.FromArgb(1, 255, 255, 255)), Cursor = cursors[index]
            };
            _resizeParts[index] = grip;
            _resizeLayer.Children.Add(grip);
        }
        _runtime = new GlassShellRuntime(_owner, View, QueuePageRefresh);
        _runtime.AccountRequested += OnAccountRequested;
        View.ThemeToggleRequested += OnThemeToggle;
        View.MinimizeRequested += OnMinimize;
        View.CloseRequested += OnClose;
        View.DragRequested += OnDrag;
        View.RegionsChanged += OnRegionsChanged;
        View.PageContentReleased += OnContentReleased;
        View.NavDownload.MouseEnter += PrepareResources;
        View.NavFavorites.MouseEnter += PrepareResources;
        View.WorkspaceSurface.MouseWheel += OnWorkspaceGutterWheel;
        View.SplashFinished += (_, _) => OnStartupInterfaceShown();
        View.FarewellOverlayFade += OnFarewellOverlayFade;
        // From the splash's first frame the blur is shown through its shapes (each carries its own fade).
        View.SplashStarted += (_, _) => _backdropPresence?.Snap(1);
        _preferredMinimum = new Size(_owner.MinWidth, _owner.MinHeight);
        _owner.StateChanged += OnWindowStateChanged;
        _owner.PreviewMouseDown += OnInteractiveInput;
        _owner.PreviewKeyDown += OnInteractiveInput;
        _owner.PreviewMouseWheel += OnInteractiveInput;
        _owner.IsVisibleChanged += OnWindowVisibilityChanged;
        _owner.LocationChanged += OnWindowLocationChanged;
        _owner.DpiChanged += OnWindowDpiChanged;
        if (_startupPreload)
        {
            GlassStartupPreload.Begin();
            // The first-run guide (when it has something to show) holds the splash for its pages.
            _onboarding = GlassOnboardingFlow.Create(_owner, View);
            View.BeginSplash(skipIntro: Settings.Get<bool>("UiSkipWindowAnimations"));
        }
        _owner.Loaded += OnLoaded;
        _owner.SizeChanged += OnSizeChanged;
        _owner.Closed += OnClosed;
        _owner.Activated += OnActivated;
        // Loaded chooses desktop Acrylic or launcher wallpaper after the real HWND and layout exist.
        if (_owner.IsLoaded) OnLoaded(_owner, new RoutedEventArgs());
    }
    internal static void EnsureContentPortal(UIElement content, ContentControl target) {
        if (ReferenceEquals(target.Content, content)) return;
        Detach(content);
        target.Content = content;
    }
    private static void Detach(UIElement element) {
        // ContentControls/Viewboxes can insert a template/container visual. Remove from the real logical owner first.
        if (element is FrameworkElement logicalElement) {
            switch (logicalElement.Parent) {
                case Panel logicalPanel: logicalPanel.Children.Remove(element); return;
                case Decorator logicalDecorator when logicalDecorator.Child == element: logicalDecorator.Child = null; return;
                case ContentControl logicalControl when logicalControl.Content == element: logicalControl.Content = null; return;
                case ContentPresenter logicalPresenter when logicalPresenter.Content == element: logicalPresenter.Content = null; return;
            }
        }
        DependencyObject? parent = VisualTreeHelper.GetParent(element);
        switch (parent) {
            case Panel panel: panel.Children.Remove(element); break;
            case Decorator decorator when decorator.Child == element: decorator.Child = null; break;
            case ContentPresenter presenter when presenter.Content == element: presenter.Content = null; break;
            case ContentControl control when control.Content == element: control.Content = null; break;
            default:
                if (element is FrameworkElement { Parent: ContentControl logical } && logical.Content == element) logical.Content = null;
                break;
        }
    }

    private void OnLoaded(object? sender, RoutedEventArgs args) {
        // Window-wide opacity would tint the native backing HWND and recreate layered-window artifacts.
        _owner.Opacity = 1;
        UpdateWorkArea();
        if (_backdrop is null && _owner.GlassPreviewState is null) {
            GlassMaterial.SetDesktopBackdropEnabled(_owner, true);
            _backdrop = GlassWindowBackdrop.Attach(_owner, new GlassBackdropOptions {
                UseDarkTheme = ModTheme.IsDarkTheme,
                ManageWindowRegion = false,
                EnableExperimentalWin10Backdrop = true,
                DarkFallbackColor = Color.FromRgb(24, 24, 24),
                RegionsForClientSize = View.GetDesktopBackdropRegions
            });
            _backdrop.StatusChanged += OnBackdropChanged;
            _backdrop.DiagnosticChanged += OnBackdropDiagnosticChanged;
            // Keep the native host hidden before the first splash shape has been positioned.
            if (View.HoldsBackdrop) _backdrop.SetPresence(0);
            if (_performance) _backdrop.SetPresence(0);
            _backdropPresence = new PCLLF.Wpf.Motion.SpringMotion(View, _backdrop.Presence, value => _backdrop?.SetPresence(_performance ? 0 : value),
                new PCLLF.Wpf.Motion.SpringParameters(.45, 1));
            OnBackdropChanged(_backdrop, EventArgs.Empty);
            OnBackdropDiagnosticChanged(_backdrop, EventArgs.Empty);
        }
        UpdateVideoWallpaperActivity();
        Refresh();
        if (_startupPreload && !View.IsSplashing && !View.HoldsBackdrop) OnStartupInterfaceShown();
        if (CanRenderWindow && !_owner.IsBackgroundSleeping) _refreshTimer.Start();
    }

    private void OnStartupInterfaceShown() {
        RevealBackdrop();
        if (!_startupPreload) return;
        // The guide's tour and greeting come first; the automatic dialogs wait until it is over.
        if (_onboarding is { IsRunning: true } guide) {
            guide.Finished += ReleaseStartupDialogs;
            guide.OnInterfaceShown();
            return;
        }
        ReleaseStartupDialogs();
    }

    internal void ShowClassicSwitchIntroduction() {
        if (_disposed || _onboarding is not null) return;
        _onboarding = GlassOnboardingFlow.Create(_owner, View);
        _onboarding?.OnInterfaceShown();
    }

    private void ReleaseStartupDialogs() {
        // Render the unobstructed workspace before the background threads enqueue their dialogs.
        _owner.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => {
            if (!_disposed) GlassStartupPreload.MarkInterfaceShown();
        }));
    }

    internal UIElement ResizeGrip(int index) => _resizeParts[index];

    private void OnThemeToggle(object? sender, EventArgs args) => FormMain.ToggleLauncherColorMode();

    internal bool TryRefreshTheme(bool dark, Action apply)
    {
        if (!_attached || _disposed || ModTheme.IsDarkTheme == dark) return false;
        apply();
        Refresh(forcePreferences: true);
        return true;
    }

    private void OnMinimize(object? sender, EventArgs args) => _owner.WindowState = WindowState.Minimized;
    private readonly Dictionary<UIElement, (Brush? Original, Brush Fading, double Opacity)> _closingMasks = new();
    private bool _closingVisuals;

    // An approved close owns its last complete video frame. Preserve existing clip masks and
    // restore them if the close is cancelled. No per-frame rebuilding of overlay brushes.
    private void OnFarewellOverlayFade(double fade) {
        if (_disposed) return;
        if (!_closingVisuals && View.IsClosing) {
            _closingVisuals = true;
            _refreshTimer.Stop();
            UpdateVideoWallpaperActivity();
            RefreshAudioVisualization();
            ModTheme.RefreshDecorations();
        } else if (_closingVisuals && !View.IsClosing) {
            _closingVisuals = false;
            foreach (var (element, state) in _closingMasks) {
                if (element.OpacityMask == state.Fading)
                    element.SetCurrentValue(UIElement.OpacityMaskProperty, state.Original);
            }
            _closingMasks.Clear();
            ModTheme.RefreshDecorations();
            UpdateWindowActivity();
            return;
        }
        if (!_closingVisuals) return;
        double opacity = 1 - Math.Clamp(fade, 0, 1);
        Fade(_root);
        Fade(_contentLayer);

        void Fade(Panel parent) {
            for (int i = 0; i < parent.Children.Count; ++i) {
                var layer = parent.Children[i];
                if (ReferenceEquals(layer, View) || ReferenceEquals(layer, _contentLayer)) continue;
                if (!_closingMasks.TryGetValue(layer, out var entry)) {
                    var original = layer.OpacityMask;
                    Brush fading = original?.CloneCurrentValue() ?? new SolidColorBrush(Colors.Black);
                    _closingMasks[layer] = entry = (original, fading, fading.Opacity);
                    layer.SetCurrentValue(UIElement.OpacityMaskProperty, fading);
                }
                entry.Fading.Opacity = opacity * entry.Opacity;
            }
        }
    }

    private void OnClose(object? sender, EventArgs args) {
        if (!View.IsClosing) _owner.EndProgram(true);
    }
    private void OnDrag(object? sender, EventArgs args) {
        if (Mouse.LeftButton != MouseButtonState.Pressed) return;
        try { _owner.DragMove(); }
        catch (InvalidOperationException) { }
    }

    private void OnRegionsChanged(object? sender, EventArgs args) {
        RefreshRegions((args as GlassLauncherView.SurfaceChange)?.Regions);
        if (!View.IsClosing) UpdateToastPlacement();
    }

    internal void UpdateGameActivity() {
        if (_disposed) return;
        UpdateVideoWallpaperActivity();
        RefreshAudioVisualization();
        _lastInteraction = Environment.TickCount64;
        if (_owner.IsBackgroundSleeping) {
            _refreshTimer.Stop();
            _music?.CloseCard(immediate: true);
        }
        else if (CanRenderWindow && _owner.IsLoaded) {
            _refreshTimer.Start();
            Refresh();
        }
    }

    private PCLLF.Wpf.Motion.SpringMotion? _backdropPresence;
    private bool _revealQueued;

    // Minimizing hides the native blur at once; restoring brings the interface back first and fades the blur in after
    // it (Windows would otherwise show the separate backdrop window before WPF has redrawn the content).
    private void OnWindowLocationChanged(object? sender, EventArgs args) => QueueWorkAreaCheck();
    private void OnWindowDpiChanged(object sender, DpiChangedEventArgs args) => QueueWorkAreaCheck();
    internal void BackendChanged() => _modalEffects?.BackendChanged();

    private void QueueWorkAreaCheck()
    {
        if (_disposed || !_owner.IsLoaded || !CanRenderWindow || _owner.GlassPreviewState is not null ||
            _workAreaCheck?.Status == DispatcherOperationStatus.Pending) return;
        _workAreaCheck = _owner.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            _workAreaCheck = null;
            UpdateWorkArea();
        }));
    }

    internal static (Size MinSize, double RailAllowance) FitWorkArea(Size preferred, Size available)
    {
        double allowance = available.Width >= preferred.Width + LeftOverhangAllowance ? LeftOverhangAllowance : 0;
        double minWidth = allowance > 0 ? preferred.Width + allowance : Math.Min(preferred.Width, 810);
        return (new Size(Math.Min(minWidth, available.Width), Math.Min(preferred.Height, available.Height)), allowance);
    }

    private void UpdateWorkArea()
    {
        if (_disposed || _windowResizing || !CanRenderWindow || _owner.GlassPreviewState is not null ||
            !WindowResizer.TryGetMonitorLayout(_owner, out Rect work, out Rect bounds) || work == _lastWorkArea) return;
        _lastWorkArea = work;
        var (minimum, allowance) = FitWorkArea(_preferredMinimum, work.Size);
        double delta = allowance - View.LeftExpansionAllowance;
        bool wasSaveable = _owner.IsSizeSaveable;
        _owner.IsSizeSaveable = false;
        try
        {
            View.SetRailExpansionAvailable(allowance > 0);
            View.SetLeftExpansionAllowance(allowance);
            _owner.MinWidth = minimum.Width;
            _owner.MinHeight = minimum.Height;
            if (_owner.WindowState != WindowState.Normal) return;
            double width = Math.Clamp(bounds.Width + delta, minimum.Width, work.Width);
            double height = Math.Clamp(bounds.Height, minimum.Height, work.Height);
            double left = Math.Clamp(bounds.Left - delta, work.Left, Math.Max(work.Left, work.Right - width));
            double top = Math.Clamp(bounds.Top, work.Top, Math.Max(work.Top, work.Bottom - height));
            _owner.Width = width;
            _owner.Height = height;
            _owner.Left += left - bounds.Left;
            _owner.Top += top - bounds.Top;
        }
        finally { _owner.IsSizeSaveable = wasSaveable; }
    }

    private void OnWindowStateChanged(object? sender, EventArgs args) => UpdateWindowActivity();
    private void OnWindowVisibilityChanged(object sender, DependencyPropertyChangedEventArgs args) => UpdateWindowActivity();

    private void UpdateWindowActivity()
    {
        if (_disposed) return;
        bool visible = CanRenderWindow;
        UpdateVideoWallpaperActivity();
        RefreshAudioVisualization();
        if (!visible)
        {
            _music?.CloseCard(immediate: true);
            _refreshTimer.Stop();
            _backdropPresence?.Snap(0);
            return;
        }
        QueueWorkAreaCheck();
        if (!_owner.IsBackgroundSleeping && _owner.IsLoaded && !_refreshTimer.IsEnabled) { Refresh(); _refreshTimer.Start(); }
        if (!View.HoldsBackdrop) RevealBackdrop();
    }

    // Waits for two rendered frames of the interface, then fades the native blur in.
    private void RevealBackdrop() {
        if (_backdrop is null || _backdropPresence is null || _revealQueued) return;
        _revealQueued = true;
        int frames = 0;
        EventHandler? onFrame = null;
        onFrame = (_, _) => {
            if (++frames < 2) return;
            System.Windows.Media.CompositionTarget.Rendering -= onFrame;
            _revealQueued = false;
            if (_disposed || View.HoldsBackdrop || _owner.WindowState == WindowState.Minimized) return;
            _backdropPresence.Retarget(1, !PCLLF.Wpf.Motion.MotionPreferences.AllowsAnimation);
        };
        System.Windows.Media.CompositionTarget.Rendering += onFrame;
    }
    private void RefreshRegions(IReadOnlyList<GlassWindowRegion>? surfaces = null) {
        if (View.ActualWidth <= 0 || View.ActualHeight <= 0) return;
        // Both HWNDs reserve the motion envelope only during the spring. At rest the
        // blur HWND must also clear the empty strip so clicks can reach other apps.
        surfaces ??= View.GetSurfaceRegions();
        _backdrop?.SetRegions(View.GetDesktopBackdropRegions(View.RenderSize, surfaces), reserveLeftInset: View.ReserveRailInset);
        if (View.IsClosing) return;
        var hitRegions = new List<GlassWindowRegion>(surfaces.Count + _resizeParts.Length);
        foreach (var surface in View.GetWindowHitRegions(surfaces))
            hitRegions.Add(surface with { CornerRadius = 0 });
        _resizeLayer.Visibility = surfaces.Count >= 2 ? Visibility.Visible : Visibility.Collapsed;
        if (surfaces.Count < 2) {
            _windowRegion?.SetRegions(hitRegions);
            return;
        }
        Rect rail = surfaces[0].Bounds, body = surfaces[1].Bounds;
        Rect controls = surfaces.Count > 2 ? surfaces[2].Bounds : Rect.Empty;
        // The account card under the rail shares its left edge: the grips run along both, down to the window's foot.
        if (surfaces.Count > GlassLauncherView.AccountRegionIndex) rail.Union(surfaces[GlassLauncherView.AccountRegionIndex].Bounds);
        UpdateResizeGrips(rail, body, controls, hitRegions);
        _windowRegion?.SetRegions(hitRegions);
    }
    private void UpdateResizeGrips(Rect rail, Rect body, Rect controls, List<GlassWindowRegion> hitRegions) {
        if (_resizeParts[0] is null) return;
        const double corner = 12, edge = 8, controlsCorner = 6;
        double outerRight = Math.Max(body.Right, View.ActualWidth);
        double outerBottom = Math.Max(body.Bottom, View.ActualHeight);
        double rightEdgeTop = Math.Max(body.Top + corner, controls.IsEmpty ? body.Top : controls.Bottom);
        double topEdgeRight = controls.IsEmpty ? body.Right - corner : Math.Min(body.Right - corner, controls.Left - 4);
        ReadOnlySpan<Rect> bounds = [
            new(body.Left + corner, body.Bottom - edge, Math.Max(0, body.Width - 2 * corner), outerBottom - body.Bottom + edge),
            new(rail.Left, rail.Top + 36, edge, Math.Max(0, rail.Height - 72)),
            new(rail.Left, rail.Bottom - corner, corner, corner),
            new(rail.Left, rail.Top, corner, corner),
            new(body.Right - edge, rightEdgeTop, outerRight - body.Right + edge, Math.Max(0, body.Bottom - corner - rightEdgeTop)),
            new(body.Right - corner, body.Bottom - corner, outerRight - body.Right + corner, outerBottom - body.Bottom + corner),
            !controls.IsEmpty
                ? new(controls.Right - controlsCorner, controls.Top, controlsCorner, controlsCorner)
                : new(body.Right - corner, body.Top, corner, corner),
            new(body.Left + corner, body.Top, Math.Max(0, topEdgeRight - (body.Left + corner)), edge)
        ];
        for (int index = 0; index < bounds.Length; index++) {
            Rect box = bounds[index]; FrameworkElement grip = _resizeParts[index];
            if (Canvas.GetLeft(grip) != box.Left) Canvas.SetLeft(grip, box.Left);
            if (Canvas.GetTop(grip) != box.Top) Canvas.SetTop(grip, box.Top);
            if (grip.Width != box.Width) grip.Width = box.Width;
            if (grip.Height != box.Height) grip.Height = box.Height;
            // The three left grips are already covered by the animation envelope.
            if (index is >= 1 and <= 3 && View.ReserveRailInset) continue;
            if (box.Width > 0 && box.Height > 0) hitRegions.Add(new GlassWindowRegion(box, 0));
        }
    }
    internal void SetMaterialDensity(double opacity) {
        GlassMaterial.SetOpacityMultiplier(_root, Math.Clamp(opacity, 0, 1));
    }
    internal void SetWindowResizing(bool resizing) {
        if (_disposed || _windowResizing == resizing) return;
        _windowResizing = resizing;
        _modalEffects?.SetWindowResizing(resizing);
        UpdateVideoWallpaperActivity();
        GlassMaterial.SetDeferWallpaperBlur(_root, resizing);
        if (!resizing) {
            // Apply a different monitor's work area once, after the pointer releases the grip.
            QueueWorkAreaCheck();
            _nextWallpaperRefresh = 0;
            _owner.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => {
                if (_disposed || _windowResizing) return;
                Refresh();
                _modalEffects?.RefreshSnapshot();
            }));
        }
    }
    private void OnSizeChanged(object sender, SizeChangedEventArgs args) {
        RefreshRegions();
        if (_windowResizing) return;
        _nextWallpaperRefresh = 0;
        _modalEffects?.RefreshSnapshot();
    }
    private void OnActivated(object? sender, EventArgs args) {
        _lastInteraction = Environment.TickCount64;
        if (_refreshTimer.Interval > TimeSpan.FromMilliseconds(200)) {
            _refreshTimer.Interval = TimeSpan.FromMilliseconds(200);
            QueuePageRefresh();
        }
        RefreshRegions();
    }
    private void OnClosed(object? sender, EventArgs args) => Dispose();

    public void Dispose() {
        if (_disposed) return;
        _disposed = true;
        View.FarewellOverlayFade -= OnFarewellOverlayFade;
        _closingMasks.Clear();
        _onboarding?.Dispose();
        _wallpaperImage = null;
        _wallpaperSource = null;
        _systemWallpaper = null;
        ClearSystemWallpaper();
        GlassCommandChrome.SetToolTipScrollTracking(_root, false);
        _visualizer?.Update(false, false, GlassAudioVisualizer.SpectrumStyle.Bars);
        _music?.CloseCard(immediate: true);
        _owner.PreviewMouseDown -= OnMusicOutsideClick;
        _modalView?.RemoveHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler(OnModalAction));
        _modalEffects?.Dispose();
        if (_backdrop is not null) {
            _backdrop.StatusChanged -= OnBackdropChanged;
            _backdrop.DiagnosticChanged -= OnBackdropDiagnosticChanged;
            _backdrop.Dispose();
        }
        _windowRegion?.Dispose();
        _refreshTimer.Stop(); _refreshTimer.Tick -= OnRefreshTick;
        if (_appToolTipResources is { } resources) {
            if (_hadOriginalAppToolTip) resources[typeof(ToolTip)] = _originalAppToolTip;
            else resources.Remove(typeof(ToolTip));
        }
        _homePage?.Dispose();
        _agentSettings?.Dispose();
        foreach (GlassResourceBrowserPage browser in _downloadBrowsers.Values) browser.Dispose();
        _favoritesBrowser?.Dispose();
        foreach (GlassResourceDetailPage details in _resourceDetails.Values) details.Dispose();
        _instanceSelection?.Dispose();
        foreach (GlassLocalResourcesPage page in _localResources.Values) page.Dispose();
        _help?.Dispose();
        _schematicManager?.Dispose();
        _worldExplorer?.Dispose();
        _javaCatalogue?.Dispose();
        _instanceJava?.Leave();
        CloseMultiplayer();
        _updatePage?.Dispose();
        _personalizationPage?.Dispose();
        _directMessage?.Dispose();
        _directMessage = null;
        _accountWorkspace?.Dispose();
        foreach (var action in _extraButtons) action.Dispose();
        _extraButtons.Clear();
        _extraLift?.Dispose();
        if (_extraActions is { } actions) actions.SizeChanged -= OnToastObstacleSizeChanged;
        if (_musicButton is { } musicButton) musicButton.View.SizeChanged -= OnToastObstacleSizeChanged;
        if (_music is { } music) music.Card.SizeChanged -= OnMusicOverlaySizeChanged;
        View.MusicDock.SizeChanged -= OnMusicOverlaySizeChanged;
        if (_toasts is { } toasts) { toasts.SizeChanged -= OnToastObstacleSizeChanged; toasts.Dispose(); }
        _runtime?.Dispose();
        if (_runtime is not null) _runtime.AccountRequested -= OnAccountRequested;
        View.ThemeToggleRequested -= OnThemeToggle;
        View.MinimizeRequested -= OnMinimize; View.CloseRequested -= OnClose;
        View.DragRequested -= OnDrag;
        View.RegionsChanged -= OnRegionsChanged;
        View.PageContentReleased -= OnContentReleased;
        View.NavDownload.MouseEnter -= PrepareResources;
        View.NavFavorites.MouseEnter -= PrepareResources;
        View.WorkspaceSurface.MouseWheel -= OnWorkspaceGutterWheel;
        _owner.StateChanged -= OnWindowStateChanged;
        _owner.PreviewMouseDown -= OnInteractiveInput;
        _owner.PreviewKeyDown -= OnInteractiveInput;
        _owner.PreviewMouseWheel -= OnInteractiveInput;
        _owner.IsVisibleChanged -= OnWindowVisibilityChanged;
        _owner.LocationChanged -= OnWindowLocationChanged;
        _owner.DpiChanged -= OnWindowDpiChanged;
        if (_workAreaCheck?.Status == DispatcherOperationStatus.Pending) _workAreaCheck.Abort();
        _workAreaCheck = null;
        GlassVideoWallpaper.ReleaseWindow();
        // Only the preference is shared. Drop the retired workbench's active rendering state.
        PCLLF.Wpf.Motion.MotionPreferences.SetProfile(PCLCS.VisualProfiles.Default);
        GlassPerformance.Enabled = false;
        if (_startupPreload) GlassStartupPreload.Cancel();
        _backdropPresence?.Dispose();
        View.Dispose();
        _owner.Loaded -= OnLoaded; _owner.SizeChanged -= OnSizeChanged;
        _owner.Closed -= OnClosed; _owner.Activated -= OnActivated;
    }
}

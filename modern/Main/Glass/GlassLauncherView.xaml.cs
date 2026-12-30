// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PCLLF.Wpf.Motion;
using WindowMotion = PCL.WindowMotion;

namespace PCLLF.Wpf.Glass;

/// <summary>Native visual shell; all launcher operations are supplied by its owner.</summary>
public partial class GlassLauncherView : UserControl, IDisposable
{
    internal static readonly DependencyProperty PreventWindowDragProperty = DependencyProperty.RegisterAttached(
        "PreventWindowDrag", typeof(bool), typeof(GlassLauncherView), new PropertyMetadata(false));

    internal const double TransitionFrameCap = 1 / 40d;
    private GlassLauncherViewState _state = new();
    private bool _stateApplied, _stateSnapMotion;
    private bool _updatingState;
    private bool _layoutPending;
    private bool _disposed;
    private bool _keyboardInteraction;
    private readonly WindowMotion _splashDeadline = new(), _closeDeadline = new();

    public event EventHandler StartRequested;
    public event EventHandler CancelRequested;
    public event EventHandler SelectInstanceRequested;
    public event EventHandler InstanceSettingsRequested;
    public event EventHandler AccountRequested;
    public event EventHandler ThemeToggleRequested;
    public event EventHandler MinimizeRequested;
    public event EventHandler CloseRequested;
    public event EventHandler RecentWorldRequested;
    public event EventHandler BackRequested;
    public event EventHandler DragRequested;
    public event EventHandler RegionsChanged;
    public event Action<bool> DependencyCheckChanged;
    public event Action<bool> AutoFillChanged;
    public event Action<bool> ShowLaunchLogChanged;
    public event Action<int> NavigationRequested;
    internal event Action<UIElement> PageContentReleased;

    /// <summary>True while a page transition, rail expansion or entrance cascade is playing; owners can defer heavy refreshes.</summary>
    public bool IsTransitioning => _pageMotion.IsRunning || _homeMotion.IsRunning || _railExpandMotion.IsRunning ||
        _sidebarLeaving || _sidebarFlipMotion?.IsRunning == true || _columnMotion?.IsRunning == true ||
        _workspaceMotion?.IsRunning == true || StaggeredEntrance.IsPlaying;
    /// <summary>True between a section change and the arrival of that section's page; the current page should stay as displayed.</summary>
    public bool IsAwaitingSection => _titlesPending;
    internal bool IsAwaitingPageContent => _awaitingPageContent;

    private bool ShouldSnapMotion => _state.ReduceMotion || !IsLoaded || _keyboardInteraction;
    internal bool AnimateInnerPageChanges => !ShouldSnapMotion;

    public GlassLauncherView()
    {
        InitializeComponent();
        _railLabels = [RailBrandText, NavLaunchText, NavDownloadText, NavFavoritesText, NavLinkText,
            NavSettingsText, NavOtherText, RailToggleText, AccountNameText];
        foreach (var label in _railLabels) label.RenderTransform = new TranslateTransform();
        // The rail and account card own separate reveal clips and input bounds.
        FrameworkElement[] targets = [NavSelectionPresentation, NavLaunch, NavDownload, NavFavorites, NavLink,
            NavSettings, NavOther, RailToggleButton];
        _railButtonClips = targets.Select(element => (element, new RectangleGeometry { RadiusX = 8, RadiusY = 8 })).ToArray();
        InitializeAmbient();
        InitializeAccountCard();
#if !OFFICIAL_RELEASE
        DevelopmentBaseline.Text = LauncherText.Get("基线版本") + " " + global::PCL.ModBase.ReleaseBaselineVersion;
        var stamp = typeof(GlassLauncherView).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "PCL.DevelopmentBuildUtc")?.Value;
        if (DateTimeOffset.TryParseExact(stamp, "yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var built))
            DevelopmentBuildTime.Text = LauncherText.Get("构建于") + " " + built.ToLocalTime().ToString("yyyy.MM.dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        DevelopmentMark.Visibility = Visibility.Visible;
#endif
        SecondarySurface.RenderTransform = new TransformGroup { Children = { _secondaryWidthScale, _sidebarFlipOffset, _secondaryShift } };
        SecondaryContent.RenderTransformOrigin = new Point(.5, .42);
        SecondaryContent.RenderTransform = new TransformGroup { Children = { _secondaryContentUnstretch, _sidebarFlipScale } };
        AccountSideSurface.RenderTransform = new TransformGroup { Children = { _secondaryWidthScale, AccountSideTranslation } };
        AccountSideHost.RenderTransform = _accountContentUnstretch;
        MainColumn.RenderTransform = _mainColumnWidthOffset;
        AccountMethodLock.Data = Geometry.Parse(global::PCL.PageInstanceLogin.LockGlyph);
        SidebarScroller.Style = (Style)global::PCL.GlassPageResources.GetSharedResources()["GlassPresentationScrollViewer"];
        SidebarScroller.SetResourceReference(Control.ForegroundProperty, "GlassSecondaryTextBrush");
        _surfaceMaskHost = MainSurface;
        _expansionMotion = new SpringMotion(this, 0, ApplyExpansion, MotionTokens.Spatial);
        _railMotion = new SpringMotion(this, 0, ApplyRail, MotionTokens.Spatial);
        _railExpandMotion = new SpringMotion(this, 0, ApplyRailExpansion, RailExpandSpring);
        _navigationMotion = new SpringMotion(this, 0, value => NavigationTranslation.Y = value, MotionTokens.Reveal);
        _navSelectionFade = new SpringMotion(this, 1, value => NavSelection.Opacity = Math.Clamp(value, 0, 1), MotionTokens.Reveal);
        _sidebarSelectionMotion = new SpringMotion(this, 0, value => SidebarSelectionTranslation.Y = value, SelectionSpring);
        // The sidebar list fades out softly at its top and bottom edges while it can scroll, like the page content.
        SideRail.Child = null;
        SideRail.Child = new ScrollEdgeFade(SidebarScroller, 36, 36);
        // Transitions pause rather than skip when the UI thread stalls (page construction, list loading).
        _sidebarSelectionMotion.MaxFrameSeconds = TransitionFrameCap;
        _accountMotion = new SpringMotion(this, 0, ApplyAccountPopover, MotionTokens.Reveal);
        _homeMotion = new SpringMotion(this, 1, ApplyHomeTransition, MotionTokens.Reveal);
        _currentPage = new PageSlot(PageContent);
        _alternatePage = new PageSlot(AlternatePageContent);
        _pageMotion = new SpringMotion(this, 1, ApplyPageTransition, PageSpring) { MaxFrameSeconds = TransitionFrameCap };
        _titleMotion = new SpringMotion(this, 0, ApplyTitleTransition, MotionTokens.Reveal);
        _optionsMotion = new SpringMotion(this, 1, ApplyOptionsAvailability, MotionTokens.Reveal);
        Loaded += OnLoaded;
        // Start the splash in the same pass the view loads (after OnLoaded has the logo), so the first frame the window
        // shows is already the splash; if layout is not ready yet, try again right after it.
        Loaded += (_, _) =>
        {
            StartSplash();
            if (_splashRequested) Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() => {
                StartSplash();
                if (_splashRequested) AbortSplash();
            }));
        };
        Unloaded += OnUnloaded;
        IsVisibleChanged += OnViewIsVisibleChanged;
        SizeChanged += OnSizeChanged;
        MainSurface.SizeChanged += OnSurfaceGeometryChanged;
        NavigationSurface.SizeChanged += OnRailSizeChanged;
        AccountCardSurface.SizeChanged += OnRailSizeChanged;
        BodyFrame.SizeChanged += OnSurfaceGeometryChanged;
        BodyContentRoot.SizeChanged += OnSurfaceGeometryChanged;
        AuxiliaryCards.SizeChanged += OnLaunchCardSizeChanged;
        PrimaryCard.SizeChanged += OnLaunchCardSizeChanged;
        WindowControlsSurface.SizeChanged += OnSurfaceGeometryChanged;
        WindowControlsWallpaperFrost.SizeChanged += OnSurfaceGeometryChanged;
        PreviewKeyDown += OnPreviewKeyDown;
        PreviewMouseDown += OnPreviewMouseDown;
        UpdateRailToolTips();
        ApplySidebarLayout();
        SetState(_state);
    }

    public void SetState(GlassLauncherViewState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        bool snapMotion = state.ReduceMotion || !IsLoaded || _keyboardInteraction;
        if (_stateApplied && _state == state && _stateSnapMotion == snapMotion &&
            DependencyCheckBox.IsChecked == state.DependencyCheckEnabled && AutoFillCheckBox.IsChecked == state.AutoFillEnabled &&
            LaunchLogCheckBox.IsChecked == state.ShowLaunchLog)
        {
            ApplyPalette(state.UseDarkText);
            return;
        }
        bool identityChanged = !_stateApplied || state.AccountName != _state.AccountName || state.AccountMethod != _state.AccountMethod ||
            state.AccountMethodLocked != _state.AccountMethodLocked ||
            state.AccountPictureKey != _state.AccountPictureKey || state.AccountUuid != _state.AccountUuid;
        bool avatarChanged = identityChanged || !ReferenceEquals(state.AccountAvatar, _state.AccountAvatar);
        bool launchChanged = !_stateApplied || state.IsLaunching != _state.IsLaunching;
        _stateApplied = true;
        _stateSnapMotion = snapMotion;
        bool optionsAvailabilityChanged = _state.LaunchOptionsAvailable != state.LaunchOptionsAvailable;
        bool homeChanged = _state.IsHome != state.IsHome;
        bool navigationChanged = _state.SelectedNavigationId != state.SelectedNavigationId;
        bool titleChanged = _state.CanGoBack != state.CanGoBack;
        bool layoutDirty = homeChanged || navigationChanged ||
            _state.IsLaunching != state.IsLaunching ||
            _state.HasInstance != state.HasInstance ||
            _state.LaunchOptionsAvailable != state.LaunchOptionsAvailable ||
            _state.RecentWorldAvailable != state.RecentWorldAvailable ||
            _state.ReduceMotion != state.ReduceMotion ||
            string.IsNullOrWhiteSpace(_state.LaunchStatus) != string.IsNullOrWhiteSpace(state.LaunchStatus) ||
            string.IsNullOrWhiteSpace(_state.InstanceDescription) != string.IsNullOrWhiteSpace(state.InstanceDescription);
        if (navigationChanged && _workspaceOpen)
            SetAccountWorkspaceOpen(false);
        if (navigationChanged && !state.IsHome && !_state.IsHome && !ShouldSnapMotion)
            HoldTitles();
        if (navigationChanged)
            _pageDirection = Array.IndexOf(NavigationOrder, state.SelectedNavigationId) >= Array.IndexOf(NavigationOrder, _state.SelectedNavigationId) ? 1 : -1;
        _state = state;
        if (homeChanged && ActualWidth > 0)
        {
            SetSecondaryColumnWidth(SecondaryWidth(state.IsHome || _workspaceOpen), animate: !ShouldSnapMotion);
        }
        _updatingState = true;
        try
        {
            if (homeChanged)
                _homeMotion.Retarget(state.IsHome ? 1 : 0, ShouldSnapMotion);
            bool sidebarChanged = navigationChanged || homeChanged;
            if (sidebarChanged)
                ClearPendingSidebar();
            if (sidebarChanged || ShouldSnapMotion && (_sidebarLeaving || _sidebarFlipMotion?.IsRunning == true))
                StartSidebarFlip();
            if (titleChanged) _titleMotion.Retarget(state.CanGoBack ? 1 : 0, ShouldSnapMotion);
            ApplyHomeTransition(_homeMotion.Value);
            ApplyTitleTransition(_titleMotion.Value);
            if (!_titlesPending || state.IsHome) ApplyTitles();
            ApplyAccountState(state, identityChanged, avatarChanged, launchChanged);
            ApplyLaunchState(state, optionsAvailabilityChanged);
            ApplyRecentWorldState(state);
            ApplyPalette(state.UseDarkText);
            WorkspaceHint.Text = LauncherText.Get("页面选项");
            SetSelectedNavigation(ShouldSnapMotion);
            if (ShouldSnapMotion)
            {
                _expansionMotion.Snap(_expanded && state.LaunchOptionsAvailable ? 1 : 0);
                _railMotion.Snap(_hasSidebar ? 1 : 0);
                _accountMotion.Snap(_accountOpen ? 1 : 0);
                _homeMotion.Snap(state.IsHome ? 1 : 0);
                if (_columnMotion is { IsRunning: true } widthMotion) widthMotion.Snap(_columnTarget);
                _titleMotion.Snap(state.CanGoBack ? 1 : 0);
                _optionsMotion.Snap(state.LaunchOptionsAvailable ? 1 : 0);
                _pageMotion.Snap(1);
            }
        }
        finally
        {
            _updatingState = false;
        }
        if (layoutDirty) ScheduleLayout();
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Geometry> FrozenGlyphCache = new(StringComparer.Ordinal);
    private static readonly Geometry StopGlyph = GetCachedGlyph("M5,5 H19 V19 H5 Z");

    private static Geometry GetCachedGlyph(string data)
    {
        if (string.IsNullOrWhiteSpace(data)) return null;
        return FrozenGlyphCache.GetOrAdd(data, static raw =>
        {
            try
            {
                Geometry parsed = Geometry.Parse(raw);
                if (parsed.Bounds.IsEmpty) return null;
                if (parsed.CanFreeze) parsed.Freeze();
                return parsed;
            }
            catch (FormatException)
            {
                return null;
            }
        });
    }

    private void ScheduleLayout()
    {
        if (_layoutPending || _disposed) return;
        _layoutPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            _layoutPending = false;
            if (_disposed) return;
            UpdateWorkspaceSize();
            ArrangeHomeDeck();
            SetSelectedNavigation(ShouldSnapMotion);
            SyncSurfaceRegions();
        }));
    }

    private void EnsureAppLogo()
    {
        if (AppLogoImage.Source is null)
        {
            try { AppLogoImage.Source = LoadLogoSource(); }
            catch (Exception error) when (error is System.IO.IOException or InvalidOperationException or NotSupportedException) { }
        }
    }

    private static ImageSource LoadLogoSource() =>
        (ImageSource)Application.LoadComponent(new Uri("/PCLLF.Modern;component/Images/Branding/PCLLF.Logo.xaml", UriKind.Relative));

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_disposed) return;
        UpdatePageComposition();
        global::PCL.AccountCardPictures.Changed += AccountCardPictureChanged;
        if (_accountCardKey is { } key && global::PCL.AccountCardPictures.TryGetCached(key, out var picture) &&
            !ReferenceEquals(AccountCardImage.Source, picture)) SetAccountCardPicture(picture);
        EnsureAppLogo();
        SyncSurfaceRegions();
        ScheduleLayout();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_localRailBackground) _maskBounds = Rect.Empty;
        SetLocalRailBackground(false);
        ReleasePageComposition();
        global::PCL.AccountCardPictures.Changed -= AccountCardPictureChanged;
        WindowControlsBodyBrush.Visual = null;
    }

    private void OnViewIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsLoaded) UpdatePageComposition();
        if (IsVisible) {
            UpdateWallpaperClip();
        } else {
            StopComposedExit();
            WindowControlsBodyBrush.Visual = null;
        }
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateNavigationRows();
        UpdateWorkspaceSize();
        AccountPopover.HorizontalAlignment = HorizontalAlignment.Left;
        AccountPopover.VerticalAlignment = VerticalAlignment.Bottom;
        SetAccountPopoverMargin(_leftExpansionAllowance);
        AccountPopover.MaxHeight = Math.Max(160, ActualHeight - 40);
        SyncSurfaceRegions();
        ScheduleLayout();
    }

    private void NavigationButton_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || _navigationHoverMotions.ContainsKey(button)) return;
        button.ApplyTemplate();
        _navigationHoverMotions.Add(button, new SpringMotion(button, 0,
            value => ApplyNavigationHover(button, value), MotionTokens.Reveal));
        button.IsEnabledChanged += NavigationButton_IsEnabledChanged;
        UpdateNavigationHover(button, ShouldSnapMotion);
    }

    private void NavigationButton_Unloaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        button.IsEnabledChanged -= NavigationButton_IsEnabledChanged;
        if (_navigationHoverMotions.Remove(button, out SpringMotion motion)) motion.Dispose();
    }

    private void NavigationButton_HoverChanged(object sender, MouseEventArgs e)
    {
        if (sender is Button button) UpdateNavigationHover(button);
    }

    private void NavigationButton_IsEnabledChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is Button button) UpdateNavigationHover(button, true);
    }

    private void OnSurfaceGeometryChanged(object sender, SizeChangedEventArgs e) => SyncSurfaceRegions();
    private void HomeDeck_SizeChanged(object sender, SizeChangedEventArgs e) => ArrangeHomeDeck();
    private void NavigationButtons_SizeChanged(object sender, SizeChangedEventArgs e) => SetSelectedNavigation(ShouldSnapMotion);

    private void ExpandButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_shownSidebar.Home || !_state.IsHome || !_state.LaunchOptionsAvailable) return;
        _expanded = !_expanded;
        ExpandButton.ToolTip = _expanded ? LauncherText.Get("收起启动选项") : LauncherText.Get("更多启动选项");
        AutomationProperties.SetName(ExpandButton, _expanded ? LauncherText.Get("收起启动选项") : LauncherText.Get("展开启动选项"));
        _expansionMotion.Retarget(_expanded ? 1 : 0, ShouldSnapMotion);
    }

    private void LaunchButton_Click(object sender, RoutedEventArgs e)
    {
        if (_state.IsLaunching) CancelRequested?.Invoke(this, EventArgs.Empty);
        else StartRequested?.Invoke(this, EventArgs.Empty);
    }

    private void NavigationButton_Click(object sender, RoutedEventArgs e)
    {
        SetAccountOpen(false);
        SetAccountWorkspaceOpen(false);
        if (sender is Button button && int.TryParse(button.Tag?.ToString(), out int page)) NavigationRequested?.Invoke(page);
    }

    private void AccountButton_Click(object sender, RoutedEventArgs e)
    {
        var request = new System.ComponentModel.CancelEventArgs();
        AccountRequested?.Invoke(this, request);
        if (request.Cancel) return;
        // With a full account workspace supplied by the shell, the avatar opens that page instead of the small popover.
        if (HasAccountWorkspace)
        {
            SetAccountWorkspaceOpen(!_workspaceOpen);
            return;
        }
        SetAccountOpen(!_accountOpen);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        _keyboardInteraction = true;
        if (e.Key == Key.Escape && _workspaceOpen)
        {
            SetAccountWorkspaceOpen(false);
            AccountButton.Focus();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && _accountOpen)
        {
            SetAccountOpenCore(false, true);
            AccountButton.Focus();
            e.Handled = true;
        }
    }

    private void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        _keyboardInteraction = false;
        if (e.OriginalSource is not DependencyObject source) return;
        if (_accountOpen && !IsWithin(source, AccountPopover) && !IsWithin(source, AccountButton)) SetAccountOpen(false);
    }

    private static DependencyObject GetInputParent(DependencyObject item) =>
        item is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(item) : LogicalTreeHelper.GetParent(item);

    private static bool IsWithin(DependencyObject source, DependencyObject ancestor)
    {
        for (DependencyObject item = source; item != null; item = GetInputParent(item))
            if (ReferenceEquals(item, ancestor)) return true;
        return false;
    }

    private void Chrome_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        RequestWindowDrag((DependencyObject)sender, e);
    }

    private void AccountWorkspace_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_workspaceOpen) RequestWindowDrag((DependencyObject)sender, e);
    }

    private void RequestWindowDrag(DependencyObject boundary, MouseButtonEventArgs e)
    {
        if (e.Handled || e.ChangedButton != MouseButton.Left || e.OriginalSource is not DependencyObject source) return;
        for (DependencyObject item = source; item != null && !ReferenceEquals(item, boundary); item = GetInputParent(item))
        {
            if (item is ButtonBase or TextBoxBase or PasswordBox or Selector or RangeBase or Thumb or System.Windows.Documents.Hyperlink ||
                (bool)item.GetValue(PreventWindowDragProperty)) return;
        }
        DragRequested?.Invoke(this, EventArgs.Empty);
        e.Handled = true;
    }

    private void DependencyCheckBox_Changed(object sender, RoutedEventArgs e) { if (!_updatingState) DependencyCheckChanged?.Invoke(DependencyCheckBox.IsChecked == true); }
    private void AutoFillCheckBox_Changed(object sender, RoutedEventArgs e) { if (!_updatingState) AutoFillChanged?.Invoke(AutoFillCheckBox.IsChecked == true); }
    private void LaunchLogCheckBox_Changed(object sender, RoutedEventArgs e) { if (!_updatingState) ShowLaunchLogChanged?.Invoke(LaunchLogCheckBox.IsChecked == true); }
    private void SelectInstanceButton_Click(object sender, RoutedEventArgs e) => SelectInstanceRequested?.Invoke(this, EventArgs.Empty);
    private void InstanceSettingsButton_Click(object sender, RoutedEventArgs e) => InstanceSettingsRequested?.Invoke(this, EventArgs.Empty);
    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => MinimizeRequested?.Invoke(this, EventArgs.Empty);
    private void ThemeToggleButton_Click(object sender, RoutedEventArgs e) => ThemeToggleRequested?.Invoke(this, EventArgs.Empty);
    private void CloseButton_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);
    private void RecentWorldButton_Click(object sender, RoutedEventArgs e) => RecentWorldRequested?.Invoke(this, EventArgs.Empty);

    // The recent world card clips its image backdrop to its rounded outline.
    private void RecentWorldSurface_SizeChanged(object sender, SizeChangedEventArgs e) =>
        RecentWorldSurface.Clip = new RectangleGeometry(new Rect(e.NewSize), 14, 14);

    private void RecentWorldButton_MouseEnter(object sender, MouseEventArgs e) => SetRecentWorldHover(true);
    private void RecentWorldButton_MouseLeave(object sender, MouseEventArgs e) => SetRecentWorldHover(false);

    private void BackButton_Click(object sender, RoutedEventArgs e) => BackRequested?.Invoke(this, EventArgs.Empty);
    private void RailToggleButton_Click(object sender, RoutedEventArgs e) => SetRailExpanded(!_railExpanded);
    private void CloseAccountButton_Click(object sender, RoutedEventArgs e) { SetAccountOpen(false); AccountButton.Focus(); }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        // A closed view (e.g. the workbench left by a shell switch) takes no more input: keyboard, screen readers and
        // UI Automation could otherwise still reach its buttons and drive disposed motions.
        IsEnabled = false;
        IsHitTestVisible = false;
        ReleasePageComposition();
        global::PCL.AccountCardPictures.Changed -= AccountCardPictureChanged;
        LayoutUpdated -= OnRailLayoutUpdated;
        StopSplashFrames();
        CancelAccountCardShuffle();
        ApplySplashAccount(1);
        StopFarewellFrames();
        StopDepthFrames();
        _titleFallback?.Stop();
        _sidebarSwap?.Abort();
        ClearPendingSidebar();
        WindowControlsBodyBrush.Visual = null;
        if (_systemWallpaper is { } system) GlassMaterial.ReleaseWallpaperCache(this, system);
        _systemWallpaper = null;
        SetWallpaperMaterialSource(null);
        WallpaperImage.Source = null;
        WallpaperImage.CacheMode = null;
        WallpaperImage.Effect = null;
        _expansionMotion.Dispose();
        _railMotion.Dispose();
        _railExpandMotion.Dispose();
        _packSplit?.Dispose();
        _downloadPop?.Dispose();
        _navigationMotion.Dispose();
        _navSelectionFade.Dispose();
        _sidebarSelectionMotion.Dispose();
        _accountMotion.Dispose();
        _homeMotion.Dispose();
        _pageMotion.Dispose();
        ReleasePage(_currentPage);
        ReleasePage(_alternatePage);
        _titleMotion.Dispose();
        _optionsMotion.Dispose();
        _sidebarFlipMotion?.Dispose();
        _titleSwapMotion?.Dispose();
        _columnMotion?.Dispose();
        _workspaceMotion?.Dispose();
        foreach (SpringMotion hover in _navigationHoverMotions.Values) hover.Dispose();
        _navigationHoverMotions.Clear();
    }
}

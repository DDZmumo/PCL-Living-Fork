// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;

namespace PCL;

/// <summary>Focuses an in-window dialog without blurring its own text or controls.</summary>
internal sealed class GlassModalEffects : IDisposable {
    private readonly FrameworkElement _background;
    // The layer that is blurred and sampled for the dialog's frost. The shell passes only the main body so the
    // icon rail stays crisp; input to the whole background (rail included) is still withheld while a modal is open.
    private readonly FrameworkElement _blurTarget;
    private readonly FrameworkElement _owner;
    private readonly Border _scrim;
    private readonly Border? _videoOverlay;
    private readonly ImageBrush? _videoBrush;
    private readonly Image? _crashSnapshot;
    private double _bodyOpacity;
    private readonly FrameworkElement _dialog;
    private readonly BlurEffect _blur = new() { Radius = 0, RenderingBias = RenderingBias.Performance, KernelType = KernelType.Gaussian };
    // A light frost: enough to separate the dialog from the page without smearing the whole interface.
    private readonly BitmapCache _blurCache = new() { EnableClearType = false, RenderAtScale = .6 };
    private const double BlurPeak = 6;
    private const double VideoFrostOpacity = .55;
    // Dialog pop: grows from slightly smaller and lower with a soft iOS-like spring; leaves the same way back.
    private readonly ScaleTransform _pop = new(1, 1);
    private readonly TranslateTransform _lift = new();
    private readonly SpringMotion _motion;
    private readonly Effect? _originalEffect;
    private readonly CacheMode? _originalCacheMode;
    private Image? _videoWallpaper;
    private ImageSource? _videoFrost;
    private object? _message;
    private bool _disposed;
    private bool _warning;
    private bool _resizing;
    private bool _backdropActive;
    private bool _capturedBackgroundInput;
    private bool _backgroundWasEnabled, _backgroundWasHitTestVisible;
    private IInputElement? _returnFocus;
    private (FrameworkElement Host, ImageSource Source)? _ownedSnapshot;
    private static readonly Color NeutralScrim = Color.FromRgb(0, 0, 0), WarningScrim = Color.FromRgb(120, 8, 10);
    private readonly SolidColorBrush _scrimBrush = new(NeutralScrim);
    private DispatcherOperation? _snapshotRefresh;
    private static readonly bool ImmediateReport = AppContext.TryGetSwitch("PCLLF.Rendering.ImmediateReport", out bool immediate) && immediate;
    internal Action<string, double>? MeasureStage { get; set; }
    private long BeginStage() => MeasureStage == null ? 0 : Stopwatch.GetTimestamp();
    private void EndStage(string stage, long start) {
        if (start != 0) MeasureStage?.Invoke(stage, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
    }
    private long _backgroundRevision;
    private (Size Size, double X, double Y, long Revision)? _capturedLayout;
    private (Size Size, double X, double Y, long Revision) CaptureLayout() {
        var dpi = VisualTreeHelper.GetDpi(_blurTarget);
        return (_blurTarget.RenderSize, dpi.DpiScaleX, dpi.DpiScaleY, _backgroundRevision);
    }
    internal double Progress => _motion.Value;
    /// <summary>Called with the veil's progress (0–1) on every step, for surfaces outside the body that go under it too.</summary>
    internal Action<double, double>? Companion { get; set; }
    internal bool HasActiveMessage => _message is not null;
    // The workbench already publishes its wallpaper and coordinate host on the common ancestor.
    // Standalone hosts without this material still use the scene snapshot.
    internal bool UseWorkspaceMaterial { get; init; }

    internal GlassModalEffects(FrameworkElement owner, FrameworkElement background, Border scrim, FrameworkElement dialog)
        : this(owner, background, background, scrim, dialog) { }

    internal GlassModalEffects(FrameworkElement owner, FrameworkElement background, FrameworkElement blurTarget, Border scrim, FrameworkElement dialog,
        Border? videoOverlay = null, Image? crashSnapshot = null) {
        _owner = owner; _background = background; _blurTarget = blurTarget; _scrim = scrim; _dialog = dialog;
        _videoOverlay = videoOverlay;
        _crashSnapshot = crashSnapshot;
        _videoBrush = videoOverlay?.Background as ImageBrush;
        if (_videoBrush is not null) {
            _videoBrush.Stretch = Stretch.Fill;
            _videoBrush.ViewportUnits = BrushMappingMode.Absolute;
            _videoOverlay!.SizeChanged += OnVideoSizeChanged;
        }
        _originalEffect = blurTarget.Effect;
        _originalCacheMode = blurTarget.CacheMode;
        _motion = new SpringMotion(owner, 0, Apply, new SpringParameters(.42, .82)); // iOS-style spring: quick, one soft overshoot
        _scrim.Background = _scrimBrush;
        _dialog.Focusable = true;
        FocusManager.SetIsFocusScope(_dialog, true);
        KeyboardNavigation.SetTabNavigation(_dialog, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetControlTabNavigation(_dialog, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetDirectionalNavigation(_dialog, KeyboardNavigationMode.Contained);
        blurTarget.SizeChanged += OnBackgroundSizeChanged;
        if (owner is Window window) window.DpiChanged += OnOwnerDpiChanged;
    }

    internal static bool IsCrashReport(object? message) => message is GlassMessageDialog { Title: "Minecraft 出现错误" };

    internal void SetMessage(object? message) {
        if (_disposed || ReferenceEquals(_message, message)) return;
        long started = BeginStage();
        CancelSnapshotRefresh();
        _message = message;
        if (message is not null) {
            bool warning = GlassModalState.IsWarning(message);
            if (_motion.Value <= .001) _scrimBrush.Color = warning ? WarningScrim : NeutralScrim;
            else if (warning != _warning)
                _scrimBrush.BeginAnimation(SolidColorBrush.ColorProperty, new System.Windows.Media.Animation.ColorAnimation(warning ? WarningScrim : NeutralScrim, TimeSpan.FromMilliseconds(260)) {
                    EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut }
                }, System.Windows.Media.Animation.HandoffBehavior.SnapshotAndReplace);
            if (_motion.Value <= .001) _scrimBrush.BeginAnimation(SolidColorBrush.ColorProperty, null);
            _warning = warning;
            _scrim.Visibility = Visibility.Visible;
            _backdropActive = true;
        }
        // Input ownership changes immediately, independently of the fade/spring endpoint.
        _dialog.IsHitTestVisible = message is not null;
        _scrim.IsHitTestVisible = message is not null;
        if (message is not null) {
            CaptureInput(message);
            UpdateBackdrop();
        }
        else {
            // Drop only our downsampled cache while the dialog still covers the blurred
            // page. Keeping it until the last frame snaps the text back to the pixel grid.
            if (ReferenceEquals(_blurTarget.CacheMode, _blurCache))
                _blurTarget.CacheMode = _originalCacheMode;
            RestoreInput();
        }
        _motion.Retarget(message is null ? 0 : 1);
        EndStage(message == null ? "close" : "open", started);
    }

    internal void SetVideoBackdrop(Image? wallpaper, ImageSource? frost) {
        if (_disposed || ReferenceEquals(_videoWallpaper, wallpaper) && ReferenceEquals(_videoFrost, frost)) return;
        CancelSnapshotRefresh();
        _capturedLayout = null;
        if (!ReferenceEquals(_videoWallpaper, wallpaper)) {
            if (_videoWallpaper is not null) _videoWallpaper.SizeChanged -= OnVideoSizeChanged;
            _videoWallpaper = wallpaper;
            if (wallpaper is not null) wallpaper.SizeChanged += OnVideoSizeChanged;
        }
        _videoFrost = frost;
        if (_backdropActive && _message is not null)
        {
            UpdateBackdrop();
            UpdateCompanion(Math.Clamp(_motion.Value, 0, 1));
        }
    }

    private void UpdateBackdrop() {
        GlassMaterial.SetIgnoreWallpaperHostEffect(_dialog, true);
        GlassMaterial.SetDesktopBackdropEnabled(_dialog, false);
        _dialog.ClearValue(GlassMaterial.AlphaFallbackProperty);
        if (UseWorkspaceMaterial && !IsCrashReport(_message) && (GlassPerformance.Enabled || _videoWallpaper is null)) {
            ReleaseOwnedSnapshot();
            ReleaseCrashSnapshot();
            _dialog.ClearValue(GlassMaterial.WallpaperSourceProperty);
            _dialog.ClearValue(GlassMaterial.WallpaperHostProperty);
            _dialog.ClearValue(GlassMaterial.WallpaperStretchProperty);
            _dialog.ClearValue(GlassMaterial.IgnoreWallpaperHostEffectProperty);
            GlassMaterial.SetAlphaFallback(_dialog, true);
            if (GlassPerformance.Enabled) RestoreBodyEffect();
            else UseLiveBodyBackdrop();
        } else if (_videoWallpaper is { } wallpaper) {
            ReleaseOwnedSnapshot();
            // Use the player's existing blurred texture in both places. A live blur on the body would
            // invalidate the cache of the entire workspace on every video frame.
            RestoreBodyEffect();
            ReleaseCrashSnapshot();
            GlassMaterial.SetWallpaperHost(_dialog, wallpaper);
            GlassMaterial.SetWallpaperSource(_dialog, _videoFrost);
        } else if (IsCrashReport(_message) && (!UseWorkspaceMaterial || ImmediateReport)) {
            UpdateStaticBackdrop();
        } else {
            // Show the dialog and block background input before rasterizing its frost source.
            ReleaseOwnedSnapshot();
            _capturedLayout = null;
            UseLiveBodyBackdrop();
            GlassMaterial.SetWallpaperStretch(_dialog, Stretch.Fill);
            GlassMaterial.SetWallpaperSource(_dialog, null);
            RefreshSnapshot();
        }
        if (_videoBrush is not null) _videoBrush.ImageSource = _videoFrost;
        UpdateVideoOverlay(Math.Clamp(_motion.Value, 0, 1));
        AlignVideoOverlay();
    }

    private void UpdateStaticBackdrop() {
        long started = BeginStage();
        ImageSource? snapshot = Snapshot();
        _capturedLayout = snapshot is null ? null : CaptureLayout();
        ReleaseOwnedSnapshot();
        FrameworkElement host = _blurTarget;
        GlassMaterial.SetWallpaperStretch(_dialog, Stretch.Fill);
        if (IsCrashReport(_message) && _crashSnapshot is not null && snapshot is not null) {
            // The workspace can continue to change behind a long report. Blur a single still instead
            // of invalidating the entire live body whenever its controls animate or update.
            RestoreBodyEffect();
            if (_crashSnapshot.Source is null) _bodyOpacity = _blurTarget.Opacity;
            _crashSnapshot.Source = snapshot;
            PCLLF.Wpf.Glass.UiEffects.UpdateSnapshot(_crashSnapshot, _blur);
            _crashSnapshot.Visibility = Visibility.Visible;
            _blurTarget.SetCurrentValue(UIElement.OpacityProperty, 0d);
            host = _crashSnapshot;
            GlassMaterial.SetWallpaperHost(_dialog, host);
        } else {
            UseLiveBodyBackdrop();
        }
        if (snapshot is not null) _ownedSnapshot = (host, snapshot);
        GlassMaterial.SetWallpaperSource(_dialog, snapshot);
        EndStage("static", started);
    }

    private void ReleaseOwnedSnapshot() {
        if (_ownedSnapshot is not { } snapshot) return;
        _ownedSnapshot = null;
        GlassMaterial.SetWallpaperSource(_dialog, null);
        // The wallpaper cache belongs to a persistent host; clearing the dialog's
        // source alone still leaves the old full-size snapshot in its cache key.
        GlassMaterial.ReleaseWallpaperCache(snapshot.Host, snapshot.Source);
    }

    private void UseLiveBodyBackdrop() {
        ReleaseCrashSnapshot();
        if (!UseWorkspaceMaterial || IsCrashReport(_message)) GlassMaterial.SetWallpaperHost(_dialog, _blurTarget);
        if (UiEffects.IsCpu(_owner)) {
            RestoreBodyEffect();
            return;
        }
        _blurTarget.CacheMode ??= _blurCache;
        UiEffects.AttachModalBlur(_blurTarget, _blur);
    }

    private void ReleaseCrashSnapshot() {
        if (_crashSnapshot?.Source is null) return;
        _blurTarget.SetCurrentValue(UIElement.OpacityProperty, _bodyOpacity);
        _crashSnapshot.Visibility = Visibility.Collapsed;
        PCLLF.Wpf.Glass.UiEffects.ReleaseSnapshot(_crashSnapshot);
    }

    private void UpdateVideoOverlay(double progress) {
        if (_videoOverlay is null) return;
        double opacity = _videoWallpaper is not null && _videoBrush?.ImageSource is not null && !SystemParameters.HighContrast
            ? VideoFrostOpacity * progress : 0;
        _videoOverlay.Opacity = opacity;
        Visibility visibility = opacity > .001 ? Visibility.Visible : Visibility.Collapsed;
        if (_videoOverlay.Visibility == visibility) return;
        _videoOverlay.Visibility = visibility;
        if (visibility == Visibility.Visible) AlignVideoOverlay();
    }

    private void OnVideoSizeChanged(object sender, SizeChangedEventArgs args) => AlignVideoOverlay();

    private void AlignVideoOverlay() {
        if (_videoOverlay is not { IsVisible: true } || _videoBrush?.ImageSource is null ||
            _videoWallpaper is not { IsVisible: true } wallpaper || wallpaper.RenderSize.Width <= 0 || wallpaper.RenderSize.Height <= 0) return;
        // Match Image.OnRender's arranged rectangle, including the part clipped by the viewport.
        // An independently centred ImageBrush crops differently on mismatched aspect ratios.
        Rect bounds = wallpaper.TransformToVisual(_videoOverlay).TransformBounds(new Rect(wallpaper.RenderSize));
        if (bounds != _videoBrush.Viewport) _videoBrush.Viewport = bounds;
    }

    private void RestoreBodyEffect() {
        UiEffects.DetachModalBlur(_blurTarget, _originalEffect);
        _blurTarget.CacheMode = _originalCacheMode;
    }

    private void ClearBackdrop() {
        long started = BeginStage();
        _backdropActive = false;
        _capturedLayout = null;
        ReleaseOwnedSnapshot();
        RestoreBodyEffect();
        ReleaseCrashSnapshot();
        GlassMaterial.SetWallpaperSource(_dialog, null);
        _dialog.ClearValue(GlassMaterial.AlphaFallbackProperty);
        _dialog.ClearValue(GlassMaterial.IgnoreWallpaperHostEffectProperty);
        _dialog.ClearValue(GlassMaterial.WallpaperHostProperty);
        if (_videoBrush is not null) _videoBrush.ImageSource = null;
        UpdateVideoOverlay(0);
        EndStage("release", started);
    }

    private void CaptureInput(object message)
    {
        if (!_capturedBackgroundInput)
        {
            _capturedBackgroundInput = true;
            _backgroundWasEnabled = _background.IsEnabled;
            _backgroundWasHitTestVisible = _background.IsHitTestVisible;
            _returnFocus = _background.IsKeyboardFocusWithin ? Keyboard.FocusedElement : null;
            _background.SetCurrentValue(UIElement.IsEnabledProperty, false);
            _background.SetCurrentValue(UIElement.IsHitTestVisibleProperty, false);
        }
        _ = _owner.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (_disposed || !ReferenceEquals(_message, message) || !_dialog.IsVisible ||
                Window.GetWindow(_dialog) is { IsActive: false }) return;
            if (!_dialog.MoveFocus(new TraversalRequest(FocusNavigationDirection.First))) _dialog.Focus();
        }));
    }

    private void RestoreInput()
    {
        if (!_capturedBackgroundInput) return;
        _capturedBackgroundInput = false;
        _background.SetCurrentValue(UIElement.IsEnabledProperty, _backgroundWasEnabled);
        _background.SetCurrentValue(UIElement.IsHitTestVisibleProperty, _backgroundWasHitTestVisible);
        IInputElement? previous = _returnFocus;
        _returnFocus = null;
        if (Window.GetWindow(_dialog) is { IsActive: false }) return;
        if (previous is UIElement { IsVisible: true, IsEnabled: true, Focusable: true }) Keyboard.Focus(previous);
        else if (_dialog.IsKeyboardFocusWithin) Keyboard.ClearFocus();
    }

    internal void SetWindowResizing(bool resizing)
    {
        if (_resizing == resizing) return;
        _resizing = resizing;
        if (!resizing) { RefreshSnapshot(); return; }
        CancelSnapshotRefresh();
    }

    // The frozen report intentionally ignores animations within the body. Only replacement
    // of the wallpaper / material, a DPI change or a completed resize requires a new raster.
    internal void InvalidateBackdrop() {
        ++_backgroundRevision;
        RefreshSnapshot();
    }
    internal void BackendChanged() {
        if (_disposed || _message is null || _videoWallpaper is not null || _crashSnapshot?.Source != null) return;
        if (UseWorkspaceMaterial && GlassPerformance.Enabled) RestoreBodyEffect();
        else UseLiveBodyBackdrop();
    }

    private void OnOwnerDpiChanged(object sender, DpiChangedEventArgs args) {
        UiEffects.RefreshModalBlur(_blurTarget);
        InvalidateBackdrop();
    }
    private void OnBackgroundSizeChanged(object sender, SizeChangedEventArgs args) {
        UiEffects.RefreshModalBlur(_blurTarget);
        RefreshSnapshot();
    }
    internal void RefreshSnapshot() {
        if (UseWorkspaceMaterial && !IsCrashReport(_message)) return;
        if (_disposed || _resizing || _message is null || _videoWallpaper is not null || _owner.Dispatcher.HasShutdownStarted || _snapshotRefresh?.Status == DispatcherOperationStatus.Pending) return;
        // A new report gets input and a live backdrop first. Once frozen, refresh
        // an existing still at render priority only if the layout actually changed.
        var priority = IsCrashReport(_message) && (_capturedLayout != null || ImmediateReport || !UseWorkspaceMaterial)
            ? DispatcherPriority.Render : DispatcherPriority.Background;
        var requested = _message;
        _snapshotRefresh = _owner.Dispatcher.BeginInvoke(priority, new Action(() => {
            _snapshotRefresh = null;
            if (_disposed || _resizing || !ReferenceEquals(_message, requested) || _videoWallpaper is not null || _capturedLayout == CaptureLayout()) return;
            long started = BeginStage();
            UpdateStaticBackdrop();
            EndStage("refresh", started);
        }));
    }

    private void CancelSnapshotRefresh() {
        if (_snapshotRefresh?.Status == DispatcherOperationStatus.Pending) _snapshotRefresh.Abort();
        _snapshotRefresh = null;
    }

    private ImageSource? Snapshot() {
        if (_blurTarget.ActualWidth <= 0 || _blurTarget.ActualHeight <= 0) return null;
        long started = BeginStage();
        Effect? effect = _blurTarget.Effect;
        CacheMode? cacheMode = _blurTarget.CacheMode;
        bool bodyHidden = _crashSnapshot?.Source is not null;
        try {
            if (bodyHidden) _blurTarget.SetCurrentValue(UIElement.OpacityProperty, _bodyOpacity);
            UiEffects.ReleaseModalPass(_blurTarget);
            _blurTarget.Effect = _originalEffect;
            _blurTarget.CacheMode = _originalCacheMode;
            return GlassBackdropSampling.Capture(_blurTarget);
        } catch (Exception error) when (error is InvalidOperationException or ArgumentException or NotSupportedException or
            System.Runtime.InteropServices.COMException or OutOfMemoryException) { return null; }
        finally {
            if (bodyHidden) _blurTarget.SetCurrentValue(UIElement.OpacityProperty, 0d);
            _blurTarget.CacheMode = cacheMode;
            _blurTarget.Effect = effect;
            UiEffects.RefreshModalBlur(_blurTarget);
            EndStage("capture", started);
        }
    }

    private void Apply(double value) {
        double p = Math.Clamp(value, 0, 1);
        _blur.Radius = BlurPeak * p;
        UiEffects.RefreshModalBlur(_blurTarget);
        if (PCLLF.Wpf.Glass.UiEffects.Available && _crashSnapshot?.Source != null)
            PCLLF.Wpf.Glass.UiEffects.UpdateSnapshot(_crashSnapshot, _blur);
        UpdateCompanion(p);
        // The raw (overshooting) value drives the pop so the dialog settles with a slight bounce.
        double v = Math.Max(0, value);
        if (p >= .999 && Math.Abs(value - 1) < .002) {
            if (_dialog.RenderTransform is not null) _dialog.RenderTransform = null; // crisp text at rest
        } else {
            if (_dialog.RenderTransform is null) {
                _dialog.RenderTransformOrigin = new Point(.5, .5);
                _dialog.RenderTransform = new TransformGroup { Children = { _pop, _lift } };
            }
            double scale = .9 + .1 * v;
            _pop.ScaleX = _pop.ScaleY = scale;
            _lift.Y = 22 * (1 - Math.Min(v, 1.05));
        }
        _scrim.Opacity = (_warning ? .30 : .18) * p;
        _scrim.Visibility = p > .001 || _message is not null ? Visibility.Visible : Visibility.Collapsed;
        _dialog.Opacity = p;
        if (p <= .001 && _message is null && _backdropActive) ClearBackdrop();
        else UpdateVideoOverlay(p);
    }

    private void UpdateCompanion(double progress) => Companion?.Invoke(progress, _videoWallpaper is null ? _blur.Radius : 0);

    public void Dispose() {
        if (_disposed) return; _disposed = true;
        _blurTarget.SizeChanged -= OnBackgroundSizeChanged;
        if (_owner is Window window) window.DpiChanged -= OnOwnerDpiChanged;
        if (_videoOverlay is not null) _videoOverlay.SizeChanged -= OnVideoSizeChanged;
        if (_videoWallpaper is not null) _videoWallpaper.SizeChanged -= OnVideoSizeChanged;
        CancelSnapshotRefresh();
        _motion.Dispose();
        ClearBackdrop();
        RestoreInput();
        _scrim.IsHitTestVisible = false; _scrim.Visibility = Visibility.Collapsed;
        _scrim.Opacity = 0; _dialog.IsHitTestVisible = false; _dialog.Opacity = 0; _message = null;
    }
}

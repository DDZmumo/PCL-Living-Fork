// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Microsoft.Win32;

namespace PCLLF.Wpf.Glass;

/// <summary>
/// A Border-compatible application-wallpaper surface. Optional blur affects only its image layer.
/// A missing image uses the inherited opaque fallback; desktop material is disabled by default.
/// </summary>
public sealed partial class GlassSurface : Border {
    public static readonly DependencyProperty WallpaperSourceProperty = GlassMaterial.WallpaperSourceProperty;
    public static readonly DependencyProperty WallpaperHostProperty = GlassMaterial.WallpaperHostProperty;
    public static readonly DependencyProperty IsMaterialEnabledProperty = GlassMaterial.IsEnabledProperty;
    public static readonly DependencyProperty BlurRadiusProperty = DependencyProperty.Register(
        nameof(BlurRadius), typeof(double), typeof(GlassSurface), new FrameworkPropertyMetadata(0d, OnMaterialPropertyChanged),
        value => value is double number && double.IsFinite(number) && number >= 0 && number <= 100);
    public static readonly DependencyProperty TintOpacityProperty = DependencyProperty.Register(
        nameof(TintOpacity), typeof(double), typeof(GlassSurface), new FrameworkPropertyMetadata(1d, OnPaintPropertyChanged),
        value => value is double number && double.IsFinite(number) && number >= 0 && number <= 1);
    /// <summary>
    /// When false the surface paints only its tint over whatever lies beneath it: no wallpaper copy (and no blur of one)
    /// is drawn inside, so the content below stays visible through the tint.
    /// </summary>
    public static readonly DependencyProperty PaintsWallpaperProperty = DependencyProperty.Register(
        nameof(PaintsWallpaper), typeof(bool), typeof(GlassSurface), new FrameworkPropertyMetadata(true, OnMaterialPropertyChanged));
    public static readonly DependencyProperty IsBackdropSurfaceProperty = DependencyProperty.Register(
        nameof(IsBackdropSurface), typeof(bool), typeof(GlassSurface), new FrameworkPropertyMetadata(false, OnPaintPropertyChanged));
    public static readonly DependencyProperty ExtendWallpaperProperty = DependencyProperty.Register(
        nameof(ExtendWallpaper), typeof(bool), typeof(GlassSurface), new FrameworkPropertyMetadata(false, OnMaterialPropertyChanged));
    public static readonly DependencyProperty HighlightOpacityProperty = DependencyProperty.Register(
        nameof(HighlightOpacity), typeof(double), typeof(GlassSurface), new FrameworkPropertyMetadata(0d, OnPaintPropertyChanged),
        value => value is double number && double.IsFinite(number) && number >= 0 && number <= 1);

    private readonly MaterialLayer _material;
    private FrameworkElement? _watchedHost;
    private Effect? _watchedEffect;
    private ImageSource? _watchedImage;
    private bool _layoutSubscribed;
    private bool _observingPreferences;
    private Window? _ownerWindow;
    private bool _trackWallpaperLayout = true;
    private readonly List<DependencyObject> _surfacePath = new(), _hostPath = new();
    private static readonly DependencyPropertyDescriptor? HostOpacity = DependencyPropertyDescriptor.FromProperty(UIElement.OpacityProperty, typeof(UIElement));
    private static readonly DependencyPropertyDescriptor? HostEffect = DependencyPropertyDescriptor.FromProperty(UIElement.EffectProperty, typeof(UIElement));

    static GlassSurface() {
        // Native composition already supplies the frosted sample. A thin neutral tint and
        // small highlight preserve its colors instead of stacking a gray veil on every card.
        var tint = new SolidColorBrush(Color.FromArgb(20, 255, 255, 255));
        tint.Freeze();
        var edge = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255));
        edge.Freeze();
        BackgroundProperty.OverrideMetadata(typeof(GlassSurface), new FrameworkPropertyMetadata(tint, OnPaintPropertyChanged));
        BorderBrushProperty.OverrideMetadata(typeof(GlassSurface), new FrameworkPropertyMetadata(edge, OnPaintPropertyChanged));
        BorderThicknessProperty.OverrideMetadata(typeof(GlassSurface), new FrameworkPropertyMetadata(new Thickness(1), OnMaterialPropertyChanged));
        CornerRadiusProperty.OverrideMetadata(typeof(GlassSurface), new FrameworkPropertyMetadata(new CornerRadius(16), OnMaterialPropertyChanged));
    }

    public GlassSurface() {
        _material = new MaterialLayer(this);
        AddVisualChild(_material);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += OnIsVisibleChanged;
    }

    public ImageSource? WallpaperSource { get => GlassMaterial.GetWallpaperSource(this); set => GlassMaterial.SetWallpaperSource(this, value); }
    public FrameworkElement? WallpaperHost { get => GlassMaterial.GetWallpaperHost(this); set => GlassMaterial.SetWallpaperHost(this, value); }
    public bool IsMaterialEnabled { get => GlassMaterial.GetIsEnabled(this); set => GlassMaterial.SetIsEnabled(this, value); }
    public double BlurRadius { get => (double)GetValue(BlurRadiusProperty); set => SetValue(BlurRadiusProperty, value); }
    /// <summary>Applies an effect to the painted surface behind the child content.</summary>
    public Effect? MaterialEffect { get => _material.Effect; set => _material.Effect = value; }
    public double TintOpacity { get => (double)GetValue(TintOpacityProperty); set => SetValue(TintOpacityProperty, value); }
    public bool PaintsWallpaper { get => (bool)GetValue(PaintsWallpaperProperty); set => SetValue(PaintsWallpaperProperty, value); }
    /// <summary>Whether this surface faces the external backdrop and supplies the theme base for its content.</summary>
    public bool IsBackdropSurface { get => (bool)GetValue(IsBackdropSurfaceProperty); set => SetValue(IsBackdropSurfaceProperty, value); }
    public bool ExtendWallpaper { get => (bool)GetValue(ExtendWallpaperProperty); set => SetValue(ExtendWallpaperProperty, value); }
    public double HighlightOpacity { get => (double)GetValue(HighlightOpacityProperty); set => SetValue(HighlightOpacityProperty, value); }
    public bool IsTransparencyActive => CanUseTransparency;
    /// <summary>A scrolling host can refresh wallpaper alignment for its visible surfaces together.</summary>
    public bool TrackWallpaperLayout {
        get => _trackWallpaperLayout;
        set {
            if (_trackWallpaperLayout == value) return;
            _trackWallpaperLayout = value;
            UpdateLayoutSubscription();
        }
    }

    internal bool CanUseTransparency => GlassMaterial.AllowsTransparency(this) &&
        (WallpaperSource is not null || GlassMaterial.GetDesktopBackdropEnabled(this));
    private double ImageOpacity => Math.Clamp(WallpaperHost?.Opacity ?? 1, 0, 1);
    // The Image's arranged bounds already account for its fit and alignment.
    private Stretch ImageStretch => WallpaperHost is Image ? Stretch.Fill : GlassMaterial.GetWallpaperStretch(WallpaperHost ?? this);
    private double EffectiveBlurRadius {
        get {
            double global = !GlassMaterial.GetIgnoreWallpaperHostEffect(this) &&
                WallpaperHost?.Effect is BlurEffect { KernelType: KernelType.Gaussian } blur ? blur.Radius : 0;
            return Math.Sqrt(BlurRadius * BlurRadius + global * global);
        }
    }

    // The material is a separate visual behind Border.Child, so no effect ever reaches content.
    protected override int VisualChildrenCount => base.VisualChildrenCount + (_material is null ? 0 : 1);
    protected override Visual GetVisualChild(int index) {
        if (_material is not null) {
            if (index == 0) return _material;
            index--;
        }
        return base.GetVisualChild(index);
    }

    protected override Size MeasureOverride(Size constraint) {
        var result = base.MeasureOverride(constraint);
        _material.Measure(result);
        return result;
    }

    protected override Size ArrangeOverride(Size arrangeSize) {
        var result = base.ArrangeOverride(arrangeSize);
        _material.Arrange(new Rect(arrangeSize));
        return result;
    }

    // MaterialLayer owns background/border rendering, including rounded clipping of its blur.
    protected override void OnRender(DrawingContext drawingContext) { }

    internal void InvalidateMaterial() {
        if (_material is null) return;
        WatchWallpaperHost();
        UpdateLayoutSubscription();
        _material.Update();
    }

    internal void InvalidateMaterialPaint(bool includeBackdrop) => _material?.InvalidatePaint(includeBackdrop);

    private double? _paintWidth, _paintHeight;
    /// <summary>Draw the tint and outline at the revealed size without remeasuring the surface.</summary>
    public void SetPaintWidth(double? width) => SetPaintSize(width, null);
    public void SetPaintSize(double? width, double? height) {
        if (_paintWidth == width && _paintHeight == height) return;
        _paintWidth = width;
        _paintHeight = height;
        if (width.HasValue && !PaintsWallpaper && _material.TryResizeReveal()) return;
        InvalidateMaterialPaint(includeBackdrop: false);
    }

    private static void OnPaintPropertyChanged(DependencyObject element, DependencyPropertyChangedEventArgs args) {
        var surface = (GlassSurface)element;
        if (!ReferenceEquals(args.OldValue, args.NewValue) ||
            (args.Property == BorderBrushProperty && surface._paintWidth.HasValue && DevComposition.RailRequested))
            surface.InvalidateMaterialPaint(includeBackdrop: false);
    }

    private static void OnMaterialPropertyChanged(DependencyObject element, DependencyPropertyChangedEventArgs args) =>
        ((GlassSurface)element).InvalidateMaterial();

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs args) {
        if (IsLoaded && IsVisible) InvalidateMaterial();
        else PauseWallpaperReader();
    }

    private void OnLoaded(object sender, RoutedEventArgs args) {
        if (_observingPreferences) return;
        _observingPreferences = true;
        _ownerWindow = Window.GetWindow(this);
        if (_ownerWindow != null) _ownerWindow.Closed += OnOwnerClosed;
        PCLLF.Wpf.Motion.MotionPreferences.ProfileChanged += OnProfileChanged;
        SystemParameters.StaticPropertyChanged += OnSystemParameterChanged;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        InvalidateMaterial();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args) => Detach();
    private void OnOwnerClosed(object? sender, EventArgs args) => Detach();

    // Closing a presentation source can skip Unloaded on descendants.
    private void Detach() {
        if (_ownerWindow != null) _ownerWindow.Closed -= OnOwnerClosed;
        _ownerWindow = null;
        _observingPreferences = false;
        PCLLF.Wpf.Motion.MotionPreferences.ProfileChanged -= OnProfileChanged;
        SystemParameters.StaticPropertyChanged -= OnSystemParameterChanged;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        SetLayoutSubscription(false);
        UnwatchWallpaperHost();
        _material.ReleaseWallpaper();
    }

    protected override void OnVisualParentChanged(DependencyObject oldParent) {
        base.OnVisualParentChanged(oldParent);
        if (ReadsWallpaper)
            WatchRelativeTransforms(WallpaperCoordinateHost);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi) {
        base.OnDpiChanged(oldDpi, newDpi);
        InvalidateMaterial();
    }

    private void UpdateLayoutSubscription() =>
        SetLayoutSubscription(TrackWallpaperLayout && ReadsWallpaper);

    private void SetLayoutSubscription(bool subscribe) {
        if (_layoutSubscribed == subscribe) return;
        _layoutSubscribed = subscribe;
        if (subscribe) LayoutUpdated += OnLayoutUpdated;
        else LayoutUpdated -= OnLayoutUpdated;
    }

    private void WatchWallpaperHost() {
        var host = ReadsWallpaper ? WallpaperCoordinateHost : null;
        bool watchEffect = !GlassMaterial.GetIgnoreWallpaperHostEffect(this);
        if (!ReferenceEquals(host, _watchedHost)) {
            UnwatchWallpaperHost(); _watchedHost = host;
            if (host is not null) {
                HostOpacity?.AddValueChanged(host, HostOpacityChanged);
                HostEffect?.AddValueChanged(host, HostEffectPropertyChanged);
                host.SizeChanged += HostSizeChanged;
            }
        }
        var effect = watchEffect ? host?.Effect : null;
        if (!ReferenceEquals(effect, _watchedEffect)) {
            if (_watchedEffect is { IsFrozen: false }) _watchedEffect.Changed -= HostPresentationChanged;
            _watchedEffect = effect;
            if (effect is { IsFrozen: false }) effect.Changed += HostPresentationChanged;
        }
        ImageSource? image = host is null ? null : WallpaperSource;
        // Store only sources actually subscribed. Freezable.Changed requires a matching add on removal.
        if (image is not { IsFrozen: false } || WallpaperBlurCache.IsVideoFrame(image)) image = null;
        if (!ReferenceEquals(image, _watchedImage)) {
            if (_watchedImage is { IsFrozen: false }) _watchedImage.Changed -= WallpaperSourceChanged;
            _watchedImage = image;
            if (image is not null) {
                // Advance the cache revision before any subscriber can request the new pixels.
                WallpaperBlurCache.SourceRevision(image);
                image.Changed += WallpaperSourceChanged;
            }
        }
        WatchRelativeTransforms(host);
    }
    private void UnwatchWallpaperHost() {
        if (_watchedHost is not null) {
            HostOpacity?.RemoveValueChanged(_watchedHost, HostOpacityChanged);
            HostEffect?.RemoveValueChanged(_watchedHost, HostEffectPropertyChanged);
            _watchedHost.SizeChanged -= HostSizeChanged;
        }
        if (_watchedEffect is { IsFrozen: false }) _watchedEffect.Changed -= HostPresentationChanged;
        if (_watchedImage is { IsFrozen: false }) _watchedImage.Changed -= WallpaperSourceChanged;
        _watchedImage = null;
        _watchedHost = null; _watchedEffect = null;
        ClearTransformWatches();
    }
    private void HostEffectPropertyChanged(object? sender, EventArgs args) {
        if (!GlassMaterial.GetIgnoreWallpaperHostEffect(this)) InvalidateMaterial();
    }
    private void HostSizeChanged(object sender, SizeChangedEventArgs args) {
        _material.PrepareWallpaper();
        _material.InvalidateWallpaper();
    }
    private void HostPresentationChanged(object? sender, EventArgs args) => InvalidateMaterial();
    // An image fade changes neither the blur texture nor the card geometry. The
    // retained brush can fade over the same fallback without a new drawing layer.
    private void HostOpacityChanged(object? sender, EventArgs args) => _material.RefreshImageOpacity();
    private void WallpaperSourceChanged(object? sender, EventArgs args) {
        // The existing ImageBrush sees writes to the shared video texture without rebuilding its sample.
        if (_watchedImage is { } source && WallpaperBlurCache.IsVideoFrame(source)) return;
        _material.ReleaseWallpaper();
        InvalidateMaterial();
    }

    private void OnProfileChanged(object? sender, EventArgs args) {
        if (PCLLF.Wpf.Motion.MotionPreferences.Profile != PCLCS.VisualProfile.Performance && ReadsWallpaper &&
            WallpaperSource is { } source && !WallpaperBlurCache.IsVideoFrame(source)) _material.PrepareWallpaper();
    }

    private void OnSystemParameterChanged(object? sender, PropertyChangedEventArgs args) => QueuePreferenceRefresh();
    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs args) => QueuePreferenceRefresh();
    private void QueuePreferenceRefresh() {
        if (Dispatcher.HasShutdownStarted) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() => {
            if (!IsLoaded) return;
            GlassSystemPreferences.Refresh();
            InvalidateMaterial();
        }));
    }

    private void RelativeTransformChanged() {
        // Moving a surface only changes its sample rectangle. Update the retained brush in place;
        // LayoutUpdated also picks up deferred origin/arrange changes before composition.
        if (_layoutSubscribed) RefreshWallpaperSample();
        else if (IsLoaded && PaintsWallpaper && WallpaperSource is not null && CanUseTransparency)
            _material.InvalidateWallpaper();
    }
    public void RefreshWallpaperSample() {
        if (!IsLoaded || !IsVisible || !PaintsWallpaper || WallpaperSource is not { } source ||
            !GlassMaterial.AllowsTransparency(this)) return;
        _outsideViewport = OutsideScrollClip(out var toViewport);
        if (!_outsideViewport) _material.RefreshWallpaperSample(source, toViewport);
    }
    private void OnLayoutUpdated(object? sender, EventArgs args) => RefreshWallpaperSample();

    private sealed partial class MaterialLayer : FrameworkElement {
        private readonly GlassSurface _owner;
        private readonly WallpaperPlane _wallpaper;
        private readonly FinishPlane _finish;
        private Size _outerSize;
        private Size _arrangedSize;
        private CornerRadius _outerCorners;
        private Geometry? _outerGeometry;

        internal MaterialLayer(GlassSurface owner) {
            _owner = owner;
            IsHitTestVisible = false;
            Focusable = false;
            _wallpaper = new WallpaperPlane(owner) { IsHitTestVisible = false };
            _finish = new FinishPlane(owner, this) { IsHitTestVisible = false };
            AddVisualChild(_wallpaper);
            AddVisualChild(_finish);
        }

        protected override int VisualChildrenCount => 2;
        protected override Visual GetVisualChild(int index) => index switch {
            0 => _wallpaper,
            1 => _finish,
            _ => throw new ArgumentOutOfRangeException(nameof(index))
        };

        internal bool HasComposite => _wallpaper.Effect is GlassCompositeEffect;
        internal bool TryResizeReveal() => !HasComposite && _finish.TryResizeReveal();
        private void UpdateComposite(Size size) {
            if (!UiEffects.Available) return;
            if (DevComposition.RailRequested) _finish.UpdateRevealEffect(size);
            var previous = _wallpaper.Effect as GlassCompositeEffect;
            var current = _owner._paintWidth.HasValue || _owner._paintHeight.HasValue ? null : GlassCompositeEffect.Configure(_owner, size, previous,
                GlassMaterial.GetMinimumBackdropOpacity(_owner));
            if (ReferenceEquals(previous, current)) return;
            _wallpaper.Effect = current;
            _wallpaper.InvalidateVisual();
            _finish.InvalidateVisual();
        }

        internal Geometry GetOuterGeometry(Size size) {
            if (size.Width <= 0 || size.Height <= 0) return Geometry.Empty;
            CornerRadius corners = _owner.CornerRadius;
            if (_outerGeometry is not null && _outerSize == size && _outerCorners == corners) return _outerGeometry;
            _outerSize = size;
            _outerCorners = corners;
            _outerGeometry = RoundedGeometry(new Rect(size), corners);
            return _outerGeometry;
        }

        internal void Update() {
            PrepareWallpaper();
            UpdateComposite(RenderSize);
            bool showWallpaper = _owner.PaintsWallpaper && _owner.WallpaperSource is not null && _owner.CanUseTransparency;
            _wallpaper.Visibility = showWallpaper ? Visibility.Visible : Visibility.Hidden;
            _wallpaper.InvalidateVisual();
            _finish.InvalidateVisual();
        }

        internal void InvalidateWallpaper() => _wallpaper.InvalidateVisual();

        internal void RefreshWallpaperSample(ImageSource source, Matrix? toViewport) => _wallpaper.RefreshSample(source, toViewport);
        internal void RefreshImageOpacity() => _wallpaper.RefreshImageOpacity();

        internal void InvalidatePaint(bool includeBackdrop) {
            UpdateComposite(RenderSize);
            _finish.InvalidateVisual();
            if (includeBackdrop) _wallpaper.InvalidateVisual();
        }

        protected override Size MeasureOverride(Size availableSize) {
            _wallpaper.Measure(availableSize);
            _finish.Measure(availableSize);
            return new Size();
        }

        protected override Size ArrangeOverride(Size finalSize) {
            // The host-level texture already includes the blur halo. Moving a card only changes sampling.
            if (_arrangedSize != finalSize) UpdateComposite(finalSize);
            _wallpaper.Arrange(new Rect(finalSize));
            _finish.Arrange(new Rect(finalSize));
            if (_arrangedSize != finalSize) {
                _arrangedSize = finalSize;
                _wallpaper.InvalidateVisual();
                _finish.InvalidateVisual();
            }
            return finalSize;
        }

    }

    private sealed class WallpaperPlane : FrameworkElement {
        private readonly GlassSurface _owner;
        internal WallpaperBlurCache.Frame? Frame;
        private ImageBrush? _brush;
        private SolidColorBrush? _fallback;
        internal WallpaperPlane(GlassSurface owner) {
            _owner = owner;
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Linear);
        }
        internal void Release() { Frame = null; if (_brush is not null) _brush.ImageSource = null; }
        internal void RefreshImageOpacity() {
            if (_brush is null) return;
            double opacity = _owner.ImageOpacity;
            if (opacity >= .999) opacity = 1;
            if (_brush.Opacity != opacity) _brush.Opacity = opacity;
        }
        internal void RefreshSample(ImageSource source, Matrix? toViewport) {
            // A card prepared outside the scroll viewport can retain an old drawing. Update
            // its existing brush to the shared blurred frame and current coordinates together.
            if (_brush is { } brush) AlignBrush(brush, source, toViewport);
        }
        private bool AlignBrush(ImageBrush brush, ImageSource source, Matrix? toViewport = null) {
            var prepared = Frame;
            double padding = prepared?.Padding ?? 0;
            Rect bounds = _owner.SampleWallpaperBounds(this, padding, toViewport);
            if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0) return false;
            ImageSource image = prepared?.Source ?? source;
            Stretch stretch = padding > 0 ? Stretch.Fill : _owner.ImageStretch;
            // A popup crossing the edge mirrors its wallpaper sample.
            TileMode tile = _owner.ExtendWallpaper ? TileMode.FlipXY : TileMode.None;
            if (!ReferenceEquals(brush.ImageSource, image)) brush.ImageSource = image;
            if (brush.Stretch != stretch) brush.Stretch = stretch;
            if (brush.TileMode != tile) brush.TileMode = tile;
            if (brush.Viewport != bounds) brush.Viewport = bounds;
            return true;
        }
        protected override void OnRender(DrawingContext drawingContext) {
            if (_owner.WallpaperSource is not { } source || !_owner.CanUseTransparency) return;
            _brush ??= new ImageBrush {
                AlignmentX = AlignmentX.Center,
                AlignmentY = AlignmentY.Center,
                ViewportUnits = BrushMappingMode.Absolute
            };
            if (!AlignBrush(_brush, source)) return;
            Color color = GlassMaterial.GetFallbackColor(_owner);
            Color opaque = Color.FromRgb(color.R, color.G, color.B);
            Brush fallback;
            if (GlassMaterial.GetFallbackBrush(_owner) is SolidColorBrush liveFallback) fallback = liveFallback;
            else {
                if (_fallback?.Color != opaque) { _fallback = new SolidColorBrush(opaque); _fallback.Freeze(); }
                fallback = _fallback;
            }
            // Paint the backdrop itself inside the same contour as the tint and rim.
            // A separate visual clip can be stale when a collapsed surface is reattached.
            var outline = _owner._material.HasComposite ? null : _owner._material.GetOuterGeometry(RenderSize);
            if (outline == null) drawingContext.DrawRectangle(fallback, null, new Rect(RenderSize));
            else drawingContext.DrawGeometry(fallback, null, outline);
            RefreshImageOpacity();
            if (outline == null) drawingContext.DrawRectangle(_brush, null, new Rect(RenderSize));
            else drawingContext.DrawGeometry(_brush, null, outline);
        }
    }

    private sealed class FinishPlane(GlassSurface owner, MaterialLayer layer) : FrameworkElement {
        private static readonly LinearGradientBrush HighlightBrush = CreateHighlightBrush();
        private SolidColorBrush? _opaqueFallback;
        private Size _borderSize;
        private CornerRadius _borderCorners;
        private Thickness _borderThickness;
        private Geometry? _borderGeometry;
        private Reveal? _reveal;
        private bool _showingReveal;

        // Animated rail sizes change far more often than the brushes. Keep the fill and ring
        // attached, and edit only their rectangles while the maximum layout size stays fixed.
        private sealed class Reveal {
            internal readonly RectangleGeometry Fill = new(), Inner = new();
            internal readonly GeometryGroup Border;
            internal Reveal() {
                Border = new GeometryGroup { FillRule = FillRule.EvenOdd, Children = { Fill, Inner } };
            }
            internal void Resize(Size size, double radius, double thickness) {
                radius = Math.Min(radius, Math.Min(size.Width, size.Height) / 2);
                Fill.Rect = new Rect(size);
                if (Fill.RadiusX != radius) Fill.RadiusX = Fill.RadiusY = radius;
                var inner = new Rect(thickness, thickness, Math.Max(0, size.Width - 2 * thickness),
                    Math.Max(0, size.Height - 2 * thickness));
                Inner.Rect = inner;
                var r = Math.Max(0, radius - thickness);
                if (Inner.RadiusX != r) Inner.RadiusX = Inner.RadiusY = r;
            }
        }
        private Size VisibleSize(Size layout) => new(
            Math.Max(0, Math.Min(layout.Width, owner._paintWidth ?? layout.Width)),
            Math.Max(0, Math.Min(layout.Height, owner._paintHeight ?? layout.Height)));

        internal void UpdateRevealEffect(Size layout) {
            var previous = Effect as RailRevealEffect;
            RailRevealEffect? next = null;
            try {
                if (owner.IsBackdropSurface && owner._paintWidth.HasValue)
                    next = RailRevealEffect.Configure(owner, layout, VisibleSize(layout), previous);
            } catch (Exception error) when (UiEffects.RenderFailure(error)) {
                UiEffectSession.Fail(owner, UiEffectFailure.Rail, error);
            }
            if (ReferenceEquals(previous, next)) return;
            Effect = next;
            InvalidateVisual();
        }

        internal bool TryResizeReveal() {
            if (Effect is RailRevealEffect shader) {
                var visible = VisibleSize(RenderSize);
                if (visible.Width < 1 || visible.Height < 1 || !UiEffects.Supports(owner, UiShader.Rail)) return false;
                shader.Resize(RenderSize, visible, VisualTreeHelper.GetDpi(owner).DpiScaleX);
                return true;
            }
            if (!_showingReveal || _reveal == null) return false;
            var size = VisibleSize(RenderSize);
            if (size.Width <= 0 || size.Height <= 0) return false;
            _reveal.Resize(size, owner.CornerRadius.TopLeft, owner.BorderThickness.Left);
            return true;
        }

        private static LinearGradientBrush CreateHighlightBrush() {
            var brush = new LinearGradientBrush(Colors.White, Colors.Transparent, new Point(0, 0), new Point(0, 1));
            brush.Freeze();
            return brush;
        }

        private Geometry GetBorderGeometry(Size size, CornerRadius corners, Thickness thickness, Geometry outer) {
            if (_borderGeometry is not null && _borderSize == size && _borderCorners == corners && _borderThickness == thickness)
                return _borderGeometry;
            _borderSize = size;
            _borderCorners = corners;
            _borderThickness = thickness;
            var innerBounds = new Rect(thickness.Left, thickness.Top,
                Math.Max(0, size.Width - thickness.Left - thickness.Right),
                Math.Max(0, size.Height - thickness.Top - thickness.Bottom));
            var innerRadius = new CornerRadius(
                Math.Max(0, corners.TopLeft - Math.Max(thickness.Left, thickness.Top)),
                Math.Max(0, corners.TopRight - Math.Max(thickness.Right, thickness.Top)),
                Math.Max(0, corners.BottomRight - Math.Max(thickness.Right, thickness.Bottom)),
                Math.Max(0, corners.BottomLeft - Math.Max(thickness.Left, thickness.Bottom)));
            // CombinedGeometry reconstructs path figures on every bounds walk beneath an Effect,
            // even when frozen. Ordinary concentric outlines need only two cached contours.
            Geometry border = thickness.Left == thickness.Right && thickness.Top == thickness.Bottom && thickness.Left == thickness.Top
                ? RoundedGeometry(new Rect(size), corners, innerBounds, innerRadius)
                : Geometry.Combine(outer, RoundedGeometry(innerBounds, innerRadius), GeometryCombineMode.Exclude, null, .03, ToleranceType.Absolute);
            border.Freeze();
            _borderGeometry = border;
            return border;
        }

        protected override void OnRender(DrawingContext drawingContext) {
            _showingReveal = false;
            if (layer.HasComposite) return;
            var size = VisibleSize(RenderSize);
            if (size.Width <= 0 || size.Height <= 0) return;
            var corners = owner.CornerRadius;
            bool shader = Effect is RailRevealEffect;
            if (!shader && owner._paintWidth.HasValue && !owner.PaintsWallpaper && corners == new CornerRadius(corners.TopLeft)
                && owner.BorderThickness == new Thickness(owner.BorderThickness.Left)) {
                _reveal ??= new Reveal();
                _reveal.Resize(size, corners.TopLeft, owner.BorderThickness.Left);
                _showingReveal = true;
            }
            var outer = shader ? new RectangleGeometry(new Rect(RenderSize))
                : _showingReveal ? _reveal!.Fill : layer.GetOuterGeometry(size);
            var transparent = owner.CanUseTransparency || (GlassMaterial.GetAlphaFallback(owner) && GlassMaterial.AllowsTransparency(owner));
            var background = owner.Background;
            if (!transparent) {
                background = SystemParameters.HighContrast ? SystemColors.WindowBrush : ThemeBase;
            }
            double opacity = transparent ? owner.TintOpacity * GlassMaterial.GetOpacityMultiplier(owner) : 1;
            if (transparent && (owner.IsBackdropSurface || owner.PaintsWallpaper && owner.WallpaperSource is not null)) {
                double minimum = GlassMaterial.GetMinimumBackdropOpacity(owner);
                double tint = background is SolidColorBrush brush ? opacity * brush.Opacity * brush.Color.A / 255d : 0;
                if (tint < minimum) {
                    // Only supply the tint missing from the shared base. Cards that simply sit over a
                    // protected surface need no second base, and stronger user tints already supply it.
                    drawingContext.PushOpacity((minimum - tint) / (1 - tint));
                    drawingContext.DrawGeometry(ThemeBase, null, outer);
                    drawingContext.Pop();
                }
            }
            if (opacity < 0.999) drawingContext.PushOpacity(opacity);
            drawingContext.DrawGeometry(background, null, outer);
            if (opacity < 0.999) drawingContext.Pop();

            if (shader) return; // The shader clips the full tint plane and adds the rim.
            if (transparent && owner.HighlightOpacity > 0) {
                drawingContext.PushOpacity(owner.HighlightOpacity);
                drawingContext.DrawGeometry(HighlightBrush, null, outer);
                drawingContext.Pop();
            }

            var thickness = owner.BorderThickness;
            if (thickness.Left + thickness.Top + thickness.Right + thickness.Bottom <= 0) return;
            var border = _showingReveal ? _reveal!.Border : GetBorderGeometry(size, corners, thickness, outer);
            drawingContext.DrawGeometry(SystemParameters.HighContrast ? SystemColors.WindowTextBrush : owner.BorderBrush, null, border);
        }

        private Brush ThemeBase => (Brush?)GlassMaterial.GetFallbackBrush(owner) ?? OpaqueBrush(GlassMaterial.GetFallbackColor(owner));

        private Brush OpaqueBrush(Color color) {
            Color opaque = Color.FromRgb(color.R, color.G, color.B);
            if (_opaqueFallback?.Color == opaque) return _opaqueFallback;
            _opaqueFallback = new SolidColorBrush(opaque);
            _opaqueFallback.Freeze();
            return _opaqueFallback;
        }
    }

    private static Geometry RoundedGeometry(Rect bounds, CornerRadius corners, Rect inner = default, CornerRadius innerCorners = default) {
        if (bounds.Width <= 0 || bounds.Height <= 0) return Geometry.Empty;
        var geometry = new StreamGeometry { FillRule = FillRule.EvenOdd };
        using (var context = geometry.Open()) {
            WriteContour(context, bounds, corners);
            if (inner.Width > 0 && inner.Height > 0) WriteContour(context, inner, innerCorners);
        }
        geometry.Freeze();
        return geometry;
    }

    /// <summary>Append a clockwise rounded surface to a shared fill or clip.</summary>
    public static void WriteContour(StreamGeometryContext context, Rect bounds, CornerRadius corners) {
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        double limit = Math.Min(bounds.Width, bounds.Height) / 2;
        var tl = Math.Min(corners.TopLeft, limit);
        var tr = Math.Min(corners.TopRight, limit);
        var br = Math.Min(corners.BottomRight, limit);
        var bl = Math.Min(corners.BottomLeft, limit);
        context.BeginFigure(new Point(bounds.Left + tl, bounds.Top), true, true);
        context.LineTo(new Point(bounds.Right - tr, bounds.Top), true, false);
        context.ArcTo(new Point(bounds.Right, bounds.Top + tr), new Size(tr, tr), 0, false, SweepDirection.Clockwise, true, false);
        context.LineTo(new Point(bounds.Right, bounds.Bottom - br), true, false);
        context.ArcTo(new Point(bounds.Right - br, bounds.Bottom), new Size(br, br), 0, false, SweepDirection.Clockwise, true, false);
        context.LineTo(new Point(bounds.Left + bl, bounds.Bottom), true, false);
        context.ArcTo(new Point(bounds.Left, bounds.Bottom - bl), new Size(bl, bl), 0, false, SweepDirection.Clockwise, true, false);
        context.LineTo(new Point(bounds.Left, bounds.Top + tl), true, false);
        context.ArcTo(new Point(bounds.Left + tl, bounds.Top), new Size(tl, tl), 0, false, SweepDirection.Clockwise, true, false);
    }
}

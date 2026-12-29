// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;
using PCLCS;

namespace PCLLF.Presentation.Controls;

/// <summary>
/// Frosted glass under a classic surface (a card, the sidebar): the window's background — whatever the background
/// canvas shows, tiled, aligned, blurred or playing a video — blurred again and clipped to the surface's rounded shape.
/// The surface's own colour is drawn over it. The window supplies its background canvas as an inherited property,
/// and each surface samples the portion behind it as the layout moves.
/// </summary>
public sealed class ClassicFrost : Canvas
{
    private const double CardBlurRadius = 24, SidebarBlurRadius = 36;
    private const double CardTintOpacity = .80, SidebarTintOpacity = .72;
    private static readonly ConditionalWeakTable<Panel, Group> Samples = new();

    // The decoder publishes two planes together. Lay its blurred plane out once using exactly the
    // same placement as the clear brush, then let each card crop that drawing in host coordinates.
    private static readonly ConditionalWeakTable<Panel, VideoSample> Videos = new();
    private sealed class VideoSample(ImageSource clear, ImageSource blurred)
    {
        internal readonly ImageSource Clear = clear, Blurred = blurred;
        private readonly ImageBrush _brush = new(blurred);
        private readonly RectangleGeometry _bounds = new();
        private DrawingImage? _sample;

        internal ImageSource Frame(ImageBrush original, Size size)
        {
            if (_bounds.Rect.Size != size) _bounds.Rect = new Rect(size);
            if (_brush.Stretch != original.Stretch) _brush.Stretch = original.Stretch;
            if (_brush.AlignmentX != original.AlignmentX) _brush.AlignmentX = original.AlignmentX;
            if (_brush.AlignmentY != original.AlignmentY) _brush.AlignmentY = original.AlignmentY;
            if (_brush.TileMode != original.TileMode) _brush.TileMode = original.TileMode;
            if (_brush.ViewportUnits != original.ViewportUnits) _brush.ViewportUnits = original.ViewportUnits;
            if (_brush.Viewport != original.Viewport) _brush.Viewport = original.Viewport;
            return _sample ??= new DrawingImage(new GeometryDrawing(_brush, null, _bounds));
        }
    }

    public static void SetVideo(Panel host, ImageSource? clear, ImageSource? blurred)
    {
        if (Videos.TryGetValue(host, out var old)) {
            if (ReferenceEquals(old.Clear, clear) && ReferenceEquals(old.Blurred, blurred)) return;
            Videos.Remove(host);
        } else if (clear == null || blurred == null) return;
        if (clear != null && blurred != null) Videos.Add(host, new VideoSample(clear, blurred));
        if (Samples.TryGetValue(host, out var group)) group.Refresh();
    }

    // One subscription and one outstanding raster request per wallpaper, including
    // when a ScrollViewer reveals a whole page of cards during a single layout.
    private sealed class Group : HashSet<ClassicFrost>
    {
        private static readonly DependencyPropertyDescriptor[] Properties = {
            DependencyPropertyDescriptor.FromProperty(Panel.BackgroundProperty, typeof(Panel)),
            DependencyPropertyDescriptor.FromProperty(OpacityProperty, typeof(Panel)),
            DependencyPropertyDescriptor.FromProperty(EffectProperty, typeof(Panel))
        };
        private DispatcherOperation? _pending;
        private Window? _owner;
        private readonly Dictionary<double, IDisposable> _jobs = new();

        private bool HasCurrentJob(Panel host, double radius) {
            if (!_jobs.TryGetValue(radius, out var lease)) return false;
            if (GlassBackdropSampling.IsCurrentResize(host, radius, lease)) return true;
            lease.Dispose();
            _jobs.Remove(radius);
            return false;
        }

        internal bool Resize(Panel host, double radius) {
            if (HasCurrentJob(host, radius)) return true;
            var lease = GlassBackdropSampling.PrepareResize(host, radius, success => {
                _jobs.Remove(radius);
                if (!success) return; // retain the last good blur until the next material change
                foreach (var frost in new List<ClassicFrost>(this))
                    if (ReferenceEquals(frost._backdrop, host) && frost._blur.Radius == radius) frost.Sync();
            });
            if (lease == null) return false;
            _jobs.Add(radius, lease);
            return true;
        }

        private void CancelResize() {
            foreach (var job in _jobs.Values) job.Dispose();
            _jobs.Clear();
        }

        public void Join(Panel host, ClassicFrost frost)
        {
            if (Count == 0) {
                foreach (var property in Properties) property.AddValueChanged(host, Changed);
                _owner = Window.GetWindow(host);
                if (_owner != null) _owner.Closed += OwnerClosed;
            }
            Add(frost);
        }

        public void Leave(Panel host, ClassicFrost frost)
        {
            Remove(frost);
            if (Count != 0) return;
            if (_owner != null) _owner.Closed -= OwnerClosed;
            _owner = null;
            CancelResize();
            foreach (var property in Properties) property.RemoveValueChanged(host, Changed);
            _pending?.Abort();
            _pending = null;
            Samples.Remove(host);
        }

        private void OwnerClosed(object? sender, EventArgs args)
        {
            foreach (var frost in new List<ClassicFrost>(this)) frost.Attach(false);
        }

        private void Changed(object? sender, EventArgs args)
        {
            if (_jobs.Count != 0 && sender is Panel host) {
                HasCurrentJob(host, CardBlurRadius);
                HasCurrentJob(host, SidebarBlurRadius);
            }
            Refresh();
        }

        public void Refresh() {
            foreach (var frost in new List<ClassicFrost>(this)) frost.Sync();
        }

        public void Schedule(Panel host)
        {
            if (_pending != null) return;
            _pending = host.Dispatcher.InvokeAsync(() => {
                try {
                    // A cache miss can render a detached visual and re-enter layout.
                    foreach (var frost in new List<ClassicFrost>(this))
                        if (ReferenceEquals(frost._backdrop, host) && !HasCurrentJob(host, frost._blur.Radius))
                            frost.Sync(build: true);
                } finally { _pending = null; }
            }, DispatcherPriority.Background);
        }
    }

    public static readonly DependencyProperty BackdropProperty = DependencyProperty.RegisterAttached("Backdrop",
        typeof(Panel), typeof(ClassicFrost), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits,
            (element, _) => { if (element is ClassicFrost frost) frost.WatchBackdrop(); }));
    public static Panel? GetBackdrop(DependencyObject element) => (Panel?)element.GetValue(BackdropProperty);
    public static void SetBackdrop(DependencyObject element, Panel? value) => element.SetValue(BackdropProperty, value);

    public static readonly DependencyProperty IsSidebarProperty = DependencyProperty.Register(nameof(IsSidebar),
        typeof(bool), typeof(ClassicFrost), new PropertyMetadata(false, (element, _) => ((ClassicFrost)element).RefreshMaterial()));
    public bool IsSidebar { get => (bool)GetValue(IsSidebarProperty); set => SetValue(IsSidebarProperty, value); }

    private static readonly DependencyPropertyKey TintOpacityPropertyKey = DependencyProperty.RegisterReadOnly(nameof(TintOpacity),
        typeof(double), typeof(ClassicFrost), new PropertyMetadata(1d));
    public static readonly DependencyProperty TintOpacityProperty = TintOpacityPropertyKey.DependencyProperty;

    /// <summary>How much of the theme tint to paint over the active wallpaper sample.</summary>
    public double TintOpacity => (double)GetValue(TintOpacityProperty);

    private readonly Border _slice;
    private readonly BlurEffect _blur = new() { Radius = CardBlurRadius, KernelType = KernelType.Gaussian,
        RenderingBias = RenderingBias.Performance };
    private readonly VisualBrush _brush = new() { Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.Absolute,
        AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top };
    private ImageBrush? _shared;
    private double _padding;
    private ImageSource? _wallpaper;
    private (Size Size, DpiScale Dpi, double Radius, Stretch Stretch) _sampleKey;
    private readonly BitmapCache _cache = new() { RenderAtScale = .5, EnableClearType = false };
    private readonly RectangleGeometry _clip = new();
    private CornerRadius _radius;
    private Panel? _backdrop;
    private ScrollContentPresenter? _viewport;
    private bool _attached;
    private Window? _profileOwner;

    internal static readonly DependencyProperty TintSourceProperty = DependencyProperty.Register(
        "TintSource", typeof(Brush), typeof(ClassicFrost), new PropertyMetadata(null, SyncPolicy));
    private (Size Size, DpiScale Dpi, CornerRadius Corners, SolidColorBrush? Tint)? _composition;
    private bool _combined;

    static ClassicFrost() {
        UiEffects.ObserveCardPolicy(typeof(ClassicFrost), SyncPolicy);
    }

    private static void SyncPolicy(DependencyObject sender, DependencyPropertyChangedEventArgs args) {
        if (sender is ClassicFrost { _attached: true } frost) {
            frost._composition = null;
            frost.Sync();
        }
    }

    public ClassicFrost()
    {
        IsHitTestVisible = false;
        Clip = _clip;
        _slice = new Border {
            Background = _brush, Visibility = Visibility.Collapsed,
            Effect = _blur,
            CacheMode = _cache
        };
        Children.Add(_slice);
        // A collapsed page can stay loaded. Do not leave its cards on LayoutUpdated
        // or keep their host's raster jobs alive until the whole window is closed.
        Loaded += (_, _) => {
            _profileOwner = Window.GetWindow(this);
            if (_profileOwner != null) _profileOwner.Closed += DetachProfile;
            MotionPreferences.ProfileChanged += OnProfileChanged;
            UpdateAttachment();
        };
        Unloaded += DetachProfile;
        IsVisibleChanged += (_, _) => UpdateAttachment();
    }

    // Closing a presentation source can skip Unloaded. The static profile event must not
    // keep the old window or material alive across a shell switch.
    private void DetachProfile(object? sender, EventArgs args)
    {
        if (_profileOwner != null) _profileOwner.Closed -= DetachProfile;
        _profileOwner = null;
        MotionPreferences.ProfileChanged -= OnProfileChanged;
        Attach(false);
    }

    private void UpdateAttachment() =>
        Attach(IsLoaded && IsVisible && MotionPreferences.Profile != VisualProfile.Performance);

    private void OnProfileChanged(object? sender, EventArgs args)
    {
        bool attached = _attached;
        UpdateAttachment();
        if (attached && _attached) Sync();
    }

    /// <summary>The surface's corner radius (the frost is clipped to it).</summary>
    public CornerRadius CornerRadius
    {
        get => _radius;
        set { _radius = value; Sync(); }
    }

    private void Attach(bool attach)
    {
        if (_attached == attach) return;
        _attached = attach;
        if (attach) {
            LayoutUpdated += OnLayoutUpdated;
            for (DependencyObject? parent = VisualTreeHelper.GetParent(this); parent is Visual; parent = VisualTreeHelper.GetParent(parent))
                if (parent is ScrollContentPresenter viewport) { _viewport = viewport; break; }
        } else {
            LayoutUpdated -= OnLayoutUpdated;
            _viewport = null;
        }
        WatchBackdrop();
    }

    private void WatchBackdrop()
    {
        Panel? backdrop = _attached ? GetBackdrop(this) : null;
        if (!ReferenceEquals(_backdrop, backdrop)) {
            if (_backdrop is not null) {
                if (Samples.TryGetValue(_backdrop, out var previous)) previous.Leave(_backdrop, this);
            }
            _backdrop = backdrop;
            if (_backdrop is not null) {
                Samples.GetValue(_backdrop, static _ => new Group()).Join(_backdrop, this);
            }
        }
        Sync();
    }

    private void OnLayoutUpdated(object? sender, EventArgs args) => Sync();

    /// <summary>Keep visible samples aligned when a render transform moves them without running layout.</summary>
    public static void SyncTransforms(Panel backdrop)
    {
        if (!Samples.TryGetValue(backdrop, out var samples)) return;
        Visual space = VisualTreeHelper.GetParent(backdrop) as Visual ?? backdrop;
        foreach (var frost in samples) {
            if (!frost._slice.IsVisible) continue;
            frost.UpdateViewbox(space, frost.SampleBounds());
        }
    }

    private Rect SampleBounds()
    {
        var crop = new Rect(RenderSize);
        if (_combined) return crop; // the shader already clips the pre-blurred plane to its actual bounds
        double padding = _blur.Radius * 1.5;
        crop.Inflate(padding, padding);
        return crop;
    }

    private bool UpdateViewbox(Visual space, Rect crop)
    {
        // An absolute VisualBrush viewbox includes the wallpaper canvas's offset within its parent.
        Rect viewbox;
        try {
            if (_shared?.ImageSource != null && _backdrop != null) {
                viewbox = GlassBackdropSampling.MapBounds(this, _backdrop, crop);
                viewbox.Offset(_padding, _padding);
                if (_shared.Viewbox != viewbox) _shared.Viewbox = viewbox;
                return true;
            }
            viewbox = GlassBackdropSampling.MapBounds(this, space, crop);
        }
        catch (InvalidOperationException) { Hide(); return false; } // Detaching during a page change.
        if (_brush.Viewbox != viewbox) _brush.Viewbox = viewbox;
        return true;
    }

    private void RefreshMaterial()
    {
        _blur.Radius = IsSidebar ? SidebarBlurRadius : CardBlurRadius;
        Sync();
    }

    // Samples the part of the background behind this surface, with a margin so the blur has no faded edge.
    private void Sync(bool build = false)
    {
        if (!_attached || !IsVisible || SystemParameters.HighContrast || ActualWidth <= 0 || ActualHeight <= 0 ||
            _backdrop is not { IsLoaded: true, IsVisible: true, Background: not null } backdrop)
        {
            Hide();
            return;
        }
        var bounds = new Rect(RenderSize);
        if (_clip.Rect != bounds) _clip.Rect = bounds;
        double radius = Math.Max(0, _radius.TopLeft);
        if (_clip.RadiusX != radius) _clip.RadiusX = _clip.RadiusY = radius;
        try
        {
            if (_viewport is { } viewport && !GlassBackdropSampling.ViewportBounds(this, viewport, bounds).IntersectsWith(new Rect(viewport.RenderSize)))
            {
                Hide();
                return;
            }
        }
        catch (InvalidOperationException) { Hide(); return; } // not in the same window (yet)
        var brush = backdrop.Background as ImageBrush;
        var dpi = VisualTreeHelper.GetDpi(backdrop);
        ImageSource? image;
        double padding = 0;
        bool pending = false;
        bool shared;
        if (brush != null && Videos.TryGetValue(backdrop, out var video) &&
            ReferenceEquals(video.Clear, brush.ImageSource) && video.Blurred.Width > 0 &&
            backdrop.Children.Count == 0 && backdrop.Clip == null && backdrop.OpacityMask == null &&
            brush.ViewboxUnits == BrushMappingMode.RelativeToBoundingBox && brush.Viewbox == new Rect(0, 0, 1, 1) &&
            brush.Transform.Value.IsIdentity && brush.RelativeTransform.Value.IsIdentity &&
            (!IsSidebar || MotionPreferences.Profile == VisualProfile.Balanced)) {
            image = video.Frame(brush, backdrop.RenderSize);
            shared = true;
        } else {
            shared = GlassBackdropSampling.TryWallpaper(backdrop, _blur.Radius, build, out image, out padding, out pending);
        }
        bool resizing = pending && _shared?.ImageSource != null && brush != null && ReferenceEquals(_wallpaper, brush.ImageSource) &&
            _sampleKey.Stretch == brush.Stretch && _sampleKey.Radius == _blur.Radius &&
            (_sampleKey.Size != backdrop.RenderSize || !_sampleKey.Dpi.Equals(dpi)) &&
            Samples.TryGetValue(backdrop, out var active) && active.Resize(backdrop, _blur.Radius);
        if (shared || resizing) {
            _shared ??= new ImageBrush { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
            if (shared) {
                _padding = padding;
                _wallpaper = brush!.ImageSource;
                _sampleKey = (backdrop.RenderSize, dpi, _blur.Radius, brush.Stretch);
                if (!ReferenceEquals(_shared.ImageSource, image)) _shared.ImageSource = image;
            }
            double opacity = backdrop.Opacity * backdrop.Background.Opacity;
            if (_shared.Opacity != opacity) _shared.Opacity = opacity;
            if (!ReferenceEquals(_slice.Background, _shared)) {
                _brush.Visual = null;
                _slice.Effect = null;
                _slice.CacheMode = null;
                _slice.Background = _shared;
            }
        } else {
            _wallpaper = null;
            if (pending && Samples.TryGetValue(backdrop, out var group)) group.Schedule(backdrop);
            if (_shared?.ImageSource != null) _shared.ImageSource = null;
            if (!ReferenceEquals(_slice.Background, _brush)) {
                _slice.Background = _brush;
                _slice.Effect = _blur;
                _slice.CacheMode = _cache;
            }
            if (!ReferenceEquals(_brush.Visual, backdrop)) _brush.Visual = backdrop;
        }
        if (UiEffects.Available) {
            var tint = !IsSidebar && (shared || resizing) && UiEffects.GetBackend(this) == 1 &&
                GetValue(TintSourceProperty) is SolidColorBrush { IsFrozen: true } color ? color : null;
            var key = (RenderSize, dpi, _radius, tint);
            if (!_composition.HasValue || !_composition.Value.Equals(key)) {
                _composition = key;
                _combined = UiEffects.UpdateCardPlane(this, tint, CardTintOpacity, _radius);
                Clip = _combined ? null : _clip;
            }
        }
        Rect crop = SampleBounds();
        if (!UpdateViewbox(VisualTreeHelper.GetParent(backdrop) as Visual ?? backdrop, crop)) return;
        if (GetLeft(_slice) != crop.Left) SetLeft(_slice, crop.Left);
        if (GetTop(_slice) != crop.Top) SetTop(_slice, crop.Top);
        if (_slice.Width != crop.Width) _slice.Width = crop.Width;
        if (_slice.Height != crop.Height) _slice.Height = crop.Height;
        if (_slice.Visibility != Visibility.Visible) {
            // The wallpaper sample can have alpha. Composite it over the opaque theme base so the sharp
            // wallpaper behind this surface cannot contribute through that alpha a second time.
            SetResourceReference(BackgroundProperty, "ColorBrushBackground");
            _slice.Visibility = Visibility.Visible;
        }
        SetTintOpacity(_combined ? 0 : IsSidebar ? SidebarTintOpacity : CardTintOpacity);
    }

    private void Hide()
    {
        _wallpaper = null;
        _composition = null;
        if (_combined) {
            UiEffects.UpdateCardPlane(this, null, 0, _radius);
            Clip = _clip;
            _combined = false;
        }
        if (_shared?.ImageSource != null) _shared.ImageSource = null;
        if (_brush.Visual is not null) _brush.Visual = null;
        if (_slice.Visibility != Visibility.Collapsed) {
            _slice.Visibility = Visibility.Collapsed;
            ClearValue(BackgroundProperty);
        }
        SetTintOpacity(1);
    }

    private void SetTintOpacity(double value)
    {
        if (TintOpacity != value) SetValue(TintOpacityPropertyKey, value);
    }
}

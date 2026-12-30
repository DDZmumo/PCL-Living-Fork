// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ThemeTransition = PCL.ThemeTransition;
using GlassMusicSurface = PCL.GlassMusicSurface;

namespace PCLLF.Wpf.Glass;

public partial class GlassLauncherView
{
    private bool _lastRailAnimating;
    private IReadOnlyList<GlassWindowRegion> _lastRegions = Array.Empty<GlassWindowRegion>();
    private FrameworkElement _surfaceMaskHost;
    private readonly RectangleGeometry _bodyContentClip = new();
    private readonly RectangleGeometry _controlsWallpaperClip = new();
    private (Rect Body, Rect Cutout, double BodyRadius, double CutoutRadius, Rect Dock)? _lastBodyClipKey;
    // The body's notch under the window buttons (BodyFrame coordinates); the splash cuts it too, so the buttons' own
    // frosted slice looks the same during the splash and after it (no jump when the normal clip takes over).
    private (Rect Rect, double Radius)? _controlsCutout;

    private readonly GeometryGroup FrameClip = new() { FillRule = FillRule.Nonzero };
    public Geometry SurfaceClip => FrameClip;
    // External consumers can still request the brush. The live window uses the
    // geometry directly, avoiding a window-sized opacity layer on every repaint.
    private DrawingBrush _frameMask;
    private Rect _maskBounds;
    public Brush SurfaceOpacityMask => _frameMask ??= new DrawingBrush(new GeometryDrawing(Brushes.White, null, FrameClip)) {
        ViewboxUnits = BrushMappingMode.Absolute, ViewportUnits = BrushMappingMode.Absolute,
        Viewbox = _maskBounds, Viewport = _maskBounds, Stretch = Stretch.Fill
    };

    public void SetSurfaceMaskHost(FrameworkElement host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (_surfaceMaskHost != null && !ReferenceEquals(_surfaceMaskHost, host))
        {
            if (_depthActive) _surfaceMaskHost.Opacity = 1;
            if (ReferenceEquals(_surfaceMaskHost.Clip, FrameContour)) _surfaceMaskHost.Clip = null;
            if (_materialFallbackBrush is not null)
            {
                _surfaceMaskHost.ClearValue(GlassMaterial.FallbackBrushProperty);
                _surfaceMaskHost.ClearValue(GlassMaterial.FallbackColorProperty);
            }
        }
        _surfaceMaskHost = host;
        if (_depthActive) host.Opacity = Math.Clamp(_depth[0] / .3, 0, 1);
        host.Clip = FrameContour;
        if (ThemeTransition.PaletteTarget(_materialFallbackBrush) is Color color) SetMaterialFallback(color);
        UpdateWallpaperClip();
    }

    /// <summary>The painted rounded surfaces; transparent gaps and corners stay outside the window shape.</summary>
    public IReadOnlyList<GlassWindowRegion> GetSurfaceRegions()
    {
        if (NavigationSurface.ActualWidth <= 0 || BodyFrame.ActualWidth <= 0 || WindowControlsSurface.ActualWidth <= 0 || ActualHeight <= 0)
            return Array.Empty<GlassWindowRegion>();
        if (_splashActive || _splashRequested) return new[] { new GlassWindowRegion(new Rect(RenderSize), 0) };

        var surfaces = new List<GlassWindowRegion>(5) {
            new GlassWindowRegion(GlassBackdropSampling.ViewportBounds(NavigationSurface, this,
                ReferenceEquals(RailPresentation.Clip, _railReveal) ? _railReveal.Rect : new Rect(NavigationSurface.RenderSize)), NavigationSurface.CornerRadius.TopLeft),
            new GlassWindowRegion(GlassBackdropSampling.ViewportBounds(BodyFrame, this, new Rect(BodyFrame.RenderSize)), BodyFrame.CornerRadius.TopLeft),
            new GlassWindowRegion(GlassBackdropSampling.ViewportBounds(WindowControlsSurface, this, new Rect(WindowControlsSurface.RenderSize)), WindowControlsChrome.CornerRadius.TopLeft)
        };
        // The account card under the rail is a surface of its own (AccountRegionIndex), anchored to the bottom left.
        if (AccountCardSurface.ActualWidth > 0 && AccountCardSurface.ActualHeight > 0)
            surfaces.Add(new GlassWindowRegion(GlassBackdropSampling.ViewportBounds(AccountCardSurface, this,
                ReferenceEquals(AccountRevealHost.Clip, _accountReveal) ? _accountReveal.Rect : new Rect(AccountCardSurface.RenderSize)),
                // The shell switch fades the layer through its own depth opacity; elsewhere the region fades with the card.
                AccountCardSurface.CornerRadius.TopLeft, _depthActive ? 1 : AccountCardSurface.Opacity));
        // The bottom-right dock protrudes like the window controls: its own region after the controls.
        if (MusicDockShown) surfaces.Add(MusicRegion(MusicDockSurface));
        if (_musicDockCompanion is { IsVisible: true, ActualWidth: > 0, ActualHeight: > 0, Opacity: > .01 } playlist)
            surfaces.Add(MusicRegion(playlist));
        return surfaces;

        GlassWindowRegion MusicRegion(GlassMusicSurface surface) {
            Rect bounds = GlassBackdropSampling.ViewportBounds(surface, this, new Rect(surface.RenderSize));
            double scale = Math.Min(bounds.Width / surface.ActualWidth, bounds.Height / surface.ActualHeight);
            return new(bounds, surface.Chrome.CornerRadius.TopLeft * scale, surface.Opacity);
        }
    }

    public IReadOnlyList<GlassWindowRegion> GetDesktopBackdropRegions() => GetDesktopBackdropRegions(RenderSize);

    public IReadOnlyList<GlassWindowRegion> GetDesktopBackdropRegions(Size clientSize) =>
        GetDesktopBackdropRegions(clientSize, null);

    internal IReadOnlyList<GlassWindowRegion> GetDesktopBackdropRegions(Size clientSize, IReadOnlyList<GlassWindowRegion> surfaces)
    {
        if (_farewellActive) return _farewellBackdrop;
        // The backdrop host also asks on every move/resize: keep the splash shapes (or nothing) while it runs.
        if (_splashActive) return SplashBackdropRegions();
        if (_depthActive) return DepthBackdropRegions(surfaces ?? GetSurfaceRegions());
        if (_splashRequested) return Array.Empty<GlassWindowRegion>();
        surfaces ??= GetSurfaceRegions();
        if (surfaces.Count < 3) return surfaces;
        GlassWindowRegion rail = surfaces[0], body = surfaces[1], controls = surfaces[2];
        double widthDelta = clientSize.Width - RenderSize.Width;
        double heightDelta = clientSize.Height - RenderSize.Height;
        if (WallpaperImage.Source is null && Math.Abs(widthDelta) <= .5 && Math.Abs(heightDelta) <= .5) return surfaces;
        // The rail and body stretch vertically. The window controls keep their size and follow the right edge.
        if (Math.Abs(widthDelta) > 0.5) {
            Rect bounds = controls.Bounds;
            bounds.Offset(widthDelta, 0);
            controls = controls with { Bounds = bounds };
            body = body with { Bounds = ResizeBounds(body.Bounds, widthDelta, 0) };
        }
        if (Math.Abs(heightDelta) > 0.5) {
            rail = rail with { Bounds = ResizeBounds(rail.Bounds, 0, heightDelta) };
            body = body with { Bounds = ResizeBounds(body.Bounds, 0, heightDelta) };
        }
        var backdrop = new List<GlassWindowRegion>(surfaces.Count) { rail };
        if (WallpaperImage.Source is null) backdrop.Add(body);
        backdrop.Add(controls);
        for (int index = 3; index < surfaces.Count; index++)
        {
            GlassWindowRegion surface = surfaces[index];
            Rect moved = surface.Bounds;
            // The account card is anchored to the bottom left; the music dock and playlist to the bottom right.
            if (index == AccountRegionIndex) { if (Math.Abs(heightDelta) > .5) moved.Offset(0, heightDelta); }
            else if (Math.Abs(widthDelta) > .5 || Math.Abs(heightDelta) > .5) moved.Offset(widthDelta, heightDelta);
            backdrop.Add(surface with { Bounds = moved });
        }
        return backdrop;

        static Rect ResizeBounds(Rect bounds, double widthDelta, double heightDelta) =>
            new(bounds.Location, new Size(Math.Max(1, bounds.Width + widthDelta), Math.Max(1, bounds.Height + heightDelta)));
    }

    public IReadOnlyList<GlassWindowRegion> GetWindowHitRegions() => GetWindowHitRegions(GetSurfaceRegions());

    internal IReadOnlyList<GlassWindowRegion> GetWindowHitRegions(IReadOnlyList<GlassWindowRegion> surfaces)
    {
        if (surfaces.Count < 3 || !ReserveRailInset) return surfaces;
        Rect rail = surfaces[0].Bounds;
        // Keep one fixed native envelope for the moving rail and account card. Their
        // individual WPF clips still control painting and hit testing inside it.
        var expanded = new List<GlassWindowRegion>(surfaces);
        if (expanded.Count > AccountRegionIndex) {
            rail.Union(expanded[AccountRegionIndex].Bounds);
            expanded.RemoveAt(AccountRegionIndex);
        }
        expanded[0] = surfaces[0] with { Bounds = new Rect(0, rail.Top, rail.Right, rail.Height) };
        return expanded;
    }

    private void SyncSurfaceRegions()
    {
        var regions = GetSurfaceRegions();
        UpdateWallpaperClip(regions);
        NotifyRegionsChanged(regions);
    }

    private void NotifyRegionsChanged(IReadOnlyList<GlassWindowRegion> regions = null)
    {
        if (!IsLoaded) return;
        regions ??= GetSurfaceRegions();
        bool animating = IsRailAnimating;
        if (_lastRailAnimating == animating && _lastRegions.Count == regions.Count && _lastRegions.SequenceEqual(regions)) return;
        _lastRailAnimating = animating;
        _lastRegions = regions;
        RegionsChanged?.Invoke(this, new SurfaceChange(regions));
    }

    // Keep the native hit mask on the exact geometry just painted, including spring overshoot.
    internal sealed class SurfaceChange(IReadOnlyList<GlassWindowRegion> regions) : EventArgs
    {
        internal IReadOnlyList<GlassWindowRegion> Regions { get; } = regions;
    }

    private void UpdateWallpaperClip(IReadOnlyList<GlassWindowRegion> regions = null)
    {
        if (MainSurface.ActualWidth <= 0 || MainSurface.ActualHeight <= 0) return;
        UpdateSurfaceMask(_farewellActive ? _farewellSurfaces : regions ?? GetSurfaceRegions());
        if (BodyContentRoot.ActualWidth > 0 && BodyContentRoot.ActualHeight > 0)
        {
            Rect innerBounds = new(BodyContentRoot.RenderSize);
            double innerRadius = Math.Max(0, BodyFrame.CornerRadius.TopRight - Math.Max(BodyFrame.BorderThickness.Right, BodyFrame.BorderThickness.Top));
            if (_bodyContentClip.Rect != innerBounds) _bodyContentClip.Rect = innerBounds;
            if (_bodyContentClip.RadiusX != innerRadius) _bodyContentClip.RadiusX = _bodyContentClip.RadiusY = innerRadius;
            if (!ReferenceEquals(BodyContentRoot.Clip, _bodyContentClip))
                BodyContentRoot.Clip = _bodyContentClip;
        }
        if (IsVisible && WindowControlsWallpaperFrost.Visibility == Visibility.Visible &&
            BodyFrame.ActualWidth > 0 && BodyFrame.ActualHeight > 0 &&
            BodyContentRoot.ActualWidth > 0 && BodyContentRoot.ActualHeight > 0 &&
            WindowControlsSurface.ActualWidth > 0 && WindowControlsSurface.ActualHeight > 0)
        {
            Rect capsuleBounds = new(WindowControlsSurface.RenderSize);
            double capsuleRadius = WindowControlsChrome.CornerRadius.TopLeft;
            if (_controlsWallpaperClip.Rect != capsuleBounds) _controlsWallpaperClip.Rect = capsuleBounds;
            if (_controlsWallpaperClip.RadiusX != capsuleRadius) _controlsWallpaperClip.RadiusX = _controlsWallpaperClip.RadiusY = capsuleRadius;
            if (!ReferenceEquals(WindowControlsWallpaperFrost.Clip, _controlsWallpaperClip))
                WindowControlsWallpaperFrost.Clip = _controlsWallpaperClip;

            const double blurPad = 36;
            MusicDockSurface.UpdateBackdrop(BodyFrame, BodyBackdropLayer);
            // The playlist overlaps the workspace. Its frosted slice needs the painted page,
            // including the frame's background underneath translucent cards and wallpaper.
            _musicDockCompanion?.UpdateBackdrop(BodyFrame, BodyFrame);
            UpdatePlaylistCutout(_musicDockCompanion);
            Rect bodyInControls = BodyFrame.TransformToVisual(WindowControlsSurface).TransformBounds(new Rect(BodyFrame.RenderSize));
            double sliceLeft = Math.Max(bodyInControls.Left, -blurPad);
            double sliceTop = bodyInControls.Top;
            double sliceRight = bodyInControls.Right;
            double sliceBottom = Math.Min(bodyInControls.Bottom, capsuleBounds.Height + blurPad);
            double sliceWidth = Math.Max(0, sliceRight - sliceLeft);
            double sliceHeight = Math.Max(0, sliceBottom - sliceTop);
            Canvas.SetLeft(WindowControlsBodyFrost, sliceLeft);
            Canvas.SetTop(WindowControlsBodyFrost, sliceTop);
            WindowControlsBodyFrost.Width = sliceWidth;
            WindowControlsBodyFrost.Height = sliceHeight;
            var bodyCorner = new CornerRadius(0, BodyFrame.CornerRadius.TopRight, 0, 0);
            WindowControlsBodyFrostBase.CornerRadius = bodyCorner;
            WindowControlsBodyFrostVisual.CornerRadius = bodyCorner;

            Rect contentSlice = WindowControlsSurface.TransformToVisual(BodyBackdropLayer).TransformBounds(new Rect(sliceLeft, sliceTop, sliceWidth, sliceHeight));
            if (!ReferenceEquals(WindowControlsBodyBrush.Visual, BodyBackdropLayer))
                WindowControlsBodyBrush.Visual = BodyBackdropLayer;
            if (WindowControlsBodyBrush.Viewbox != contentSlice)
                WindowControlsBodyBrush.Viewbox = contentSlice;

            Rect fullBody = new(BodyFrame.RenderSize);
            Rect controlsInBody = WindowControlsSurface.TransformToVisual(BodyFrame).TransformBounds(capsuleBounds);
            var insetCutout = new Rect(
                controlsInBody.Left + 1,
                controlsInBody.Top - 2,
                Math.Max(0, controlsInBody.Width + 2),
                Math.Max(0, controlsInBody.Height + 1));
            double cutoutRadius = Math.Max(0, capsuleRadius - 1);
            _controlsCutout = (insetCutout, cutoutRadius);
            Rect dockCutout = MusicDockShown ? MusicDockCutout() : Rect.Empty;
            double dockRadius = cutoutRadius;
            // The dock notch is part of the key: it follows the dock while it grows out of / folds into the corner.
            var bodyClipKey = (fullBody, insetCutout, BodyFrame.CornerRadius.TopRight, cutoutRadius, dockCutout);
            if (_lastBodyClipKey != bodyClipKey)
            {
                _lastBodyClipKey = bodyClipKey;
                Geometry cutouts = new RectangleGeometry(insetCutout, cutoutRadius, cutoutRadius);
                if (!dockCutout.IsEmpty)
                    cutouts = new CombinedGeometry(GeometryCombineMode.Union, cutouts, new RectangleGeometry(dockCutout, dockRadius, dockRadius));
                var bodyCut = Geometry.Combine(
                    new RectangleGeometry(fullBody, BodyFrame.CornerRadius.TopLeft, BodyFrame.CornerRadius.TopLeft),
                    cutouts, GeometryCombineMode.Exclude, null, .03, ToleranceType.Absolute);
                bodyCut.Freeze();
                if (!_splashActive && !_farewellActive) BodyFrame.Clip = bodyCut; // the splash / farewell own the body clip while they run
            }
        }
        else
        {
            _lastBodyClipKey = null;
            _controlsCutout = null;
            MusicDockSurface.ClearBackdrop();
            _musicDockCompanion?.ClearBackdrop();
            UpdatePlaylistCutout(null);
            if (WindowControlsBodyBrush.Visual is not null) WindowControlsBodyBrush.Visual = null;
            if (BodyFrame.Clip is not null && !_splashActive && !_farewellActive) BodyFrame.Clip = null;
        }
    }

    private readonly RectangleGeometry _playlistBody = new(), _playlistNotch = new();
    private readonly SolidColorBrush _pageBehindPlaylist = new(Colors.White);
    private CombinedGeometry _outsidePlaylist;
    private DrawingBrush _playlistFadeMask;

    private void UpdatePlaylistCutout(GlassMusicSurface playlist)
    {
        if (playlist is not { IsVisible: true, ActualWidth: > 0, ActualHeight: > 0, Opacity: > .01 } ||
            !playlist.Chrome.IsTransparencyActive || _splashActive || _farewellActive)
        {
            BodyPresentation.Clip = null;
            BodyPresentation.OpacityMask = null;
            return;
        }
        // Cut the sharp page out of its presentation only. The playlist's brush still sees
        // the intact BodyFrame, including its border, with room for the Gaussian halo.
        Rect body = new(BodyPresentation.RenderSize);
        Rect notch = playlist.TransformToVisual(BodyPresentation).TransformBounds(new Rect(playlist.RenderSize));
        double radius = playlist.Chrome.CornerRadius.TopLeft * notch.Width / playlist.ActualWidth;
        notch.Inflate(-1, -1);
        if (notch.IsEmpty) return;
        if (_playlistBody.Rect != body) _playlistBody.Rect = body;
        if (_playlistNotch.Rect != notch) _playlistNotch.Rect = notch;
        radius = Math.Max(0, radius - 1);
        if (_playlistNotch.RadiusX != radius) _playlistNotch.RadiusX = _playlistNotch.RadiusY = radius;
        if (_outsidePlaylist is null)
        {
            _outsidePlaylist = new CombinedGeometry(GeometryCombineMode.Exclude, _playlistBody, _playlistNotch);
            var drawing = new DrawingGroup();
            drawing.Children.Add(new GeometryDrawing(Brushes.White, null, _outsidePlaylist));
            drawing.Children.Add(new GeometryDrawing(_pageBehindPlaylist, null, _playlistNotch));
            _playlistFadeMask = new DrawingBrush(drawing) { ViewboxUnits = BrushMappingMode.Absolute, ViewportUnits = BrushMappingMode.Absolute };
        }
        if (playlist.Opacity >= .999)
        {
            BodyPresentation.Clip = _outsidePlaylist;
            BodyPresentation.OpacityMask = null;
        }
        else
        {
            _pageBehindPlaylist.Opacity = 1 - playlist.Opacity;
            if (_playlistFadeMask.Viewbox != body) _playlistFadeMask.Viewbox = _playlistFadeMask.Viewport = body;
            BodyPresentation.OpacityMask = _playlistFadeMask;
            BodyPresentation.Clip = null;
        }
    }

    private Rect MusicDockCutout()
    {
        Rect capsuleBounds = new(MusicDockSurface.RenderSize);
        Rect dockInBody = MusicDockSurface.TransformToVisual(BodyFrame).TransformBounds(capsuleBounds);
        return new Rect(dockInBody.Left + 1, dockInBody.Top + 1, Math.Max(0, dockInBody.Width + 2), Math.Max(0, dockInBody.Height + 1));
    }

    private bool _localRailBackground;

    private void SetLocalRailBackground(bool enabled)
    {
        if (enabled == _localRailBackground) return;
        _localRailBackground = enabled;
        if (enabled)
        {
            ShellRoot.Background = null;
            RailMotionBodyBase.Visibility = Visibility.Visible;
            RailPresentation.SetResourceReference(Panel.BackgroundProperty, "GlassWindowBrush");
            AccountRevealHost.SetResourceReference(Panel.BackgroundProperty, "GlassWindowBrush");
        }
        else
        {
            RailPresentation.ClearValue(Panel.BackgroundProperty);
            AccountRevealHost.ClearValue(Panel.BackgroundProperty);
            RailMotionBodyBase.Visibility = Visibility.Hidden;
            if (!_splashRequested && !_splashActive)
                ShellRoot.SetResourceReference(Panel.BackgroundProperty, "GlassWindowBrush");
        }
    }

    private void UpdateSurfaceMask(IReadOnlyList<GlassWindowRegion> regions)
    {
        var fallback = GlassBackdropSampling.TryMap(this, _surfaceMaskHost, out var matrix)
            ? null : TransformToVisual(_surfaceMaskHost);
        Rect Project(Rect bounds) => fallback == null ? Rect.Transform(bounds, matrix) : fallback.TransformBounds(bounds);
        var shapes = FrameClip.Children;
        // Updating a complex ancestor clip repaints the entire workspace. The
        // two reveal hosts already clip both their children and their backgrounds.
        // Keep the exact rectangles for native regions, but don't send changing
        // rail geometry to the compositor while the right pane stays put.
        bool local = _railSliding && IsLoaded && !_splashRequested && !_splashActive &&
            !_farewellActive && !_depthActive && fallback == null && matrix.IsIdentity &&
            regions.Count > AccountRegionIndex && ReferenceEquals(RailPresentation.Clip, _railReveal) &&
            ReferenceEquals(AccountRevealHost.Clip, _accountReveal);
        Rect viewport = Project(new Rect(RenderSize));
        bool changed = shapes.Count != regions.Count || local != _localRailBackground || viewport != _maskBounds;
        SetLocalRailBackground(local);
        for (int index = 0; index < regions.Count; index++)
        {
            GlassWindowRegion region = regions[index];
            Rect bounds = Project(region.Bounds);
            if (index >= shapes.Count) shapes.Add(new RectangleGeometry());
            var rectangle = (RectangleGeometry)shapes[index];
            bool partOfFrame = !local || index is not (0 or AccountRegionIndex);
            if (rectangle.Rect != bounds) { rectangle.Rect = bounds; changed |= partOfFrame; }
            if (rectangle.RadiusX != region.CornerRadius) {
                rectangle.RadiusX = rectangle.RadiusY = region.CornerRadius;
                changed |= partOfFrame;
            }
        }
        while (shapes.Count > regions.Count) shapes.RemoveAt(shapes.Count - 1);
        // Keep the public region descriptions but feed WPF one compact path.
        // Clipping with a GeometryGroup would rebuild its child paths on hit tests.
        if (changed)
        {
            using var path = FrameContour.Open();
            if (local)
                GlassSurface.WriteContour(path, new Rect(0, 0, Math.Max(0, regions[1].Bounds.Left), viewport.Height), default);
            for (int i = 0; i < shapes.Count; ++i)
            {
                if (local && i is 0 or AccountRegionIndex) continue;
                var shape = (RectangleGeometry)shapes[i];
                GlassSurface.WriteContour(path, shape.Rect, new CornerRadius(shape.RadiusX));
            }
        }
        _maskBounds = viewport;
        if (_frameMask != null && _frameMask.Viewbox != _maskBounds)
            _frameMask.Viewbox = _frameMask.Viewport = _maskBounds;
    }
}

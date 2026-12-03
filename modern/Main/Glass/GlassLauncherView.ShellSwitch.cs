// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.Windows.Shapes.Path;
using PCLLF.Wpf.Motion;

namespace PCLLF.Wpf.Glass;

/// <summary>
/// Switching between the classic window and the workbench. Leaving, the surfaces sink into depth from the top of the
/// stack down (window buttons, rail, body): each shrinks and fades into darkness, then vanishes. Arriving, they rise
/// out of depth in stacking order (body, rail, window buttons): each appears dark, grows back to full size and lights
/// up. The darkness is one rounded shape over each surface; the native blur follows every surface frame by frame.
/// Inside the body, the sidebar card's content and the page content are layers of their own: arriving, they rise out
/// of depth after the body (and fade in), so the stack reads body → rail → sidebar card → page → window buttons.
/// </summary>
public partial class GlassLauncherView
{
    private const double DepthScale = .9, InnerDepthScale = .94, DepthEnterSeconds = .46, DepthExitSeconds = .3,
        DepthStagger = .09, DepthExitStagger = .06;
    // Of a layer's depth progress p (0 = deep, 1 = in place): it is fully dark below DarkSpan and visible above FadeSpan.
    private const double DarkSpan = .35, FadeSpan = .3;
    private static readonly Brush SwitchDarkBrush = Freeze(new SolidColorBrush(Color.FromRgb(8, 8, 10)));
    private bool _depthActive;
    private readonly double[] _depth = { 1, 1, 1 }; // body, rail, window buttons: the stacking order
    private readonly double[] _innerDepth = { 1, 1 }; // the sidebar card's content, the page content (inside the body)
    private Transform?[]? _depthSavedTransforms;
    private (Transform Transform, double Opacity)[]? _innerSaved;
    private ScaleTransform[]? _innerScales;
    // Stack position of each layer (bottom first) — the entering order; leaving runs it backwards.
    private static readonly int[] DepthStack = { 0, 1, 4 }, InnerStack = { 2, 3 };
    private const int StackHeight = 5;
    private EventHandler? _depthFrame;
    private Canvas? _darkLayer;
    private IReadOnlyList<GlassWindowRegion> _lastDepthBackdrop = Array.Empty<GlassWindowRegion>();

    private FrameworkElement[] DepthLayers => new FrameworkElement[] { BodyFrame, NavigationSurface, WindowControlsSurface };
    private FrameworkElement[] InnerDepthLayers => new FrameworkElement[] { SecondaryContent, PageScene };
    // Inner layers have no dark shape of their own (the body's covers them): they fade in a little later instead.
    private static double InnerOpacity(double p) => Math.Clamp((p - .08) / .55, 0, 1);

    private static Brush Freeze(Brush brush) { brush.Freeze(); return brush; }
    private static double LayerOpacity(double p) => Math.Clamp(p / FadeSpan, 0, 1);
    private static double LayerDarkness(double p) => Math.Clamp((1 - p) / (1 - DarkSpan), 0, 1);

    /// <summary>Hides the surfaces in depth before the window is shown, so it can rise into view.</summary>
    public void PrepareShellSwitchEnter()
    {
        BeginDepth();
        for (int index = 0; index < _depth.Length; index++) _depth[index] = 0;
        Array.Fill(_innerDepth, 0d);
        ApplyDepth();
    }

    /// <summary>
    /// Plays the switch: <paramref name="entering"/> rises from depth in stacking order, otherwise the surfaces sink
    /// from the top down. <paramref name="done"/> runs when the last surface has settled (at once without motion).
    /// </summary>
    public void PlayShellSwitch(bool entering, Action done)
    {
        BeginDepth();
        StopDepthFrames();
        if (!MotionPreferences.AllowsAnimation || _state.ReduceMotion || !IsLoaded || !IsVisible)
        {
            for (int index = 0; index < _depth.Length; index++) _depth[index] = entering ? 1 : 0;
            Array.Fill(_innerDepth, entering ? 1d : 0d);
            FinishDepth(entering);
            done();
            return;
        }
        double[] from = (double[])_depth.Clone(), innerFrom = (double[])_innerDepth.Clone();
        double duration = entering ? DepthEnterSeconds : DepthExitSeconds, stagger = entering ? DepthStagger : DepthExitStagger;
        var clock = Stopwatch.StartNew();
        _depthFrame = (_, _) =>
        {
            double time = clock.Elapsed.TotalSeconds;
            bool settled = true;
            // Entering starts at the bottom of the stack; leaving starts at the top.
            double Step(int stack, double start)
            {
                int order = entering ? stack : StackHeight - 1 - stack;
                double t = Math.Clamp((time - order * stagger) / duration, 0, 1);
                if (t < 1) settled = false;
                double eased = entering ? EaseOutBack(t) : t * t * (3 - 2 * t);
                return start + ((entering ? 1 : 0) - start) * eased;
            }
            for (int layer = 0; layer < _depth.Length; layer++) _depth[layer] = Step(DepthStack[layer], from[layer]);
            for (int layer = 0; layer < _innerDepth.Length; layer++) _innerDepth[layer] = Step(InnerStack[layer], innerFrom[layer]);
            ApplyDepth();
            if (!settled) return;
            StopDepthFrames();
            FinishDepth(entering);
            done();
        };
        CompositionTarget.Rendering += _depthFrame;
    }

    /// <summary>Shows the surfaces again at once (a cancelled switch).</summary>
    public void ResetShellSwitch()
    {
        StopDepthFrames();
        if (!_depthActive) return;
        for (int index = 0; index < _depth.Length; index++) _depth[index] = 1;
        Array.Fill(_innerDepth, 1d);
        FinishDepth(entering: true);
    }

    private static double EaseOutBack(double t)
    {
        const double overshoot = 1.1;
        double p = t - 1;
        return 1 + (overshoot + 1) * p * p * p + overshoot * p * p;
    }

    private void BeginDepth()
    {
        if (_depthActive) return;
        _depthActive = true;
        _depthSavedTransforms = DepthLayers.Select(layer => layer.RenderTransform).ToArray();
        // The inner layers keep their own (live) transforms: the depth scale is added after them and removed again.
        FrameworkElement[] inner = InnerDepthLayers;
        _innerSaved = inner.Select(layer => (layer.RenderTransform ?? Transform.Identity, layer.Opacity)).ToArray();
        _innerScales = inner.Select(_ => new ScaleTransform(1, 1)).ToArray();
        for (int index = 0; index < inner.Length; index++)
        {
            if (inner[index].RenderTransformOrigin == default) inner[index].RenderTransformOrigin = new Point(.5, .5);
            inner[index].RenderTransform = new TransformGroup { Children = { _innerSaved[index].Transform, _innerScales[index] } };
        }
        IsHitTestVisible = false;
    }

    private void ApplyDepth()
    {
        FrameworkElement[] layers = DepthLayers;
        for (int index = 0; index < layers.Length; index++)
        {
            double p = _depth[index];
            double scale = DepthScale + (1 - DepthScale) * p;
            layers[index].RenderTransformOrigin = new Point(.5, .5);
            layers[index].RenderTransform = new ScaleTransform(scale, scale);
            layers[index].Opacity = LayerOpacity(p);
        }
        FrameworkElement[] inner = InnerDepthLayers;
        for (int index = 0; index < inner.Length && _innerScales is not null && _innerSaved is not null; index++)
        {
            double p = _innerDepth[index], scale = InnerDepthScale + (1 - InnerDepthScale) * p;
            _innerScales[index].ScaleX = _innerScales[index].ScaleY = scale;
            inner[index].Opacity = _innerSaved[index].Opacity * InnerOpacity(p);
        }
        SyncDepthShapes();
    }

    // Everything shaped after the surfaces follows the scaled ones: the surface mask over the whole view, the dark
    // shapes, the native blur and the window shape. A RenderTransform reaches TransformToAncestor only after the next
    // arrange, so arrange first; otherwise the shapes lag a frame behind, and a frame that jumps straight to the end
    // of the motion would leave the mask at the previous (smaller) size and clip the interface.
    private void SyncDepthShapes()
    {
        if (IsLoaded) UpdateLayout();
        UpdateWallpaperClip();
        PlaceDarkShapes();
        IReadOnlyList<GlassWindowRegion> blur = DepthBackdropRegions();
        if (!blur.SequenceEqual(_lastDepthBackdrop)) { _lastDepthBackdrop = blur; RegionsChanged?.Invoke(this, EventArgs.Empty); }
    }

    // The depth progress of each surface in GetSurfaceRegions order (rail, body, window buttons, music dock...).
    private double SurfaceDepth(int surface) => surface switch { 0 => _depth[1], 1 => _depth[0], _ => _depth[2] };
    // Stacking order of each surface, bottom first: the body, the rail, then the window buttons and the dock.
    private static int SurfaceStack(int surface) => surface switch { 0 => 1, 1 => 0, _ => surface };

    // One dark shape over each surface, cut where a surface higher in the stack covers it (the window buttons sit in
    // the body's notch), so a lit surface is never darkened by the one below it.
    private void PlaceDarkShapes()
    {
        IReadOnlyList<GlassWindowRegion> surfaces = _depthActive ? GetSurfaceRegions() : Array.Empty<GlassWindowRegion>();
        if (surfaces.Count == 0)
        {
            if (_darkLayer is not null) _darkLayer.Visibility = Visibility.Collapsed;
            return;
        }
        Canvas layer = DarkLayer();
        layer.Visibility = Visibility.Visible;
        GeneralTransform toLayer;
        try { toLayer = TransformToDescendant(layer); }
        catch (InvalidOperationException) { return; }
        while (layer.Children.Count > surfaces.Count) layer.Children.RemoveAt(layer.Children.Count - 1);
        while (layer.Children.Count < surfaces.Count) layer.Children.Add(new Path { Fill = SwitchDarkBrush });
        Geometry Shape(int index)
        {
            Rect bounds = toLayer.TransformBounds(surfaces[index].Bounds);
            double radius = surfaces[index].CornerRadius * (DepthScale + (1 - DepthScale) * Math.Clamp(SurfaceDepth(index), 0, 1));
            return new RectangleGeometry(bounds, radius, radius);
        }
        for (int index = 0; index < surfaces.Count; index++)
        {
            Geometry shape = Shape(index);
            for (int other = 0; other < surfaces.Count; other++)
                if (SurfaceStack(other) > SurfaceStack(index) && surfaces[other].Bounds.IntersectsWith(surfaces[index].Bounds))
                    shape = new CombinedGeometry(GeometryCombineMode.Exclude, shape, Shape(other));
            double p = Math.Clamp(SurfaceDepth(index), 0, 1);
            var path = (Path)layer.Children[index];
            path.Data = shape;
            path.Opacity = LayerOpacity(p) * surfaces[index].Opacity * LayerDarkness(p);
        }
    }

    private Canvas DarkLayer()
    {
        if (_darkLayer is not null) return _darkLayer;
        _darkLayer = new Canvas { IsHitTestVisible = false };
        Grid.SetColumnSpan(_darkLayer, 99);
        Grid.SetRowSpan(_darkLayer, 99);
        Panel.SetZIndex(_darkLayer, int.MaxValue);
        ShellRoot.Children.Add(_darkLayer);
        // The surfaces settle (window size, rail space) while the window is still in depth: keep the shapes on them.
        ShellRoot.SizeChanged += (_, _) => { if (_depthActive) PlaceDarkShapes(); };
        return _darkLayer;
    }

    // The native blur under each surface: the surface's scaled bounds, faded with it.
    private IReadOnlyList<GlassWindowRegion> DepthBackdropRegions()
    {
        IReadOnlyList<GlassWindowRegion> surfaces = GetSurfaceRegions();
        if (surfaces.Count < 3) return surfaces;
        var regions = new List<GlassWindowRegion>(surfaces.Count);
        for (int index = 0; index < surfaces.Count; index++)
        {
            double p = Math.Clamp(SurfaceDepth(index), 0, 1), visible = LayerOpacity(p);
            if (visible <= .001 || index == 1 && WallpaperImage.Source is not null) continue;
            double radius = index <= 2 ? surfaces[index].CornerRadius * (DepthScale + (1 - DepthScale) * p) : surfaces[index].CornerRadius;
            regions.Add(surfaces[index] with { CornerRadius = radius, Opacity = surfaces[index].Opacity * visible });
        }
        return regions;
    }

    private void FinishDepth(bool entering)
    {
        if (!entering) { ApplyDepth(); return; } // the leaving window stays hidden until it closes
        FrameworkElement[] layers = DepthLayers;
        for (int index = 0; index < layers.Length; index++)
        {
            layers[index].RenderTransform = _depthSavedTransforms?[index] ?? Transform.Identity;
            layers[index].Opacity = 1;
        }
        FrameworkElement[] inner = InnerDepthLayers;
        for (int index = 0; index < inner.Length && _innerSaved is not null; index++)
        {
            inner[index].RenderTransform = _innerSaved[index].Transform;
            inner[index].Opacity = _innerSaved[index].Opacity;
        }
        _innerSaved = null;
        _innerScales = null;
        _depthActive = false;
        _depthSavedTransforms = null;
        _lastDepthBackdrop = Array.Empty<GlassWindowRegion>();
        PlaceDarkShapes();
        IsHitTestVisible = true;
        RefreshShapesAfterDepth();
        // Once more after the window has settled (its size and the rail space can still change right after a switch).
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => { if (!_depthActive) RefreshShapesAfterDepth(); }));
    }

    private void RefreshShapesAfterDepth()
    {
        if (IsLoaded) UpdateLayout(); // the restored transforms must be arranged before the shapes are measured
        SyncSurfaceRegions();
        RegionsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void StopDepthFrames()
    {
        if (_depthFrame is null) return;
        CompositionTarget.Rendering -= _depthFrame;
        _depthFrame = null;
    }
}

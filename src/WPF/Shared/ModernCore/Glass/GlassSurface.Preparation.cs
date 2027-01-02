// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows.Controls;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace PCLLF.Wpf.Glass;

// Shared by the classic and modern surfaces. Both assemblies reuse the same lifecycle rules
// without passing mutable WPF objects between their dispatchers.
public sealed partial class GlassSurface {
    private static DependencyObject? MaterialParent(DependencyObject element) => element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
    private static bool SamePath(DependencyObject? first, List<DependencyObject> path) {
        int index = 0;
        for (DependencyObject? node = first; node is not null; node = MaterialParent(node))
            if (index >= path.Count || !ReferenceEquals(path[index++], node)) return false;
        return index == path.Count;
    }
    private ScrollContentPresenter? _scrollClip;
    private bool _outsideViewport;
    private Visual? _sharedAncestor;
    private readonly List<TransformWatch> _transformWatches = new();
    private void ClearTransformWatches() {
        foreach (var watch in _transformWatches) watch.Dispose();
        _transformWatches.Clear();
        _surfacePath.Clear();
        _hostPath.Clear();
        _scrollClip = null;
        _outsideViewport = false;
        _sharedAncestor = null;
    }

    private void WatchRelativeTransforms(FrameworkElement? host) {
        if (host is not null && SamePath(this, _surfacePath) && SamePath(host, _hostPath)) return;
        ClearTransformWatches();
        if (host is null) return;
        for (DependencyObject? node = this; node != null; node = MaterialParent(node)) {
            _surfacePath.Add(node);
            if (node is ScrollContentPresenter viewport) _scrollClip ??= viewport;
        }
        for (DependencyObject? node = host; node != null; node = MaterialParent(node)) _hostPath.Add(node);
        // Both paths end at the root. A shared ancestor moves the source and the
        // destination together, so only watch their independent prefixes.
        int a = _surfacePath.Count, b = _hostPath.Count;
        while (a > 0 && b > 0 && ReferenceEquals(_surfacePath[a - 1], _hostPath[b - 1])) { --a; --b; }
        _sharedAncestor = a < _surfacePath.Count ? _surfacePath[a] as Visual : null;
        Action changed = RelativeTransformChanged;
        Action outer = _scrollClip == null ? changed : OuterTransformChanged;
        for (int i = 0; i < a; ++i) {
            if (ReferenceEquals(_surfacePath[i], _scrollClip)) changed = outer;
            if (_surfacePath[i] is UIElement element) _transformWatches.Add(new TransformWatch(element, changed));
        }
        for (int i = 0; i < b; ++i)
            if (_hostPath[i] is UIElement element) _transformWatches.Add(new TransformWatch(element, outer));
    }

    // A page-level slide moves the clip and its children together. It cannot reveal
    // a clipped card. Scroll, layout and transforms below the clip always test again.
    private void OuterTransformChanged() {
        if (_layoutSubscribed && _outsideViewport && _scrollClip is { IsArrangeValid: true } viewport &&
            (viewport.ClipToBounds || VisualTreeHelper.GetClip(viewport) is RectangleGeometry)) return;
        RelativeTransformChanged();
    }

    // A page transition changes the coordinates of every card, including hundreds
    // outside a scroll clip. Skip only fully clipped cards. The layout notification
    // and explicit scroll refresh both re-evaluate before an item can re-enter.
    private bool OutsideScrollClip() => OutsideScrollClip(out _);

    private bool OutsideScrollClip(out Matrix? toViewport) {
        toViewport = null;
        if (_scrollClip is not { } viewport || !viewport.IsArrangeValid ||
            viewport.RenderSize.Width <= 0 || viewport.RenderSize.Height <= 0 ||
            (!viewport.ClipToBounds && VisualTreeHelper.GetClip(viewport) is not RectangleGeometry) ||
            !TryToAncestor(this, viewport, out var transform)) return false;
        toViewport = transform;
        Rect bounds = Rect.Transform(new Rect(RenderSize), transform);
        const double guard = 2;
        return bounds.Bottom < -guard || bounds.Top > viewport.RenderSize.Height + guard ||
            bounds.Right < -guard || bounds.Left > viewport.RenderSize.Width + guard;
    }

    // One descriptor pair per actual transform owner, regardless of how many cards
    // sit under that page. Dispose the descriptors as soon as the last reader leaves.
    internal readonly struct TransformWatch : IDisposable {
        private static readonly ConditionalWeakTable<UIElement, Source> Sources = new();
        private readonly Source _source;
        private readonly Action _changed;
        internal TransformWatch(UIElement element, Action changed) {
            _source = Sources.GetValue(element, static item => new Source(item));
            _changed = changed;
            _source.Add(changed);
        }
        public void Dispose() => _source.Remove(_changed);

        private sealed class Source {
            private static readonly DependencyPropertyDescriptor? TransformProperty = DependencyPropertyDescriptor.FromProperty(UIElement.RenderTransformProperty, typeof(UIElement));
            private static readonly DependencyPropertyDescriptor? OriginProperty = DependencyPropertyDescriptor.FromProperty(UIElement.RenderTransformOriginProperty, typeof(UIElement));
            private readonly UIElement _element;
            private Action? _single;
            private List<Action>? _readers, _dispatching;
            internal Source(UIElement element) {
                _element = element;
                // WPF forwards non-frozen transform subproperty changes through
                // RenderTransformProperty. A second Changed handler per transform
                // would reenter Freezable notification while moving the image brush.
                TransformProperty?.AddValueChanged(element, Changed);
                OriginProperty?.AddValueChanged(element, Changed);
            }
            // Most transforms have one card. Shared ancestors can have hundreds;
            // multicast delegate removal used to copy the whole list on each unload.
            internal void Add(Action changed) {
                if (_readers != null) Writable().Add(changed);
                else if (_single == null) _single = changed;
                else {
                    _readers = new List<Action>(4) { _single, changed };
                    _single = null;
                }
            }

            // Only mutations during notification need a copy. Nested notifications
            // see the latest readers, while the outer one finishes its original list.
            private List<Action> Writable() {
                if (ReferenceEquals(_readers, _dispatching)) _readers = new List<Action>(_readers!);
                return _readers!;
            }
            private void Changed(object? sender, EventArgs args) {
                if (_readers is not { } readers) { _single?.Invoke(); return; }
                var outer = _dispatching;
                _dispatching = readers;
                try { foreach (var reader in readers) reader(); }
                finally { _dispatching = outer; }
            }
            internal void Remove(Action changed) {
                if (_readers != null) {
                    int index = _readers.LastIndexOf(changed);
                    if (index < 0) return;
                    if (_readers.Count == 2) {
                        _single = _readers[1 - index];
                        _readers = null;
                    } else Writable().RemoveAt(index);
                    return;
                }
                if (_single != changed) return;
                _single = null;
                TransformProperty?.RemoveValueChanged(_element, Changed);
                OriginProperty?.RemoveValueChanged(_element, Changed);
                Sources.Remove(_element);
            }
        }
    }

    private bool ReadsWallpaper => IsLoaded && IsVisible && PaintsWallpaper && WallpaperSource is not null && CanUseTransparency;

    private void PauseWallpaperReader() {
        SetLayoutSubscription(false);
        UnwatchWallpaperHost();
        // Keep a shared frozen sample across a temporary visibility change. A mutable
        // source may advance while detached, so it must be reacquired on return.
        if (WallpaperSource is { IsFrozen: true }) _material?.CancelPreparation();
        else _material?.ReleaseWallpaper();
    }

    private FrameworkElement WallpaperCoordinateHost => WallpaperHost ?? Window.GetWindow(this)?.Content as FrameworkElement ?? this;
    private Rect GetWallpaperBounds(Visual target, double padding = 0) =>
        SampleWallpaperBounds(target, padding, null);

    private bool TrySamplePath(Visual target, Visual common, Matrix? toViewport, out Matrix destination) {
        // Reuse the live card-to-viewport segment just computed for clipping.
        // Never keep this matrix across layout passes or scroll ticks.
        if (toViewport is { } middle && _scrollClip is { } viewport &&
            TryToAncestor(target, this, out var local) &&
            TryToAncestor(viewport, common, out var outer)) {
            destination = local * middle * outer;
            return true;
        }
        return TryToAncestor(target, common, out destination);
    }

    private Rect SampleWallpaperBounds(Visual target, double padding, Matrix? toViewport) {
        var host = WallpaperCoordinateHost;
        try {
            if (host.RenderSize.Width > 0 && host.RenderSize.Height > 0) {
                var bounds = new Rect(-padding, -padding, host.RenderSize.Width + padding * 2, host.RenderSize.Height + padding * 2);
                // TransformToVisual requests the whole scene's descendant bounds for Effect mappings.
                // Blur and shadow leave coordinates unchanged. Compose only the actual 2D transforms
                // on this hot path, and use WPF for unknown mappings, 3D and separate windows.
                // Reuse the ancestor already found when subscribing. Both walks below
                // still validate the live paths and read current transforms and offsets.
                if ((_sharedAncestor ?? host.FindCommonVisualAncestor(target)) is Visual common &&
                    TryToAncestor(host, common, out var source) && TrySamplePath(target, common, toViewport, out var destination) &&
                    destination.HasInverse) {
                    destination.Invert();
                    return Rect.Transform(bounds, source * destination);
                }
                return host.TransformToVisual(target).TransformBounds(bounds);
            }
        } catch (InvalidOperationException) {
            // Disconnected designer trees use a local preview until the shared host is loaded.
        }
        return new Rect(RenderSize);
    }

    internal static bool TryToAncestor(Visual node, Visual ancestor, out Matrix matrix) {
        matrix = Matrix.Identity;
        while (!ReferenceEquals(node, ancestor)) {
            if (VisualTreeHelper.GetEffect(node) is not (null or BlurEffect or DropShadowEffect or GlassCompositeEffect or SceneBlurEffect or MotionFadeEffect or BubbleDissolveEffect) ||
                VisualTreeHelper.GetParent(node) is not Visual parent) return false;
            // The wallpaper is fixed in window space, including during GPU page transitions.
            if (VisualTreeHelper.GetTransform(node) is { } transform) matrix.Append(transform.Value);
            Vector offset = VisualTreeHelper.GetOffset(node);
            matrix.Translate(offset.X, offset.Y);
            node = parent;
        }
        return true;
    }

    private sealed partial class MaterialLayer {
        private IDisposable? _resize;
        private bool _staticPlane;
        private long _version;
        private PreparationBatch? _prepare;
        private static readonly ConditionalWeakTable<FrameworkElement, PreparationBatch> Batches = new();

        // Initial layout often queues dozens of siblings before the first raster exists.
        // Use one dispatcher operation per host and resolve each surface's current inputs
        // at execution time. A detached surface must not cancel another surface's work.
        private sealed class PreparationBatch {
            private readonly HashSet<MaterialLayer> _pending = new();
            private DispatcherOperation? _operation;
            internal void Add(MaterialLayer layer, DispatcherPriority priority) {
                _pending.Add(layer);
                if (_operation == null) _operation = layer.Dispatcher.BeginInvoke(priority, new Action(Drain));
                else if (_operation.Priority < priority) _operation.Priority = priority;
            }
            internal void Remove(MaterialLayer layer) {
                if (!_pending.Remove(layer) || _pending.Count != 0) return;
                _operation?.Abort();
                _operation = null;
            }
            private void Drain() {
                _operation = null;
                var work = new MaterialLayer[_pending.Count];
                _pending.CopyTo(work);
                _pending.Clear();
                foreach (var layer in work) {
                    if (layer._prepare != this || _pending.Contains(layer)) continue;
                    layer._prepare = null;
                    layer.PrepareCurrent();
                }
            }
        }
        private (FrameworkElement Host, ImageSource Source, Size Size, double Radius, Stretch Stretch, DpiScale Dpi, bool Detail)? _prepared;

        internal void PrepareWallpaper() {
            if (!_owner.IsLoaded || !_owner.PaintsWallpaper || !_owner.CanUseTransparency || _owner.WallpaperSource is not { } source) { ReleaseWallpaper(); return; }
            if (!_owner.IsVisible) {
                if (!source.IsFrozen || (_prepared is { } priorFrame && !ReferenceEquals(priorFrame.Source, source)))
                    ReleaseWallpaper();
                else CancelPreparation();
                return;
            }
            bool usePlane = DevComposition.StaticRequested && UiEffects.Supports(_owner, UiShader.Blur);
            if (_staticPlane && !usePlane) ReleaseWallpaper();
            // Keep sampling the last blurred frame while the wallpaper viewport is moving every frame.
            if (_prepared.HasValue && GlassMaterial.GetDeferWallpaperBlur(_owner)) {
                CancelPreparation();
                return;
            }
            FrameworkElement host = _owner.WallpaperCoordinateHost;
            if (host.RenderSize.Width <= 0 || host.RenderSize.Height <= 0) return;
            double radius = _owner.EffectiveBlurRadius;
            Stretch stretch = _owner.ImageStretch;
            var key = (Host: host, Source: source, Size: host.RenderSize, Radius: radius, Stretch: stretch,
                Dpi: VisualTreeHelper.GetDpi(host), Detail: WallpaperBlurCache.HighDetail(host));
            if (_prepared is { } previous && previous.Equals(key) && (!usePlane || _staticPlane)) { CancelPreparation(); return; }
            if (usePlane) {
                try {
                    if (WallpaperBlurCache.TryStaticPlane(host, source, stretch, radius, out var plane)) {
                        CancelPreparation();
                        _prepared = key;
                        _staticPlane = true;
                        _wallpaper.Frame = plane;
                        _wallpaper.InvalidateVisual();
                        return;
                    }
                } catch (Exception error) when (UiEffects.RenderFailure(error)) {
                    UiEffectSession.Fail(_owner, UiEffectFailure.Frost, error);
                }
            }
            if (_staticPlane) ReleaseWallpaper();
            if (WallpaperBlurCache.TryGet(host, source, stretch, radius, out WallpaperBlurCache.Frame cached)) {
                CancelPreparation();
                _prepared = key;
                if (!Equals(_wallpaper.Frame, cached)) {
                    _wallpaper.Frame = cached;
                    _wallpaper.InvalidateVisual();
                }
                return;
            }
            if (WallpaperBlurCache.IsCurrentResize(_resize, host, source, stretch, radius)) return;
            CancelResize();
            if (Dispatcher.HasShutdownStarted) return;
            // Never nest a RenderTargetBitmap.Render in a material's OnRender or a layout callback.
            // Use DataBind (> Render) on initial preparation to avoid a 1-frame sharp->blurred flash,
            // and coalesce resize rebuilds at Background while retaining the previous blurred frame.
            bool resizing = _prepared is { } prior && ReferenceEquals(prior.Host, host) &&
                ReferenceEquals(prior.Source, source) && prior.Radius == key.Radius && prior.Stretch == key.Stretch && prior.Size != key.Size;
            var batch = Batches.GetValue(host, static _ => new PreparationBatch());
            if (_prepare != batch) CancelPreparation();
            _prepare = batch;
            batch.Add(this, resizing ? DispatcherPriority.Background : DispatcherPriority.DataBind);
        }
        private void PrepareCurrent() {
            if (!_owner.IsLoaded || !_owner.IsVisible || !_owner.PaintsWallpaper || !_owner.CanUseTransparency ||
                _owner.WallpaperSource is not { } source || (_prepared.HasValue && GlassMaterial.GetDeferWallpaperBlur(_owner))) return;
            var host = _owner.WallpaperCoordinateHost;
            var size = host.RenderSize;
            if (size.Width <= 0 || size.Height <= 0) return;
            var dpi = VisualTreeHelper.GetDpi(host);
            double radius = _owner.EffectiveBlurRadius;
            Stretch stretch = _owner.ImageStretch;
            bool detail = WallpaperBlurCache.HighDetail(host);
            var version = ++_version;
            void Apply(WallpaperBlurCache.Frame frame) {
                if (version != _version) return;
                _resize = null;
                // Detached visual rendering can re-enter layout or replace the source.
                if (_prepare != null || !_owner.IsLoaded || !_owner.IsVisible || !_owner.PaintsWallpaper ||
                    !_owner.CanUseTransparency || !ReferenceEquals(source, _owner.WallpaperSource) ||
                    !ReferenceEquals(host, _owner.WallpaperCoordinateHost) || size != host.RenderSize ||
                    radius != _owner.EffectiveBlurRadius || stretch != _owner.ImageStretch ||
                    !dpi.Equals(VisualTreeHelper.GetDpi(host)) || detail != WallpaperBlurCache.HighDetail(host)) return;
                if (frame.Padding == 0 && radius > 0 && _prepared is { } last && ReferenceEquals(last.Source, source)
                    && _wallpaper.Frame is { Padding: > 0 }) return;
                _wallpaper.Frame = frame;
                _prepared = (host, source, size, radius, stretch, dpi, detail);
                _wallpaper.InvalidateVisual();
            }
            if (_prepared is { } prior && ReferenceEquals(prior.Host, host) && ReferenceEquals(prior.Source, source) &&
                prior.Radius == radius && prior.Stretch == stretch && (prior.Size != size || !prior.Dpi.Equals(dpi))) {
                _resize = WallpaperBlurCache.PrepareResize(host, source, stretch, radius, Apply);
                if (_resize != null) return;
            }
            Apply(WallpaperBlurCache.GetOrCreate(host, source, stretch, radius));
        }

        private void CancelResize() {
            ++_version;
            _resize?.Dispose();
            _resize = null;
        }

        internal void CancelPreparation() {
            CancelResize();
            _prepare?.Remove(this);
            _prepare = null;
        }
        internal void ReleaseWallpaper() {
            if (HasComposite) _wallpaper.Effect = null;
            CancelPreparation();
            _staticPlane = false;
            _prepared = null; _wallpaper.Release();
        }

    }
}

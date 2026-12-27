// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace PCLLF.Wpf.Glass;

internal static partial class WallpaperBlurCache {
    // The ordinary pass keeps two current radii. A long game sleep may drop
    // the entire cache without changing the view's displayed frame or wallpaper.
    internal static long TrimInactive(Window window, bool deep = false) {
        window.Dispatcher.VerifyAccess();
        if (deep && (window.IsActive || (window.IsVisible && window.WindowState != WindowState.Minimized &&
            !PCLCS.LauncherActivity.For(window).Sleeping))) return 0;
        long released = 0;
        foreach (var (host, cache) in Hosts) {
            if (host.Dispatcher != window.Dispatcher || Window.GetWindow(host) != window || cache.Building) continue;
            long prior = cache.Pixels;
            if (deep) cache.ReleaseFrames();
            else cache.TrimToCurrent(host);
            released += prior - cache.Pixels;
        }
        return released * 4;
    }
    internal static BitmapSource FilterPrivate(BitmapSource image, double radius, CancellationToken token) =>
        (BitmapSource)new Raster(image, 0, radius * image.DpiX / 288, radius * image.DpiY / 288, true).Filter(token).Source;

    // Keep the previous texture for a resize. Initial display stays synchronous to avoid
    // flashing a sharp frame. Only immutable, non-private images can share an in-flight job.
    internal static IDisposable? PrepareResize(FrameworkElement host, ImageSource source, Stretch stretch, double radius,
        Action<Frame> publish) {
        host.Dispatcher.VerifyAccess();
        if (source is not BitmapSource { IsFrozen: true } || Private.TryGetValue(source, out _) || radius <= 0 ||
            IsVideoFrame(source) || !TryBuildKey(host, source, stretch, radius, out var key) ||
            !ReferenceEquals(CacheOwner(host), host) || host.Dispatcher.HasShutdownStarted) return null;
        var cache = Hosts.GetValue(host, static _ => new HostCache());
        foreach (var job in cache.Pending)
            if (job.Input.Matches(key)) return job.Join(publish);
        if (cache.Pending.Count >= 2 || cache.Building || cache.Find(key, out _)) return null;
        var pending = new PendingRaster(host, cache, key);
        cache.Pending.Add(pending);
        // Resolve the last requested size after this dispatcher's entire batch has joined.
        pending.Start = host.Dispatcher.InvokeAsync(pending.StartCapture, DispatcherPriority.Background);
        return pending.Join(publish);
    }

    // A lease may have been cancelled by RemoveSource even while the surface is still attached.
    // Check the live job, including the host identity, before reusing it on a paint-only change.
    internal static bool IsCurrentResize(IDisposable? lease, FrameworkElement host, ImageSource source, Stretch stretch, double radius) =>
        lease is PendingRaster.Lease reader && ReferenceEquals(CacheOwner(host), host) &&
        TryBuildKey(host, source, stretch, radius, out var key) && reader.Matches(host, key);

    private sealed class PendingRaster(FrameworkElement host, HostCache cache, Key input) {
        internal readonly Key Input = input;
        internal DispatcherOperation? Start;
        private readonly List<Lease> _readers = new();
        private readonly CancellationTokenSource _stop = new();
        private bool _finished;

        private bool Matches(FrameworkElement owner, Key key) =>
            !_finished && ReferenceEquals(host, owner) && Input.Matches(key);

        internal sealed class Lease(PendingRaster job, Action<Frame> callback) : IDisposable {
            private PendingRaster? _job = job;
            internal Action<Frame>? Publish = callback;
            internal bool Matches(FrameworkElement owner, Key key) => _job?.Matches(owner, key) == true;
            public void Dispose() {
                var owner = _job;
                _job = null;
                Publish = null;
                if (owner == null || owner._finished) return;
                owner._readers.Remove(this);
                if (owner._readers.Count == 0) owner.Cancel();
            }
        }

        internal IDisposable Join(Action<Frame> publish) {
            var reader = new Lease(this, publish);
            _readers.Add(reader);
            return reader;
        }

        internal void Cancel() {
            if (_finished) return;
            _finished = true;
            Start?.Abort();
            _stop.Cancel();
            _stop.Dispose();
            // A hidden card can retain a lease until its next layout. Detach both
            // the callback and the job so it cannot retain the old input bitmap.
            foreach (var reader in _readers) reader.Dispose();
            _readers.Clear();
            cache.Pending.Remove(this);
        }

        internal void StartCapture() {
            Start = null;
            if (_finished) return;
            if (cache.Find(Input, out var frame)) { Complete(frame); return; }
            Raster? raster = null;
            if (!cache.Building) {
                cache.Building = true;
                try { raster = Capture(Input); }
                catch (Exception error) when (Recoverable(error)) { }
                finally { cache.Building = false; }
            }
            // RenderTargetBitmap.Render can re-enter layout and detach all consumers.
            if (_finished) return;
            if (raster is { } ready) _ = ProcessAsync(ready, _stop.Token);
            else Complete(null);
        }

        private async Task ProcessAsync(Raster raster, CancellationToken token) {
            Frame? result = null;
            try {
                result = await PCLCS.UiComputation.RunAsync(raster.Filter, token).ConfigureAwait(false);
            } catch (OperationCanceledException) { return; }
            catch (Exception error) when (Recoverable(error)) { }
            if (token.IsCancellationRequested || host.Dispatcher.HasShutdownStarted) return;
            try {
                await host.Dispatcher.InvokeAsync(() => Complete(result), DispatcherPriority.Render, token).Task.ConfigureAwait(false);
            } catch (OperationCanceledException) { }
        }

        private void Complete(Frame? result) {
            if (_finished) return;
            _finished = true;
            _stop.Dispose();
            cache.Pending.Remove(this);
            if (!TryBuildKey(host, Input.Source, Input.Stretch, Input.Radius, out var now) || !Input.Matches(now)) result = null;
            if (result != null && cache.Find(Input, out var hit)) result = hit;
            else if (result is { Source: BitmapSource texture } frame) {
                cache.Add(Input, frame, (long)texture.PixelWidth * texture.PixelHeight);
                Interlocked.Increment(ref _buildCount);
            }
            var ready = result ?? Unblurred(Input.Source);
            foreach (var reader in _readers) reader.Publish?.Invoke(ready);
            _readers.Clear();
        }
    }
}

// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;

namespace PCLLF.Wpf.Glass;

public sealed partial class VideoWallpaperPlayback {
    private Window? _videoOwner;
    private volatile GpuPair? _activeGpu;
    private bool _creatingGpu;
    private readonly GpuRecovery _recovery = new();

    // Retry a transient loss once on a later frame. A second failure latches
    // until the monitor or owner changes. Paused players never need a timer.
    internal sealed class GpuRecovery {
        private long _retryAt;
        internal bool Faulted => _retryAt != 0;
        internal bool Allowed(long now) => now >= _retryAt;
        internal void Reset() => _retryAt = 0;
        internal void Fail(Exception error, long now) {
            _retryAt = !Faulted && error is (COMException or InvalidOperationException or TimeoutException)
                ? now + 2000 : long.MaxValue;
        }
    }
    private int _generation;
    private nint _monitor;
    private int _gpuPresented, _gpuSkipped, _imported, _importFailures;
    public int GpuPresented => _gpuPresented;
    public int ImportedFrames => _imported;
    private long _uploaded;
    private double _gpuTime, _submitTime;
    private int _timedFrames;

    public string CompositionReport => FormattableString.Invariant(
        $"videoD3D={_gpuPresented} dxgiFrames={_imported} importFailures={_importFailures} droppedD3D={_gpuSkipped} uploadedBytes={_uploaded} gpuSamples={_timedFrames} gpuMs={(_timedFrames == 0 ? -1 : _gpuTime):F2} workerMs={_submitTime:F2} fault={_activeGpu == null && _recovery.Faulted}");

    public void RefreshComposition(Window? owner) {
        _dispatcher.VerifyAccess();
        if (!DevComposition.VideoRequested || _disposed) return;
        if (!ReferenceEquals(owner, _videoOwner)) {
            RetireGpu();
            if (_videoOwner != null) _videoOwner.LocationChanged -= MonitorChanged;
            _videoOwner = owner;
            if (owner != null) owner.LocationChanged += MonitorChanged;
            _recovery.Reset();
        }
        MonitorChanged(null, EventArgs.Empty);
        if (!CanCompose) RetireGpu();
    }

    private void MonitorChanged(object? sender, EventArgs e) {
        var hwnd = _videoOwner == null ? 0 : new WindowInteropHelper(_videoOwner).Handle;
        var monitor = hwnd == 0 ? 0 : GlassCompositionHost.MonitorFromWindow(hwnd, 2);
        if (_monitor == monitor) return;
        _monitor = monitor;
        RetireGpu();
        _recovery.Reset();
    }

    private bool CanCompose => _recovery.Allowed(Environment.TickCount64) && !_disposed && !_paused && !_decodeFailed && _needsFrost &&
        _videoOwner is { IsVisible: true, WindowState: not WindowState.Minimized } && DevComposition.Eligible(_videoOwner);

    // Open off the dispatcher and continue showing CPU frames until both surfaces
    // exist. Never delay the first frame or the decoder's startup timeout.
    private async Task PrepareGpu(int w, int h, int fw, int fh) {
        if (_creatingGpu || !CanCompose) return;
        _creatingGpu = true;
        int generation = _generation;
        nint monitor = _monitor;
        CompositionNative.Device? device = null;
        try {
            device = await Task.Run(() => {
                Marshal.ThrowExceptionForHR(CompositionNative.ui_video_create(w, h, fw, fh, monitor, out var created));
                return created;
            });
            if (generation != _generation || !CanCompose) return;
            _activeGpu = new GpuPair(device, w, h, fw, fh);
            device = null;
        } catch (Exception e) when (e is not AccessViolationException) {
            if (generation == _generation) FailGpu(e);
        } finally {
            device?.Dispose();
            _creatingGpu = false;
        }
    }

    private void FailGpu(Exception error) {
        _recovery.Fail(error, Environment.TickCount64);
        RetireGpu();
        UiEffectDiagnostics.Report(UiEffectFailure.VideoComposition, error);
    }

    private void RetireGpu() {
        _generation++;
        var old = _activeGpu;
        _activeGpu = null;
        // Keep the last pair visible until its CPU replacement is ready.
        if (old != null && !old.Busy) old.Dispose();
    }

    private sealed class GpuPair(CompositionNative.Device device, int w, int h, int fw, int fh) : IDisposable {
        internal CompositionNative.Device Device => device;
        internal readonly D3DImage Picture = new(), Frost = new();
        internal readonly int[] Radii = new int[6];
        internal bool Busy;
        internal bool Attached;
        internal int Misses;
        internal bool Matches(FramePair pair) => pair.Color.Width == w && pair.Color.Height == h &&
            pair.Width == fw && pair.Height == fh;

        // WPF increments D3DImage's nested lock count even when TryLock times out.
        private static bool Acquire(D3DImage image) {
            if (image.TryLock(NonBlockingLock)) return true;
            image.Unlock();
            return false;
        }

        internal bool TryAcquire() {
            if (Busy || !Acquire(Picture)) return false;
            try {
                if (Acquire(Frost)) return Busy = true;
                return false;
            } finally { if (!Busy) Picture.Unlock(); }
        }

        internal void Unlock() {
            try { Frost.Unlock(); }
            finally { Picture.Unlock(); Busy = false; }
        }

        internal double Submit(FramePair pair) {
            if (pair.Color.Device != null) {
                Marshal.ThrowExceptionForHR(CompositionNative.ui_video_submit(device, pair.Color.Slot, Radii, 6, out double elapsed));
                return elapsed;
            }
            var input = pair.Color.Buffer;
            Marshal.ThrowExceptionForHR(CompositionNative.ui_v1_submit(device, input, input.Size, w*4, Radii, 6, out double ms));
            return ms;
        }

        internal void Publish() {
            if (!Attached) {
                Picture.SetBackBuffer(D3DResourceType.IDirect3DSurface9, CompositionNative.ui_v1_surface(device, 0));
                Frost.SetBackBuffer(D3DResourceType.IDirect3DSurface9, CompositionNative.ui_v1_surface(device, 1));
                Attached = true;
            } else if (!Picture.IsFrontBufferAvailable || !Frost.IsFrontBufferAvailable) {
                throw new InvalidOperationException("D3D front buffer lost.");
            }
            Picture.AddDirtyRect(new Int32Rect(0, 0, w, h));
            Frost.AddDirtyRect(new Int32Rect(0, 0, fw, fh));
        }

        // D3DImage owns its own COM references to the displayed surfaces. Drop
        // the producer's references on the worker after the last submission.
        public void Dispose() => _ = Task.Run(device.Dispose);
    }

    private static (double X, double Y) FrostSigma(FrostParameters options, int w, int h, int fw, int fh) {
        double dx = (options.Width > 1 ? options.Width : w) / fw;
        double dy = (options.Height > 1 ? options.Height : h) / fh;
        if (!options.Stretch) dx = dy = Math.Max(dx, dy);
        return (options.Radius / 3 / dx, options.Radius / 3 / dy);
    }

    internal static bool FillRadii(int[] radii, double sigmaX, double sigmaY, int width, int height) {
        WallpaperBlurCache.ComputeBoxRadii(sigmaX, out radii[0], out radii[2], out radii[4]);
        WallpaperBlurCache.ComputeBoxRadii(sigmaY, out radii[1], out radii[3], out radii[5]);
        for (int i = 0; i < radii.Length; i++) {
            radii[i] = Math.Min(radii[i], (i % 2 == 0 ? width : height) - 1);
            if ((uint)radii[i] > 32) return false;
        }
        return true;
    }

    // Called on the dispatcher. Exactly one submission can own the two locks
    // and the decoded buffer. An old generation cannot publish into a new player.
    private async Task PresentGpu(FramePair pair, GpuPair gpu) {
        bool locked = false;
        try {
            if (gpu != _activeGpu) return;
            if (!CanCompose || !gpu.Matches(pair)) { RetireGpu(); return; }
            if (!gpu.TryAcquire()) {
                _gpuSkipped++;
                if (++gpu.Misses >= 30) throw new TimeoutException("D3D back buffers unavailable.");
                return;
            }
            gpu.Misses = 0;
            locked = true;
            var sigma = FrostSigma(_parameters, pair.Color.Width, pair.Color.Height, pair.Width, pair.Height);
            if (!FillRadii(gpu.Radii, sigma.X, sigma.Y, pair.Width, pair.Height))
                throw new NotSupportedException("Unsupported video blur radius.");
            long start = Stopwatch.GetTimestamp();
            double ms = await Task.Run(() => gpu.Submit(pair));
            _submitTime += Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (pair.Color.Device == null) _uploaded += pair.Color.Width * pair.Color.Height * 4L;
            if (ms >= 0) { _gpuTime += ms; _timedFrames++; }
            if (gpu != _activeGpu) return;
            if (!CanCompose) { RetireGpu(); return; }
            gpu.Publish();
            if (!ReferenceEquals(_picture.ImageSource, gpu.Picture)) {
                _picture.ImageSource = gpu.Picture;
                _frost.ImageSource = gpu.Frost;
            }
            if (pair.Color.Device != null) _imported++;
            _gpuPresented++;
            RecordSubmission(pair, start);
        } catch (Exception error) when (error is not AccessViolationException) {
            if (gpu == _activeGpu) FailGpu(error);
        } finally {
            try {
                if (locked) {
                    try { gpu.Unlock(); }
                    catch (Exception error) when (Recoverable(error)) { if (gpu == _activeGpu) FailGpu(error); }
                    finally { if (gpu != _activeGpu) gpu.Dispose(); }
                }
            } finally { Release(pair); }
        }
    }
}

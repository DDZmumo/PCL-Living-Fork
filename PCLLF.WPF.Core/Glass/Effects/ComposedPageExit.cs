// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Buffers;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Controls;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PCLLF.Wpf.Glass;

/// <summary>A cancellable, non-interactive exit visual. No snapshot of the window or the incoming page.</summary>
public sealed class ComposedPageExit : IDisposable {
    private nint _page, _hwnd;
    private bool _failed, _preparing;
    private long _generation;

    // Only the HWND target belongs to the UI thread. During device creation, keep
    // transitions on WPF instead of waiting on the driver from the input handler.
    public async Task PrepareAsync(FrameworkElement owner) {
        if (_failed || _preparing || _page != 0 || !DevComposition.PageRequested ||
            !owner.IsVisible || !DevComposition.Eligible(owner) ||
            PresentationSource.FromVisual(owner) is not HwndSource source) return;
        var generation = ++_generation;
        var hwnd = source.Handle;
        var dispatcher = owner.Dispatcher;
        _preparing = true;
        nint prepared = 0;
        try {
            await Task.Run(() => Marshal.ThrowExceptionForHR(CompositionNative.page_prepare(out prepared))).ConfigureAwait(false);
            await dispatcher.InvokeAsync(() => {
                if (generation != _generation || !owner.IsVisible || !DevComposition.Eligible(owner) ||
                    PresentationSource.FromVisual(owner) is not HwndSource current || current.Handle != hwnd) return;
                Marshal.ThrowExceptionForHR(CompositionNative.page_attach(prepared, hwnd));
                _hwnd = hwnd;
                _page = prepared;
                prepared = 0;
            }).Task.ConfigureAwait(false);
        } catch (OperationCanceledException) when (dispatcher.HasShutdownStarted) { }
        catch (Exception error) when (error is not AccessViolationException) {
            UiEffectDiagnostics.Report(UiEffectFailure.PageComposition, error);
        } finally {
            if (prepared != 0) CompositionNative.page_destroy(prepared);
            if (!dispatcher.HasShutdownStarted) _ = dispatcher.BeginInvoke(new Action(() => {
                if (generation == _generation) _preparing = false;
            }));
        }
    }
    private FrameworkElement? _host;
    private Matrix _toDevice;
    private Point _origin;
    private Size _size;
    public int CompletedSubmissions { get; private set; }
    public double CaptureMilliseconds { get; private set; }

    private static bool Position(FrameworkElement host, out nint hwnd, out Matrix dpi, out Point origin) {
        hwnd = 0; dpi = Matrix.Identity; origin = default;
        if (!host.IsVisible || !host.IsArrangeValid || !DevComposition.Eligible(host) ||
            PresentationSource.FromVisual(host) is not HwndSource { RootVisual: Visual root, CompositionTarget: { } target } source)
            return false;
        hwnd = source.Handle;
        dpi = target.TransformToDevice;
        var transform = host.TransformToAncestor(root);
        if (!transform.TryTransform(default, out var top) ||
            !transform.TryTransform(new Point(1,0), out var right) ||
            !transform.TryTransform(new Point(0,1), out var down) ||
            (right-top-new Vector(1,0)).Length > .001 || (down-top-new Vector(0,1)).Length > .001) return false;
        if (!InsideClips(host)) return false;
        origin = dpi.Transform(top);
        return true;
    }

    // The HWND overlay cannot inherit the WPF clip chain. Only admit a
    // completely visible page, including after a resize or a shell reveal.
    internal static bool InsideClips(FrameworkElement host) {
        var page = new Rect(host.RenderSize);
        for (var ancestor = VisualTreeHelper.GetParent(host) as Visual; ancestor != null;
             ancestor = VisualTreeHelper.GetParent(ancestor) as Visual) {
            if (VisualTreeHelper.GetClip(ancestor) is not { } clip) continue;
            var bounds = host.TransformToAncestor(ancestor).TransformBounds(page);
            if (clip.FillContainsWithDetail(new RectangleGeometry(bounds)) != IntersectionDetail.FullyContains)
                return false;
        }
        return true;
    }

    internal static float[] DevicePoses(float[] poses, float scale) {
        var result = (float[])poses.Clone();
        for (int i = 2; i < result.Length; i += 3) result[i] *= scale;
        return result;
    }

    public bool TryShow(FrameworkElement host, float[] poses) {
        if (_failed || !DevComposition.PageRequested || poses.Length is < 6 or > 363 || poses.Length % 3 != 0) return false;
        try {
            if (_page == 0) return false;
            if (!Position(host, out var hwnd, out _toDevice, out _origin)) return false;
            _size = host.RenderSize;
            int w = checked((int)Math.Ceiling(_size.Width * _toDevice.M11));
            int h = checked((int)Math.Ceiling(_size.Height * _toDevice.M22));
            if (w is < 1 or > 4096 || h is < 1 or > 4096 || w*h > 4_000_000) return false;
            if (hwnd != _hwnd) return false;
            long start = Stopwatch.GetTimestamp();
            var pixels = ArrayPool<byte>.Shared.Rent(w*h*4);
            try {
                var bitmap = new RenderTargetBitmap(w, h, 96*_toDevice.M11, 96*_toDevice.M22, PixelFormats.Pbgra32);
                bitmap.Render(host);
                bitmap.CopyPixels(pixels, w*4, 0);
                CaptureMilliseconds += Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                var devicePoses = DevicePoses(poses, (float)_toDevice.M22);
                Marshal.ThrowExceptionForHR(CompositionNative.page_show(_page, pixels, w*h*4, w, h,
                    (float)_origin.X, (float)_origin.Y, devicePoses, poses.Length / 3));
            } finally { ArrayPool<byte>.Shared.Return(pixels, clearArray: true); }
            CompletedSubmissions++;
            _host = host;
            return true;
        } catch (Exception error) when (error is not AccessViolationException) {
            Fail(error);
            return false;
        }
    }

    public bool IsAligned() {
        try {
            return _host is { } host && host.RenderSize == _size &&
                Position(host, out var hwnd, out var dpi, out var origin) &&
                hwnd == _hwnd && dpi == _toDevice && (origin - _origin).Length < .5;
        } catch (InvalidOperationException) { return false; }
    }

    public void Cancel() {
        if (_host == null) return;
        _host = null;
        try { Marshal.ThrowExceptionForHR(CompositionNative.page_hide(_page)); }
        catch (Exception error) when (error is not AccessViolationException) { Fail(error); }
    }

    private void Fail(Exception error) {
        _failed = true;
        Dispose();
        UiEffectDiagnostics.Report(UiEffectFailure.PageComposition, error);
    }

    public void Dispose() {
        ++_generation;
        _preparing = false;
        _host = null;
        if (_page == 0) return;
        CompositionNative.page_destroy(_page);
        _page = 0;
    }
}

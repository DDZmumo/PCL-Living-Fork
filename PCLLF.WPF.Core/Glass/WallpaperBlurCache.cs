// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace PCLLF.Wpf.Glass;

/// <summary>
/// Shares an already-rendered wallpaper blur between surfaces of the same host.
/// Call on the host's Dispatcher, outside OnRender (for example, in a coalesced callback).
/// Only the supplied image is drawn; the host and its UI descendants are never captured.
/// </summary>
internal static partial class WallpaperBlurCache {
    private const int MaxDimension = 4096;
    private const long MaxPixels = 8_000_000;
    private const int MaxCachedEntries = 6;
    private static readonly ConditionalWeakTable<FrameworkElement, HostCache> Hosts = new();
    private static readonly ConditionalWeakTable<FrameworkElement, FrameworkElement> CacheOwners = new();
    private static readonly ConditionalWeakTable<ImageSource, SourceStamp> SourceStamps = new();
    private static readonly ConditionalWeakTable<ImageSource, object> VideoFrames = new();
    private static readonly ConditionalWeakTable<ImageSource, object> Private = new();
    internal static void MarkPrivate(ImageSource source) => Private.Add(source, new object());
    private static readonly ImageSource EmptySource = EmptyImage();
    private static long _buildCount;

    internal readonly record struct Frame(ImageSource Source, double Padding);

    /// <summary>Successful raster builds; cache hits and unblurred fallbacks do not increment it.</summary>
    internal static long BuildCount => Interlocked.Read(ref _buildCount);

    internal static void RegisterVideoFrame(ImageSource source) => VideoFrames.Add(source, new object());
    internal static bool IsVideoFrame(ImageSource source) => VideoFrames.TryGetValue(source, out _);

    internal static long SourceRevision(ImageSource source) {
        if (SourceStamps.TryGetValue(source, out var stamp)) return stamp.Revision;
        return source.IsFrozen ? 0 : SourceStamps.GetValue(source, static image => new SourceStamp(image)).Revision;
    }

    internal static void ShareHostCache(FrameworkElement host, FrameworkElement? owner) {
        // A popup keeps its own sampling coordinates, but identical raster keys
        // can reuse the same bounded cache as the original wallpaper host.
        host.Dispatcher.VerifyAccess();
        if (owner != null && owner.Dispatcher != host.Dispatcher) owner = null;
        if (CacheOwners.TryGetValue(host, out var current) && ReferenceEquals(current, owner)) return;
        CacheOwners.Remove(host);
        if (owner is not null) CacheOwners.Add(host, owner);
    }

    private static FrameworkElement CacheOwner(FrameworkElement host) =>
        CacheOwners.TryGetValue(host, out var owner) ? owner : host;

    internal static void RemoveSource(FrameworkElement host, ImageSource source) {
        host.Dispatcher.VerifyAccess();
        if (Hosts.TryGetValue(host, out HostCache? cache)) {
            cache.Remove(source);
            cache.Planes?.RemoveAll(item => ReferenceEquals(item.Key.Source, source));
            for (int i = cache.Pending.Count - 1; i >= 0; --i)
                if (ReferenceEquals(cache.Pending[i].Input.Source, source)) cache.Pending[i].Cancel();
        }
    }

    // The owner is dispatcher-confined. Counting lookups is opt-in for local measurements.
    internal static (long Hits, long Evictions, long Bytes, int Count) Statistics(FrameworkElement host) {
        host.Dispatcher.VerifyAccess();
        var cache = Hosts.GetValue(CacheOwner(host), static _ => new HostCache());
        cache.Measure = true;
        return (cache.Hits, cache.Evictions, cache.Pixels * 4, cache.Entries.Count);
    }

    internal static bool TryGet(FrameworkElement host, ImageSource source, Stretch stretch, double radius, out Frame frame) {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(source);
        host.Dispatcher.VerifyAccess();
        source.Dispatcher?.VerifyAccess();

        if (IsVideoFrame(source)) { frame = new(source, 0); return true; }
        if (!TryBuildKey(host, source, stretch, radius, out Key key)) { frame = Unblurred(source); return true; }
        if (radius == 0) { frame = Unblurred(source); return true; }
        if (Hosts.TryGetValue(CacheOwner(host), out HostCache? cache) && cache.Find(key, out frame)) return true;
        frame = default;
        return false;
    }

    internal static Frame GetOrCreate(FrameworkElement host, ImageSource source, Stretch stretch, double radius) {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(source);
        host.Dispatcher.VerifyAccess();
        source.Dispatcher?.VerifyAccess();

        if (IsVideoFrame(source)) return new(source, 0);
        if (!TryBuildKey(host, source, stretch, radius, out Key key) || radius == 0) return Unblurred(source);
        HostCache cache = Hosts.GetValue(CacheOwner(host), static _ => new HostCache());
        if (cache.Find(key, out var hit)) return hit;
        // A detached render can raise layout notifications. A reentrant request must
        // not recursively build the same host's texture before the first one is ready.
        if (cache.Building) return Unblurred(source);
        cache.Building = true;
        Frame frame;
        try { frame = Render(key); }
        catch (Exception error) when (Recoverable(error)) { frame = Unblurred(source); }
        finally { cache.Building = false; }
        // A failed render must not poison later requests for the same key.
        if (frame.Padding > 0 && frame.Source is BitmapSource bitmap && SourceRevision(source) == key.Revision)
            cache.Add(key, frame, (long)bitmap.PixelWidth * bitmap.PixelHeight);
        return frame;
    }

    // The higher resolution changes sampling density only. Radius, fit, DIP padding and
    // the per-host pixel budget stay identical so switching profiles never moves the image.
    internal static bool HighDetail(FrameworkElement host) =>
        PCLLF.Wpf.Motion.MotionPreferences.Profile == PCLCS.VisualProfile.Quality &&
        RenderCapability.Tier > 0 && RenderOptions.ProcessRenderMode != System.Windows.Interop.RenderMode.SoftwareOnly &&
        !UiEffects.IsCpu(host) && !SystemParameters.HighContrast;

    private static bool TryBuildKey(FrameworkElement host, ImageSource source, Stretch stretch, double radius, out Key key) {
        Size size = host.RenderSize;
        if (!double.IsFinite(radius) || radius < 0 || !Positive(size.Width) || !Positive(size.Height)) { key = default; return false; }
        DpiScale dpi = VisualTreeHelper.GetDpi(host);
        if (!Positive(dpi.DpiScaleX) || !Positive(dpi.DpiScaleY)) { key = default; return false; }
        key = new Key(source, SourceRevision(source), size, dpi.DpiScaleX, dpi.DpiScaleY, stretch, radius, HighDetail(host));
        return true;
    }

    internal static bool TryStaticPlane(FrameworkElement host, ImageSource source, Stretch stretch, double radius, out Frame frame) {
        frame = default;
        if (source is not BitmapSource { IsFrozen: true } bitmap || radius is < 10 or > 100 ||
            Private.TryGetValue(source, out _) || IsVideoFrame(source) || !ReferenceEquals(CacheOwner(host), host) ||
            !TryBuildKey(host, source, stretch, radius, out var key)) return false;
        double w = (key.Size.Width + 4 * radius) * Math.Max(1, key.DpiX);
        double h = (key.Size.Height + 4 * radius) * Math.Max(1, key.DpiY);
        if (w > MaxDimension || h > MaxDimension || w * h > MaxPixels) return false;
        var cache = Hosts.GetValue(host, static _ => new HostCache());
        var planes = cache.Planes ??= new(2);
        foreach (var item in planes) {
            if (item.Key.Matches(key) && item.Image.TryGetTarget(out var shared)) {
                frame = new(shared, 2 * radius);
                return true;
            }
        }
        var image = StaticPlane(bitmap, key.Size, stretch, radius, key.Detail);
        if (planes.Count == 2) planes.RemoveAt(0);
        planes.Add((key, new(image)));
        frame = new(image, 2 * radius);
        return true;
    }

    // Keep a single detached, mirrored wallpaper plane. WPF can cache its Gaussian
    // blur on the composition device. No window capture or UI-thread pixel readback.
    private static DrawingImage StaticPlane(BitmapSource source, Size size, Stretch stretch, double radius, bool detail) {
        double pad = 2 * radius;
        var bounds = new Rect(0, 0, size.Width + 2 * pad, size.Height + 2 * pad);
        var brush = new ImageBrush(source) {
            ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(new Point(pad, pad), size),
            Stretch = stretch, TileMode = TileMode.FlipXY
        };
        brush.Freeze();
        var plane = new DrawingVisual { Effect = new BlurEffect {
            Radius = radius, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance
        }};
        using (var dc = plane.RenderOpen()) dc.DrawRectangle(brush, null, bounds);
        var clip = new ContainerVisual { Clip = new RectangleGeometry(bounds) };
        clip.Children.Add(plane);
        var cache = new BitmapCacheBrush(clip) { BitmapCache = new BitmapCache { RenderAtScale = detail ? .75 : .5 } };
        return new DrawingImage(new GeometryDrawing(cache, null, new RectangleGeometry(bounds)));
    }

    private static Raster? Capture(Key key) {
        double padding = key.Radius * 2;
        double width = key.Size.Width + padding * 2, height = key.Size.Height + padding * 2;
        if (!Positive(width) || !Positive(height)) return null;
        double wantedWidth = Math.Ceiling(width * key.DpiX), wantedHeight = Math.Ceiling(height * key.DpiY);
        if (!Positive(wantedWidth) || !Positive(wantedHeight)) return null;
        double blurScale = key.Radius >= 30 ? 0.28 : key.Radius >= 18 ? 0.35 : key.Radius >= 10 ? 0.5 : 1;
        if (key.Detail) blurScale = Math.Min(1, blurScale * 1.4);
        double minScale = Math.Min(1, 64 / Math.Min(wantedWidth, wantedHeight));
        double reduction = Math.Min(1, Math.Min(MaxDimension / wantedWidth, MaxDimension / wantedHeight));
        reduction = Math.Min(reduction, Math.Sqrt((double)MaxPixels / wantedWidth / wantedHeight));
        reduction = Math.Min(reduction, Math.Max(blurScale, minScale));
        int pixelWidth = Math.Max(1, (int)Math.Floor(wantedWidth * reduction));
        int pixelHeight = Math.Max(1, (int)Math.Floor(wantedHeight * reduction));
        pixelWidth = Math.Min(MaxDimension, pixelWidth); pixelHeight = Math.Min(MaxDimension, pixelHeight);
        if ((long)pixelWidth * pixelHeight > MaxPixels) pixelHeight = Math.Max(1, (int)(MaxPixels / pixelWidth));

        // Derive output DPI from the chosen pixels, so downsampling/rounding never
        // changes the image's DIP size or the caller's exact 2*radius padding.
        double outputDpiX = 96 * pixelWidth / width, outputDpiY = 96 * pixelHeight / height;
        var brush = new ImageBrush(key.Source) {
            Stretch = key.Stretch,
            AlignmentX = AlignmentX.Center,
            AlignmentY = AlignmentY.Center,
            Viewport = new Rect(padding, padding, key.Size.Width, key.Size.Height),
            ViewportUnits = BrushMappingMode.Absolute,
            TileMode = TileMode.FlipXY
        };
        if (key.Source.IsFrozen) brush.Freeze();
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.LowQuality);
        using (DrawingContext context = visual.RenderOpen()) {
            context.DrawRectangle(brush, null, new Rect(0, 0, width, height));
        }
        var raster = new RenderTargetBitmap(pixelWidth, pixelHeight, outputDpiX, outputDpiY, PixelFormats.Pbgra32);
        raster.Render(visual);

        raster.Freeze();
        return new Raster(raster, padding, key.Radius / 3d * (pixelWidth / width),
            key.Radius / 3d * (pixelHeight / height), Private.TryGetValue(key.Source, out _));
    }

    private static Frame Render(Key key) {
        if (Capture(key) is not { } raster) return Unblurred(key.Source);
        var frame = raster.Filter(CancellationToken.None);
        Interlocked.Increment(ref _buildCount);
        return frame;
    }

    private readonly record struct Raster(BitmapSource Image, double Padding, double SigmaX, double SigmaY, bool Sensitive) {
        internal Frame Filter(CancellationToken token) {
            int w = Image.PixelWidth, h = Image.PixelHeight, stride = checked(w * 4);
            var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(checked(stride * h));
            try {
                token.ThrowIfCancellationRequested();
                Image.CopyPixels(buffer, stride, 0);
                BlurPbgra32(buffer, w, h, SigmaX, SigmaY, token, Sensitive);
                token.ThrowIfCancellationRequested();
                var output = BitmapSource.Create(w, h, Image.DpiX, Image.DpiY, PixelFormats.Pbgra32, null, buffer, stride);
                output.Freeze();
                return new Frame(output, Padding);
            } finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer, clearArray: Sensitive); }
        }
    }

    internal static unsafe void BlurPbgra32(byte[] pixels, int width, int height, double sigmaX, double sigmaY,
        CancellationToken token = default, bool clear = false) {
        token.ThrowIfCancellationRequested();
        if (width <= 1 && height <= 1) return;
        ComputeBoxRadii(sigmaX, out int rx0, out int rx1, out int rx2);
        ComputeBoxRadii(sigmaY, out int ry0, out int ry1, out int ry2);
        if (rx0 == 0 && rx1 == 0 && rx2 == 0 && ry0 == 0 && ry1 == 0 && ry2 == 0) return;

        int length = checked(width * height * 4);
        if (width <= 0 || height <= 0 || length > pixels.Length) throw new ArgumentOutOfRangeException(nameof(width));
        byte[] scratch = System.Buffers.ArrayPool<byte>.Shared.Rent(length);
        int[]? verticalAcc = null;
        try {
            // Private captures continue through the cleared-scratch path.
            bool small = Avx2.IsSupported && !clear && width >= 8;
            int accLength = small && Math.Max(ry0, Math.Max(ry1, ry2)) <= 7 ? 0 : width * 4;
            if (accLength > 4096) verticalAcc = System.Buffers.ArrayPool<int>.Shared.Rent(accLength);
            Span<int> acc = verticalAcc is not null ? verticalAcc.AsSpan(0, accLength) : stackalloc int[accLength];
            fixed (byte* pA = pixels)
            fixed (byte* pB = scratch)
            fixed (int* pAcc = acc) {
                byte* cur = pA;
                byte* tmp = pB;
                ReadOnlySpan<int> rx = [rx0, rx1, rx2];
                ReadOnlySpan<int> ry = [ry0, ry1, ry2];
                for (int pass = 0; pass < 3; pass++) {
                    int hRadius = rx[pass];
                    if (hRadius > 0 && width > 1) {
                        // Bound the padded scanline on the stack to just over 4 KiB.
                        if (small && hRadius <= 7 && width <= 1024)
                            BoxBlurSmall(cur, tmp, width, height, hRadius, true, token);
                        else BoxBlurHorizontal(cur, tmp, width, height, Math.Min(hRadius, width - 1), token);
                        byte* swap = cur; cur = tmp; tmp = swap;
                    }
                    int vRadius = ry[pass];
                    if (vRadius > 0 && height > 1) {
                        if (small && vRadius <= 7)
                            BoxBlurSmall(cur, tmp, width, height, Math.Min(vRadius, height - 1), false, token);
                        else BoxBlurVertical(cur, tmp, pAcc, width, height, Math.Min(vRadius, height - 1), token);
                        byte* swap = cur; cur = tmp; tmp = swap;
                    }
                }
                if (cur != pA) {
                    long byteCount = (long)width * height * 4;
                    Buffer.MemoryCopy(cur, pA, byteCount, byteCount);
                }
            }
        }
        finally {
            if (verticalAcc is not null) System.Buffers.ArrayPool<int>.Shared.Return(verticalAcc, clear);
            System.Buffers.ArrayPool<byte>.Shared.Return(scratch, clear);
        }
    }

    // W3C SVG feGaussianBlur 3-pass symmetric box filter radii matching Gaussian standard deviation sigma.
    internal static void ComputeBoxRadii(double sigma, out int r0, out int r1, out int r2) {
        if (!double.IsFinite(sigma) || sigma <= 0.15) { r0 = r1 = r2 = 0; return; }
        double wIdeal = Math.Sqrt(4d * sigma * sigma + 1d);
        int wl = (int)Math.Floor(wIdeal);
        if ((wl & 1) == 0) wl = Math.Max(1, wl - 1);
        int wu = wl + 2;
        double mIdeal = (12d * sigma * sigma - 3d * wl * wl - 12d * wl - 9d) / (-4d * wl - 4d);
        int m = Math.Clamp((int)Math.Round(mIdeal), 0, 3);
        int rl = (wl - 1) >> 1;
        int ru = (wu - 1) >> 1;
        r0 = m > 0 ? rl : ru;
        r1 = m > 1 ? rl : ru;
        r2 = m > 2 ? rl : ru;
    }

    // The reduced-resolution video frost usually has 3- to 9-tap kernels.
    // Eight BGRA pixels fit per iteration. For k <= 15, rounding the reciprocal
    // up to 16 bits cannot change the integer quotient: (255*k + k/2)*(k-1)
    // is below 65536, even for an all-white input. Larger radii use sliding sums.
    private static unsafe void BoxBlurSmall(byte* src, byte* dst, int width, int height, int radius, bool horizontal, CancellationToken token) {
        int stride = width * 4, taps = radius * 2 + 1;
        var rounding = Vector256.Create((ushort)radius);
        var inverse = Vector256.Create((ushort)((65536 + taps - 1) / taps));
        byte** rows = stackalloc byte*[15];
        byte* padded = stackalloc byte[horizontal ? stride + 8 * radius : 0];
        if (horizontal)
            for (int k = 0; k < taps; k++) rows[k] = padded + k * 4;

        for (int y = 0; y < height; y++) {
            if ((y & 31) == 0) token.ThrowIfCancellationRequested();
            if (horizontal) {
                // Extend both edges by the exact clamped pixel, including alpha.
                byte* row = src + y * stride;
                Buffer.MemoryCopy(row, padded + radius * 4, stride, stride);
                for (int k = 0; k < radius; k++) {
                    ((uint*)padded)[k] = *(uint*)row;
                    ((uint*)padded)[radius + width + k] = ((uint*)row)[width - 1];
                }
            } else {
                for (int k = 0; k < taps; k++)
                    rows[k] = src + Math.Clamp(y + k - radius, 0, height - 1) * stride;
            }
            // The final vector may overlap the preceding output, never the source.
            for (int i = 0; ; i = Math.Min(i + 32, stride - 32)) {
                var lo = rounding;
                var hi = rounding;
                for (int k = 0; k < taps; k++) {
                    var pixels = Avx.LoadVector256(rows[k] + i);
                    lo = Avx2.Add(lo, Avx2.UnpackLow(pixels, Vector256<byte>.Zero).AsUInt16());
                    hi = Avx2.Add(hi, Avx2.UnpackHigh(pixels, Vector256<byte>.Zero).AsUInt16());
                }
                var left = Avx2.MultiplyHigh(lo, inverse).AsInt16();
                var right = Avx2.MultiplyHigh(hi, inverse).AsInt16();
                Avx.Store(dst + y * stride + i, Avx2.PackUnsignedSaturate(left, right));
                if (i == stride - 32) break;
            }
        }
    }

    private static unsafe void BoxBlurHorizontal(byte* src, byte* dst, int width, int height, int radius, CancellationToken token) {
        unchecked {
            int kernel = radius * 2 + 1;
            ulong inv = ((1UL << 32) + (ulong)kernel - 1) / (ulong)kernel;
            ulong half = (ulong)(kernel >> 1);
            int stride = width * 4;
            int lastX = width - 1;

            for (int y = 0; y < height; y++) {
                if ((y & 31) == 0) token.ThrowIfCancellationRequested();
                byte* rowSrc = src + (long)y * stride;
                byte* rowDst = dst + (long)y * stride;

                int b0 = rowSrc[0], g0 = rowSrc[1], r0 = rowSrc[2], a0 = rowSrc[3];
                int sumB = b0 * (radius + 1), sumG = g0 * (radius + 1), sumR = r0 * (radius + 1), sumA = a0 * (radius + 1);
                for (int k = 1; k <= radius; k++) {
                    int idx = Math.Min(k, lastX) << 2;
                    sumB += rowSrc[idx];
                    sumG += rowSrc[idx + 1];
                    sumR += rowSrc[idx + 2];
                    sumA += rowSrc[idx + 3];
                }

                for (int x = 0; x < width; x++) {
                    int outIdx = x << 2;
                    rowDst[outIdx] = (byte)((((ulong)(uint)sumB + half) * inv) >> 32);
                    rowDst[outIdx + 1] = (byte)((((ulong)(uint)sumG + half) * inv) >> 32);
                    rowDst[outIdx + 2] = (byte)((((ulong)(uint)sumR + half) * inv) >> 32);
                    rowDst[outIdx + 3] = (byte)((((ulong)(uint)sumA + half) * inv) >> 32);

                    int leftIdx = Math.Max(x - radius, 0) << 2;
                    int rightIdx = Math.Min(x + radius + 1, lastX) << 2;
                    sumB += rowSrc[rightIdx] - rowSrc[leftIdx];
                    sumG += rowSrc[rightIdx + 1] - rowSrc[leftIdx + 1];
                    sumR += rowSrc[rightIdx + 2] - rowSrc[leftIdx + 2];
                    sumA += rowSrc[rightIdx + 3] - rowSrc[leftIdx + 3];
                }
            }
        }
    }

    private static unsafe void BoxBlurVertical(byte* src, byte* dst, int* acc, int width, int height, int radius, CancellationToken token) {
        unchecked {
            int kernel = radius * 2 + 1;
            ulong inv = ((1UL << 32) + (ulong)kernel - 1) / (ulong)kernel;
            ulong half = (ulong)(kernel >> 1);
            int rowBytes = width * 4;
            int lastY = height - 1;
            var rounding = Vector256.Create((int)half);
            var reciprocal = Vector256.Create((uint)inv);

            for (int i = 0; i < rowBytes; i++) {
                acc[i] = src[i] * (radius + 1);
            }
            for (int k = 1; k <= radius; k++) {
                byte* kRow = src + (long)Math.Min(k, lastY) * rowBytes;
                for (int i = 0; i < rowBytes; i++) {
                    acc[i] += kRow[i];
                }
            }

            for (int y = 0; y < height; y++) {
                if ((y & 31) == 0) token.ThrowIfCancellationRequested();
                byte* dstRow = dst + (long)y * rowBytes;
                byte* topRow = src + (long)Math.Max(y - radius, 0) * rowBytes;
                byte* botRow = src + (long)Math.Min(y + radius + 1, lastY) * rowBytes;
                int i = 0;
                if (Avx2.IsSupported) {
                    for (; i <= rowBytes - Vector256<int>.Count; i += Vector256<int>.Count) {
                        var sums = Avx.LoadVector256(acc + i);
                        var rounded = Avx2.Add(sums, rounding).AsUInt32();
                        // AVX2 widens only even lanes for uint multiplication. Split the lanes
                        // and take the high halves to keep the scalar rounding bit for bit.
                        var even = Avx2.ShiftRightLogical(Avx2.Multiply(rounded, reciprocal), 32);
                        var oddInputs = Avx2.ShiftRightLogical(rounded.AsUInt64(), 32).AsUInt32();
                        var odd = Avx2.Multiply(oddInputs, reciprocal);
                        var averages = Avx2.Blend(even.AsInt32(), odd.AsInt32(), 0b10101010);
                        var words = Sse2.PackSignedSaturate(averages.GetLower(), averages.GetUpper());
                        var bytes = Sse2.PackUnsignedSaturate(words, words);
                        Unsafe.WriteUnaligned(dstRow + i, bytes.AsUInt64().ToScalar());

                        var entering = Avx2.ConvertToVector256Int32(botRow + i);
                        var leaving = Avx2.ConvertToVector256Int32(topRow + i);
                        Avx.Store(acc + i, Avx2.Add(sums, Avx2.Subtract(entering, leaving)));
                    }
                }
                for (; i < rowBytes; i++) {
                    int s = acc[i];
                    dstRow[i] = (byte)((((ulong)(uint)s + half) * inv) >> 32);
                    acc[i] = s + botRow[i] - topRow[i];
                }
            }
        }
    }

    private static bool Positive(double value) => double.IsFinite(value) && value > 0;
    private static bool Recoverable(Exception error) => error is ArgumentException or InvalidOperationException or NotSupportedException or OutOfMemoryException or ExternalException;

    private static Frame Unblurred(ImageSource source) {
        if (source.IsFrozen) return new Frame(source, 0);
        try {
            var snapshot = (ImageSource)source.CloneCurrentValue();
            if (snapshot.CanFreeze) { snapshot.Freeze(); return new Frame(snapshot, 0); }
        }
        catch (Exception error) when (Recoverable(error)) { }
        // Dynamic/unfreezable sources cannot safely become shared cached state.
        // The surrounding material still supplies its own fallback tint.
        return new Frame(EmptySource, 0);
    }

    private static ImageSource EmptyImage() { var image = new DrawingImage(); image.Freeze(); return image; }

    private sealed class HostCache {
        internal readonly List<Entry> Entries = new(MaxCachedEntries);
        internal bool Building, Measure;
        internal List<(Key Key, WeakReference<DrawingImage> Image)>? Planes;
        internal readonly List<PendingRaster> Pending = new(2);
        internal long Pixels, Hits, Evictions;

        internal bool Find(Key key, out Frame frame) {
            for (int i = 0; i < Entries.Count; i++) {
                Entry existing = Entries[i];
                if (!existing.Key.Matches(key)) continue;
                if (i != 0) { Entries.RemoveAt(i); Entries.Insert(0, existing); }
                if (Measure) Hits++;
                frame = existing.Frame;
                return true;
            }
            frame = default;
            return false;
        }

        internal void Remove(ImageSource source, long? keepRevision = null) {
            for (int i = Entries.Count - 1; i >= 0; i--) {
                var key = Entries[i].Key;
                if (ReferenceEquals(key.Source, source) && key.Revision != keepRevision) RemoveAt(i);
            }
        }

        internal void Add(Key key, Frame frame, long pixels) {
            // Old revisions cannot be reused. Limit the entire host's retained Pbgra32
            // output to one maximum-size raster, even when all six slots are populated.
            if (key.Revision != 0) Remove(key.Source, key.Revision);
            while (Entries.Count != 0 && (Entries.Count >= MaxCachedEntries || Pixels + pixels > MaxPixels))
                RemoveAt(Entries.Count - 1);
            Entries.Insert(0, new Entry(key, frame, pixels));
            Pixels += pixels;
        }

        internal void ReleaseFrames() {
            for (int i = Pending.Count - 1; i >= 0; --i) Pending[i].Cancel();
            Planes?.Clear();
            while (Entries.Count != 0) RemoveAt(Entries.Count - 1);
        }

        internal void TrimToCurrent(FrameworkElement host) {
            // Plane images are weak but their keys still reference the decoded source.
            Planes?.RemoveAll(static plane => !plane.Image.TryGetTarget(out _));
            if (Entries.Count == 0) return;
            var first = Entries[0].Key;
            for (int i = Entries.Count - 1; i >= 0; --i) {
                var key = Entries[i].Key;
                if (!ReferenceEquals(key.Source, first.Source) || key.Stretch != first.Stretch ||
                    !TryBuildKey(host, key.Source, key.Stretch, key.Radius, out var current) || !key.Matches(current))
                    RemoveAt(i);
            }
            while (Entries.Count > 2) RemoveAt(Entries.Count - 1);
        }

        private void RemoveAt(int index) {
            Pixels -= Entries[index].Pixels;
            Entries.RemoveAt(index);
            if (Measure) Evictions++;
        }
    }
    private sealed record Entry(Key Key, Frame Frame, long Pixels);
    private readonly record struct Key(ImageSource Source, long Revision, Size Size, double DpiX, double DpiY, Stretch Stretch, double Radius, bool Detail) {
        internal bool Matches(Key other) => ReferenceEquals(Source, other.Source) && Revision == other.Revision &&
            Size == other.Size && DpiX == other.DpiX && DpiY == other.DpiY && Stretch == other.Stretch && Radius == other.Radius && Detail == other.Detail;
    }
    private sealed class SourceStamp {
        private long _revision;
        internal long Revision => Interlocked.Read(ref _revision);
        internal SourceStamp(ImageSource source) => source.Changed += OnChanged;
        private void OnChanged(object? sender, EventArgs args) => Interlocked.Increment(ref _revision);
    }
}

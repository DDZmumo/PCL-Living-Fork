// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PCLLF.Wpf.Glass;

/// <summary>Present external BGRA frames and their frosted copy in the same dispatcher turn.</summary>
public sealed class SceneWallpaperFrames
{
    readonly WriteableBitmap picture, frost;
    readonly (int Left, int Right)[] columns;
    readonly byte[] background, blur;
    byte[]? scenerySample;
    bool sceneryDirty;
    readonly (int Offset, int Fraction)[] horizontal;
    readonly DrawingGroup scenery = new();
    readonly DrawingGroup overlays = new();
    readonly DrawingGroup persistent = new();
    readonly ScaleTransform projection = new();
    readonly List<Plane> planes = new();
    readonly int width, height, fw, fh;
    public ImageSource BaseFrame => picture;
    public DrawingImage Source { get; }
    public DrawingImage FrostedSource { get; }

    public SceneWallpaperFrames(int width, int height)
    {
        this.width = width;
        this.height = height;
        // The 24 DIP frosted surface is subsequently enlarged by WPF. Cap
        // only its sampling grid, keeping the sharp video and layers intact.
        int divisor = width >= 1600 ? 6 : 5;
        fw = width / divisor;
        fh = height / divisor;
        columns = VideoWallpaperPlayback.SampleColumns(width, fw);
        blur = new byte[checked(fw * fh * 4)];
        background = new byte[blur.Length];
        horizontal = new (int, int)[fw];
        picture = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
        frost = new WriteableBitmap(fw, fh, 96, 96, PixelFormats.Pbgra32, null);
        var bounds = new Rect(0, 0, width, height);
        projection.CenterX = width * .5;
        projection.CenterY = height * .5;
        persistent.Transform = overlays.Transform = projection;
        Source = new DrawingImage(new DrawingGroup {
            ClipGeometry = new RectangleGeometry(bounds),
            Children = { new ImageDrawing(picture, bounds), scenery, overlays, persistent }
        });
        FrostedSource = new DrawingImage(new ImageDrawing(frost, bounds));
        WallpaperBlurCache.RegisterVideoFrame(FrostedSource);
    }

    // The sharp planes and the small CPU blur inputs share the same positions.
    // Only sample the premultiplied thumbnail once, not a WPF visual on every tick.
    sealed record Plane(ImageDrawing Drawing, int Width, int Height, byte[] Pixels, bool Persistent, bool Background);
    public ImageDrawing AddPlane(BitmapSource bitmap, Rect normalizedBounds, bool keepVisible = false, bool backgroundPlane = false)
    {
        var rect = new Rect(normalizedBounds.X * width, normalizedBounds.Y * height,
            normalizedBounds.Width * width, normalizedBounds.Height * height);
        var drawing = new ImageDrawing(bitmap, rect);
        (backgroundPlane ? scenery : keepVisible ? persistent : overlays).Children.Add(drawing);
        var small = new TransformedBitmap(bitmap, new ScaleTransform(
            normalizedBounds.Width * fw / bitmap.PixelWidth, normalizedBounds.Height * fh / bitmap.PixelHeight));
        var premultiplied = new FormatConvertedBitmap(small, PixelFormats.Pbgra32, null, 0);
        int w = premultiplied.PixelWidth, h = premultiplied.PixelHeight;
        // Transparent guard texels let a partially covered edge fade into the
        // background without clamping the last opaque pixel across the border.
        int stride = checked((w + 2) * 4);
        var pixels = new byte[checked(stride * (h + 2))];
        premultiplied.CopyPixels(pixels, stride, stride + 4);
        if (backgroundPlane) {
            scenerySample ??= new byte[background.Length];
            sceneryDirty = true;
            drawing.Changed += (_, _) => sceneryDirty = true;
        }
        planes.Add(new Plane(drawing, w, h, pixels, keepVisible || backgroundPlane, backgroundPlane));
        return drawing;
    }

    // A narrow window crops the video, but the foreground artwork needs to
    // fit inside the available transparent margins. Keep both sides and the
    // frosted copy at exactly the same scale.
    public void SetPlaneScale(double factor)
    {
        factor = Math.Clamp(factor, .01, 1);
        if (projection.ScaleX != factor) projection.ScaleX = projection.ScaleY = factor;
    }

    public void ShowPlanes(bool show) => overlays.Opacity = show ? 1 : 0;

    // Project pixel centers into the padded thumbnail. Quantizing the *origin*
    // to a whole frost texel would turn a small movement into a five-pixel jump.
    static (int Index, int Fraction) Sample(double center, double extent, double step, int length)
    {
        // At either border coverage changes over one destination pixel even
        // when the thumbnail is shrunk. Beyond it, sample only the clear pad.
        if (extent < 1) {
            double covered = Math.Max(0, Math.Min(extent, center + .5) - Math.Max(0, center - .5));
            return (0, (int)Math.Round(covered * 256));
        }
        if (center < .5) return (0, Math.Clamp((int)Math.Round((center + .5) * 256), 0, 256));
        if (extent - center < .5) return (length, Math.Clamp((int)Math.Round((center - extent + .5) * 256), 0, 256));
        int fixedPoint = Math.Clamp((int)Math.Round((center * step + .5) * 256), 256, length * 256);
        return (fixedPoint >> 8, fixedPoint & 255);
    }

    static int Bilinear(byte[] src, int i, int stride, int fx, int fy)
    {
        int upper = src[i] * (256 - fx) + src[i + 4] * fx;
        i += stride;
        int lower = src[i] * (256 - fx) + src[i + 4] * fx;
        return (upper * (256 - fy) + lower * fy + 32768) >> 16;
    }

    void BlendPlanes(bool sceneryOnly)
    {
        foreach (var plane in planes) {
            if (plane.Background != sceneryOnly) continue;
            if (!plane.Persistent && overlays.Opacity == 0) continue;
            var rect = plane.Background ? plane.Drawing.Rect : projection.TransformBounds(plane.Drawing.Rect);
            if (rect.IsEmpty || rect.Width <= 0 || rect.Height <= 0) continue;
            rect.Scale((double)fw / width, (double)fh / height);
            int x0 = Math.Max(0, (int)Math.Floor(rect.Left) - 1);
            int x1 = Math.Min(fw, (int)Math.Ceiling(rect.Right) + 1);
            int y0 = Math.Max(0, (int)Math.Floor(rect.Top) - 1);
            int y1 = Math.Min(fh, (int)Math.Ceiling(rect.Bottom) + 1);
            if (x0 >= x1 || y0 >= y1) continue;

            double stepX = plane.Width / rect.Width, stepY = plane.Height / rect.Height;
            for (int x = x0; x < x1; x++) {
                var (column, fraction) = Sample(x + .5 - rect.Left, rect.Width, stepX, plane.Width);
                horizontal[x] = (column * 4, fraction);
            }

            int stride = (plane.Width + 2) * 4;
            var src = plane.Pixels;
            for (int y = y0; y < y1; y++) {
                var (row, fy) = Sample(y + .5 - rect.Top, rect.Height, stepY, plane.Height);
                int d = (y * fw + x0) * 4;
                for (int x = x0; x < x1; x++, d += 4) {
                    var (offset, fx) = horizontal[x];
                    int s = row * stride + offset;
                    if ((src[s + 3] | src[s + 7] | src[s + stride + 3] | src[s + stride + 7]) == 0) continue;
                    int inverse = 255 - Bilinear(src, s + 3, stride, fx, fy);
                    for (int c = 0; c < 3; c++)
                        blur[d + c] = (byte)(Bilinear(src, s + c, stride, fx, fy) + (blur[d + c] * inverse + 127) / 255);
                }
            }
        }
    }

    // Called while the renderer has transferred ownership of the slot to this dispatcher.
    public bool TryPresent(ReadOnlySpan<byte> pixels, Size viewport, double backgroundBlur, Action positionLayers)
        => TryPresent(pixels, viewport, backgroundBlur, positionLayers, false, width * 4);

    public bool TryPresentWebGL(ReadOnlySpan<byte> rgba, Size viewport, double backgroundBlur, Action positionLayers)
        => TryPresent(rgba, viewport, backgroundBlur, positionLayers, true, width * 4);

    // The cached video already matches the stage height. Crop the authored
    // overscan by offsetting the first pixel and keeping the original stride.
    public bool TryPresentVideo(ReadOnlySpan<byte> pixels, int stride, Size viewport, Action positionLayers)
        => TryPresent(pixels, viewport, 0, positionLayers, false, stride);

    // WebGL readPixels is bottom-up RGBA. Fusing both conversions with the copy
    // avoids one full-resolution staging bitmap and a JavaScript loop per frame.
    static unsafe void CopyWebGL(ReadOnlySpan<byte> pixels, WriteableBitmap target)
    {
        int stride = target.BackBufferStride, rowBytes = target.PixelWidth * 4;
        var order = Vector128.Create((byte)2, 1, 0, 3, 6, 5, 4, 7, 10, 9, 8, 11, 14, 13, 12, 15);
        fixed (byte* source = pixels) {
            for (int y = 0; y < target.PixelHeight; y++) {
                byte* src = source + (target.PixelHeight - 1 - y) * rowBytes;
                byte* dst = (byte*)target.BackBuffer + y * stride;
                int x = 0;
                if (Avx2.IsSupported) {
                    var mask = Vector256.Create(order, order);
                    for (; x <= rowBytes - 32; x += 32)
                        Avx2.Shuffle(Vector256.Load(src + x), mask).Store(dst + x);
                }
                if (Vector128.IsHardwareAccelerated) {
                    for (; x <= rowBytes - 16; x += 16)
                        Vector128.Shuffle(Vector128.Load(src + x), order).Store(dst + x);
                }
                for (; x < rowBytes; x += 4) {
                    dst[x] = src[x + 2]; dst[x + 1] = src[x + 1];
                    dst[x + 2] = src[x]; dst[x + 3] = src[x + 3];
                }
            }
        }
    }

    bool TryPresent(ReadOnlySpan<byte> pixels, Size viewport, double backgroundBlur, Action positionLayers, bool webGL, int strideBytes)
    {
        if (strideBytes < width * 4 || (strideBytes & 3) != 0 ||
            pixels.Length < checked((height - 1) * strideBytes + width * 4)) throw new ArgumentException(nameof(pixels));
        // Keep the previous pair when WPF is still uploading either texture.
        // Never stall input waiting for a GPU fence or advance just one plane.
        if (!picture.TryLock(new Duration(TimeSpan.Zero))) return false;
        try {
            if (!frost.TryLock(new Duration(TimeSpan.Zero))) return false;
            try {
                unsafe {
                    if (webGL) {
                        CopyWebGL(pixels, picture);
                        picture.AddDirtyRect(new Int32Rect(0, 0, width, height));
                        int stride = picture.BackBufferStride / 4;
                        VideoWallpaperPlayback.SampleFrost(new ReadOnlySpan<uint>(picture.BackBuffer.ToPointer(), stride * height),
                            stride, height, columns, fh, background);
                    } else {
                        VideoWallpaperPlayback.SampleFrost(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(pixels),
                            strideBytes / 4, height, columns, fh, background);
                        fixed (byte* data = pixels)
                            picture.WritePixels(new Int32Rect(0, 0, width, height), (IntPtr)data, pixels.Length, strideBytes);
                    }
                }
                sceneryDirty = true;
                WriteLayers(viewport, backgroundBlur, positionLayers);
                return true;
            } finally { frost.Unlock(); }
        } finally { picture.Unlock(); }
    }

    // Between video frames the WPF foreground can move on its own. Recompose
    // from the last clean sample, never from a previously blurred foreground.
    public bool TryPresentLayers(Size viewport, double backgroundBlur, Action positionLayers)
    {
        if (!frost.TryLock(new Duration(TimeSpan.Zero))) return false;
        try {
            WriteLayers(viewport, backgroundBlur, positionLayers);
            return true;
        } finally { frost.Unlock(); }
    }

    void WriteLayers(Size viewport, double backgroundBlur, Action positionLayers)
    {
        positionLayers();
        // During the intervening display ticks only the foreground sprites
        // move. Reuse the exact video + scenery sample until either changes.
        if (scenerySample != null && sceneryDirty) {
            background.CopyTo(blur, 0);
            BlendPlanes(true);
            blur.CopyTo(scenerySample, 0);
            sceneryDirty = false;
        } else {
            (scenerySample ?? background).CopyTo(blur, 0);
        }
        BlendPlanes(false);
        double scale = Math.Max(viewport.Width / fw, viewport.Height / fh);
        double sigma = Math.Sqrt(24 * 24 + backgroundBlur * backgroundBlur) / (3 * Math.Max(1, scale));
        WallpaperBlurCache.BlurPbgra32(blur, fw, fh, sigma, sigma);
        frost.WritePixels(new Int32Rect(0, 0, fw, fh), blur, fw * 4, 0);
    }
}

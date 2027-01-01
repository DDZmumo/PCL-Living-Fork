// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using PCLLF.Desktop.Backend;
using SkiaSharp;

namespace PCLLF.Modern;

// Owns only the two bounded raster copies. No stream, codec or native Skia
// surface is retained, and the sharp image is decoded only once per load.
internal sealed class WallpaperBitmap(Bitmap sharp, Bitmap? frost, Size size, WallpaperPalette palette) : IDisposable
{
    public Bitmap Sharp { get; } = sharp;
    public Bitmap? Frost { get; } = frost;
    public Size Size { get; } = size;
    public WallpaperPalette Palette { get; } = palette;

    public void Dispose()
    {
        Sharp.Dispose();
        Frost?.Dispose();
    }

    private static Stream Open(string? path, bool night)
    {
        if (path != null) return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var name = night ? "DefaultBackgroundNight" : "DefaultBackground";
        return AssetLoader.Open(new Uri($"avares://PCLLF.Avalonia.Modern/Assets/{name}.png"));
    }

    internal static SKBitmap Decode(string? path, bool night, int edge, CancellationToken token, out Size size)
    {
        token.ThrowIfCancellationRequested();
        using var stream = Open(path, night);
        using var codec = SKCodec.Create(stream) ?? throw new InvalidDataException("无法识别背景图片。");
        var info = codec.Info;
        if (info.Width is < 1 or > 32768 || info.Height is < 1 or > 32768 || (long)info.Width * info.Height > 48_000_000)
            throw new InvalidDataException("背景图片尺寸过大，请先缩小图片。");
        var origin = codec.EncodedOrigin;
        bool swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or
            SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        size = swap ? new Size(info.Height, info.Width) : new Size(info.Width, info.Height);
        var scale = WallpaperQuality.DecodeScale(info.Width, info.Height, edge);
        var decodeSize = codec.GetScaledDimensions((float)scale);
        var decoded = SKBitmap.Decode(codec, Info(decodeSize.Width, decodeSize.Height))
            ?? throw new InvalidDataException("背景图片数据不完整。");
        int w = Math.Max(1, (int)Math.Round(size.Width * scale));
        int h = Math.Max(1, (int)Math.Round(size.Height * scale));
        if (!token.IsCancellationRequested && origin == SKEncodedOrigin.TopLeft &&
            decoded.Width == w && decoded.Height == h) return decoded;
        using var original = decoded;
        token.ThrowIfCancellationRequested();
        var result = new SKBitmap(Info(w, h));
        try
        {
            using var canvas = new SKCanvas(result);
            using var source = SKImage.FromBitmap(decoded);
            canvas.Clear(SKColors.Transparent);
            canvas.Translate(w / 2f, h / 2f);
            // Orient in the same pass as the size limit, including mirrored EXIF orientations.
            if (swap) canvas.RotateDegrees(90);
            switch (origin)
            {
                case SKEncodedOrigin.TopRight: case SKEncodedOrigin.RightBottom: canvas.Scale(-1, 1); break;
                case SKEncodedOrigin.BottomRight: case SKEncodedOrigin.LeftBottom: canvas.Scale(-1, -1); break;
                case SKEncodedOrigin.BottomLeft: case SKEncodedOrigin.LeftTop: canvas.Scale(1, -1); break;
            }
            if (swap) (w, h) = (h, w);
            var target = new SKRect(-w / 2f, -h / 2f, w / 2f, h / 2f);
            canvas.DrawImage(source, target, Sampling);
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    internal static WallpaperBitmap Load(string? path, bool night, WallpaperQuality quality, CancellationToken token)
    {
        using var source = Decode(path, night, quality.ImageEdge, token, out var size);
        var palette = WallpaperPalette.Sample(source);
        token.ThrowIfCancellationRequested();
        var sharp = Copy(source);
        try
        {
            var frost = quality.FrostEdge == 0 ? null : Blur(source, quality.FrostEdge);
            return new(sharp, frost, size, palette);
        }
        catch { sharp.Dispose(); throw; }
    }

    private static readonly SKSamplingOptions Sampling = new(SKFilterMode.Linear, SKMipmapMode.Linear);
    private static SKImageInfo Info(int w, int h) => new(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
    private static Bitmap Copy(SKBitmap bitmap) => new(PixelFormat.Bgra8888, AlphaFormat.Premul,
        bitmap.GetPixels(), new PixelSize(bitmap.Width, bitmap.Height), new Vector(96, 96), bitmap.RowBytes);

    // The source belongs to the caller and stays pinned only for this synchronous copy.
    internal static Bitmap? BlurFrame(IntPtr bgra, int width, int height, int edge)
    {
        using var source = new SKBitmap();
        return source.InstallPixels(Info(width, height), bgra, width * 4) ? Blur(source, edge) : null;
    }

    private static Bitmap Blur(SKBitmap source, int edge)
    {
        double scale = WallpaperQuality.DecodeScale(source.Width, source.Height, edge);
        var info = Info(Math.Max(1, (int)Math.Round(source.Width * scale)), Math.Max(1, (int)Math.Round(source.Height * scale)));
        using var reduced = source.Resize(info, Sampling) ?? throw new IOException("无法缩放背景图片。");
        using var target = new SKBitmap(info);
        using var canvas = new SKCanvas(target);
        float sigma = Math.Max(.5f, Math.Max(info.Width, info.Height) / 100f);
        using var filter = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp);
        using var paint = new SKPaint { ImageFilter = filter };
        canvas.Clear(SKColors.Transparent);
        canvas.DrawBitmap(reduced, 0, 0, paint);
        return Copy(target);
    }
}

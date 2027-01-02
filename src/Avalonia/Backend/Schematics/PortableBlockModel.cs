// SPDX-License-Identifier: MPL-2.0
using SkiaSharp;

namespace SchematicKit;

// Keep double precision until the shared model loader has generated the final
// unit quads. A model element uses one pivot, XYZ rotations, then rescaling.
public readonly record struct ModelUv(double X, double Y);
public readonly record struct ModelPoint(double X, double Y, double Z)
{
    public static ModelPoint operator +(ModelPoint p, ModelVector v) => new(p.X + v.X, p.Y + v.Y, p.Z + v.Z);
    public static ModelVector operator -(ModelPoint p, ModelPoint q) => new(p.X - q.X, p.Y - q.Y, p.Z - q.Z);
}

public readonly record struct ModelVector(double X, double Y, double Z)
{
    public static ModelVector operator *(ModelVector v, double k) => new(v.X * k, v.Y * k, v.Z * k);
    public static ModelVector operator +(ModelVector v, ModelVector w) => new(v.X + w.X, v.Y + w.Y, v.Z + w.Z);
}

internal readonly record struct AxisAngle(ModelVector Axis, double Degrees);
internal struct ModelTransform
{
    private ModelPoint origin;
    private ModelVector radians;
    private ModelVector scale;
    internal static ModelTransform Identity => new() { scale = new(1, 1, 1) };
    internal readonly bool IsIdentity => radians == default && scale == new ModelVector(1, 1, 1);

    internal void RotateAt(AxisAngle rotation, ModelPoint center)
    {
        origin = center;
        radians += rotation.Axis * (rotation.Degrees * Math.PI / 180);
    }

    internal void ScaleAt(ModelVector factor, ModelPoint center)
    {
        origin = center;
        scale = factor;
    }

    internal readonly ModelPoint Transform(ModelPoint value)
    {
        var (x, y, z) = value - origin;
        static void Rotate(ref double u, ref double v, double angle)
        {
            if (angle == 0) return;
            var (s, c) = Math.SinCos(angle);
            (u, v) = (u * c - v * s, u * s + v * c);
        }
        Rotate(ref y, ref z, radians.X);
        Rotate(ref z, ref x, radians.Y);
        Rotate(ref x, ref y, radians.Z);
        return origin + new ModelVector(x * scale.X, y * scale.Y, z * scale.Z);
    }
}

public readonly record struct ModelColor(byte R, byte G, byte B)
{
    internal static ModelColor FromRgb(byte red, byte green, byte blue) => new(red, green, blue);
}

public sealed partial class TextureAtlas
{
    private static (byte[] Pixels, int Width, int Height)? ReadPixels(Stream stream)
    {
        using var codec = SKCodec.Create(stream);
        if (codec == null || codec.EncodedFormat != SKEncodedImageFormat.Png) return null;
        var info = codec.Info;
        if (info.Width is <= 0 or > 8192 || info.Height is <= 0 or > 8192 ||
            (long)info.Width * info.Height > 16_000_000) return null;
        // VoxelTexture composites alpha itself, so premultiplication would darken glass twice.
        var format = new SKImageInfo(info.Width, info.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        using var image = new SKBitmap(format);
        if (codec.GetPixels(format, image.GetPixels()) != SKCodecResult.Success) return null;
        int width = Math.Min(info.Width, 256), height = Math.Min(info.Height, 256);
        if (height > width && height % width == 0) height = width;
        var source = image.GetPixelSpan();
        int stride = width * 4;
        var pixels = new byte[height * stride];
        for (int y = 0; y < height; y++)
            source.Slice(y * image.RowBytes, stride).CopyTo(pixels.AsSpan(y * stride));
        return (pixels, width, height);
    }
}

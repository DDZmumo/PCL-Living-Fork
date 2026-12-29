// SPDX-License-Identifier: MPL-2.0
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MeloongCore;

namespace PCLLF.Wpf.Glass;

public static class WallpaperImageDecoder
{
    // Bound both axes. A longest-edge-only cap still permits a 1920 x 1920 frame.
    internal static double OutputScale(int width, int height, int maxSide = 1920)
    {
        int longest = Math.Clamp(maxSide, 1, 1920);
        int shortest = Math.Max(1, longest * 9 / 16);
        return Math.Min(1d, Math.Min((double)longest / Math.Max(width, height),
            (double)shortest / Math.Min(width, height)));
    }

    public static void ApplyDecodeBounds(BitmapImage bitmap, int width, int height, int maxSide = 1920)
    {
        double scale = OutputScale(width, height, maxSide);
        if (scale >= 1) return;
        if (width >= height) bitmap.DecodePixelWidth = Math.Max(1, (int)Math.Round(width * scale));
        else bitmap.DecodePixelHeight = Math.Max(1, (int)Math.Round(height * scale));
    }

    public static BitmapSource? TryDecode(string path, int maxSide)
    {
        try {
            using Stream stream = FileUtils.ReadAsStream(path);
            if (stream.ReadByte() == 'R' && stream.ReadByte() == 'I') return null; // Let the original WebP path preserve alpha.
            stream.Position = 0;
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            if (decoder.Frames.Count == 0) return null;
            var frame = decoder.Frames[0];
            int width = frame.PixelWidth, height = frame.PixelHeight;
            if (width <= 0 || height <= 0) return null;

            stream.Position = 0;
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            ApplyDecodeBounds(bitmap, width, height, maxSide);
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        } catch { return null; }
    }

    public static BitmapSource DecodeFallback(string path, int maxSide)
    {
        using Stream stream = FileUtils.ReadAsStream(path);
        return PCLCS.InstanceResourceImages.DecodeWallpaper(stream, maxSide);
    }

    public static BitmapSource LimitLongestSide(BitmapSource source, int maxSide)
    {
        double scale = OutputScale(source.PixelWidth, source.PixelHeight, maxSide);
        if (scale >= 1) return source;
        var result = new WriteableBitmap(new TransformedBitmap(source, new ScaleTransform(scale, scale)));
        result.Freeze();
        return result;
    }
}

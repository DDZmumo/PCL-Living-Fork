// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace PCLLF.Modern;

internal sealed record WallpaperPalette(Color[] Colors, double Luma, double Energy, double Deviation)
{
    internal static readonly WallpaperPalette Empty = new([], .4, .6, 0);

    internal static bool Parse(string? value, out Color color)
    {
        var hex = value.AsSpan().Trim();
        if (hex.StartsWith("#")) hex = hex[1..];
        if (hex.Length == 6 && uint.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgb))
        {
            color = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            return true;
        }
        color = default;
        return false;
    }

    internal static string Hex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    public Color? Tint(string? selection, bool dark)
    {
        if (string.Equals(selection, "default", StringComparison.OrdinalIgnoreCase)) return null;
        if (!Parse(selection, out var color))
        {
            if (Colors.Length == 0) return null;
            color = Colors[0];
        }
        var hsl = color.ToHsl();
        var tone = HslColor.FromHsl(hsl.H, Math.Min(.8, hsl.S * 1.25), dark ? .22 : .87).ToRgb();
        if (!dark) return tone;
        // Bright yellow/green needs a luminance cap behind light navigation labels.
        static double Linear(byte value) => value < 11 ? value / (255d * 12.92) : Math.Pow((value / 255d + .055) / 1.055, 2.4);
        double r = Linear(tone.R), g = Linear(tone.G), b = Linear(tone.B);
        double luma = .2126 * r + .7152 * g + .0722 * b;
        if (luma <= .045) return tone;
        byte Channel(double v) => (byte)Math.Round(255 * (v < .0031308 ? 12.92 * v : 1.055 * Math.Pow(v, 1 / 2.4) - .055));
        double scale = .045 / luma;
        return Color.FromRgb(Channel(r * scale), Channel(g * scale), Channel(b * scale));
    }

    public double PanelFloor(bool dark, double density)
    {
        double threshold = dark ? .76 + .055 * density : .66 + .045 * density;
        double available = Math.Max(0, (dark ? 1 - Energy : Luma) - .32 * Deviation);
        return available >= threshold ? 0 : (threshold - available) / (1 - available) * Math.Min(1, density / .4);
    }

    internal static Color Mix(Color from, Color to, double amount)
    {
        byte Blend(byte a, byte b) => (byte)Math.Round(a + (b - a) * amount);
        return Color.FromArgb(from.A, Blend(from.R, to.R), Blend(from.G, to.G), Blend(from.B, to.B));
    }

    internal static WallpaperPalette Sample(SKBitmap bitmap) =>
        Sample(bitmap.Width, bitmap.Height, (x, y) => bitmap.GetPixel(x, y));

    // Read at most 640 pixels from the player's first complete frame. Do not
    // copy or retain its buffer, or take a lock on each video tick.
    internal static WallpaperPalette Sample(WriteableBitmap bitmap)
    {
        using var pixels = bitmap.Lock();
        if (pixels.Format != PixelFormat.Bgra8888 && pixels.Format != PixelFormat.Rgba8888) return Empty;
        bool bgra = pixels.Format == PixelFormat.Bgra8888;
        return Sample(pixels.Size.Width, pixels.Size.Height, (x, y) =>
        {
            int n = Marshal.ReadInt32(pixels.Address, y * pixels.RowBytes + x * 4);
            // Media Foundation supplies opaque RGB32; its high byte is reserved.
            return new SKColor((byte)(bgra ? n >> 16 : n), (byte)(n >> 8), (byte)(bgra ? n : n >> 16), 255);
        });
    }

    private static WallpaperPalette Sample(int width, int height, Func<int, int, SKColor> read)
    {
        const int count = 24;
        var bands = new Average[count];
        var neutral = new Average();
        double sum = 0, squares = 0, energy = 0;
        int rows = Math.Min(20, height), cols = Math.Min(32, width);
        for (int y = 0; y < rows; y++)
        for (int x = 0; x < cols; x++)
        {
            var pixel = read((2 * x + 1) * width / (2 * cols), (2 * y + 1) * height / (2 * rows));
            double a = pixel.Alpha / 255d;
            if (a < .1) continue;
            double r = pixel.Red, g = pixel.Green, b = pixel.Blue;
            double luma = (.2126 * r + .7152 * g + .0722 * b) / 255;
            sum += a * luma;
            squares += a * luma * luma;
            energy += a * (.2126 * r * r + .7152 * g * g + .0722 * b * b);
            neutral.Add(pixel, a);
            var spread = Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
            if (spread < 14) continue;
            var hue = Color.FromRgb(pixel.Red, pixel.Green, pixel.Blue).ToHsl().H;
            bands[(int)Math.Round(hue * count / 360) % count].Add(pixel, a * spread);
        }
        if (neutral.Weight <= 0) return Empty;
        var colors = new List<Color>(6);
        var chosen = new List<int>(6);
        double cutoff = bands.Max(b => b.Weight) * .03;
        foreach (var i in Enumerable.Range(0, count).OrderByDescending(i => bands[i].Weight))
        {
            if (bands[i].Weight <= 0 || bands[i].Weight < cutoff) break;
            if (chosen.Any(j => Math.Min(Math.Abs(i - j), count - Math.Abs(i - j)) < 2)) continue;
            colors.Add(bands[i].Value);
            chosen.Add(i);
            if (colors.Count >= 6) break;
        }
        if (colors.Count == 0) colors.Add(neutral.Value);
        for (int i = 0; colors.Count < 4 && i < 8; i++)
        {
            var color = colors[i / 2 % colors.Count];
            var shade = i % 2 == 0 ? Mix(color, Avalonia.Media.Colors.White, .38) : Mix(color, Avalonia.Media.Colors.Black, .32);
            if (colors.All(c => Math.Abs(c.R - shade.R) + Math.Abs(c.G - shade.G) + Math.Abs(c.B - shade.B) > 55))
                colors.Add(shade);
        }
        double mean = sum / neutral.Weight;
        return new(colors.ToArray(), mean, Math.Sqrt(energy / neutral.Weight) / 255,
            Math.Sqrt(Math.Max(0, squares / neutral.Weight - mean * mean)));
    }

    private struct Average
    {
        private double red, green, blue;
        public double Weight { get; private set; }
        public void Add(SKColor p, double weight)
        {
            red += p.Red * weight;
            green += p.Green * weight;
            blue += p.Blue * weight;
            Weight += weight;
        }
        public Color Value => Color.FromRgb((byte)Math.Round(red / Weight), (byte)Math.Round(green / Weight), (byte)Math.Round(blue / Weight));
    }
}

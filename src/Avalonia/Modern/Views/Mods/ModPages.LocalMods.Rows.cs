// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.VisualTree;
using PCLCS;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using SkiaSharp;
using static PCLLF.Modern.WorkspaceControls;
using static PCLLF.Modern.ResourcePages;
using static PCLLF.Modern.WorkspacePage;

namespace PCLLF.Modern;

internal sealed partial class ModPages : WorkspacePage
{
    // Process only the bounded preview on the existing icon worker. The source archive
    // and the shared fallback bitmap stay untouched, including on virtualized rebinds.
    internal static byte[] GrayThumbnail(byte[] thumbnail)
    {
        using var image = SKBitmap.Decode(thumbnail) ?? throw new InvalidDataException("无法读取资源缩略图。");
        var pixels = image.Pixels;
        for (int i = 0; i < pixels.Length; i++)
        {
            var color = pixels[i];
            byte value = (byte)((77 * color.Red + 150 * color.Green + 29 * color.Blue) >> 8);
            pixels[i] = new SKColor(value, value, value, color.Alpha);
        }
        image.Pixels = pixels;
        using var result = image.Encode(SKEncodedImageFormat.Png, 100);
        return result.ToArray();
    }

    internal static Border ResourceLockBadge(bool enabled = true) => new()
    {
        IsHitTestVisible = false, Width = 15, Height = 15, CornerRadius = new CornerRadius(8),
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = enabled ? VerticalAlignment.Bottom : VerticalAlignment.Top,
        BorderThickness = new Thickness(.8), BorderBrush = new SolidColorBrush(Color.FromArgb(145, 255, 255, 255)),
        Background = new SolidColorBrush(Color.FromArgb(235, 40, 40, 40)),
        Child = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(LockIcon), Fill = Brushes.White,
            Width = 8, Height = 9.5, Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
    };
}

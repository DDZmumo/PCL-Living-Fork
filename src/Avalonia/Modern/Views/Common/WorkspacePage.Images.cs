// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using PCLCS;
using PCLLF.Desktop.Backend;
using SkiaSharp;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal abstract partial class WorkspacePage
{
    internal static readonly Dictionary<string, Bitmap> assets = new();
    internal static Bitmap Asset(string name)
    {
        if (assets.TryGetValue(name, out var image)) return image;
        using var input = AssetLoader.Open(new Uri($"avares://PCLLF.Avalonia.Modern/Assets/{name}.png"));
        return assets[name] = new Bitmap(input);
    }
    internal static byte[] DecodeThumbnail(byte[] payload)
    {
        using var data = SKData.CreateCopy(payload);
        using var codec = SKCodec.Create(data) ?? throw new InvalidDataException("无法读取项目图标。");
        var size = codec.Info;
        if (size.Width is < 1 or > 2048 || size.Height is < 1 or > 2048 ||
            codec.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Webp or SKEncodedImageFormat.Gif))
            throw new InvalidDataException("图标尺寸或格式不正确。");
        using var bitmap = SKBitmap.Decode(codec) ?? throw new InvalidDataException("项目图标数据不完整。");
        double scale = Math.Min(1, 96d / Math.Max(size.Width, size.Height));
        var target = new SKImageInfo(Math.Max(1, (int)(size.Width * scale)), Math.Max(1, (int)(size.Height * scale)));
        using var small = bitmap.Resize(target, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        using var encoded = small.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }
}

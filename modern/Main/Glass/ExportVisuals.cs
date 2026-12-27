// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.IO;
using System.Windows.Media.Imaging;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Route = PCL.FormMain.PageSubType;

namespace PCL;

internal static class ExportVisuals
{
    internal static (BitmapSource Preview, byte[] Png) DecodeIcon(string file)
    {
        using var input = File.OpenRead(file);
        var frame = BitmapFrame.Create(input, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnDemand);
        if (frame.PixelWidth < 1 || frame.PixelHeight < 1 || (long)frame.PixelWidth * frame.PixelHeight > 32_000_000)
            throw new InvalidDataException("整合包图标尺寸无效或超过 3200 万像素。");
        const int size = 256;
        double scale = (double)size / Math.Max(frame.PixelWidth, frame.PixelHeight);
        double width = frame.PixelWidth * scale, height = frame.PixelHeight * scale;
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var dc = visual.RenderOpen())
            dc.DrawImage(frame, new Rect((size - width) / 2, (size - height) / 2, width, height));
        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var buffer = new MemoryStream();
        encoder.Save(buffer);
        return (bitmap, buffer.ToArray());
    }

    // Shared by the favorites batch header and export categories. First item sits on top.
    internal const int MaxStackedIcons = 5;
    internal static Image AddStackedIcon(Grid strip, ImageSource? source)
    {
        int index = strip.Children.Count;
        var image = new Image { Width = 26, Height = 26, Stretch = Stretch.UniformToFill,
            Source = source, Clip = new RectangleGeometry(new Rect(0, 0, 26, 26), 7, 7) };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        var ring = new Border { Child = image, CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(2),
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(index * 19, 0, 0, 0) };
        ring.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationDialogFill");
        ring.SetResourceReference(Border.BackgroundProperty, "GlassPresentationField");
        Panel.SetZIndex(ring, MaxStackedIcons - index);
        strip.Children.Add(ring);
        return image;
    }

    internal const string SelectionProperty = nameof(CheckBox.IsChecked);
    internal static bool Selected(CheckBox check) => check.IsChecked == true;
    internal static StackPanel Rows() => new GlassSettingRowStack();
    internal static Style Style(string key) => GlassDialogControls.Style(key);
    internal static CheckBox Switch(CheckBox source) { source.Style = Style("GlassPresentationSwitch"); return source; }
    internal static Binding Caption(CheckBox source) => new("Content.Text") { Source = source };
    internal static Border Chip(string text) => GlassControls.GroupChip(text);
    internal static ImageSource? PlaceholderIcon => GlassResourceProjectRow.PlaceholderIcon;
    internal static TextBox TextBox() => GlassDialogControls.TextBox();
    internal static Grid WithPlaceholder(TextBox input, string text) => GlassDialogControls.WithPlaceholder(input, text);
    internal static Button PagerButton(string title, Action click) => GlassControls.Command(title, click, size: GlassControls.Size.Compact);
    internal static string Icon(string name) => name switch {
        "CheckOptionsMod" => ResourceBrowserCatalog.Find(Route.DownloadMod)!.Icon,
        "CheckOptionsResourcePacks" or "CheckOptionsScreenshots" => ResourceBrowserCatalog.Find(Route.DownloadResourcePack)!.Icon,
        "CheckOptionsShaderPacks" => ResourceBrowserCatalog.Find(Route.DownloadShader)!.Icon,
        "CheckOptionsSaves" => ResourceBrowserCatalog.Find(Route.DownloadMap)!.Icon,
        "CheckOptionsSchematics" => ResourceBrowserCatalog.Find(Route.DownloadDataPack)!.Icon,
        "CheckOptionsServers" => ModBase.Logo.IconButtonServer,
        "CheckOptionsReplays" => ModBase.Logo.IconPlay,
        "CheckOptionsLicense" => ModBase.Logo.IconButtonList,
        "CheckOptionsJava" => ModBase.Logo.IconButtonSetup,
        _ => ResourceBrowserCatalog.InstallIcon
    };

    internal static void PreserveRowSize(Grid grid)
    {
        GlassPageLayout.PreserveRowSize(grid);
    }
}

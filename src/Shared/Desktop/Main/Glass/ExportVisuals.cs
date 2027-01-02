// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.IO;
using System.Windows.Media.Imaging;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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

#if PCLLF_CLASSIC
    internal const string SelectionProperty = nameof(MyCheckBox.Checked);
    internal static bool Selected(MyCheckBox check) => check.Checked;
    internal static StackPanel Rows() => new StackPanel();
    internal static Style Style(string key) => (Style)GlassPresentationSession.GetSharedResources()[key];
    internal static CheckBox Switch(MyCheckBox source)
    {
        var button = new CheckBox { Style = Style("GlassPresentationSwitch") };
        button.SetBinding(ToggleButton.IsCheckedProperty, new Binding(SelectionProperty) { Source = source, Mode = BindingMode.TwoWay });
        System.Windows.Automation.AutomationProperties.SetName(button, ((ExportOption)source.Tag).Title ?? "");
        return button;
    }

    internal static Binding Caption(MyCheckBox source) =>
        new(nameof(TextBlock.Text)) { Source = source.FindName("LabText") };
    internal static Border Chip(string text)
    {
        var label = new TextBlock { Text = text, FontSize = 12 };
        label.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrush1");
        var chip = new Border { Child = label, CornerRadius = new CornerRadius(5), Padding = new Thickness(8, 2, 8, 2),
            VerticalAlignment = VerticalAlignment.Center };
        chip.SetResourceReference(Border.BackgroundProperty, "ColorBrushGray6");
        return chip;
    }

    private static readonly Lazy<ImageSource> Placeholder = new(() => new MyBitmap(ModBase.PathImage + "Icons/NoIcon.png"));
    internal static ImageSource? PlaceholderIcon => Placeholder.Value;
    internal static TextBox TextBox() => new MyTextBox();
    internal static Grid WithPlaceholder(TextBox input, string text)
    {
        ((MyTextBox)input).HintText = text;
        System.Windows.Automation.AutomationProperties.SetName(input, text);
        return new Grid { Children = { input } };
    }
    internal static Button PagerButton(string title, Action click)
    {
        var button = new Button { Content = title, Style = Style("GlassPresentationButton"), Padding = new Thickness(10, 3, 10, 3) };
        button.Click += (_, _) => click();
        return button;
    }
    internal static string Icon(string name)
    {
        var key = name switch {
            "CheckOptionsMod" => "ItemMod", "CheckOptionsResourcePacks" => "ItemResourcePacks",
            "CheckOptionsShaderPacks" => "ItemShaderPacks", "CheckOptionsSaves" => "ItemSaves",
            "CheckOptionsScreenshots" => "ItemScreenshots", "CheckOptionsSchematics" => "ItemSchematics",
            "CheckOptionsJava" => "ItemJava", "CheckOptionsBasic" => "ItemOverall", _ => null
        };
        if (key != null && ModMain.FrmInstanceLeft?.FindName(key) is MyListItem { Logo: { Length: > 0 } logo }) return logo;
        return ModBase.Logo.IconButtonList;
    }
#else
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

#endif
    internal static void PreserveRowSize(Grid grid)
    {
#if !PCLLF_CLASSIC
        GlassPageLayout.PreserveRowSize(grid);
#endif
    }
}

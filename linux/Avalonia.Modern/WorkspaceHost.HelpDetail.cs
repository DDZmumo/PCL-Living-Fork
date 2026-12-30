// SPDX-License-Identifier: MPL-2.0
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using SkiaSharp;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private static Image? LocalHelpImage(string? source, int size)
    {
        if (source == null || !source.StartsWith("pack://application:,,,/images/Blocks/", StringComparison.OrdinalIgnoreCase))
            return null;
        var file = Path.GetFileName(source);
        return AssetLoader.Exists(new Uri("avares://PCLLF.Avalonia.Modern/Assets/" + file)) ? Artwork(file, size) : null;
    }

    private Control? HelpElement(XElement node)
    {
        string Attr(string key, string fallback = "") => ((string?)node.Attribute(key) ?? fallback).Replace("{}", "");
        var title = Attr("Title");
        var content = Attr("Text", Attr("Content", node.HasElements ? "" : node.Value.Trim()));
        var action = Attr("EventType");
        var data = Attr("EventData");
        bool Flag(string name) => Attr(name).Equals("True", StringComparison.OrdinalIgnoreCase);
        Control[] Elements() => node.Elements().Select(HelpElement).OfType<Control>().ToArray();
        Control Children() => Lines(8, Elements());
        switch (node.Name.LocalName)
        {
            case "MyCard":
                if (Flag("CanSwap"))
                {
                    var expandable = Disclosure(title, Children, !Flag("IsSwapped") && !Attr("IsSwapped").StartsWith("{variable"));
                    return new GlassPanel { Child = expandable, Padding = new Thickness(18, 10) };
                }
                return new GlassPanel { Child = title.Length == 0 ? Children() : Lines(12, Text(title, 15, true), Children()),
                    Padding = new Thickness(20) };
            case "StackPanel":
                if (Attr("Orientation") != "Horizontal") return Children();
                var wrap = new WrapPanel();
                foreach (var item in Elements()) { item.Margin = new Thickness(0, 0, 8, 4); wrap.Children.Add(item); }
                return wrap;
            case "Grid":
                var cells = Elements();
                if (cells.Length == 2 && node.Elements().Last().Name.LocalName == "MyImage")
                {
                    var grid = new Grid { ColumnDefinitions = new("2*,3*"), ColumnSpacing = 16 };
                    Grid.SetColumn(cells[1], 1);
                    grid.Children.AddRange(cells);
                    return grid;
                }
                return Lines(8, cells);
            case "MyHint":
                var hint = Surface(Text(content, 13), "Field", 9);
                hint.Padding = new Thickness(12, 9);
                hint.BorderBrush = Tint(Attr("IsWarn") == "False" ? LogBlue : LogAmber, 130);
                return hint;
            case "MyListItem":
                if (action == "打开帮助" && title.Length == 0 && helpCatalog?.Resolve(data) is { } topic) return HelpRow(topic);
                return HelpRow(title.Length > 0 ? title : content, Attr("Info"), Attr("Logo"), "CommandBlock.png",
                    () => HelpAction(action, data));
            case "MyIconTextButton":
            case "MyTextButton":
            case "MyIconButton":
            case "MyButton":
                if (content.Length == 0) content = Attr("ToolTip", action);
                var button = AsyncBtn(content, () => HelpAction(action, data));
                button.HorizontalAlignment = HorizontalAlignment.Left;
                if (action.Length == 0) button.IsEnabled = false;
                if (Attr("ToolTip").Length > 0) ToolTip.SetTip(button, Attr("ToolTip"));
                return button;
            case "MyImage":
                return HelpImage(Attr("Source"));
            case "Label":
            case "TextBlock":
                if (content.Length == 0) return null;
                return new SelectableTextBlock { Text = content, TextWrapping = TextWrapping.Wrap,
                    FontWeight = Attr("FontWeight") is "Bold" or "SemiBold" ? FontWeight.SemiBold : FontWeight.Normal,
                    FontSize = double.TryParse(Attr("FontSize"), out var size) ? Math.Clamp(size, 11, 24) : 14 };
            default: return null;
        }
    }

    private readonly LauncherContentDownload helpImages = new();

    private Control? HelpImage(string source)
    {
        if (LocalHelpImage(source, 40) is { } icon) return icon;
        if (!Uri.TryCreate(source, UriKind.Absolute, out var uri) || !LauncherContentDownload.IsHttps(uri) ||
            uri.Host is not ("i0.hdslb.com" or "i1.hdslb.com" or "s2.loli.net" or "s21.ax1x.com")) return null;
        var image = new Image { Stretch = Stretch.Uniform, StretchDirection = Avalonia.Media.StretchDirection.DownOnly, MaxHeight = 375 };
        var link = Btn("查看原图", () => OpenInformationSite(source));
        link.HorizontalAlignment = HorizontalAlignment.Center;
        link.IsVisible = false;
        var holder = new Grid { MinHeight = 32, Children = { image, link } };
        var token = Token;
        Bitmap? owned = null;
        CancellationTokenSource? pending = null;
        holder.DetachedFromVisualTree += (_, _) =>
        {
            pending?.Cancel();
            image.Source = null;
            owned?.Dispose();
            owned = null;
        };
        holder.AttachedToVisualTree += async (_, _) =>
        {
            using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
            pending = request;
            var ct = request.Token;
            try
            {
                await iconSlots.WaitAsync(ct);
                try
                {
                    var bytes = await helpImages.FetchAsync(source, LauncherContentDownload.ImageBytes, ct);
                    var decoded = await Task.Run(() =>
                    {
                        using var encoded = SKData.CreateCopy(bytes);
                        using var codec = SKCodec.Create(encoded) ?? throw new InvalidDataException("无法读取帮助插图。");
                        LauncherContentDownload.ValidateImageSize(codec.Info.Width, codec.Info.Height);
                        using var stream = new MemoryStream(bytes);
                        return Bitmap.DecodeToWidth(stream, Math.Min(1000, codec.Info.Width));
                    }, ct);
                    if (ct.IsCancellationRequested) { decoded.Dispose(); return; }
                    image.Source = owned = decoded;
                    link.IsVisible = false;
                }
                finally { iconSlots.Release(); }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception) { if (!ct.IsCancellationRequested) link.IsVisible = true; }
            finally { if (pending == request) pending = null; }
        };
        return holder;
    }
}

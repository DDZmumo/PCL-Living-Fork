// SPDX-License-Identifier: MPL-2.0
using System.Xml.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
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
        HorizontalAlignment Align(HorizontalAlignment fallback) => Attr("HorizontalAlignment") switch
        {
            "Center" => HorizontalAlignment.Center, "Right" => HorizontalAlignment.Right,
            "Left" => HorizontalAlignment.Left, "Stretch" => HorizontalAlignment.Stretch, _ => fallback
        };
        double Dimension(string key, double fallback, double max) =>
            double.TryParse(Attr(key), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture,
                out var value) && double.IsFinite(value) ? Math.Clamp(value, 1, max) : fallback;
        Control? VectorIcon(string path, double size)
        {
            if (path.Length is 0 or > 32768 || path[0] is not ('M' or 'F')) return null;
            try
            {
                var vector = Glyph(Filled(path));
                vector.Width = vector.Height = size;
                vector.Margin = default;
                vector.HorizontalAlignment = Align(HorizontalAlignment.Center);
                return vector;
            }
            catch (Exception error) when (error is FormatException or ArgumentException) { return null; }
        }
        Control[] Elements() => node.Elements().Select(HelpElement).OfType<Control>().ToArray();
        Control Children() => Lines(8, Elements());
        switch (node.Name.LocalName)
        {
            case "MyCard":
                if (Flag("CanSwap"))
                {
                    var expanded = !Flag("IsSwapped") && !Attr("IsSwapped").StartsWith("{variable", StringComparison.Ordinal);
                    bool animate = !string.Equals(Attr("UseAnimation"), "False", StringComparison.OrdinalIgnoreCase);
                    var expandable = Disclosure(title, Children, expanded, caption: Text(title, 15, true), animate: animate);
                    return new GlassPanel { Child = expandable, Padding = new Thickness(18, 10), CornerRadius = new(14) };
                }
                return new GlassPanel { Child = title.Length == 0 ? Children() : Lines(12, Text(title, 15, true), Children()),
                    Padding = new Thickness(20), CornerRadius = new(14) };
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
                var warn = !string.Equals(Attr("IsWarn"), "False", StringComparison.OrdinalIgnoreCase);
                var mark = Glyph(warn ? "M12,3 L22,21 H2 Z M12,9 V13 M12,17 V17.1" : Icon(Route.About));
                mark.Margin = default;
                var hint = Surface(Leading(mark, Text(content, 13), 10), "Field", 9);
                hint.Padding = new Thickness(12, 9);
                hint.BorderBrush = Tint(warn ? LogAmber : LogBlue, 130);
                return hint;
            case "Path":
                return VectorIcon(Attr("Data"), Dimension("Width", 20, 64));
            case "MyListItem":
                if (action == "打开帮助" && title.Length == 0 && helpCatalog?.Resolve(data) is { } topic) return HelpRow(topic);
                return HelpRow(title.Length > 0 ? title : content, Attr("Info"), Attr("Logo"), "CommandBlock.png",
                    () => HelpAction(action, data));
            case "MyIconTextButton":
            case "MyTextButton":
            case "MyIconButton":
            case "MyButton":
                if (content.Length == 0) content = Attr("ToolTip", action);
                bool primary = Attr("ColorType") == "Highlight";
                var button = AsyncBtn(content, () => HelpAction(action, data), primary);
                if (VectorIcon(Attr("Logo"), Math.Clamp(16 * Dimension("LogoScale", 1, 2), 12, 28)) is { } logo)
                {
                    button.Content = node.Name.LocalName == "MyIconButton" ? logo : Row(logo, Text(content, 14));
                }
                if (node.Name.LocalName == "MyIconButton")
                {
                    button.Padding = default;
                    button.Width = Dimension("Width", 32, 64);
                    button.MinWidth = button.MinHeight = 0;
                }
                if (node.Name.LocalName == "MyTextButton")
                {
                    button.Background = Brushes.Transparent;
                    button.BorderThickness = default;
                }
                button.Height = Dimension("Height", double.NaN, 72);
                button.HorizontalAlignment = Align(HorizontalAlignment.Left);
                AutomationProperties.SetName(button, content);
                if (action.Length == 0) button.IsEnabled = false;
                if (Attr("ToolTip").Length > 0) ToolTip.SetTip(button, Attr("ToolTip"));
                return button;
            case "MyImage":
                return HelpImage(Attr("Source"));
            case "Label":
            case "TextBlock":
                if (content.Length == 0) return null;
                return new SelectableTextBlock { Text = content, TextWrapping = TextWrapping.Wrap,
                    HorizontalAlignment = Align(HorizontalAlignment.Stretch),
                    FontWeight = Attr("FontWeight") is "Bold" or "SemiBold" ? FontWeight.SemiBold : FontWeight.Normal,
                    FontSize = Math.Max(11, Dimension("FontSize", 14, 24)) };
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

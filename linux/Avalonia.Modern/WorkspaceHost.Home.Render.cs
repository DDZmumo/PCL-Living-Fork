// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private Control HomeElement(HomeItem item, bool preview)
    {
        string title = item.Get("Title");
        string text = item.Get("Text", item.Get("Content", title));
        Control[] Children() => item.Children.Select(child => HomeElement(child, preview)).ToArray();
        Control CardBody()
        {
            var children = Children();
            // WPF's sample positions its first panel below a superimposed title. Our header
            // already occupies a separate row, and the glass surface already has padding.
            if (children.FirstOrDefault() is StackPanel or WrapPanel && children[0].Margin.Top >= 35)
                children[0].Margin = default;
            return Lines(5, children);
        }
        Control view;
        switch (item.Kind)
        {
            case "MyCard":
                view = item.Flag("CanSwap")
                    ? new GlassPanel { Child = Disclosure(title, CardBody, !item.Flag("IsSwapped")), Padding = new(18, 10) }
                    : title.Length == 0 ? Card(CardBody()) : Card(Text(title, 15, true), CardBody());
                break;
            case "Grid":
                view = HomeGrid(item, preview);
                break;
            case "StackPanel" when item.Get("Orientation") != "Horizontal":
                view = Lines(0, Children());
                break;
            case "StackPanel" or "WrapPanel":
                var wrap = new WrapPanel();
                wrap.Children.AddRange(Children());
                view = wrap;
                break;
            case "Border":
                var border = new Border { Child = Lines(0, Children()), Padding = HomeInset(item.Get("Padding")),
                    BorderThickness = HomeInset(item.Get("BorderThickness")), CornerRadius = new(item.Number("CornerRadius", 0, 100)) };
                HomeBrush(border, Border.BackgroundProperty, item.Get("Background"));
                HomeBrush(border, Border.BorderBrushProperty, item.Get("BorderBrush"));
                view = border;
                break;
            case "Separator":
                view = Divider();
                break;
            case "MyHint":
                var tone = item.Get("Theme", item.Flag("IsWarn") ? "Yellow" : "Blue") switch
                {
                    "Red" => LogRed, "Yellow" => LogAmber, _ => LogBlue
                };
                var hint = Surface(Text(text, 13));
                hint.Background = Tint(tone, 25);
                hint.BorderBrush = Tint(tone, 130);
                hint.Padding = new Thickness(12, 9);
                view = hint;
                break;
            case "MyImage":
                view = (Control?)LocalHelpImage(item.Get("Source"), 32) ?? Hint("图片不可用");
                break;
            case "Path":
                var glyph = Glyph(Filled(item.Get("Data")));
                HomeBrush(glyph, Avalonia.Controls.Shapes.Shape.FillProperty, item.Get("Fill"));
                view = glyph;
                break;
            case "TextBlock" or "Label":
                var label = new SelectableTextBlock
                {
                    Text = text, FontSize = Math.Max(9, item.Number("FontSize", 14, 60)),
                    TextWrapping = item.Get("TextWrapping") == "NoWrap" ? TextWrapping.NoWrap : TextWrapping.Wrap,
                    FontWeight = item.Get("FontWeight") is "Bold" or "SemiBold" ? FontWeight.SemiBold : FontWeight.Normal,
                    TextAlignment = item.Get("TextAlignment") switch
                    {
                        "Center" => TextAlignment.Center, "Right" => TextAlignment.Right, _ => TextAlignment.Left
                    }
                };
                HomeBrush(label, TextBlock.ForegroundProperty, item.Get("Foreground"));
                HomeBrush(label, TextBlock.BackgroundProperty, item.Get("Background"));
                view = label;
                break;
            case "Button" or "MyButton" or "MyExtraTextButton" or "MyTextButton" or "MyListItem"
                or "MyIconButton" or "MyIconTextButton":
                view = HomeButton(item, text, preview);
                break;
            default: throw new InvalidDataException("无法显示主页控件 " + item.Kind);
        }

        view.Margin = HomeInset(item.Get("Margin"));
        view.Width = item.Number("Width", view.Width);
        view.Height = item.Number("Height", view.Height);
        view.MinWidth = item.Number("MinWidth", view.MinWidth);
        view.MinHeight = item.Number("MinHeight", view.MinHeight);
        view.MaxWidth = Math.Max(view.MinWidth, item.Number("MaxWidth", view.MaxWidth));
        view.MaxHeight = Math.Max(view.MinHeight, item.Number("MaxHeight", view.MaxHeight));
        view.Opacity = item.Number("Opacity", 1, 1);
        view.IsVisible = item.Get("Visibility") is not ("Collapsed" or "Hidden");
        view.IsEnabled &= item.Flag("IsEnabled", true);
        view.IsHitTestVisible = item.Flag("IsHitTestVisible", true);
        if (item.Get("ToolTip") is { Length: > 0 } tip) ToolTip.SetTip(view, tip);
        view.HorizontalAlignment = item.Get("HorizontalAlignment") switch
        {
            "Left" => HorizontalAlignment.Left, "Center" => HorizontalAlignment.Center,
            "Right" => HorizontalAlignment.Right, "Stretch" => HorizontalAlignment.Stretch, _ => view.HorizontalAlignment
        };
        view.VerticalAlignment = item.Get("VerticalAlignment") switch
        {
            "Top" => VerticalAlignment.Top, "Center" => VerticalAlignment.Center,
            "Bottom" => VerticalAlignment.Bottom, "Stretch" => VerticalAlignment.Stretch, _ => view.VerticalAlignment
        };
        return view;
    }

    private Control HomeButton(HomeItem item, string text, bool preview)
    {
        string action = item.Get("EventType");
        bool list = item.Kind == "MyListItem";
        if (text.Length == 0) text = item.Get("ToolTip", action == "打开帮助"
            ? item.Get("EventData") : action.Length > 0 ? action : "操作不可用");
        var button = AsyncBtn(text, () => RunHomeAction(item), item.Get("ColorType") == "Highlight");
        button.IsEnabled = !preview && action.Length > 0 && (!list || item.Get("Type") == "Clickable" || action == "打开帮助");
        AutomationProperties.SetName(button, text);
        string logo = item.Get("Logo");
        Control? icon = logo.StartsWith('M') ? Glyph(Filled(logo)) : LocalHelpImage(logo, 28);
        if (list)
        {
            button.Classes.Clear();
            button.Classes.Add("row");
            button.Padding = new Thickness(8, 6);
            var caption = Caption(text, item.Get("Info"));
            button.Content = icon == null ? caption : Leading(icon, caption);
        }
        else
        {
            if (icon != null)
            {
                icon.Width = icon.Height = Math.Max(10, 16 * item.Number("LogoScale", 1, 2));
                if (item.Kind == "MyIconButton")
                {
                    button.Padding = default;
                    button.MinWidth = button.MinHeight = 0;
                    button.Content = icon;
                }
                else button.Content = Row(icon, Text(text));
            }
            if (item.Kind == "MyTextButton")
            {
                button.Background = Brushes.Transparent;
                button.BorderThickness = default;
            }
            if (item.Get("ColorType") == "Red") button.Bind(Button.ForegroundProperty, new DynamicResourceExtension("DangerInk"));
        }
        if (item.Properties.ContainsKey("Padding")) button.Padding = HomeInset(item.Get("Padding"));
        return button;
    }

    private Grid HomeGrid(HomeItem item, bool preview)
    {
        static GridLength Length(string value)
        {
            if (value == "Auto") return GridLength.Auto;
            bool star = value.EndsWith('*');
            if (star) value = value[..^1];
            if (value == "") return new GridLength(1, GridUnitType.Star);
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ||
                !double.IsFinite(n) || n < 0 || n > 4096) throw new InvalidDataException("无效的主页网格尺寸。");
            return new GridLength(n, star ? GridUnitType.Star : GridUnitType.Pixel);
        }
        var grid = new Grid();
        foreach (var child in item.Children)
        {
            if (child.Kind == "Grid.ColumnDefinitions")
                foreach (var column in child.Children)
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = Length(column.Get("Width")),
                        MinWidth = column.Number("MinWidth", 0) });
            else if (child.Kind == "Grid.RowDefinitions")
                foreach (var row in child.Children)
                    grid.RowDefinitions.Add(new RowDefinition { Height = Length(row.Get("Height")),
                        MinHeight = row.Number("MinHeight", 0) });
            else
            {
                var view = HomeElement(child, preview);
                Grid.SetColumn(view, (int)child.Number("Grid.Column", 0, 100));
                Grid.SetRow(view, (int)child.Number("Grid.Row", 0, 100));
                Grid.SetColumnSpan(view, Math.Max(1, (int)child.Number("Grid.ColumnSpan", 1, 100)));
                Grid.SetRowSpan(view, Math.Max(1, (int)child.Number("Grid.RowSpan", 1, 100)));
                grid.Children.Add(view);
            }
        }
        return grid;
    }

    private static Thickness HomeInset(string value)
    {
        if (value.Length is 0 or > 80) return default;
        var parts = value.Split(',').Select(p =>
            double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n)
                ? Math.Clamp(n, 0, 256) : 0).ToArray();
        return parts switch
        {
            [var all] => new(all), [var h, var v] => new(h, v), [var l, var t, var r, var b] => new(l, t, r, b),
            _ => default
        };
    }

    private static void HomeBrush(Control control, StyledProperty<IBrush?> property, string value)
    {
        if (value.Length is 0 or > 40) return;
        if (value.StartsWith('{') && value.Length > 2)
        {
            string resource = value[^2] switch
            {
                '1' => "Ink", '2' => "Action", '3' => "Muted", '4' => "Rail",
                '5' => "Picked", '6' => "Hover", '7' => "Sheet", _ => "Field"
            };
            control.Bind(property, new DynamicResourceExtension(resource));
        }
        else if (Color.TryParse(value, out var color)) control.SetValue(property, new SolidColorBrush(color));
    }
}

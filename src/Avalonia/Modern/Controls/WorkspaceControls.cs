// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PCLCS;

namespace PCLLF.Modern;

internal static class WorkspaceControls
{
    internal static T Protect<T>(T control, PackFeature feature) where T : Control
    {
        if (PackGuard.Locked(feature))
        {
            control.IsEnabled = false;
            ToolTip.SetTip(control, PackGuard.Reason(feature));
        }
        return control;
    }

    internal static TextBlock Text(string? label, double size = 14, bool bold = false) =>
        new() { Text = label == null ? null : LauncherText.Get(label), TextWrapping = TextWrapping.Wrap, FontSize = size,
            VerticalAlignment = VerticalAlignment.Center, FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal };

    internal static TextBlock Hint(string? label)
    {
        var t = Text(label, 12);
        t.Classes.Add("muted");
        return t;
    }

    internal static StackPanel Stack(params Control[] children)
    {
        var stack = new StackPanel { Spacing = 9, VerticalAlignment = VerticalAlignment.Center };
        stack.Children.AddRange(children);
        return stack;
    }

    internal static StackPanel Row(params Control[] children)
    {
        var row = Stack(children);
        row.Orientation = Orientation.Horizontal;
        row.Spacing = 6;
        return row;
    }

    internal static Grid Pair(Control left, Control right)
    {
        var grid = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 10 };
        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);
        return grid;
    }

    internal static Border Sheet(Control content) => new() { Classes = { "sheet" }, Child = content };
    internal static GlassPanel Card(params Control[] content) => new() { Padding = new Thickness(18, 15), Child = Stack(content) };
    internal static StackPanel Caption(string name, string? description = null) =>
        string.IsNullOrEmpty(description) ? Stack(Text(name, 15, true)) : Stack(Text(name, 15, true), Hint(description));

    internal static TextBox Edit(string placeholder, string? value = null) =>
        UI.Shared.ControlParts.Input(LauncherText.Get(placeholder), value);
    internal static ScrollViewer Scroll(Control control) => new()
    {
        Content = control,
        AllowAutoHide = false,
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
    };

    internal static Border Chip(string label, double fontSize = 11, bool accent = false)
    {
        var chip = Surface(SingleLine(label, fontSize), accent ? "Picked" : "Field", 4, false);
        chip.Padding = new Thickness(5, 1);
        chip.VerticalAlignment = VerticalAlignment.Center;
        return chip;
    }

    internal static Border Divider() => Surface(new Border { Height = 1 }, "GlassSeparator", 0, false);

    internal static Border Surface(Control content, string shade = "Field", int radius = 8, bool edge = true) =>
        UI.Shared.ControlParts.Surface(content, shade, radius, edge);

    internal static ComboBox Combo(IEnumerable<string> values, string? selected = null)
    {
        var list = values.ToArray();
        return new ComboBox { ItemsSource = list, HorizontalAlignment = HorizontalAlignment.Stretch,
            SelectedItem = list.Contains(selected) ? selected : list.FirstOrDefault() };
    }

    internal static Grid Leading(Control mark, Control content, double spacing = 12)
    {
        var grid = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = spacing };
        Grid.SetColumn(content, 1);
        grid.Children.Add(mark);
        grid.Children.Add(content);
        return grid;
    }

    internal static StackPanel Lines(double spacing, params Control[] controls)
    {
        var stack = Stack(controls);
        stack.Spacing = spacing;
        return stack;
    }

    internal static TextBlock SingleLine(string text, double size = 14, bool bold = false)
    {
        var label = Text(text, size, bold);
        label.TextWrapping = TextWrapping.NoWrap;
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        label.MaxLines = 1;
        return label;
    }
}

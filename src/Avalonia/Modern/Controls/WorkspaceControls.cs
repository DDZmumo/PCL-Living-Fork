// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PCLCS;

namespace PCLLF.Modern;

internal static class WorkspaceControls
{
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
}

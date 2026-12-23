// SPDX-License-Identifier: MPL-2.0
using System;
using System.Windows;
using System.Windows.Controls;
using PCLCS;

namespace PCL;

internal sealed class WorkbenchPackPolicyPanel : PackPolicyPanel
{
    internal static WorkbenchPackPolicyPanel Shared { get; } = new();

    protected override FrameworkElement ActionButton(string caption, Action click, CommandTone tone)
    {
        var button = new MyButton {
            Text = caption, Height = 32, Padding = new Thickness(14, 0, 14, 0),
            ColorType = tone == CommandTone.Normal ? MyButton.ColorState.Normal : MyButton.ColorState.Highlight
        };
        button.Click += (_, _) => click();
        return button;
    }

    protected override FrameworkElement Warning(string message) =>
        new MyHint { Theme = MyHint.Themes.Yellow, Text = message };

    protected override FrameworkElement Heading(string title) => Text(title, 16, bold: true);

    protected override Panel AddCard(Panel parent)
    {
        var rows = new StackPanel { Margin = new Thickness(16, 10, 16, 10) };
        parent.Children.Add(new MyCard { Children = { rows } });
        return rows;
    }

    protected override void AddRow(Panel rows, string title, FrameworkElement value)
    {
        if (value is ComboBox) value.Width = 144;
        DockPanel.SetDock(value, Dock.Right);
        var label = Text(title);
        label.Margin = new Thickness(0, 0, 10, 0);
        rows.Children.Add(new DockPanel { Margin = new Thickness(0, 7, 0, 7), Children = { value, label } });
    }
}

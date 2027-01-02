// SPDX-License-Identifier: MPL-2.0
using System;
using System.Windows;
using System.Windows.Controls;
using PCLCS;

namespace PCL;

internal sealed class WorkbenchPackPolicyPanel : PackPolicyPanel
{
    internal static WorkbenchPackPolicyPanel Shared { get; } = new();

    protected override bool CompactEditor => true;

    protected override Action<bool> AddCategory(Panel nav, string name, Action select)
    {
        var button = new RadioButton { Content = name, Margin = new Thickness(2), Padding = new Thickness(8, 4, 8, 4),
            Style = ExportVisuals.Style("GlassPresentationRadioButton") };
        System.Windows.Automation.AutomationProperties.SetName(button, name);
        button.Checked += (_, _) => select();
        nav.Children.Add(button);
        return active => button.IsChecked = active;
    }

    internal sealed class AccessChoices : WrapPanel { }

    protected override RuleSelection CreateRuleSelector(string[] labels, int initial, Action changed)
    {
        var choices = new AccessChoices();
        int index = initial;
        var options = new RadioButton[labels.Length];
        for (int i = 0; i < labels.Length; i++) {
            int current = i;
            var button = options[i] = new RadioButton {
                Content = labels[i], Style = ExportVisuals.Style("GlassPresentationRadioButton"),
                Padding = new Thickness(10, 4, 10, 4), MinHeight = 28, IsChecked = i == initial
            };
            button.Checked += (_, _) => { index = current; changed(); };
            choices.Children.Add(button);
        }
        return new(choices, () => index, selected => options[selected].IsChecked = true);
    }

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
        if (value is AccessChoices) {
            var grid = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var caption = Text(title);
            grid.Children.Add(caption);
            Grid.SetColumn(value, 1);
            grid.Children.Add(value);
            grid.SizeChanged += (_, e) => {
                if (!e.WidthChanged) return;
                bool narrow = e.NewSize.Width < 405;
                Grid.SetColumn(value, narrow ? 0 : 1);
                Grid.SetRow(value, narrow ? 1 : 0);
                value.Margin = narrow ? new Thickness(0, 5, 0, 0) : new Thickness();
            };
            rows.Children.Add(grid);
            return;
        }
        DockPanel.SetDock(value, Dock.Right);
        var label = Text(title);
        label.Margin = new Thickness(0, 0, 10, 0);
        rows.Children.Add(new DockPanel { Margin = new Thickness(0, 7, 0, 7), Children = { value, label } });
    }
}

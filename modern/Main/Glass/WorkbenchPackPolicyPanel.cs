// SPDX-License-Identifier: MPL-2.0
using System;
using System.Windows;
using System.Windows.Controls;
using PCLCS;

namespace PCL;

internal sealed class WorkbenchPackPolicyPanel : PackPolicyPanel
{
    internal static WorkbenchPackPolicyPanel Shared { get; } = new();

    protected override FrameworkElement ActionButton(string caption, Action click, CommandTone tone) =>
        GlassControls.Command(caption, click, tone switch {
            CommandTone.Primary => GlassControls.Tone.Primary,
            CommandTone.Caution => GlassControls.Tone.Caution,
            _ => GlassControls.Tone.Normal
        });

    protected override FrameworkElement Warning(string message) =>
        GlassDialogControls.Notice(message, DialogTone.Warning);

    protected override FrameworkElement Heading(string title) => GlassSettingRows.Heading(title);

    protected override Panel AddCard(Panel parent)
    {
        var rows = new GlassSettingRowStack();
        var card = GlassSettingRows.Card(collapsible: false);
        card.Child = rows;
        parent.Children.Add(card);
        return rows;
    }

    protected override void AddRow(Panel rows, string title, FrameworkElement value) =>
        GlassSettingRows.Row(rows, title, null, value);
}

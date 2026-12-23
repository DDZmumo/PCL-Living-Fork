// SPDX-License-Identifier: MPL-2.0
using System;
using System.Windows;
using System.Windows.Controls;
using Route = PCL.FormMain.PageSubType;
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

    protected override bool CompactEditor => true;

    protected override Action<bool> AddCategory(Panel nav, string name, Action select)
    {
        var icon = name switch {
            "界面导航" => ModBase.Logo.IconButtonList,
            "游戏版本" => ResourceBrowserCatalog.InstallIcon,
            "组件管理" => ModBase.Logo.IconButtonSetup,
            "模组管理" => ResourceBrowserCatalog.Find(Route.DownloadMod)!.Icon,
            "游戏资源" => ResourceBrowserCatalog.Find(Route.DownloadResourcePack)!.Icon,
            "启动设置" => ModBase.Logo.IconPlay,
            "实例管理" => ResourceBrowserCatalog.Find(Route.DownloadDataPack)!.Icon,
            "整包更新" => ModBase.Logo.IconButtonRefresh,
            "启动器设置" => ModBase.Logo.IconButtonTheme,
            _ => ModBase.Logo.IconButtonPersonalSettings
        };
        var filter = new RadioButton {
            Content = name, Margin = new Thickness(2),
            Style = GlassDialogControls.Style("GlassLocalResourceFilter")
        };
        GlassPageLayout.ConfigureResourceFilter(filter, icon);
        filter.Checked += (_, _) => select();
        nav.Children.Add(filter);
        return active => filter.IsChecked = active;
    }

    protected override RuleSelection CreateRuleSelector(string[] labels, int initial, Action changed)
    {
        var bar = new GlassSegmentBar(labels, labels.Length > 2 ? 76 : 62, "", classic: false);
        bar.Select(initial, animate: false);
        bar.Selected += _ => changed();
        return new(bar, () => bar.SelectedIndex, index => bar.Select(index, animate: bar.IsVisible));
    }

    protected override void AddRow(Panel rows, string title, FrameworkElement value)
    {
        var row = GlassSettingRows.Row(rows, title, null, value);
        if (value is not GlassSegmentBar choices) {
            // Auto rows leave surplus MinHeight below the text. Pad both sides of the measured line instead.
            row.MinHeight = 0;
            row.Margin = new Thickness(0, 9, 0, 9);
            return;
        }
        row.MinHeight = 36;
        row.Margin = new Thickness(0, 4, 0, 4);
        row.SizeChanged += (_, e) => {
            if (!e.WidthChanged) return;
            bool stack = e.NewSize.Width < (choices.Count > 2 ? 410 : 265);
            Grid.SetRow(choices, stack ? 1 : 0);
            Grid.SetColumn(choices, stack ? 0 : 1);
            Grid.SetColumnSpan(choices, stack ? 2 : 1);
            choices.HorizontalAlignment = stack ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            choices.Margin = stack ? new Thickness(0, 6, 0, 0) : new Thickness();
        };
    }
}

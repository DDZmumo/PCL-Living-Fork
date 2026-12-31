// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using PCLCS;

namespace PCLLF.Modern;

public partial class Workbench
{
    // The shared option list follows the WPF PageSubType ids. Avalonia's enum has
    // different numbers, so map routes explicitly rather than using a numeric cast.
    private static readonly Dictionary<Route, string> VisibilityKeys = new()
    {
        [Route.Launch] = "UiHiddenSetupLaunch", [Route.Java] = "UiHiddenSetupJava",
        [Route.Sync] = "UiHiddenSetupPersonal", [Route.DownloadSettings] = "UiHiddenSetupDownload",
        [Route.BackupSettings] = "UiHiddenSetupBackup", [Route.Appearance] = "UiHiddenSetupUi",
        [Route.System] = "UiHiddenSetupSystem", [Route.Language] = "UiHiddenSetupLanguage",
        [Route.Experiments] = "UiHiddenSetupExperiments", [Route.Updates] = "UiHiddenSetupUpdate",
        [Route.Agent] = "UiHiddenOtherAgent", [Route.Schematics] = "UiHiddenOtherSchematics",
        [Route.Worlds] = "UiHiddenOtherWorldExplorer", [Route.Tools] = "UiHiddenOtherTest",
        [Route.Help] = "UiHiddenOtherHelp", [Route.Logs] = "UiHiddenOtherLogs",
        [Route.Links] = "UiHiddenOtherLinks", [Route.About] = "UiHiddenOtherAbout",
        [Route.GameModify] = "UiHiddenFunctionInstanceModify"
    };

    public bool IsFeatureHidden(string key) =>
        // F12 reveals preferences but must not override the instance's update policy.
        key == "UiHiddenFunctionModUpdate" && Selected is { } game &&
            Data.Games.TryGetValue(game.Folder, out var settings) && settings.DisableModUpdates ||
        !RevealHidden && Data.HiddenFeatures?.Contains(key) == true;

    public bool IsRailHidden(int row) => row > 0 && row <= LauncherVisibility.Main.Count &&
        LauncherVisibility.PageHidden(LauncherVisibility.Main[row - 1].Key, IsFeatureHidden);

    public bool IsPageHidden(Route page) => page is not (Route.Home or Route.Detail) &&
        (IsRailHidden(Group.For(page).Row) || VisibilityKeys.TryGetValue(page, out var key) && IsFeatureHidden(key));

    public Route VisibleDestination(Route target)
    {
        if (target is Route.Home or Route.Detail || !IsPageHidden(target)) return target;
        var group = Group.For(target);
        if (IsRailHidden(group.Row)) return Route.Home;
        return group.Pages.FirstOrDefault(item => !IsPageHidden(item.Page))?.Page ?? Route.Home;
    }

    public void ToggleHiddenFeatures()
    {
        RevealHidden = !RevealHidden;
        RefreshVisibility();
        Notify(LauncherText.Get(RevealHidden ? "功能隐藏设置已暂时关闭！" : "功能隐藏设置已重新开启！"));
    }

    internal void RefreshVisibility()
    {
        if (IsPageHidden(Route.Agent)) Living = false;
        var target = VisibleDestination(Page);
        if (target == Page) Redraw();
        else Go(target);
    }
}

public sealed partial class WorkspaceHost
{
    private Control VisibilitySettings()
    {
        if (vm.IsFeatureHidden("UiHiddenFunctionHidden")) return new StackPanel { IsVisible = false };
        var items = Data.HiddenFeatures ??= [];
        var shortcut = Row(Chip("F12"), Hint(vm.RevealHidden ? "恢复隐藏" : "暂时显示"));
        var help = Pair(Hint("点击项目即可隐藏，再次点击恢复。"), shortcut);
        help.Margin = new Thickness(0, 13);
        var rows = Stack(help);
        rows.Spacing = 0;
        void Options(string title, IReadOnlyList<LauncherVisibility.Option> options)
        {
            var count = Hint(LauncherText.Format("已隐藏 {0} / {1}", options.Count(o => items.Contains(o.Key)), options.Count));
            var header = Pair(Text(title, 14, true), count);
            header.Margin = new Thickness(0, 12, 0, 8);
            var choices = new WrapPanel();
            foreach (var option in options)
            {
                var hidden = items.Contains(option.Key);
                var button = Btn(option.Label, () =>
                {
                    if (!items.Remove(option.Key)) items.Add(option.Key);
                    if (!vm.TrySave())
                    {
                        if (hidden) items.Add(option.Key); else items.Remove(option.Key);
                        return;
                    }
                    var offset = viewer.Offset;
                    vm.RefreshVisibility();
                    if (vm.Page == Route.Appearance)
                    {
                        var active = viewer;
                        active.Loaded += (_, _) => active.Offset = offset;
                    }
                }, hidden);
                var glyph = Glyph(hidden ? "M2,2 L22,22 M4,7 Q1,9 1,12 Q8,22 17,18 M8,5 Q17,1 23,12 L20,16 M9,10 A4,4 0 0 0 14,15" :
                    "M1,12 Q12,-3 23,12 Q12,27 1,12 Z M9,12 A3,3 0 1 0 15,12 A3,3 0 1 0 9,12");
                glyph.Width = glyph.Height = 15;
                button.Content = Row(glyph, SingleLine(option.Label, 13));
                button.Margin = new Thickness(0, 0, 8, 8);
                Avalonia.Automation.AutomationProperties.SetName(button,
                    LauncherText.Get(option.Label) + " · " + LauncherText.Get(hidden ? "已隐藏" : "显示"));
                if (option.Hint != null) ToolTip.SetTip(button, LauncherText.Get(option.Hint));
                choices.Children.Add(button);
            }
            rows.Children.Add(Divider());
            rows.Children.Add(header);
            rows.Children.Add(choices);
        }
        Options("主页面", LauncherVisibility.Main);
        Options("设置子页面", LauncherVisibility.Setup);
        Options("更多子页面", LauncherVisibility.More);
        Options("特定功能", LauncherVisibility.Features.Where(item => item.Key != "UiLauncherEmail").ToArray());
        return Stack(Badge(vm.RevealHidden ? "功能隐藏 · 暂时显示中" : "功能隐藏"), Card(rows));
    }
}

// SPDX-License-Identifier: MPL-2.0
using PCLCS;

namespace PCLLF.Modern;

public partial class Workbench
{
    // The shared option list follows the WPF PageSubType ids. Avalonia's enum has
    // different numbers, so map routes explicitly rather than using a numeric cast.
    private static readonly Dictionary<Route, string> VisibilityKeys = new()
    {
        [Route.Launch] = "UiHiddenSetupLaunch", [Route.Java] = "UiHiddenSetupJava",
        [Route.JavaDownload] = "UiHiddenSetupJava",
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

    public bool IsRailHidden(int row) => PackRailHidden(row) ||
        (row != 4 || Services.Bundle == null) && row > 0 && row <= LauncherVisibility.Main.Count &&
        LauncherVisibility.PageHidden(LauncherVisibility.Main[row - 1].Key, IsFeatureHidden);

    public bool IsPageHidden(Route page)
    {
        if (page == Route.Home || page == Route.System && Services.Bundle != null) return false;
        if (page == Route.Detail) return PackRailHidden(1) && PackRailHidden(2);
        return PackPageHidden(page) || IsRailHidden(Group.For(page).Row) ||
            VisibilityKeys.TryGetValue(page, out var key) && IsFeatureHidden(key);
    }

    public Route VisibleDestination(Route target)
    {
        if (!IsPageHidden(target)) return target;
        if (target == Route.Detail) return Route.Home;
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

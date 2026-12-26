// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using PCLLF.Wpf.Glass;
using Page = PCL.FormMain.PageType;
using Sub = PCL.FormMain.PageSubType;

namespace PCL;

internal sealed partial class GlassShellIntegration
{
    private GlassAboutPage? _about;
    private GlassHelpPage? _help;
    private GlassHelpDetailPage? _helpDetail;
    private FormMain.PageStackData? _helpDetailRoute;
    private GlassSchematicManagerPage? _schematicManager;
    private GlassWorldExplorerPage? _worldExplorer;
    private GlassLogsPage? _logs;
    private GlassAgentSettingsPage? _agentSettings;
    private GlassLaunchPresetsPage? _launchPresets;
    private GlassTemplatesPage? _templates;
    private GlassIpv6NetworkPage? _ipv6Network;

    private void OpenMorePage(Page route, Sub sub)
    {
        if (route == Page.HelpDetail)
        {
            _helpDetailRoute = _owner.PageCurrent;
            _helpDetail = new GlassHelpDetailPage((ModMain.HelpEntry)((object[])_helpDetailRoute.Additional)[0]);
            _helpDetail.Open();
            View.SetPageContent(_helpDetail);
        }
        else if (sub == Sub.OtherAbout)
        {
            _about ??= new GlassAboutPage();
            _about.Open();
            View.SetPageContent(_about);
        }
        else if (sub == Sub.OtherLogs)
        {
            _logs ??= new GlassLogsPage();
            _logs.Open();
            View.SetPageContent(_logs);
        }
        else if (sub == Sub.OtherAgent)
        {
            _agentSettings ??= new GlassAgentSettingsPage(() => _homePage?.RefreshAgentAvailability(), () => HomePage.ClearAgentHistoryAsync());
            _agentSettings.Open();
            View.SetPageContent(_agentSettings);
        }
        else if (sub == Sub.OtherPresets)
        {
            _launchPresets ??= new GlassLaunchPresetsPage();
            _launchPresets.Open();
            View.SetPageContent(_launchPresets);
        }
        else if (sub == Sub.OtherTemplates)
        {
            _templates ??= new GlassTemplatesPage();
            _templates.Open();
            View.SetPageContent(_templates);
        }
        else if (sub == Sub.OtherIpv6)
        {
            _ipv6Network ??= new GlassIpv6NetworkPage();
            _ipv6Network.Open();
            View.SetPageContent(_ipv6Network);
        }
        else if (sub == Sub.OtherWorldExplorer)
        {
            _worldExplorer = new GlassWorldExplorerPage(request: _owner.PageCurrent.Additional as WorldSeedRequest);
            View.SetPageContent(_worldExplorer);
        }
        else if (sub == Sub.OtherSchematics)
        {
            _schematicManager ??= new GlassSchematicManagerPage(_owner);
            _schematicManager.Open(_owner.GlassPreviewState is null, _owner.PageCurrent.Additional as ModMinecraft.McInstance);
            View.SetPageContent(_schematicManager);
        }
        else
        {
            _help ??= new GlassHelpPage();
            _help.Open(_owner.GlassPreviewState is null);
            View.SetPageContent(_help);
        }
    }

    internal void ReloadHelp()
    {
        _owner.PageChange(Page.Other, Sub.OtherHelp);
        _owner.Dispatcher.InvokeAsync(() => _help?.Reload());
    }

    // Grouped like the settings sidebar: 工具 (things to use) and 帮助与信息 (help, records, about).
    private IReadOnlyList<GlassSidebarItem> MoreSidebar()
    {
        var items = new List<GlassSidebarItem> { new() { Label = LauncherText.Get("工具"), IsHeader = true } };
        items.Add(Item("LivingAgent", Sub.OtherAgent, GlassSidebarIcons.Agent));
        items.Add(Item(LauncherText.Get("多预设启动 · Beta"), Sub.OtherPresets, GlassSidebarIcons.Launch));
        items.Add(Item(LauncherText.Get("模板实例 · Beta"), Sub.OtherTemplates, GlassSidebarIcons.Download));
        // IPv6联机 is a peer of the existing 联机 module below, not an isolated More-only feature. The More link remains only as
        // a direct compatibility shortcut for manual source addresses; the primary entry is installed beside Terracotta.
        items.Add(Item(LauncherText.Get("投影管理"), Sub.OtherSchematics, ResourceBrowserCatalog.Find(Sub.DownloadDataPack)!.Icon));
        items.Add(Item(LauncherText.Get("种子探索器"), Sub.OtherWorldExplorer, ResourceBrowserCatalog.Find(Sub.DownloadMap)!.Icon));
        if (FormMain.ShowMorePage(Sub.OtherTest)) items.Add(Item(LauncherText.Get("工具百宝箱"), Sub.OtherTest, GlassSidebarIcons.Toolbox));
        items.Add(new GlassSidebarItem { Label = LauncherText.Get("帮助与信息"), IsHeader = true });
        if (FormMain.ShowMorePage(Sub.OtherHelp)) items.Add(Item(LauncherText.Get("帮助"), Sub.OtherHelp, GlassSidebarIcons.Help, refresh: true));
        items.Add(Item(LauncherText.Get("日志"), Sub.OtherLogs, GlassSidebarIcons.Logs, refresh: true));
        if (FormMain.ShowMorePage(Sub.OtherAbout)) items.Add(Item(LauncherText.Get("关于与鸣谢"), Sub.OtherAbout, GlassSidebarIcons.About));
        return items;

        GlassSidebarItem Item(string title, Sub sub, string icon, bool refresh = false) => new() {
            Label = title, IconData = icon, IsSelected = sub == _owner.GlassMoreSubPage,
            Invoked = () => _owner.PageChange(Page.Other, sub),
            Actions = refresh ? [new GlassSidebarAction { ToolTip = LauncherText.Get("刷新"), IconData = ModBase.Logo.IconButtonRefresh,
                    Invoked = sub == Sub.OtherLogs ? () => _logs?.Reload() : ReloadHelp }]
                : Array.Empty<GlassSidebarAction>()
        };
    }
}

// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using PCLCS.Applications;
using PCLLF.Wpf.Glass;
using Page = PCL.FormMain.PageType;
using Sub = PCL.FormMain.PageSubType;

namespace PCL;

internal sealed partial class GlassShellIntegration
{
    private GlassAboutPage? _about;
    private GlassLinksPage? _links;
    private GlassHelpPage? _help;
    private GlassHelpDetailPage? _helpDetail;
    private FormMain.PageStackData? _helpDetailRoute;
    private GlassSchematicManagerPage? _schematicManager;
    private GlassWorldExplorerPage? _worldExplorer;
    private GlassLogsPage? _logs;
    private GlassAgentSettingsPage? _agentSettings;

    private void OpenMorePage(Page route, Sub sub)
    {
        if (route == Page.HelpDetail)
        {
            _helpDetailRoute = _owner.PageCurrent;
            _helpDetail = new GlassHelpDetailPage((ModMain.HelpEntry)((object[])_helpDetailRoute.Additional)[0]);
            _helpDetail.Open();
            View.SetPageContent(_helpDetail);
        }
        else if (sub == Sub.OtherLinks)
        {
            _links ??= new GlassLinksPage();
            _links.Open();
            View.SetPageContent(_links);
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
        var items = new List<GlassSidebarItem>();
        string? section = "工具";
        void Add(string title, Sub sub, string icon, bool refresh = false) {
            if (!FormMain.ShowMorePage(sub)) return;
            if (section is not null) {
                items.Add(new GlassSidebarItem { Label = LauncherText.Get(section), IsHeader = true });
                section = null;
            }
            items.Add(Item(LauncherText.Get(title), sub, icon, refresh));
        }
        Add("LivingAgent", Sub.OtherAgent, GlassSidebarIcons.Agent);
        Add("投影管理", Sub.OtherSchematics, ResourceBrowserCatalog.Find(Sub.DownloadDataPack)!.Icon);
        Add("种子探索器", Sub.OtherWorldExplorer, ResourceBrowserCatalog.Find(Sub.DownloadMap)!.Icon);
        Add("工具百宝箱", Sub.OtherTest, GlassSidebarIcons.Toolbox);
        section = "帮助与信息";
        Add("帮助", Sub.OtherHelp, GlassSidebarIcons.Help, true);
        Add("日志", Sub.OtherLogs, GlassSidebarIcons.Logs, true);
        Add("友情链接", Sub.OtherLinks, GlassSidebarIcons.Links);
        Add("关于与鸣谢", Sub.OtherAbout, GlassSidebarIcons.About);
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

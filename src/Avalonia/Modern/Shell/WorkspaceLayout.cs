// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using PCLCS;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class WorkspaceLayout : WorkspacePage
{
    internal WorkspaceLayout(WorkspacePages pages) : base(pages) { }

    internal bool RestartBlocked => Pages.Worlds.InWorldPreview || Pages.Worlds.ReleasingWorldPreview || Pages.Living.Busy;

    public bool FindVersion()
    {
        if (findVersion == null || cancelSelection != null) return false;
        findVersion();
        return true;
    }

    internal void UpdateWidth()
    {
        if (columns == null) return;
        double viewport = TopLevel.GetTopLevel(deck) is MainWindow shell ? shell.WorkspaceViewportWidth : deck.Bounds.Width + 86;
        var fraction = Math.Clamp((viewport - 900) / 60, 0, 1);
        // GlassLauncherView.WorkspaceLayout keeps the two outside gutters fixed.
        // Only the gap between columns and the secondary column itself interpolate.
        var gap = 16 + 8 * fraction;
        bool account = ShellNavigation.IsAccount(vm.Page);
        double normal = account ? 260 + 20 * fraction : 206 + 24 * fraction;
        if (account) columns.ColumnDefinitions[1].Width = new GridLength(gap);
        else columns.ColumnSpacing = gap;
        // The preview also permits small windows with the navigation rail expanded.
        double width = Math.Clamp(viewport - 86 - 25 - 68 - gap - (account ? 292 : 332),
            account ? 194 : 148, normal);
        if (width == sidebarWidth) return;
        sidebarWidth = width;
        columns.ColumnDefinitions[0].Width = new GridLength(width);
    }
    public bool ConsumeBack(bool escape)
    {
        if (Pages.Worlds.BackFromWorldPreview()) return true;
        if (Pages.Help.BackFromHelp()) return true;
        if (vm.Living && vm.IsHome && Pages.Living.Dismiss()) return true;
        if ((escape || vm.Page is Route.Login or Route.Skins) && escapeAction?.Invoke() == true) return true;
        if (cancelSelection == null) return false;
        cancelSelection();
        return true;
    }
    public void ToggleHidden()
    {
        Data.ShowHidden = !Data.ShowHidden;
        vm.Save();
        vm.Redraw();
    }
    internal void Navigate(Route target)
    {
        if (target == Route.Help && Pages.Help.InHelpDetail) { Pages.Help.LeaveDetail(); vm.Redraw(); }
        else vm.Go(target);
    }

    public void Refresh() => _ = Guard(async () =>
    {
        if (vm.Page == Route.Logs && Pages.Logs.IsExporting) return;
        if (vm.Page == Route.Help) Pages.Help.RefreshCatalog();
        Pages.Downloads.Invalidate(vm.Page);
        if (vm.Page is Route.Instances or Route.Home) await vm.RefreshAsync();
        else if (vm.Page is Route.Java or Route.GameJava)
        {
            var page = Token;
            await vm.DetectAsync();
            if (!page.IsCancellationRequested) vm.Redraw();
        }
        else vm.Redraw();
    });

    internal void RenderPage()
    {
        if (TopLevel.GetTopLevel(deck) is { } root) GlassToolTips.Dismiss(root);
        Pages.Worlds.ResetWorldPreview();
        scrollHome = null;
        if (backToTop != null) backToTop.IsVisible = false;
        if (vm.Page != Route.Help) Pages.Help.LeaveDetail();
        if (vm.Page is not (Route.Java or Route.JavaDownload or Route.Tasks)) Pages.Java.ResetReturn();
        if (vm.Page != Route.Detail) Pages.Downloads.LeaveDetail();
        if (!vm.IsHome) Pages.Living.StopLiving();
        Context.Begin();
        findVersion = null;
        columns = null;
        escapeAction = null;
        cancelSelection = null;
        if (vm.IsHome || ShellNavigation.IsAccount(vm.Page))
        {
            // The old scene can finish its exit animation without keeping a detached
            // workspace and all of its recycled row containers rooted until the next visit.
            body = null!;
            viewer = null!;
            documentHost = null!;
        }
        if (vm.IsHome) { Switch(null); return; }
        var group = vm.CurrentGroup;
        if (ShellNavigation.IsAccount(vm.Page)) { Pages.Accounts.ShowAccountWorkspace(group); return; }
        var current = vm.Page switch { Route.Detail => vm.DetailOrigin, Route.JavaDownload => Route.Java, _ => vm.Page };
        var heading = vm.Page switch {
            Route.Help when Pages.Help.InHelpDetail => Pages.Help.DetailTitle,
            Route.Detail => vm.Detail?.Title ?? "资源详情",
            Route.JavaDownload => "下载 Java",
            Route.Instances => "版本选择",
            >= Route.Overview and <= Route.Clone => "版本设置 - " + vm.Selected?.Id,
            _ => group.Title
        };
        var tabs = Stack();
        tabs.UseLayoutRounding = false;
        tabs.VerticalAlignment = VerticalAlignment.Top;
        tabs.Spacing = 2;
        if (current == Route.Favorites) Pages.Downloads.FavoriteTabs(tabs);
        else if (current == Route.Instances) Pages.Instances.FolderTabs(tabs);
        else if (vm.Page is >= Route.Overview and <= Route.Clone && vm.Selected is { HasDataDirectory: false })
            Pages.Instances.ManagedTabs(tabs);
        else if (current == Route.Tasks)
        {
            Pages.Tasks.TaskSidebar(tabs);
        }
        else
        {
            string? label = null;
            foreach (var tab in group.Pages)
            {
                label = Section(tab.Page) ?? label;
                if (vm.IsPageHidden(tab.Page)) continue;
                if (label != null) tabs.Children.Add(SectionLabel(label, tabs.Children.Count == 0));
                label = null;
                var button = SideTab(tab.Label, tab.Page, current == tab.Page, () => Go(tab.Page));
                tabs.Children.Add(WithTabAction(tab.Page, button));
            }
        }
        var left = Sidebar(tabs, group);
        var grid = new Grid { ColumnDefinitions = new("176,*"), ColumnSpacing = 24 };
        columns = grid;
        sidebarWidth = 0;
        UpdateWidth();
        grid.Children.Add(left);
        // WPF reserves an 88 DIP heading from the frame edge. The host already
        // includes the 24 DIP top inset. Only the page, not its title, is centered.
        var pane = new Grid { RowDefinitions = new("64,*") };
        var title = Text(heading, 24, true);
        title.Classes.Add("pageTitle");
        title.FontFamily = App.InterfaceFont;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.MaxLines = 1;
        title.Height = 32;
        // Feather only the wallpaper sample. The text and the back button
        // remain sharp and contribute the same dimensions to the header.
        var backing = new Grid { VerticalAlignment = VerticalAlignment.Center, ZIndex = 1,
            Children = { Frost(false), title } };
        var headerRow = new Grid { Tag = heading, Height = 36, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 16, 32, 0), ColumnDefinitions = new("Auto,*"), HorizontalAlignment = HorizontalAlignment.Left };
        Grid.SetColumn(backing, 1);
        headerRow.Children.Add(backing);
        if (Pages.Help.InHelpDetail || ShellNavigation.HasBack(vm.Page))
        {
            var back = Symbol("M14,5 L7,12 14,19", "返回", () => { if (!Pages.Worlds.BackFromWorldPreview() && !Pages.Help.BackFromHelp()) vm.Back(); });
            // The feathered edge extends beyond the 36 DIP button. Keep both
            // overlays below the text, and the actual hit target above the frost.
            back.Width = back.Height = 36;
            back.Margin = new Thickness(0, 0, 4, 0);
            back.ZIndex = 2;
            Avalonia.Automation.AutomationProperties.SetAutomationId(back, "Page.Back");
            var backGlass = Frost(true);
            backGlass.Classes.Add("backFrost");
            headerRow.Children.Add(new Grid { Width = 36, Margin = back.Margin, IsHitTestVisible = false,
                Children = { backGlass } });
            headerRow.Children.Add(back);
        }
        pane.Children.Add(headerRow);
        body = Stack();
        body.Classes.Add("workspaceColumn");
        body.Spacing = 12;
        body.VerticalAlignment = VerticalAlignment.Top;
        body.Margin = new Thickness(0, 0, 0, 4);
        viewer = Scroll(body);
        bool fixedColumn = vm.Page switch
        {
            Route.Java or Route.GameJava => false,
            Route.Launch or Route.Sync or Route.DownloadSettings or Route.BackupSettings or Route.Appearance or Route.System or Route.Updates => true,
            >= Route.Overview and <= Route.Clone => true,
            _ => false
        };
        if (fixedColumn)
        {
            // Match GlassPageLayout.AlignSettingsColumn, including the scroll bar lane.
            var column = body;
            column.MaxWidth = 800;
            column.HorizontalAlignment = HorizontalAlignment.Left;
            column.Margin = new Thickness(0, 10, 0, 10);
            column.Spacing = 22;
            if (vm.Page is Route.GameOptions or Route.Launch or Route.GameAccount or Route.Sync)
                column.Margin = new Thickness(0, 12, 0, 16);
            if (vm.Page is Route.System or Route.DownloadSettings or Route.BackupSettings)
                column.Margin = new Thickness(0, 25, 0, 10);
            viewer.SizeChanged += (_, e) =>
            {
                if (e.NewSize.Width > 12) column.Width = Math.Min(800, e.NewSize.Width - 12);
            };
        }
        else if (vm.Page is Route.Java or Route.GameJava or Route.JavaDownload)
        {
            body.Margin = new Thickness(0, 6, 0, 13);
            body.Spacing = 14;
        }
        else if (vm.Page is Route.Language or Route.Experiments)
        {
            body.Margin = new Thickness(25, 16, 25, 20);
            body.Spacing = 22;
        }
        if (Data.VisualMode != 2) FadeScrollEdges(viewer);
        var scrollTo = SmoothScroll(viewer);
        scrollHome = () => scrollTo(default);
        viewer.ScrollChanged += (sender, _) =>
        {
            if (ReferenceEquals(sender, viewer) && backToTop != null) backToTop.IsVisible = !Pages.Worlds.InWorldPreview && viewer.Offset.Y > 160;
        };
        documentHost = new Grid { MaxWidth = 920, Children = { viewer } };
        documentHost.Classes.Add("workspaceBody");
        Grid.SetRow(documentHost, 1);
        pane.Children.Add(documentHost);
        Grid.SetColumn(pane, 1);
        grid.Children.Add(pane);
        Switch(new Scene(grid, left, headerRow, documentHost, group, current));
        try
        {
            switch (vm.Page)
            {
                case Route.Instances: Pages.Instances.InstancesPage(); break;
                case Route.Install: Pages.Downloads.InstallPage(); break;
                case Route.Mod or Route.Modpack or Route.Map or Route.ResourcePack or Route.Shader or Route.Datapack: Pages.Downloads.SearchPage(); break;
                case Route.Favorites: Pages.Downloads.FavoritesPage(); break;
                case Route.Detail: Pages.Downloads.DetailPage(scrollTo); break;
                case Route.Tasks: Pages.Tasks.TasksPage(); break;
                case Route.JavaDownload: Add(Pages.Java.JavaDownloadSettings(vm.Selected?.Java ?? 17)); break;
                case Route.Link or Route.Join or Route.Component: Pages.Multiplayer.RoomPage(); break;
                case >= Route.Overview and <= Route.Clone: Pages.Instances.InstancePage(); break;
                case >= Route.Launch and <= Route.Updates: Pages.Settings.SettingsPage(); break;
                case Route.Agent: Pages.Living.AgentSettings(); break;
                case Route.Tools: Pages.Tools.ToolboxPage(); break;
                case Route.Worlds: Pages.Worlds.SeedExplorerPage(); break;
                case Route.Schematics:
                    if (vm.Selected is { } game) Pages.Instances.FilesPage(game);
                    else Add(Nav("选择游戏实例", Route.Instances));
                    break;
                case Route.Help: Pages.Help.Show(); break;
                case Route.Logs: Pages.Logs.LogsPage(); break;
                case Route.Links: Pages.Links.Show(); break;
                case Route.About: Pages.About.Show(); break;
            }
        }
        catch (Exception e) { Add(Card(Hint(e.GetBaseException().Message))); }
    }
}

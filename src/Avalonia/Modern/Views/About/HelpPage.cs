// SPDX-License-Identifier: MPL-2.0
// Adapted from src/WPF/Modern/Main/Glass/GlassHelpPage.cs and the shared GlassPresentationExpander.
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using static PCLLF.Modern.WorkspaceControls;
using static PCLLF.Modern.AboutPage;
using static PCLLF.Modern.LogPages;

namespace PCLLF.Modern;

internal sealed partial class HelpPage : WorkspacePage
{
    internal HelpPage(WorkspacePages pages) : base(pages) { }

    private InformationCatalog? helpCatalog;
    private string? helpDownload;
    private string helpQuery = "";
    private HashSet<string> helpExpanded = ["指南"];
    private readonly Stack<(string Id, string Title, Vector Scroll)> helpTrail = new();
    private Vector? helpRestore;
    internal bool InHelpDetail => vm.Page == Route.Help && helpTrail.Count > 0;

    internal string DetailTitle => helpTrail.Peek().Title;

    internal void LeaveDetail()
    {
        helpTrail.Clear();
        helpRestore = null;
    }

    internal void RefreshCatalog()
    {
        helpCatalog = null;
        if (InHelpDetail) return;
        helpQuery = "";
        helpExpanded = ["指南"];
    }

    internal async Task OpenLocalTopic(string data, CancellationToken token)
    {
        var catalog = helpCatalog ?? await Task.Run(() => InformationCatalog.Load(token), token);
        if (token.IsCancellationRequested) return;
        if (catalog.Resolve(data) is not { Markup: not null } topic)
            throw new InvalidDataException("没有找到对应的本地帮助。");
        helpCatalog = catalog;
        helpTrail.Push((topic.Id, topic.Title, default));
        Go(Route.Help);
    }

    internal string? TakeDownload()
    {
        var address = helpDownload;
        helpDownload = null;
        return address;
    }

    internal bool BackFromHelp()
    {
        if (!InHelpDetail) return false;
        helpRestore = helpTrail.Pop().Scroll;
        vm.Redraw();
        return true;
    }

    internal void Show()
    {
        var token = Token;
        var content = body;
        var scroller = viewer;
        var host = documentHost;
        host.Margin = new Thickness(0, 12, 0, 0);
        content.Spacing = 16;
        var categories = Lines(16);
        var results = Lines(0);
        bool scheduled = false;
        void Search()
        {
            if (token.IsCancellationRequested || helpCatalog == null) return;
            var query = helpQuery.Trim();
            categories.IsVisible = query.Length == 0;
            results.IsVisible = !categories.IsVisible;
            results.Children.Clear();
            if (categories.IsVisible) return;
            var matches = helpCatalog.Find(query);
            var rows = Lines(0);
            if (matches.Count == 0) { var empty = Hint("无搜索结果"); empty.FontSize = 14; rows.Children.Add(empty); }
            foreach (var topic in matches) rows.Children.Add(new Border { Child = HelpRow(topic) });
            results.Children.Add(new GlassPanel { Child = rows, Padding = new Thickness(20), CornerRadius = new(14) });
            Cascade(rows.Children);
        }
        if (!InHelpDetail)
        {
            var query = Edit("搜索帮助", helpQuery);
            findVersion = () => { query.Focus(); query.SelectAll(); };
            escapeAction = () =>
            {
                if (!query.IsKeyboardFocusWithin || string.IsNullOrEmpty(query.Text)) return false;
                query.Clear();
                return true;
            };
            void ScheduleSearch()
            {
                if (token.IsCancellationRequested || scheduled) return;
                scheduled = true;
                Dispatcher.UIThread.Post(() =>
                {
                    scheduled = false;
                    if (token.IsCancellationRequested) return;
                    scroller.Offset = default;
                    Search();
                }, DispatcherPriority.Background);
            }
            var bar = SearchBar(query, () => { ScheduleSearch(); return Task.CompletedTask; });
            bar.Margin = new Thickness(0, 0, 0, 15);
            host.RowDefinitions = new("Auto,*");
            Grid.SetRow(scroller, 1);
            if (vm.Services.Capabilities.HasStartupGuide)
            {
                var guide = Btn("开始界面导览", () =>
                {
                    if (!token.IsCancellationRequested) (TopLevel.GetTopLevel(deck) as MainWindow)?.StartGuide(vm, true);
                });
                guide.Margin = new Thickness(0, 0, 0, 15);
                guide.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
                host.Children.Add(Pair(bar, guide));
            }
            else host.Children.Add(bar);
            query.TextChanged += (_, _) =>
            {
                if (token.IsCancellationRequested) return;
                if (helpQuery == (query.Text ?? "")) return;
                helpQuery = query.Text ?? "";
                ScheduleSearch();
            };
        }
        _ = Guard(async () =>
        {
            try
            {
                var catalog = helpCatalog;
                if (catalog == null)
                {
                    var label = Hint("正在加载帮助列表");
                    label.FontSize = 13;
                    label.HorizontalAlignment = HorizontalAlignment.Center;
                    var busy = Card(ResourceLoader(42), label);
                    busy.HorizontalAlignment = HorizontalAlignment.Center;
                    busy.Margin = new Thickness(0, 12, 0, 0);
                    content.Children.Add(busy);
                    catalog = await Task.Run(() => InformationCatalog.Load(token), token);
                    if (token.IsCancellationRequested) return;
                    helpCatalog = catalog;
                }
                content.Children.Clear();
                if (InHelpDetail)
                {
                    var current = catalog.Resolve(helpTrail.Peek().Id) ?? throw new InvalidDataException("没有找到帮助内容。");
                    if (current.Id == "启动器/备份设置.json")
                        content.Children.Add(Card(Hint("下文的注册表步骤适用于旧版启动器。当前版本在「通用」中导入或导出设置，JSON 备份不包含账号和密钥。"),
                            Nav("打开通用设置", Route.System)));
                    foreach (var node in current.Document().Elements())
                        if (HelpElement(node) is { } item) content.Children.Add(item);
                }
                else
                {
                    foreach (var category in catalog.Categories)
                    {
                        var section = Disclosure(category, () => Lines(0, catalog.Entries
                                .Where(entry => entry.Categories.Contains(category)).Select(entry => new Border { Child = HelpRow(entry) }).ToArray()),
                            helpExpanded.Contains(category), expanded =>
                            {
                                if (expanded) helpExpanded.Add(category);
                                else helpExpanded.Remove(category);
                            }, caption: Text(category, 15, true));
                        categories.Children.Add(new GlassPanel { Child = section, Padding = new Thickness(18, 10), CornerRadius = new(14) });
                    }
                    content.Children.AddRange([categories, results]);
                    Search();
                }
                if (helpRestore is { } offset)
                {
                    helpRestore = null;
                    Dispatcher.UIThread.Post(() => { if (!token.IsCancellationRequested) scroller.Offset = offset; }, DispatcherPriority.Loaded);
                }
            }
            catch (Exception) when (token.IsCancellationRequested) { }
            catch (Exception e)
            {
                content.Children.Clear();
                content.Children.Add(Card(Note("加载帮助内容失败。" + e.Message), Btn("重试", Pages.Layout.Refresh)));
            }
        });
    }

    private Control HelpRow(HelpTopic topic) => HelpRow(topic.Title, topic.Description, topic.Logo, topic.Icon,
        () => OpenHelpTopic(topic));

    private Task OpenHelpTopic(HelpTopic topic)
    {
        // Resolve event aliases without recursively following malformed/cyclic links.
        for (int depth = 0; topic.EventType == "打开帮助"; depth++)
        {
            if (depth >= 24 || helpCatalog?.Resolve(topic.Data) is not { } target)
                throw new InvalidDataException("没有找到帮助内容。");
            topic = target;
        }
        if (topic.EventType != null) return HelpAction(topic.EventType, topic.Data);
        if (helpTrail.Count >= 24) throw new InvalidOperationException("请先返回上一页。");
        helpTrail.Push((topic.Id, topic.Title, viewer.Offset));
        vm.Redraw();
        return Task.CompletedTask;
    }

    private Control HelpRow(string title, string description, string? logo, string fallback, Func<Task> run)
    {
        Control icon;
        if (logo is { Length: > 0 } && (logo.StartsWith('M') || logo.StartsWith('F')))
        {
            try { icon = Glyph(Filled(logo)); }
            catch (Exception e) when (e is FormatException or ArgumentException) { icon = Artwork(fallback, 28); }
        }
        else icon = LocalHelpImage(logo, 28) ?? Artwork(fallback, 28);
        icon.Width = icon.Height = 28;
        icon.Margin = default;
        var note = SingleLine(description, 12);
        note.Classes.Add("muted");
        if (!string.IsNullOrWhiteSpace(description)) ToolTip.SetTip(note, description);
        var page = Token;
        var row = AsyncBtn(title, () => page.IsCancellationRequested ? Task.CompletedTask : run());
        row.Classes.Clear();
        row.Classes.Add("row");
        row.Classes.Add("bandContent");
        row.Content = Leading(icon, Lines(0, Text(title, 14, true), note), 10);
        row.MinHeight = 52;
        row.Padding = new Thickness(8, 6);
        AutomationProperties.SetName(row, title);
        return Pages.Resources.ResourceBand(row);
    }

    // Treat actions in the bundled WPF examples as data. Never pass an executable,
    // arguments, a registry file or a server address to a shell or the launch engine.
    internal async Task HelpAction(string type, string data)
    {
        var ct = Token;
        if (ct.IsCancellationRequested || vm.Page != Route.Help) return;
        switch (type)
        {
            case "打开帮助" when helpCatalog?.Resolve(data) is { } target:
                await OpenHelpTopic(target);
                break;
            case "打开网页": Pages.Links.OpenInformationSite(data); break;
            case "复制文本": await Copy(data); break;
            case "弹出窗口" when TopLevel.GetTopLevel(deck) is Window owner:
                var message = data.Split('|', 2);
                await ConfirmAsync(owner, message[0], (message.ElementAtOrDefault(1) ?? "").Replace(@"\n", "\n"), false);
                break;
            case "下载文件":
                // The bundled XAML example has a Unicode path and an escaped space.
                // Validate it with the downloader, while keeping browser links separate.
                var decoded = Uri.UnescapeDataString(data);
                if (decoded.Any(char.IsControl) || decoded.Contains('\\') ||
                    !LauncherContentDownload.IsHttps(LegacyToolboxDownloadSession.ParseUrl(data)) ||
                    LegacyToolboxDownloadSession.SuggestName(data).Length == 0)
                    throw new IOException("地址无效。");
                helpDownload = data;
                Go(Route.Tools);
                if (vm.Page != Route.Tools) helpDownload = null;
                else vm.Notify(LauncherText.Get("已填入下载地址。检查保存位置和文件名后，点击「开始下载」。"));
                break;
            case "启动游戏":
                // This help example includes a version and server. Let the user choose an
                // installed instance without silently changing the selection or connecting.
                Go(Route.Instances);
                vm.Notify(LauncherText.Get("请手动选择并启动实例。帮助示例不会自动连接服务器。"));
                break;
            case "打开文件":
                if (helpTrail.TryPeek(out var page) && page.Id == "启动器/备份设置.json")
                {
                    Go(Route.System);
                    vm.Notify(LauncherText.Get("请在「设置文件」中导入或导出 JSON 备份。启动器不会直接操作注册表。"));
                    break;
                }
                vm.Notify(LauncherText.Get("帮助示例不允许运行外部程序、脚本或注册表文件。"));
                break;
            case "内存优化":
                Go(Route.Tools);
                vm.Notify(LauncherText.Get("请在工具百宝箱中点击「内存优化」。"));
                break;
            case "清理垃圾": await Pages.Tools.CleanGameFiles(); break;
            default: vm.Notify("当前平台暂不支持此帮助操作。"); break;
        }
    }
}

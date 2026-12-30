// SPDX-License-Identifier: MPL-2.0
// Adapted from modern/Main/Glass/GlassHelpPage.cs and the shared GlassPresentationExpander.
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private InformationCatalog? helpCatalog;
    private string helpQuery = "";
    private HashSet<string> helpExpanded = ["指南"];
    private readonly Stack<(string Id, string Title, Vector Scroll)> helpTrail = new();
    private Vector? helpRestore;
    private bool InHelpDetail => vm.Page == Route.Help && helpTrail.Count > 0;

    private bool BackFromHelp()
    {
        if (!InHelpDetail) return false;
        helpRestore = helpTrail.Pop().Scroll;
        vm.Redraw();
        return true;
    }

    private void HelpPage()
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
            if (matches.Count == 0) rows.Children.Add(Note("无搜索结果"));
            foreach (var topic in matches)
            {
                var row = HelpRow(topic);
                rows.Children.Add(row);
                InformationRise(row, (rows.Children.Count - 1) * 40);
            }
            results.Children.Add(new GlassPanel { Child = rows, Padding = new Thickness(20) });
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
            var bar = SearchBar(query, () => { Search(); return Task.CompletedTask; });
            bar.Margin = new Thickness(0, 0, 0, 15);
            host.RowDefinitions = new("Auto,*");
            Grid.SetRow(scroller, 1);
            host.Children.Add(bar);
            query.TextChanged += (_, _) =>
            {
                if (token.IsCancellationRequested) return;
                if (helpQuery == (query.Text ?? "")) return;
                helpQuery = query.Text ?? "";
                if (scheduled) return;
                scheduled = true;
                Dispatcher.UIThread.Post(() =>
                {
                    scheduled = false;
                    if (token.IsCancellationRequested) return;
                    scroller.Offset = default;
                    Search();
                }, DispatcherPriority.Background);
            };
        }
        _ = Guard(async () =>
        {
            try
            {
                var catalog = helpCatalog;
                if (catalog == null)
                {
                    var busy = Card(LogBusy("正在加载帮助列表"));
                    busy.HorizontalAlignment = HorizontalAlignment.Center;
                    content.Children.Add(busy);
                    catalog = await Task.Run(() => InformationCatalog.Load(token), token);
                    if (token.IsCancellationRequested) return;
                    helpCatalog = catalog;
                }
                content.Children.Clear();
                if (InHelpDetail)
                {
                    var current = catalog.Resolve(helpTrail.Peek().Id) ?? throw new InvalidDataException("没有找到帮助内容。");
                    foreach (var node in current.Document().Elements())
                        if (HelpElement(node) is { } item) content.Children.Add(item);
                }
                else
                {
                    foreach (var category in catalog.Categories)
                    {
                        var section = Disclosure(category, () => Lines(0, catalog.Entries
                                .Where(entry => entry.Categories.Contains(category)).Select(HelpRow).ToArray()),
                            helpExpanded.Contains(category), expanded =>
                            {
                                if (expanded) helpExpanded.Add(category);
                                else helpExpanded.Remove(category);
                            });
                        categories.Children.Add(new GlassPanel { Child = section, Padding = new Thickness(18, 10) });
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
            catch (Exception e) when (!token.IsCancellationRequested)
            {
                content.Children.Clear();
                content.Children.Add(Card(Note("加载帮助内容失败。" + e.Message), Btn("重试", Refresh)));
            }
        });
    }

    private Button HelpRow(HelpTopic topic) => HelpRow(topic.Title, topic.Description, topic.Logo, topic.Icon,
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

    private Button HelpRow(string title, string description, string? logo, string fallback, Func<Task> run)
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
        var row = AsyncBtn(title, run);
        row.Classes.Clear();
        row.Classes.Add("row");
        row.Content = Leading(icon, Lines(0, Text(title, 14, true), note), 10);
        row.MinHeight = 52;
        row.Padding = new Thickness(8, 6);
        AutomationProperties.SetName(row, title);
        return row;
    }

    private async Task HelpAction(string type, string data)
    {
        switch (type)
        {
            case "打开帮助" when helpCatalog?.Resolve(data) is { } target:
                await OpenHelpTopic(target);
                break;
            case "打开网页": OpenInformationSite(data); break;
            case "复制文本": await Copy(data); break;
            case "弹出窗口" when TopLevel.GetTopLevel(this) is Window owner:
                var message = data.Split('|');
                await ConfirmAsync(owner, message[0], message.ElementAtOrDefault(1) ?? "", false);
                break;
            case "清理垃圾": await CleanLogs(); break;
            default: vm.Notify("当前平台暂不支持此帮助操作。"); break;
        }
    }

    // Keep the same 36 DIP hit area, 26 DIP badge and deferred body in Help and About.
    private StackPanel Disclosure(string title, Func<Control> create, bool open = false, Action<bool>? changed = null,
        Control? caption = null, Control? extra = null)
    {
        var arrow = Glyph("M7,4 L15,12 7,20");
        arrow.Width = arrow.Height = 9;
        arrow.Margin = default;
        var rotation = new RotateTransform();
        arrow.RenderTransform = rotation;
        var badge = Surface(arrow, "Picked", 13, false);
        badge.Width = badge.Height = 26;
        var clip = new Border { ClipToBounds = true };
        Control Build()
        {
            try { return create(); }
            catch (Exception e) { return Note("无法读取此内容。" + e.Message); }
        }
        var panel = new Border { Padding = new Thickness(0, 8, 0, 0) };
        clip.Child = panel;
        if (open) panel.Child = Build();
        double height = 0;
        var motion = new Motion(clip, open ? 1 : 0, .34, .87, value =>
        {
            double t = Motion.Unit(value);
            rotation.Angle = 90 * value;
            clip.MaxHeight = t == 1 ? double.PositiveInfinity : height * t;
            clip.Opacity = t;
            clip.IsVisible = t > 0;
        });
        var header = Btn(title, () =>
        {
            open = !open;
            changed?.Invoke(open);
            panel.Child ??= Build();
            panel.Measure(new Size(clip.Parent is Control parent ? parent.Bounds.Width : Bounds.Width, double.PositiveInfinity));
            height = panel.DesiredSize.Height;
            motion.To(open ? 1 : 0, !Data.Motion);
        });
        header.Classes.Clear();
        header.Classes.Add("row");
        header.MinHeight = 36;
        header.Padding = new Thickness(0, 4);
        header.Content = Pair(caption ?? Text(title, 14, true), extra == null ? badge : Row(extra, badge));
        AutomationProperties.SetName(header, title);
        motion.To(open ? 1 : 0, true);
        return Lines(0, header, clip);
    }
}

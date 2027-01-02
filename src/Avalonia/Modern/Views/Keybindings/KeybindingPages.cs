// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLLF.Desktop.Backend;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class KeybindingPages : WorkspacePage
{
    internal KeybindingPages(WorkspacePages pages) : base(pages) { }

    private sealed record BindingLine(string? Heading, InstanceKeybindingData? Entry);

    private static Grid BindingColumns()
    {
        var grid = new Grid { ColumnDefinitions = new("*,100,76,96") };
        // Keep the WPF widths on ordinary windows. Reserve space for the action
        // name when the expanded rail and side pane share a compact window.
        bool compact = false;
        grid.SizeChanged += (_, e) =>
        {
            bool narrow = e.NewSize.Width < 385;
            if (compact == narrow) return;
            compact = narrow;
            grid.ColumnDefinitions = new(narrow ? "*,70,62,78" : "*,100,76,96");
        };
        return grid;
    }

    internal void KeybindingsPage(Instance game)
    {
        var page = Token;
        var scrollView = viewer;
        var search = Edit("搜索按键 / 模组名 / 文件名");
        var profile = new DesktopPersonalSettings(Data, game);
        JObject personal = new();
        DesktopKeybindings? snapshot = null;
        bool conflictsOnly = false, loading = false;
        var filters = new WrapPanel();
        var empty = Hint("");
        empty.Margin = new(5, 0, 5, 8);
        var header = BindingColumns();
        header.Margin = new(0, 12, 0, 4);
        foreach (var label in new[] { "动作", "个人方案", "同步状态", "当前按键" })
        {
            var title = SingleLine(label, 12);
            title.Classes.Add("muted");
            if (header.Children.Count == 3) title.TextAlignment = TextAlignment.Center;
            Grid.SetColumn(title, header.Children.Count);
            header.Children.Add(title);
        }
        var loadingText = Text("正在读取按键和本地模组信息…");
        loadingText.TextAlignment = TextAlignment.Center;
        var loader = new KeybindingLoader();
        Button retry = null!, all = null!, shared = null!;
        GlassPanel notice = null!, card = null!;
        ViewportList<BindingLine> rows = null!;
        rows = new(CreateRow);
        var rowsPose = new Pose(rows);
        var filterMotion = new Motion(rows, 1, .23, .95, value => rowsPose.Apply(value, (1 - value) * 7));
        var table = Stack(filters, empty, header, rows);
        table.Spacing = 0;
        card = new GlassPanel { Child = table, Padding = new(16, 14), CornerRadius = new(10),
            MinHeight = 80, Margin = new(0, 0, 0, 15) };
        Button Filter(bool onlyOccupied)
        {
            var b = Btn("", () =>
            {
                if (conflictsOnly == onlyOccupied) return;
                conflictsOnly = onlyOccupied;
                Fill(true);
                if (Data.Motion && Data.VisualMode != 2 && rows.IsVisible)
                {
                    filterMotion.To(0, true);
                    filterMotion.To(1);
                }
            });
            b.Classes.Clear();
            b.Classes.Add("segment");
            b.CornerRadius = new(10);
            b.Padding = new(12, 8);
            b.Margin = new(2, 0);
            b.Height = 38;
            b.FontSize = 14;
            filters.Children.Add(b);
            return b;
        }
        all = Filter(false);
        shared = Filter(true);
        ToolTip.SetTip(shared, "不同界面可能复用同一按键，同键占用不一定代表冲突。");
        ToolTip.SetTip(search, "点击右侧键位按钮后重新绑定，Esc 取消。模组归属依据本地语言资源识别。");
        var bar = SearchBar(search, () => { Fill(true); return Task.CompletedTask; });
        bar.Margin = new(0, 15, 0, 25);
        body.Spacing = 0;
        body.Margin = new(0, 10);
        body.Children.AddRange([bar, card]);
        retry = AsyncBtn("重试", Load);
        retry.HorizontalAlignment = HorizontalAlignment.Center;
        notice = new GlassPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Padding = new(16, 14), CornerRadius = new(10), MaxWidth = 392,
            Child = Stack(loader, loadingText, retry)
        };
        documentHost.Children.Add(notice);
        findVersion = () => { search.BringIntoView(); search.Focus(); search.SelectAll(); };
        escapeAction = () =>
        {
            if (cancelBinding is { } cancel) { cancel(); return true; }
            if (string.IsNullOrEmpty(search.Text)) return false;
            search.Clear();
            return true;
        };
        InputChanges.Coalesce(search, page, () => Fill(true));
        _ = Load();

        async Task Load()
        {
            if (loading || page.IsCancellationRequested) return;
            loading = true;
            var offset = scrollView.Offset;
            scrollView.IsVisible = false;
            notice.IsVisible = loader.IsVisible = true;
            retry.IsVisible = false;
            loadingText.Text = LauncherText.Get("正在读取按键和本地模组信息…");
            loader.Start(Data.Motion);
            try
            {
                var result = await Task.Run(() =>
                {
                    var keys = DesktopKeybindings.Read(game, page);
                    var values = profile.Profile()["values"] as JObject ?? new JObject();
                    return (keys, values);
                }, page);
                if (page.IsCancellationRequested) return;
                if (!ReferenceEquals(vm.Selected, game)) throw new IOException("实例已更改，请重新选择。");
                snapshot = result.keys;
                personal = result.values;
                ToolTip.SetTip(card, snapshot.Entries.Any(e => !e.Saved)
                    ? "尚未保存的原版按键显示默认键位。模组按键需在游戏内保存设置后才可识别。" : null);
                Fill(false);
                notice.IsVisible = false;
                scrollView.IsVisible = true;
                Dispatcher.UIThread.Post(() =>
                {
                    if (!page.IsCancellationRequested) scrollView.Offset = offset;
                }, DispatcherPriority.Loaded);
            }
            catch (OperationCanceledException) when (page.IsCancellationRequested) { }
            catch (Exception error)
            {
                if (page.IsCancellationRequested) return;
                loadingText.Text = LauncherText.Get("读取按键失败，请重试。") + "\n" + error.GetBaseException().Message;
                retry.IsVisible = true;
            }
            finally
            {
                loading = false;
                loader.Stop();
                loader.IsVisible = false;
            }
        }

        void Fill(bool scrollHome)
        {
            if (page.IsCancellationRequested || snapshot == null) return;
            var query = search.Text?.Trim() ?? "";
            var view = snapshot.View(query, conflictsOnly);
            all.Content = $"{LauncherText.Get(query.Length == 0 ? "全部" : "搜索结果")} ({view.MatchingCount})";
            shared.Content = $"{LauncherText.Get("同键占用")} ({view.ConflictCount})";
            all.Classes.Set("activeSegment", !conflictsOnly);
            shared.Classes.Set("activeSegment", conflictsOnly);
            AutomationProperties.SetName(all, all.Content + (conflictsOnly ? "" : "，已选择"));
            AutomationProperties.SetName(shared, shared.Content + (conflictsOnly ? "，已选择" : ""));
            header.IsVisible = rows.IsVisible = view.VisibleCount != 0;
            empty.IsVisible = !rows.IsVisible;
            empty.Text = LauncherText.Get(snapshot.Entries.Count == 0 ?
                "暂无按键记录。请先启动一次该版本的游戏并保存设置。" : "没有找到符合条件的按键。");
            var lines = new List<BindingLine>();
            foreach (var block in view.Blocks)
            {
                if (block.IsGroup) lines.Add(new($"{InstanceKeybindingView.DisplayKey(block.Normalized)} 键位 · 与 {block.TotalCount - 1} 项共用", null));
                foreach (var member in block.Members) lines.Add(new(null, member));
            }
            if (scrollHome) scrollView.Offset = default;
            rows.ItemsSource = lines;
        }

        Control CreateRow(BindingLine line)
        {
            if (line.Entry is not { } entry)
            {
                var group = SingleLine(line.Heading!, 14, true);
                group.Margin = new(0, 12, 0, 4);
                return group;
            }
            var keys = snapshot!;
            string action = entry.Name ?? entry.Key!;
            var names = Stack(SingleLine(action));
            names.Spacing = 0;
            names.Margin = new(0, 0, 12, 0);
            string detail = entry.Owners == "Minecraft" ? "" : entry.Owners;
            if (!entry.Saved) detail = (detail == "" ? "" : detail + " · ") + "原版默认值 · 此项尚未保存";
            if (detail.Length > 0)
            {
                var info = SingleLine(detail, 12);
                info.Classes.Add("muted");
                names.Children.Add(info);
            }
            var grid = BindingColumns();
            grid.Children.Add(names);
            string id = PersonalOptionsRules.CanonicalKey(entry.Key!);
            if (PersonalOptionsCatalog.Contains(id))
            {
                var raw = personal[id] is { Type: JTokenType.String } item ? (string?)item : null;
                var label = raw == null ? SingleLine("未保存", 12) :
                    SingleLine(InstanceKeybindingView.DisplayKey(PersonalOptionsRules.NormalizeBinding(raw)));
                if (raw == null) label.Classes.Add("muted");
                label.Margin = new(0, 0, 10, 0);
                ToolTip.SetTip(label, raw == null ? "个人方案尚未保存此键位" : label.Text);
                Grid.SetColumn(label, 1);
                grid.Children.Add(label);
                if (raw != null)
                {
                    bool participating = Data.PersonalSync && !Data.For(game).PersonalIndependent && Data.PersonalExcluded?.Contains(id) == false;
                    var badge = Chip(participating ? "参与" : "未参与", participating ? 14 : 12, participating);
                    badge.CornerRadius = new(6);
                    badge.Padding = new(7, 1);
                    badge.HorizontalAlignment = HorizontalAlignment.Left;
                    ToolTip.SetTip(badge, participating ? "参与同步" : "未参与同步");
                    Grid.SetColumn(badge, 2);
                    grid.Children.Add(badge);
                }
            }
            string value = InstanceKeybindingView.DisplayKey(entry.Normalized);
            var keyLabel = SingleLine(value, 13);
            if (entry.SharedCount > 1) keyLabel.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("WarningInk"));
            var button = new Button { Classes = { "slim" }, Content = keyLabel, Tag = entry,
                HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 30, Height = 30, Padding = new(4, 0), FontSize = 13 };
            var tip = entry.Key + "\n" + entry.Owners + (!entry.Saved ? "\n原版默认键位" : "");
            ToolTip.SetTip(button, tip);
            ToolTip.SetTip(names, action + "\n" + tip);
            AutomationProperties.SetName(button, action + " · " + value);
            button.Click += (_, _) => _ = Guard(() =>
            {
                Check(keys);
                string? reset = keys.Default(entry);
                CaptureBinding(button, action, input => Save(keys, entry, input), reset != null && reset != entry.Normalized
                    ? () => Save(keys, entry, reset, restoreDefault: true) : null);
                return Task.CompletedTask;
            });
            Grid.SetColumn(button, 3);
            grid.Children.Add(button);
            var frame = new Border { Child = grid, MinHeight = 40, Padding = new(0, 3), BorderThickness = new(0, 0, 0, 1) };
            frame.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("GlassSeparator"));
            return frame;
        }

        void Check(DesktopKeybindings keys)
        {
            page.ThrowIfCancellationRequested();
            RequireIdle();
            if (loading || vm.Scanning || snapshot != keys || !ReferenceEquals(game, vm.Selected))
                throw new IOException("实例或按键列表已变化，请刷新后重试。");
        }

        async Task Save(DesktopKeybindings keys, InstanceKeybindingData entry, string input, bool restoreDefault = false)
        {
            Check(keys);
            var change = keys.Prepare(entry, input, restoreDefault);
            if (change.Conflicts.Count > 0 && !await vm.Confirm("同键占用", "这个键已用于：\n" +
                string.Join("\n", change.Conflicts.Take(8).Select(item => item.Name + " · " + item.Owners)) +
                "\n仍然使用这个键吗？")) return;
            Check(keys);
            await vm.Job("保存按键", (_, token) =>
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(page, token);
                keys.Save(change, linked.Token);
                return Task.CompletedTask;
            }, Load, retryable: false, access: JobAccess.Update(game));
        }
    }
}

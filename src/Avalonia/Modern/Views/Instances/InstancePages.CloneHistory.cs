// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using PCLCS;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using PCLLF.UI.Shared;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class InstancePages : WorkspacePage
{
    internal void CloneHistory(Instance game) => new RestorePointPage(this, game).Show();

    private Control HistorySettings(Instance game)
    {
        var local = Data.For(game);
        bool independent = local.CaptureHistory.HasValue || local.PruneHistory.HasValue;
        var mode = Combo(["跟随全局设置", "实例独立配置"], independent ? "实例独立配置" : "跟随全局设置");
        var create = CloneSwitch("自动创建");
        create.IsChecked = local.CaptureHistory ?? Data.CaptureHistory;
        var policy = Combo(["全部保留", "保留最近若干份"], (local.PruneHistory ?? Data.PruneHistory) ? "保留最近若干份" : "全部保留");
        int count = Math.Clamp(local.PruneHistory.HasValue ? local.HistoryRetention : Data.HistoryRetention, 1, 100);
        var number = Edit("保留份数", count.ToString());
        number.MaxLength = 3;
        number.Width = 72;
        var limit = Lines(0, Divider(), CloneSetting("保留份数", "保留的自动还原点数量，范围 1 到 100。", Row(number, Hint("个"))));
        var custom = Lines(0, Divider(), CloneSetting("自动创建", "启动游戏或修改环境前记录一个还原点。", create),
            Divider(), CloneSetting("保留策略", "只限制自动还原点的数量，手动还原点不计入。", policy), limit);
        void Save()
        {
            custom.IsVisible = independent;
            limit.IsVisible = policy.SelectedIndex == 1;
            local.CaptureHistory = independent ? create.IsChecked == true : null;
            local.PruneHistory = independent ? limit.IsVisible : null;
            if (independent) local.HistoryRetention = count;
            vm.Save();
        }
        void Commit()
        {
            if (!independent || !limit.IsVisible || number.Text == count.ToString()) return;
            if (int.TryParse(number.Text, out int next) && next is >= 1 and <= 100)
            {
                count = next;
                Save();
            }
            else vm.Notify("自动还原点保留数量必须为 1 到 100。");
            number.Text = count.ToString();
        }
        custom.IsVisible = independent;
        limit.IsVisible = policy.SelectedIndex == 1;
        mode.SelectionChanged += (_, _) =>
        {
            if (mode.SelectedIndex < 0) return;
            Commit();
            independent = mode.SelectedIndex == 1;
            Save();
        };
        number.LostFocus += (_, _) => Commit();
        Enter(number, () => { Commit(); return Task.CompletedTask; });
        create.IsCheckedChanged += (_, _) => Save();
        policy.SelectionChanged += (_, _) => { if (policy.SelectedIndex >= 0) Save(); };
        var rows = Lines(0, CloneSetting("配置来源", "跟随“设置 → 备份与还原”中的全局默认，或为这个实例单独设置。", mode), custom);
        var section = Lines(8, Badge("还原点设置"), new GlassPanel { Child = rows, Padding = new Thickness(16, 2) });
        section.Margin = new Thickness(0, 0, 0, 22);
        return section;
    }

    private sealed class RestorePointPage(InstancePages host, Instance game)
    {
        private readonly CancellationToken page = host.Token;
        private readonly StackPanel column = host.body;
        private readonly Thickness restingMargin = host.body.Margin;
        private readonly CloneService service = new();
        private readonly HashSet<string> selected = new(StringComparer.Ordinal);
        private readonly TextBox search = Edit("搜索还原点 / 版本 / 时间");
        private readonly TextBlock empty = Text("暂无还原点。");
        private readonly TextBlock summary = SingleLine("", 12.5, true);
        private readonly StackPanel status = Lines(8);
        private readonly GlassPanel dock = new() { CornerRadius = new(14), Padding = new Thickness(6, 5),
            Margin = new Thickness(20, 0, 20, 18), VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Center, IsVisible = false, IsHitTestVisible = false };
        private Motion dockMotion = null!;
        private readonly GlassPanel list = new() { CornerRadius = new(10), MinHeight = 55, Margin = new Thickness(0, 0, 0, 14),
            Padding = new Thickness(16, 14), VerticalAlignment = VerticalAlignment.Top };
        private Button all = null!, healthy = null!, restore = null!, create = null!, selectAll = null!;
        private ViewportList<EnvironmentPoint> entries = null!;
        private EnvironmentPoint[] points = [], visible = [];
        private bool healthyOnly;

        internal void Show()
        {
            var body = host.body;
            var input = host.SearchBar(search, () => { Filter(); return Task.CompletedTask; });
            host.findVersion = () => { search.Focus(); search.SelectAll(); };
            InputChanges.Coalesce(search, page, Filter);
            var buttons = new WrapPanel();
            create = host.AsyncBtn("创建还原点", () => Run("创建还原点", (p, t) => service.Capture(game, t, p), false));
            selectAll = host.Btn("全选", () => SelectAll(selected.Count < visible.Length));
            foreach (var button in new[] { host.Btn("打开文件夹", OpenFolder, true), create, selectAll })
            {
                button.Margin = new Thickness(0, 0, 8, 8);
                button.FontSize = 13.5;
                button.Height = button.MinHeight = 34;
                button.Padding = new Thickness(16, 0);
                button.MinWidth = 0;
                buttons.Children.Add(button);
            }
            // GlassPageLayout.AttachSearch merges the search and command surface after loading the XAML.
            var toolbar = new GlassPanel { CornerRadius = new(12), Padding = new Thickness(10, 10, 10, 2),
                Margin = new Thickness(0, 0, 0, 18), Child = Lines(10, input, buttons) };
            all = FilterButton("全部", false);
            healthy = FilterButton("正常运行", true);
            empty.Margin = new Thickness(5, 0, 5, 8);
            empty.Opacity = .65;
            entries = new ViewportList<EnvironmentPoint>(PointRow);
            list.Child = Lines(0, new WrapPanel { Children = { all, healthy }, ItemSpacing = 6 }, empty, entries);
            list.IsVisible = false;
            body.Children.Insert(0, Lines(0, toolbar, host.HistorySettings(game), list));
            restore = host.AsyncBtn("恢复", () => selected.Count == 1 ? Restore(Selected().Single()) : Task.CompletedTask);
            var delete = host.AsyncBtn("删除", () => Delete(Selected()));
            delete.Bind(Button.ForegroundProperty, new DynamicResourceExtension("DangerInk"));
            var commands = new WrapPanel();
            summary.Margin = new Thickness(10, 0, 14, 0);
            summary.MaxWidth = 240;
            commands.Children.Add(summary);
            void AddCommand(Button command, string icon)
            {
                string label = command.Content?.ToString() ?? "";
                var caption = SingleLine(label, 13.5);
                var glyph = Glyph(icon);
                glyph.Margin = default;
                command.Content = Row(glyph, caption);
                ToolTip.SetTip(command, label);
                AutomationProperties.SetName(command, label);
                host.documentHost.SizeChanged += (_, e) => caption.IsVisible = e.NewSize.Width >= 530;
                command.Margin = new Thickness(4, 0);
                command.Height = command.MinHeight = 32;
                command.MinWidth = 0;
                commands.Children.Add(command);
            }
            AddCommand(restore, ReloadIcon);
            AddCommand(delete, Filled(LegacyBaseIcons.IconButtonDelete));
            AddCommand(host.Btn("取消选择", () => SelectAll(false)), Filled(LegacyBaseIcons.IconButtonCross));
            dock.Child = commands;
            var dockPose = new Pose(dock);
            dockPose.Apply(0, 12, .96);
            dockMotion = new Motion(dock, 0, .24, .86, progress =>
            {
                if (page.IsCancellationRequested) return;
                dockPose.Apply(progress, 12 * (1 - progress), .96 + .04 * progress);
                if (progress <= 0 && !dock.IsHitTestVisible)
                {
                    dock.IsVisible = false;
                    DockClearance();
                }
                else if (dock.IsVisible) dock.SampleBackdrop();
            });
            dock.SizeChanged += (_, _) => DockClearance();
            host.documentHost.Children.Add(dock);
            host.documentHost.Children.Add(status);
            status.HorizontalAlignment = HorizontalAlignment.Center;
            status.VerticalAlignment = VerticalAlignment.Center;
            host.escapeAction = () =>
            {
                if (selected.Count == 0) return false;
                SelectAll(false);
                return true;
            };
            host.documentHost.KeyDown += (_, e) =>
            {
                if (e.Key != Key.A || e.KeyModifiers != KeyModifiers.Control || search.IsKeyboardFocusWithin ||
                    e.Source is TextBox) return;
                SelectAll(true);
                e.Handled = true;
            };
            _ = host.Guard(Load);
        }

        private async Task Load()
        {
            status.Children.Clear();
            status.Children.Add(new GlassPanel { CornerRadius = new(14), Padding = new Thickness(18, 14),
                Child = host.Pages.Layout.LogBusy("正在读取还原点…") });
            status.IsVisible = true;
            create.IsEnabled = selectAll.IsEnabled = false;
            try
            {
                var pending = await Task.Run(() => service.Pending(game), page);
                if (page.IsCancellationRequested) return;
                if (pending)
                {
                    status.Children.Clear();
                    status.Children.Add(Card(Hint("有未完成的环境修改，请先恢复。"),
                        host.AsyncBtn("恢复未完成的修改", async () =>
                        {
                            if (await host.vm.Confirm("恢复环境", $"检查并恢复「{game.Id}」上次中断的文件事务？"))
                                await Run("恢复未完成的环境修改", (_, token) => service.Recover(game, token), true);
                        })));
                    return;
                }
                points = await Task.Run(() => service.Points(game), page);
                if (page.IsCancellationRequested) return;
                status.Children.Clear();
                status.IsVisible = false;
                list.IsVisible = true;
                create.IsEnabled = selectAll.IsEnabled = true;
                Filter();
            }
            catch (Exception e) when (!page.IsCancellationRequested)
            {
                status.Children.Clear();
                var retry = host.AsyncBtn("重试", Load);
                retry.HorizontalAlignment = HorizontalAlignment.Center;
                status.Children.Add(Card(Hint("读取还原点失败 · " + e.Message), retry));
            }
        }

        private Button FilterButton(string title, bool only)
        {
            var button = host.Btn(title, () => { healthyOnly = only; Filter(); });
            button.Classes.Clear();
            button.Classes.Add("segment");
            button.Margin = new Thickness(2, 0);
            button.Padding = new Thickness(12, 4);
            return button;
        }

        private void Filter()
        {
            if (page.IsCancellationRequested) return;
            string query = search.Text?.Trim() ?? "";
            var matched = points.Where(p => $"{p.Label} {p.Description} {p.Created:yyyy-MM-dd HH:mm}"
                .Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            all.Content = $"{LauncherText.Get("全部")} ({matched.Length})";
            healthy.Content = $"{LauncherText.Get("正常运行")} ({matched.Count(p => p.Healthy)})";
            all.Classes.Set("activeSegment", !healthyOnly);
            healthy.Classes.Set("activeSegment", healthyOnly);
            visible = matched.Where(p => !healthyOnly || p.Healthy).ToArray();
            selected.IntersectWith(visible.Select(p => p.Id));
            empty.IsVisible = visible.Length == 0;
            empty.Text = LauncherText.Get(points.Length == 0 ? "暂无还原点。" : "没有找到符合条件的还原点。");
            entries.ItemsSource = visible;
            UpdateSelection();
        }

        private EnvironmentPoint[] Selected() => visible.Where(p => selected.Contains(p.Id)).ToArray();

        private void SelectAll(bool enabled)
        {
            selected.Clear();
            if (enabled) selected.UnionWith(visible.Select(p => p.Id));
            entries.ItemsSource = visible.ToArray();
            UpdateSelection();
        }

        private void UpdateSelection()
        {
            restore.IsEnabled = selected.Count == 1;
            bool show = selected.Count > 0;
            if (show) summary.Text = $"已选择 {selected.Count} 个还原点";
            if (show == dock.IsHitTestVisible) return;
            dock.IsHitTestVisible = dock.IsEnabled = show;
            if (show)
            {
                dock.IsVisible = true;
                DockClearance();
            }
            dockMotion.To(show ? 1 : 0, !host.Data.Motion || host.Data.VisualMode == 2);
        }

        private void DockClearance()
        {
            if (page.IsCancellationRequested) return;
            // WPF reserves 95 DIP instead of 14 below its last list. This host also
            // appends the archive section, so reserve the difference after that
            // section and account for wrapped commands until the dock disappears.
            var extra = dock.IsVisible ? Math.Max(95 - 14, dock.Bounds.Height + dock.Margin.Bottom + 8) : 0;
            column.Margin = new Thickness(restingMargin.Left, restingMargin.Top,
                restingMargin.Right, restingMargin.Bottom + extra);
        }

        private Control PointRow(EnvironmentPoint point)
        {
            var check = new CheckBox { Width = 28, MinWidth = 0, Margin = new Thickness(0, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center, IsChecked = selected.Contains(point.Id) };
            AutomationProperties.SetName(check, "选择 " + point.Label);
            check.IsCheckedChanged += (_, _) =>
            {
                if (check.IsChecked == true) selected.Add(point.Id); else selected.Remove(point.Id);
                UpdateSelection();
            };
            var text = point.Created.ToString("yyyy-MM-dd HH:mm") + (point.Healthy ? " · 正常运行" : "") +
                (string.IsNullOrEmpty(point.Description) ? "" : " · " + point.Description);
            var select = host.Btn(point.Label, () => check.IsChecked = check.IsChecked != true);
            select.Classes.Clear();
            select.Classes.Add("row");
            select.Classes.Add("bandContent");
            select.Content = Lines(2, SingleLine(point.Label, 15, true), Hint(text));
            select.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            select.MinHeight = 52;
            select.Padding = new Thickness(0, 4);
            AutomationProperties.SetName(select, point.Label);
            var actions = Row(
                host.Symbol(ReloadIcon, "恢复此还原点", () => _ = host.Guard(() => Restore(point))),
                host.Symbol(Filled(LegacyBaseIcons.IconButtonInfo), "详情", () => _ = host.Guard(() => Details(point))),
                host.Symbol(Filled(LegacyBaseIcons.IconButtonOpen), "打开还原点文件夹", OpenFolder),
                host.Symbol(Filled(LegacyBaseIcons.IconButtonDelete), "删除此还原点", () => _ = host.Guard(() => Delete([point]))));
            actions.Spacing = 0;
            foreach (var item in actions.Children) { item.Width = 30; item.Height = 32; }
            var row = Pair(Leading(check, select, 0), actions);
            host.Pages.Resources.AddHoverBand(row);
            row.MinHeight = 52;
            var line = Divider();
            line.VerticalAlignment = VerticalAlignment.Bottom;
            line.Margin = new Thickness(32, 0, 8, 0);
            line.IsHitTestVisible = false;
            Grid.SetColumnSpan(line, 2);
            row.Children.Add(line);
            ToolTip.SetTip(row, point.Label + "\n" + text);
            return row;
        }

        private void OpenFolder()
        {
            var path = service.HistoryFolder(game);
            if (Directory.Exists(path)) host.vm.Services.Files.OpenFolder(path);
            else host.vm.Notify("此版本还没有环境还原点。");
        }

        private Task Details(EnvironmentPoint point) => ConfirmAsync((Window)TopLevel.GetTopLevel(host.deck)!,
            "还原点详情", $"{point.Label}\n{point.Created:yyyy-MM-dd HH:mm:ss}\n{point.Description}\n" +
            (point.Healthy ? "正常运行记录" : "尚未标记正常运行") + $"\n包含 {point.FileCount} 个环境文件", false);

        private async Task Restore(EnvironmentPoint point)
        {
            host.CheckCloneSelection(game, page);
            var shared = game.Isolated ? "" : "\n此操作也会更改共用游戏目录中的 Mod 和配置。";
            if (!await host.vm.Confirm("恢复游戏环境", $"将「{game.Id}」恢复到 {point.Created:yyyy-MM-dd HH:mm:ss}？\n" +
                "恢复前会自动保存当前环境。存档与截图不受影响。" + shared)) return;
            await Run("恢复游戏环境", (p, t) => service.Restore(game, point.Id, t, p), true);
        }

        private async Task Delete(EnvironmentPoint[] items)
        {
            if (items.Length == 0) return;
            host.CheckCloneSelection(game, page);
            var label = items.Length == 1 ? $"「{items[0].Label}」({items[0].Created:yyyy-MM-dd HH:mm:ss})" : $"已选的 {items.Length} 个还原点";
            if (!await host.vm.Confirm("删除还原点", $"永久删除「{game.Id}」的{label}？\n删除后无法恢复，不会更改当前游戏文件。")) return;
            await Run("删除还原点", (_, token) => service.DeletePoints(game, items, token), true);
        }

        private async Task Run(string title, Action<IProgress<Transfer>, CancellationToken> work, bool write)
        {
            host.CheckCloneSelection(game, page);
            await host.vm.Job(title, (progress, token) =>
            {
                work(progress, token);
                return Task.CompletedTask;
            }, () => host.RefreshClonePage(game, page), retryable: false,
                access: write ? new JobAccess(InstanceOperation.Restore, game.Folder, game.Data) : JobAccess.Snapshot(game));
        }
    }
}

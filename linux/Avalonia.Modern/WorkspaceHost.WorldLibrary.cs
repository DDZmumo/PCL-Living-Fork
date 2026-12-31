// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Automation;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Layout;
using Avalonia.Media;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using PCLLF.UI.Shared;
using static PCLLF.Desktop.Backend.LibraryFiles;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private void CheckSelection(Instance game, CancellationToken lifetime)
    {
        lifetime.ThrowIfCancellationRequested();
        if (!ReferenceEquals(game, vm.Selected) || !game.HasDataDirectory)
            throw new IOException("当前实例已变化，请刷新后重试。");
        RequireIdle();
    }

    private async Task RestoreSavedWorld(Instance game, string path)
    {
        var page = Token;
        CheckSelection(game, page);
        if (!await vm.Confirm("导入存档", $"将「{Path.GetFileName(path)}」还原到「{game.Id}」的新存档目录，保留现有存档。")) return;
        CheckSelection(game, page);
        var saves = DataFolder(game, "saves");
        await vm.Job("导入存档", (_, ct) => GameFiles.RestoreWorldAsync(path, saves, ct), () =>
        {
            if (ReferenceEquals(vm.Selected, game))
            {
                vm.UpdateRecent();
                if (!page.IsCancellationRequested)
                {
                    if (vm.Page == Route.Saves) vm.Redraw();
                    else Go(Route.Saves);
                }
            }
            return Task.CompletedTask;
        }, retryable: false, access: JobAccess.Update(game));
    }

    private Control ArchiveRow(Instance game, string path, bool instance)
    {
        var page = Token;
        var info = new FileInfo(path);
        var detail = info.Exists ? $"{info.LastWriteTime:yyyy-MM-dd HH:mm}  ·  {InstanceResourceDetailsRules.FormatSize(info.Length)}" : "文件已移除";
        var title = SingleLine(Path.GetFileNameWithoutExtension(path), 14);
        ToolTip.SetTip(title, path);
        var caption = Stack(title, Hint(detail));
        caption.Spacing = 2;
        var line = Pair(caption, AsyncBtn(instance ? "还原为副本" : "还原存档", async () =>
        {
            CheckSelection(game, page);
            if (!instance) { await RestoreSavedWorld(game, path); return; }
            var id = GameFiles.NewCopyName(game);
            if (!await vm.Confirm("还原实例", $"还原为「{id}」，保留原实例。")) return;
            CheckSelection(game, page);
            await vm.Job("还原 " + id, (_, ct) => GameFiles.RestoreCopy(game, path, id, ct),
                vm.AfterInstall(game.Root, id), retryable: false, access: JobAccess.Copy(game, id, restore: true));
        }));
        line.MinHeight = 44;
        line.Margin = new Thickness(8, 2);
        return ResourceBand(line);
    }

    private void BackupsPage(Instance game)
    {
        CloneHistory(game);
        var page = Token;
        var snapshots = GameFiles.Snapshots(game);
        var create = AsyncBtn("创建备份", () =>
        {
            CheckSelection(game, page);
            return vm.Job("备份实例 " + game.Id, (_, ct) => Backup(game.Folder, snapshots, ct),
                () => page.IsCancellationRequested ? Task.CompletedTask : RescanHere(), access: JobAccess.Snapshot(game));
        }, true);
        var additional = Stack(Pair(Leading(InstanceIcon(game, 42, page), Caption(game.Id,
                game.Isolated ? "独立实例 · 完整目录备份" : "共享游戏目录 · 存档需单独备份")), create),
            Hint(BackupLimits + " 备份可能含个人信息，分享整合包请前往导出页。"));
        additional.Margin = new Thickness(16, 4, 16, 16);
        void Archives(string heading, string folder, bool instance)
        {
            var list = new ViewportList<string>(p => ArchiveRow(game, p, instance), 8);
            var status = Hint("正在读取…");
            additional.Children.AddRange([Divider(), Pair(Badge(heading), Btn("打开目录", () => Open(folder))), status, list]);
            _ = Guard(async () =>
            {
                var rows = await Task.Run(() => WorldLibrary.ArchivesIn(folder, page), page);
                page.ThrowIfCancellationRequested();
                status.Text = rows.Length == 0 ? "暂无备份" : $"{rows.Length} 份 · 最近的备份在前";
                list.ItemsSource = rows;
            });
        }
        Archives("实例备份", snapshots, true);
        Archives("存档备份", BackupFolder(game), false);
        Archives("自动存档备份", AutomaticBackups.WorldFolder(game), false);
        body.Children.Add(FoldSection("实例与存档备份", -1, additional, false));
    }

    private Control WorldBackupSettings(Instance game, CancellationToken page)
    {
        var local = Data.For(game);
        var mode = Combo(["跟随全局设置", "实例独立配置"]);
        var auto = new CheckBox { Content = LauncherText.Get("启动游戏前自动备份世界"), Margin = new Thickness(0, 6, 0, 8) };
        var policy = Combo(["全部保留", "保留最近若干份"]);
        mode.MinWidth = policy.MinWidth = 220;
        var count = Edit("保留份数");
        count.MaxLength = 2;
        count.Width = 68;
        count.HorizontalAlignment = HorizontalAlignment.Left;
        ToolTip.SetTip(count, "保留 1 到 50 份自动备份。手动备份不计入上限。");
        static StackPanel Field(string label, Control editor)
        {
            var hint = Hint(label);
            hint.FontSize = 13;
            var line = Lines(5, hint, editor);
            line.Margin = new Thickness(0, 4, 0, 8);
            AutomationProperties.SetName(editor, LauncherText.Get(label));
            return line;
        }
        var number = Field("保留份数", count);
        var overrides = Lines(0, auto, Field("保留策略", policy), number);
        var panel = Lines(0, Field("配置来源", mode), overrides);
        panel.Margin = new Thickness(16, 0, 16, 10);
        bool binding = false, countDirty = false;
        void Load()
        {
            binding = true;
            mode.SelectedIndex = local.BackupWorlds.HasValue || local.KeepAllWorlds.HasValue ? 1 : 0;
            auto.IsChecked = local.BackupWorlds ?? Data.BackupWorlds;
            policy.SelectedIndex = Data.BackupPolicy(local).WorldLimit == 0 ? 0 : 1;
            int raw = local.KeepAllWorlds.HasValue ? local.WorldBackupRetention : Data.WorldBackupRetention;
            count.Text = (raw is >= 1 and <= 50 ? raw : 5).ToString();
            countDirty = false;
            Reveal(overrides, mode.SelectedIndex == 1, true);
            Reveal(number, policy.SelectedIndex == 1, true);
            binding = false;
        }
        Load();
        void Save()
        {
            if (binding || page.IsCancellationRequested || mode.SelectedIndex < 0 || policy.SelectedIndex < 0) return;
            bool own = mode.SelectedIndex == 1;
            if (!int.TryParse(count.Text, out int keep) || keep is < 1 or > 50)
            {
                vm.Notify("每个世界保留的备份份数必须为 1 到 50。");
                Load();
                return;
            }
            var previous = (local.BackupWorlds, local.KeepAllWorlds, local.WorldBackupRetention);
            local.BackupWorlds = own ? auto.IsChecked == true : null;
            local.KeepAllWorlds = own ? policy.SelectedIndex == 0 : null;
            if (own) local.WorldBackupRetention = keep;
            if (!vm.TrySave())
            {
                (local.BackupWorlds, local.KeepAllWorlds, local.WorldBackupRetention) = previous;
                Load();
                return;
            }
            countDirty = false;
            if (!own)
            {
                Load();
                return;
            }
            Reveal(number, policy.SelectedIndex == 1);
            Reveal(overrides, own);
        }
        mode.SelectionChanged += (_, _) => Save();
        auto.IsCheckedChanged += (_, _) => Save();
        policy.SelectionChanged += (_, _) => Save();
        count.TextChanged += (_, _) => { if (!binding && count.IsKeyboardFocusWithin) countDirty = true; };
        count.LostFocus += (_, _) => { if (countDirty) Save(); };
        Enter(count, () => { if (countDirty) Save(); return Task.CompletedTask; });
        var section = FoldSection("存档自动备份", -1, panel, false, 58);
        section.Margin = new Thickness(0, 15, 0, 5);
        return section;
    }

    private void SavedWorldsPage(Instance game)
    {
        var page = Token;
        string saves = DataFolder(game, "saves"), backups = BackupFolder(game);
        var filter = Edit("搜索存档名称 / 文件信息");
        var scroll = viewer;
        var chosen = new HashSet<string>(StringComparer.Ordinal);
        var expandedWorlds = new HashSet<string>(StringComparer.Ordinal);
        SavedWorld[] all = [], visible = [];
        int sort = 0;
        var tools = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
        var open = ResourceCommand(tools, Btn("打开文件夹", () => Open(saves)), Filled(LegacyBaseIcons.IconButtonOpen), true);
        ToolTip.SetTip(open, "打开文件夹\n" + saves);
        if (vm.Page == Route.Saves) tools.Children.Add(AsyncBtn("从文件安装", async () =>
        {
            if (await Pick("导入存档", "*.zip") is { } file) await RestoreSavedWorld(game, file);
        }));
        var count = SingleLine("正在读取存档…", 13);
        StackPanel selection = null!;
        var list = new ViewportList<SavedWorld>(WorldRow) { Margin = new Thickness(4, 0) };
        var empty = Hint("");
        empty.HorizontalAlignment = HorizontalAlignment.Center;
        empty.Margin = new Thickness(8, 22);
        empty.IsVisible = false;
        var selectAll = Btn("全选", () => Select(chosen.Count != visible.Length));
        var backup = AsyncBtn("立即备份", () => BackupWorlds(all));
        selectAll.IsEnabled = backup.IsEnabled = false;
        tools.Children.AddRange([selectAll, backup]);
        foreach (var button in tools.Children.OfType<Button>())
        {
            button.FontSize = 13.5;
            button.Height = 34;
            button.MinWidth = 0;
            button.Padding = new Thickness(12, 0);
        }
        selection = Row(AsyncBtn("备份所选", () => BackupWorlds(visible.Where(w => chosen.Contains(w.Folder)).ToArray())),
            Btn("取消选择", () => Select(false)));
        selection.IsVisible = false;
        var search = SearchBar(filter, () => { Fill(); return Task.CompletedTask; });
        body.Spacing = 12;
        if (vm.Page == Route.Saves) body.Children.Add(WorldBackupSettings(game, page));
        body.Children.Add(new GlassPanel { Child = Lines(10, search, tools, selection), Padding = new Thickness(12), CornerRadius = new(14) });
        string[] labels = ["最后游玩 · 倒序", "最后游玩 · 正序", "文件名 · A→Z", "文件名 · Z→A"];
        string[] options = ["最后游玩 · 最近在前", "最后游玩 · 最早在前", "文件名 · A → Z", "文件名 · Z → A"];
        var menu = new ContextMenu { Classes = { "folderMenu" }, Placement = PlacementMode.Bottom };
        Button order = null!;
        order = Btn("", () => menu.Open(order));
        order.MinWidth = 88;
        order.ContextMenu = menu;
        var allGlyph = Glyph(Filled(LegacyBaseIcons.IconButtonList));
        allGlyph.Width = allGlyph.Height = 14;
        allGlyph.Margin = default;
        var pill = Surface(Row(allGlyph, count), "Picked", 14, false);
        pill.HorizontalAlignment = HorizontalAlignment.Left;
        pill.VerticalAlignment = VerticalAlignment.Center;
        pill.Padding = new Thickness(10, 5);
        var header = Pair(pill, order);
        header.Margin = new Thickness(0, 0, 0, 3);
        string Arrow(int index) => index is 0 or 3
            ? "M4,4 V20 M1,17 L4,20 7,17 M10,5 H23 M10,12 H20 M10,19 H17"
            : "M4,20 V4 M1,7 L4,4 7,7 M10,5 H17 M10,12 H20 M10,19 H23";
        void Fit()
        {
            bool compact = header.Bounds.Width is > 0 and < 570;
            var title = SingleLine(labels[sort], 13.5);
            title.IsVisible = !compact;
            order.Content = Row(Glyph(Arrow(sort)), title);
            order.Padding = new Thickness(compact ? 8 : 16, 0);
            ToolTip.SetTip(order, labels[sort]);
            AutomationProperties.SetName(order, labels[sort]);
        }
        menu.ItemsSource = options.Select((text, index) => Menu(text, Arrow(index), () =>
        {
            sort = index;
            Fit();
            Fill();
            return Task.CompletedTask;
        })).ToArray();
        header.SizeChanged += (_, e) => { if (e.PreviousSize.Width == 0 || (e.NewSize.Width < 570) != (e.PreviousSize.Width < 570)) Fit(); };
        Fit();
        var content = new GlassPanel { Child = Lines(0, header, list, EmptyResource(empty)), Padding = new Thickness(12.5), CornerRadius = new(14) };
        body.Children.Add(content);
        findVersion = () => { filter.Focus(); filter.SelectAll(); };
        escapeAction = () => { if (chosen.Count == 0) return false; Select(false); return true; };
        documentHost.KeyDown += (_, e) =>
        {
            if (e.Key != Key.A || e.KeyModifiers != KeyModifiers.Control || filter.IsKeyboardFocusWithin || e.Source is TextBox) return;
            Select(true);
            e.Handled = true;
        };
        void Selection()
        {
            selection.IsVisible = chosen.Count > 0;
            count.Text = chosen.Count == 0 ? $"全部 ({visible.Length})" : $"已选择 {chosen.Count} 个存档";
        }
        void Select(bool enabled)
        {
            chosen.Clear();
            if (enabled) chosen.UnionWith(visible.Select(w => w.Folder));
            list.ItemsSource = visible.ToArray();
            Selection();
        }
        void Fill()
        {
            if (page.IsCancellationRequested) return;
            var term = filter.Text?.Trim() ?? "";
            var matches = all.Where(w => $"{w.Name} {Path.GetFileName(w.Folder)} {w.Version} {w.PlayedUtc.ToLocalTime():yyyy-MM-dd HH:mm}"
                .Contains(term, StringComparison.OrdinalIgnoreCase));
            visible = (sort < 2
                ? LocalResourceSort.ByTime(matches, sort == 0, w => w.PlayedUtc == default ? null : w.PlayedUtc, w => w.Name, w => w.Folder)
                : LocalResourceSort.ByName(matches, sort == 2, w => w.Name, w => w.Folder)).ToArray();
            chosen.IntersectWith(visible.Select(w => w.Folder));
            Selection();
            empty.Text = all.Length == 0 ? "暂无存档，可以从本地文件安装 ZIP 存档。" : "没有找到匹配的存档。";
            empty.IsVisible = visible.Length == 0;
            selectAll.IsEnabled = visible.Length > 0;
            backup.IsEnabled = all.Length > 0;
            scroll.Offset = default;
            list.ItemsSource = visible;
        }
        async Task BackupWorlds(SavedWorld[] targets)
        {
            CheckSelection(game, page);
            if (targets.Length == 0 || !await vm.Confirm("立即备份", $"为「{game.Id}」的 {targets.Length} 个存档分别创建备份？已有备份将保留。")) return;
            CheckSelection(game, page);
            await vm.Job("备份存档", async (progress, token) =>
            {
                int done = 0;
                foreach (var world in targets)
                {
                    token.ThrowIfCancellationRequested();
                    var source = Child(DataFolder(game, "saves"), Leaf(Path.GetFileName(world.Folder)));
                    if (source != world.Folder || !File.Exists(Child(source, "level.dat"))) throw new IOException("存档已变化，请刷新后重试。");
                    progress.Report(new(done, targets.Length, world.Name));
                    await Backup(source, backups, token);
                    progress.Report(new(++done, targets.Length, world.Name));
                }
            }, () => page.IsCancellationRequested ? Task.CompletedTask : RescanHere(), retryable: false, access: JobAccess.Snapshot(game));
        }
        InputChanges.Coalesce(filter, page, Fill);
        _ = Guard(async () =>
        {
            var data = await Task.Run(() => WorldLibrary.Scan(saves, backups, page), page);
            page.ThrowIfCancellationRequested();
            all = data.Worlds;
            Fill();
            ResourceEnter(content);
        });

        Control WorldRow(SavedWorld row)
        {
            var file = row.Folder;
            var folder = Path.GetFileName(file);
            var icon = new Image { Source = Asset("Grass"), Width = 32, Height = 32, Stretch = Stretch.UniformToFill };
            icon.Clip = new RectangleGeometry(new Rect(0, 0, 32, 32), 7, 7);
            ViewportImage.Load(icon, page, ct => Task.Run<byte[]?>(() =>
            {
                var path = Child(file, "icon.png");
                if (!File.Exists(path)) return null;
                using var input = LauncherWorkspace.OpenRegularFile(path);
                if (input.Length is <= 0 or > 2097152) return null;
                var bytes = new byte[input.Length];
                input.ReadExactly(bytes);
                ct.ThrowIfCancellationRequested();
                return DecodeThumbnail(bytes);
            }, ct));
            string when = row.PlayedUtc == default ? "" : $"最后游玩 {row.PlayedUtc.ToLocalTime():yyyy-MM-dd HH:mm}";
            var title = SingleLine(row.Name, 14, true);
            title.MinHeight = 21;
            ToolTip.SetTip(title, file);
            var subtitle = SingleLine(string.Join("  ·  ", new[] { row.Version, when }.Where(t => !string.IsNullOrWhiteSpace(t))), 12);
            subtitle.Classes.Add("muted");
            var bio = Stack(title, subtitle);
            bio.Spacing = 0;
            var actions = Row();
            actions.Spacing = 0;
            var fixedTools = Row();
            fixedTools.Spacing = 2;
            var children = Stack();
            children.Spacing = 2;
            children.Margin = new Thickness(26, 3, 0, 6);
            children.IsVisible = false;
            if (row.Archives.Length != 0)
            {
                bool expanded = expandedWorlds.Contains(file);
                var arrow = Glyph("M6,9 L12,15 L18,9");
                arrow.Width = arrow.Height = 10;
                arrow.Margin = default;
                var rotation = new RotateTransform();
                arrow.RenderTransform = rotation;
                var turn = new Motion(arrow, 0, .22, 1, t => rotation.Angle = 180 * t);
                var expand = new Button { Height = 30, Padding = new Thickness(10, 0),
                    Content = Row(arrow, Text($"备份 {row.Archives.Length}", 12)) };
                Avalonia.Automation.AutomationProperties.SetName(expand, $"备份 {row.Archives.Length}");
                void ChangeBackups(bool snap)
                {
                    if (children.Children.Count == 0)
                        foreach (var zip in row.Archives)
                            children.Children.Add(Leading(Glyph("M5,4 V12 Q5,16 9,16 H20 M15,11 L20,16 15,21"), ArchiveRow(game, zip, false)));
                    Reveal(children, expanded, snap);
                    turn.To(expanded ? 1 : 0, snap || !ResourceMotion);
                }
                expand.Click += (_, _) =>
                {
                    expanded = !expanded;
                    if (expanded) expandedWorlds.Add(file); else expandedWorlds.Remove(file);
                    ChangeBackups(false);
                };
                if (expanded) ChangeBackups(true);
                fixedTools.Children.Add(expand);
            }
            var details = Stack();
            bool detailsOpen = false;
            details.Margin = new Thickness(52, 2, 8, 10);
            details.IsVisible = false;
            void ActionIcon(string glyph, string label, Func<Task> click)
            {
                var button = Symbol(glyph, label, () => _ = Guard(click));
                button.Width = button.Height = 30;
                actions.Children.Add(button);
            }
            var preview = Symbol(Icon(Route.Worlds), "预览地图", () => _ = Guard(() => ShowWorldAsync(file)));
            preview.Width = preview.Height = 30;
            fixedTools.Children.Add(preview);
            ActionIcon("M12,16 V4 M7,9 L12,4 L17,9 M4,15 V20 H20 V15", "立即备份", () =>
            {
                CheckSelection(game, page);
                return vm.Job("备份 " + row.Name, (_, ct) => Backup(file, backups, ct),
                    () => page.IsCancellationRequested ? Task.CompletedTask : RescanHere(), access: JobAccess.Snapshot(game));
            });
            ActionIcon(Icon(Route.About), "存档详情", async () =>
            {
                if (detailsOpen) { detailsOpen = false; Reveal(details, false); return; }
                var info = await Task.Run(() => (Text:WorldMetadataFiles.Describe(file, WorldLibrary.CheckMetadata, (_, _) => { }),
                    Data:WorldMetadataFiles.Read(file, true, WorldLibrary.CheckMetadata)), page);
                page.ThrowIfCancellationRequested();
                var buttons = Row(Btn("打开文件夹", () => DesktopPaths.OpenFolder(file)));
                if (info.Data?.Seed is long seed) buttons.Children.Add(AsyncBtn("复制种子", () => Copy(seed.ToString())));
                details.Children.Clear();
                details.Children.AddRange([Divider(), Text(info.Text), buttons]);
                detailsOpen = true;
                Reveal(details, true);
            });
            if (!game.Version.StartsWith("1.19", StringComparison.Ordinal) && vm.Account != null)
                ActionIcon("M6,3 L21,12 L6,21 Z", "进入存档", () => { CheckSelection(game, page); return vm.StartAsync(folder); });
            var check = new CheckBox { Width = 26, MinWidth = 0, IsChecked = chosen.Contains(file) };
            AutomationProperties.SetName(check, "选择 " + row.Name);
            check.IsCheckedChanged += (_, _) =>
            {
                if (check.IsChecked == true) chosen.Add(file); else chosen.Remove(file);
                Selection();
            };
            var main = Leading(check, Leading(icon, bio), 4);
            main.Margin = new Thickness(8, 2);
            main.MinHeight = 40;
            var header = Pair(ResourceBand(main, check, actions, bio), fixedTools);
            header.ColumnSpacing = 2;
            var line = Divider();
            line.Margin = new Thickness(82, 0, 8, 0);
            var group = Stack(header, details, children, line);
            group.Spacing = 0;
            return group;
        }
    }
}

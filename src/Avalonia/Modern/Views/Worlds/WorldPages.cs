// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Automation;
using Avalonia.Layout;
using Avalonia.Media;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using PCLLF.UI.Shared;
using static PCLLF.Desktop.Backend.LibraryFiles;
using static PCLLF.Modern.WorkspaceControls;
using static PCLLF.Modern.ResourcePages;

namespace PCLLF.Modern;

internal sealed partial class WorldPages : WorkspacePage
{
    internal WorldPages(WorkspacePages pages) : base(pages) { }

    internal void CheckSelection(Instance game, CancellationToken lifetime)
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
        var note = SingleLine(detail, 12);
        note.Classes.Add("muted");
        var caption = Stack(title, note);
        caption.Spacing = 2;
        var action = instance ? "还原为副本" : "还原存档";
        var restore = AsyncBtn(action, async () =>
        {
            CheckSelection(game, page);
            if (!instance) { await RestoreSavedWorld(game, path); return; }
            var id = GameFiles.NewCopyName(game);
            if (!await vm.Confirm("还原实例", $"还原为「{id}」，保留原实例。")) return;
            CheckSelection(game, page);
            await vm.Job("还原 " + id, (_, ct) => GameFiles.RestoreCopy(game, path, id, ct),
                vm.AfterInstall(game.Root, id), retryable: false, access: JobAccess.Copy(game, id, restore: true));
        });
        var label = restore.Content;
        var glyph = Glyph(Icon(Route.Backups));
        glyph.Margin = default;
        AutomationProperties.SetName(restore, LauncherText.Get(action));
        ToolTip.SetTip(restore, LauncherText.Get(action));
        var line = Pair(caption, restore);
        line.SizeChanged += (_, e) =>
        {
            bool compact = e.NewSize.Width < 336;
            restore.Content = compact ? glyph : label;
            restore.Padding = new Thickness(compact ? 8 : 14, 0);
        };
        line.MinHeight = 44;
        line.Margin = new Thickness(8, 2);
        return Pages.Resources.ResourceBand(line);
    }

    internal void BackupsPage(Instance game)
    {
        Pages.Instances.CloneHistory(game);
        var page = Token;
        var snapshots = GameFiles.Snapshots(game);
        var create = AsyncBtn("创建备份", () =>
        {
            CheckSelection(game, page);
            return vm.Job("备份实例 " + game.Id, (_, ct) => Backup(game.Folder, snapshots, ct),
                () => page.IsCancellationRequested ? Task.CompletedTask : Pages.Instances.RescanHere(), access: JobAccess.Snapshot(game));
        }, true);
        var additional = Stack(Pair(Leading(Pages.Instances.InstanceIcon(game, 42, page), Caption(game.Id,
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
        mode.Width = policy.Width = 220;
        mode.HorizontalAlignment = policy.HorizontalAlignment = HorizontalAlignment.Right;
        var count = Edit("保留份数");
        count.MaxLength = 2;
        count.Width = 68;
        count.HorizontalAlignment = HorizontalAlignment.Center;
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

    internal void SavedWorldsPage(Instance game)
    {
        var page = Token;
        string saves = DataFolder(game, "saves"), backups = BackupFolder(game);
        var filter = Edit("搜索存档名称 / 文件信息");
        var scroll = viewer;
        var chosen = new HashSet<string>(StringComparer.Ordinal);
        var expandedWorlds = new HashSet<string>(StringComparer.Ordinal);
        var realized = new HashSet<Action>();
        SavedWorld? anchor = null;
        SavedWorld[] all = [], visible = [];
        int sort = 0;
        var tools = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
        var open = ResourceCommand(tools, Btn("打开文件夹", () => Open(saves)), Filled(LegacyBaseIcons.IconButtonOpen), true);
        ToolTip.SetTip(open, "打开文件夹\n" + saves);
        if (vm.Page == Route.Saves) ResourceCommand(tools, AsyncBtn("从文件安装", async () =>
        {
            if (await Pick("导入存档", "*.zip") is { } file) await RestoreSavedWorld(game, file);
        }), Filled(WorkbenchIcons.Install));
        var dock = new ResourceDock(this, "存档");
        var filters = new WrapPanel();
        var count = Pages.Resources.ResourceFilter(filters, Filled(LegacyBaseIcons.IconButtonList), () => filter.Clear());
        var list = new ViewportList<SavedWorld>(WorldRow);
        var empty = Hint("");
        empty.HorizontalAlignment = HorizontalAlignment.Center;
        empty.Margin = new Thickness(8, 22);
        empty.IsVisible = false;
        var selectAll = ResourceCommand(tools, Btn("全选", () => Select(chosen.Count != visible.Length)),
            Filled(LegacyBaseIcons.IconButtonCheck));
        var backup = ResourceCommand(tools, AsyncBtn("立即备份", () => BackupWorlds(all)), Filled(LegacyBaseIcons.IconButtonSave));
        selectAll.IsEnabled = backup.IsEnabled = false;
        tools.Classes.Add("resourceCommands");
        tools.SizeChanged += (_, _) => SizeResourceCommands(tools);
        var search = SearchBar(filter, () => { Fill(); return Task.CompletedTask; });
        search.Classes.Add("resourceSearch");
        body.Spacing = 12;
        if (vm.Page == Route.Saves) body.Children.Add(WorldBackupSettings(game, page));
        body.Children.Add(new GlassPanel { Child = Lines(10, search, tools), Padding = new Thickness(12.5), CornerRadius = new(14) });
        SetResourceFilter(count, LauncherText.Get("正在读取存档…"), true, true);
        var header = Pages.Resources.ResourceSort(filters, mode => { sort = mode; Fill(); }, worlds: true);
        var content = new GlassPanel { Child = Lines(3, header, list, Pages.Resources.EmptyResource(empty)), Padding = new Thickness(12.5), CornerRadius = new(14) };
        body.Children.Add(content);
        dock.Command("备份所选", Filled(LegacyBaseIcons.IconButtonSave),
            () => BackupWorlds(visible.Where(w => chosen.Contains(w.Folder)).ToArray()));
        dock.Cancel(() => Select(false));
        findVersion = () => { filter.Focus(); filter.SelectAll(); };
        documentHost.KeyDown += (_, e) =>
        {
            if (page.IsCancellationRequested || InWorldPreview || e.Key != Key.A || e.KeyModifiers is not (KeyModifiers.Control or KeyModifiers.Meta)
                || filter.IsKeyboardFocusWithin || e.Source is TextBox) return;
            Select(true);
            e.Handled = true;
        };
        void Selection()
        {
            if (page.IsCancellationRequested) return;
            foreach (var refresh in realized.ToArray()) refresh();
            cancelSelection = chosen.Count > 0 ? () => Select(false) : null;
            dock.Show(chosen.Count);
        }
        void Select(bool enabled)
        {
            chosen.Clear();
            anchor = null;
            if (enabled) chosen.UnionWith(visible.Select(w => w.Folder));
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
            SetResourceFilter(count, LauncherText.Get(term == "" ? "全部" : "搜索结果") + $" ({visible.Length})", true, true);
            Selection();
            empty.Text = all.Length == 0 ? "暂无存档，可以从本地文件安装 ZIP 存档。" : "没有找到匹配的存档。";
            empty.IsVisible = visible.Length == 0;
            list.IsVisible = !empty.IsVisible;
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
            }, () => page.IsCancellationRequested ? Task.CompletedTask : Pages.Instances.RescanHere(), retryable: false, access: JobAccess.Snapshot(game));
        }
        InputChanges.Coalesce(filter, page, Fill);
        _ = Guard(async () =>
        {
            var data = await Task.Run(() => WorldLibrary.Scan(saves, backups, page), page);
            page.ThrowIfCancellationRequested();
            all = data.Worlds;
            Fill();
            Pages.Resources.EnterResourceRows(list);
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
            title.LineHeight = 19;
            var subtitle = SingleLine(string.Join("  ·  ", new[] { row.Version, when }.Where(t => !string.IsNullOrWhiteSpace(t))), 12);
            subtitle.LineHeight = 16;
            subtitle.Classes.Add("muted");
            var bio = Stack(title, subtitle);
            bio.Spacing = 0;
            var actions = Row();
            actions.Spacing = 0;
            var children = Stack();
            children.Spacing = 5;
            children.Margin = new Thickness(12, 0, 8, 4);
            children.IsVisible = false;
            var expand = WorldBackupToggle(game, row, children, expandedWorlds, out var backupCount);
            var details = Stack();
            bool detailsOpen = false;
            details.Margin = new Thickness(52, 2, 8, 10);
            details.IsVisible = false;
            void ActionIcon(string glyph, string label, Func<Task> click)
            {
                var action = Symbol(glyph, label, () => _ = Guard(click));
                action.Width = 29;
                action.Height = 30;
                actions.Children.Add(action);
            }
            ActionIcon(Filled(LegacyBaseIcons.IconButtonSave), "备份此存档", () =>
            {
                CheckSelection(game, page);
                return vm.Job("备份 " + row.Name, (_, ct) => Backup(file, backups, ct),
                    () => page.IsCancellationRequested ? Task.CompletedTask : Pages.Instances.RescanHere(), access: JobAccess.Snapshot(game));
            });
            if (!game.Version.StartsWith("1.19", StringComparison.Ordinal) && vm.Account != null)
                ActionIcon("M6,3 L21,12 L6,21 Z", "进入存档", () => { CheckSelection(game, page); return vm.StartAsync(folder); });
            ActionIcon(Icon(Route.Worlds), "预览地图", () => ShowWorldAsync(file));
            ActionIcon(Filled(LegacyBaseIcons.IconButtonInfo), "存档详情", async () =>
            {
                if (detailsOpen) { detailsOpen = false; Reveal(details, false); return; }
                var info = await Task.Run(() => (Text:WorldMetadataFiles.Describe(file, WorldLibrary.CheckMetadata, (_, _) => { }),
                    Data:WorldMetadataFiles.Read(file, true, WorldLibrary.CheckMetadata)), page);
                page.ThrowIfCancellationRequested();
                var buttons = new WrapPanel { ItemSpacing = 6, LineSpacing = 6 };
                buttons.Children.Add(Btn("打开文件夹", () => vm.Services.Files.OpenFolder(file)));
                if (info.Data?.Seed is long seed) buttons.Children.Add(AsyncBtn("复制种子", () => Copy(seed.ToString())));
                details.Children.Clear();
                details.Children.AddRange([Divider(), Text(info.Text), buttons]);
                detailsOpen = true;
                Reveal(details, true);
            });
            var check = ResourceCheck(row.Name);
            check.IsChecked = chosen.Contains(file);
            var button = ResourceBody(row.Name, icon, bio);
            ToolTip.SetTip(button, row.Name + "\n" + file);
            var band = Pages.Resources.ResourceBand(Leading(check, button, 0), actions, bio);
            var line = Pair(band, expand);
            line.ColumnSpacing = 4;
            var divider = ResourceDivider();
            Grid.SetColumnSpan(divider, 2);
            line.Children.Add(divider);
            line.SizeChanged += (_, e) =>
            {
                bool tight = e.NewSize.Width < 360;
                backupCount.Text = tight ? row.Archives.Length.ToString() : $"{LauncherText.Get("备份")} {row.Archives.Length}";
                foreach (var action in actions.Children) action.Width = tight ? 25 : 29;
            };
            var modifiers = KeyModifiers.None;
            bool syncing = false;
            band.AddHandler(InputElement.PointerPressedEvent, (_, e) => modifiers = e.KeyModifiers, RoutingStrategies.Tunnel);
            band.AddHandler(InputElement.KeyDownEvent, (_, e) =>
            {
                if (e.Key is Key.Enter or Key.Space) modifiers = e.KeyModifiers;
            }, RoutingStrategies.Tunnel);
            button.Click += (_, _) =>
            {
                if (modifiers == KeyModifiers.None && chosen.Count == 0) _ = Guard(() => ShowWorldAsync(file));
                else check.IsChecked = check.IsChecked != true;
            };
            check.IsCheckedChanged += (_, _) =>
            {
                if (syncing || page.IsCancellationRequested) return;
                int end = Array.IndexOf(visible, row);
                if (end < 0) return;
                int start = modifiers.HasFlag(KeyModifiers.Shift) && anchor != null ? Array.IndexOf(visible, anchor) : -1;
                if (start < 0) { start = end; anchor = row; }
                for (int i = Math.Min(start, end); i <= Math.Max(start, end); i++)
                {
                    if (check.IsChecked == true) chosen.Add(visible[i].Folder);
                    else chosen.Remove(visible[i].Folder);
                }
                Selection();
            };
            void Refresh()
            {
                syncing = true;
                check.IsChecked = chosen.Contains(file);
                syncing = false;
            }
            band.AttachedToVisualTree += (_, _) => { realized.Add(Refresh); Refresh(); };
            band.DetachedFromVisualTree += (_, _) => realized.Remove(Refresh);
            return Lines(0, line, details, children);
        }
    }

    private Button WorldBackupToggle(Instance game, SavedWorld world, StackPanel children,
        HashSet<string> expandedWorlds, out TextBlock count)
    {
        bool expanded = expandedWorlds.Contains(world.Folder);
        var arrow = Glyph("M1,1 L5,5 9,1");
        arrow.Width = 10;
        arrow.Height = 6;
        arrow.Margin = default;
        var rotation = new RotateTransform();
        arrow.RenderTransform = rotation;
        var turn = new Motion(arrow, 0, .22, 1, t => rotation.Angle = 180 * t);
        var history = Glyph("M2,8 A6,6 0 1 1 4,12 M2,3 V8 H7 M8,4 V8 L11,10");
        history.Width = history.Height = 13;
        history.Margin = default;
        count = SingleLine($"{LauncherText.Get("备份")} {world.Archives.Length}", 12);
        var chip = Surface(Row(history, count, arrow), "Picked", 6, false);
        chip.Padding = new Thickness(8, 2);
        chip.MinHeight = 22;
        var toggle = new Button { Height = 30, Background = Brushes.Transparent, Padding = default,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), Content = chip };

        void Change(bool snap)
        {
            if (expanded && children.Children.Count == 0)
            {
                if (world.Archives.Length == 0)
                {
                    var note = Hint("暂无备份，可先备份此存档。");
                    note.Margin = new Thickness(24, 4, 0, 6);
                    children.Children.Add(note);
                }
                foreach (var zip in world.Archives)
                {
                    var branch = Glyph("M1,0 V6 Q1,10 5,10 H12 M8,6 L12,10 8,14");
                    branch.Width = 14;
                    branch.Height = 16;
                    branch.Margin = new Thickness(5, 0);
                    var card = Surface(ArchiveRow(game, zip, false), "Field", 11);
                    children.Children.Add(Leading(branch, card, 0));
                }
            }
            var hint = LauncherText.Format(expanded ? "收起备份（{0}）" : "展开备份（{0}）", world.Archives.Length);
            ToolTip.SetTip(toggle, hint);
            AutomationProperties.SetName(toggle, hint);
            Reveal(children, expanded, snap);
            turn.To(expanded ? 1 : 0, snap || !ResourceMotion);
        }
        toggle.Click += (_, _) =>
        {
            expanded = !expanded;
            if (expanded) expandedWorlds.Add(world.Folder); else expandedWorlds.Remove(world.Folder);
            Change(false);
        };
        Change(true);
        return toggle;
    }
}

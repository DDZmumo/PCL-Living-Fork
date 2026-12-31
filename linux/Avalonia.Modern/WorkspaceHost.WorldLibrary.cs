// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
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
        return Pair(Stack(title, Hint(detail)), AsyncBtn(instance ? "还原为副本" : "还原存档", async () =>
        {
            CheckSelection(game, page);
            if (!instance) { await RestoreSavedWorld(game, path); return; }
            var id = GameFiles.NewCopyName(game);
            if (!await vm.Confirm("还原实例", $"还原为「{id}」，保留原实例。")) return;
            CheckSelection(game, page);
            await vm.Job("还原 " + id, (_, ct) => GameFiles.RestoreCopy(game, path, id, ct),
                vm.AfterInstall(game.Root, id), retryable: false, access: JobAccess.Copy(game, id, restore: true));
        }));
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

    private void SavedWorldsPage(Instance game)
    {
        var page = Token;
        string saves = DataFolder(game, "saves"), backups = BackupFolder(game);
        var filter = Edit("搜索存档名称或文件夹");
        var preferences = Data.For(game);
        var backupPolicy = Combo(["跟随全局设置", "开启", "不启用"]);
        backupPolicy.SelectedIndex = preferences.BackupWorlds switch { true => 1, false => 2, _ => 0 };
        backupPolicy.SelectionChanged += (_, _) =>
        {
            if (page.IsCancellationRequested || backupPolicy.SelectedIndex < 0) return;
            var before = preferences.BackupWorlds;
            preferences.BackupWorlds = backupPolicy.SelectedIndex switch { 1 => true, 2 => false, _ => null };
            if (!vm.TrySave()) preferences.BackupWorlds = before;
        };
        var sort = Combo(new[] { "最后游玩 · 倒序", "最后游玩 · 正序", "名称" }, "最后游玩 · 倒序");
        var tools = new WrapPanel();
        tools.Children.Add(Btn("打开文件夹", () => Open(saves)));
        if (vm.Page == Route.Saves) tools.Children.Add(AsyncBtn("从文件安装", async () =>
        {
            if (await Pick("导入存档", "*.zip") is { } file) await RestoreSavedWorld(game, file);
        }));
        tools.Children.Add(Nav("还原点", Route.Backups));
        foreach (Control child in tools.Children) child.Margin = new Thickness(0, 0, 8, 4);
        var count = Hint("正在读取存档…");
        var list = new ViewportList<SavedWorld>(WorldRow, 8);
        var empty = Hint("这个实例暂时没有存档。");
        empty.IsVisible = false;
        if (vm.Page == Route.Saves)
            Add(SectionBox("存档备份", Setting("自动备份存档", "启动前备份本实例的存档，可在还原点中查看。", backupPolicy)));
        Add(Card(tools, Pair(filter, sort), count));
        body.Children.AddRange([list, empty]);
        var scroll = viewer;
        _ = Guard(async () =>
        {
            var data = await Task.Run(() => WorldLibrary.Scan(saves, backups, page), page);
            page.ThrowIfCancellationRequested();
            void Fill()
            {
                if (page.IsCancellationRequested) return;
                string term = filter.Text?.Trim() ?? "";
                var found = data.Worlds.Where(w => w.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    Path.GetFileName(w.Folder).Contains(term, StringComparison.OrdinalIgnoreCase));
                var items = (sort.SelectedIndex switch
                {
                    1 => found.Reverse(),
                    2 => found.OrderBy(w => w.Name, StringComparer.CurrentCultureIgnoreCase),
                    _ => found
                }).ToArray();
                count.Text = $"全部 ({items.Length})  ·  备份 {data.Archives.Length} 份";
                empty.Text = data.Worlds.Length == 0 ? "这个实例暂时没有存档。" : "没有找到匹配的存档。";
                empty.IsVisible = items.Length == 0;
                scroll.Offset = default;
                list.ItemsSource = items;
            }
            InputChanges.Coalesce(filter, page, Fill);
            sort.SelectionChanged += (_, _) => Fill();
            Fill();
        });

        Control WorldRow(SavedWorld row)
        {
            var file = row.Folder;
            var folder = Path.GetFileName(file);
            var icon = new Image { Source = Asset("Grass"), Width = 40, Height = 40, Stretch = Stretch.UniformToFill };
            icon.Clip = new RectangleGeometry(new Rect(0, 0, 40, 40), 7, 7);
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
            var title = SingleLine(row.Name, 15);
            title.FontWeight = FontWeight.SemiBold;
            ToolTip.SetTip(title, file);
            var bio = Stack(title, SingleLine(string.Join("  ·  ", new[] {row.Version, when}.Where(t => !string.IsNullOrWhiteSpace(t))),12));
            bio.Spacing = 2;
            var actions = Row();
            var children = Stack();
            children.Margin = new Thickness(14, 3, 0, 0);
            children.IsVisible = false;
            if (row.Archives.Length != 0)
            {
                var expand = Btn("", () => { });
                void Update() => expand.Content = Row(Glyph(children.IsVisible ? "M6,15 L12,9 L18,15" : "M6,9 L12,15 L18,9"),
                    Text($"备份 {row.Archives.Length}", 12));
                expand.Click += (_, _) =>
                {
                    children.IsVisible = !children.IsVisible;
                    if (children.Children.Count == 0)
                        foreach (var zip in row.Archives)
                            children.Children.Add(Leading(Glyph("M5,4 V12 Q5,16 9,16 H20 M15,11 L20,16 15,21"), ArchiveRow(game, zip, false)));
                    Update();
                };
                Update();
                actions.Children.Add(expand);
            }
            var details = Stack();
            details.IsVisible = false;
            void ActionIcon(string glyph, string label, Func<Task> click)
            {
                var button = Symbol(glyph, label, () => _ = Guard(click));
                button.Width = 30;
                actions.Children.Add(button);
            }
            ActionIcon(Icon(Route.Worlds), "预览地图", () => ShowWorldAsync(file));
            ActionIcon("M12,16 V4 M7,9 L12,4 L17,9 M4,15 V20 H20 V15", "立即备份", () =>
            {
                CheckSelection(game, page);
                return vm.Job("备份 " + row.Name, (_, ct) => Backup(file, backups, ct),
                    () => page.IsCancellationRequested ? Task.CompletedTask : RescanHere(), access: JobAccess.Snapshot(game));
            });
            ActionIcon(Icon(Route.About), "存档详情", async () =>
            {
                if (details.IsVisible) { details.IsVisible = false; return; }
                var info = await Task.Run(() => (Text:WorldMetadataFiles.Describe(file, WorldLibrary.CheckMetadata, (_, _) => { }),
                    Data:WorldMetadataFiles.Read(file, true, WorldLibrary.CheckMetadata)), page);
                page.ThrowIfCancellationRequested();
                var buttons = Row(Btn("打开文件夹", () => DesktopPaths.OpenFolder(file)));
                if (info.Data?.Seed is long seed) buttons.Children.Add(AsyncBtn("复制种子", () => Copy(seed.ToString())));
                details.Children.Clear();
                details.Children.AddRange([Divider(), Text(info.Text), buttons]);
                details.IsVisible = true;
            });
            if (!game.Version.StartsWith("1.19", StringComparison.Ordinal) && vm.Account != null)
                ActionIcon("M6,3 L21,12 L6,21 Z", "进入存档", () => { CheckSelection(game, page); return vm.StartAsync(folder); });
            return Card(Pair(Leading(icon, bio), actions), details, children);
        }
    }
}

// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using PCLCS;
using PCLLF.UI.Shared;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using static PCLLF.Desktop.Backend.LibraryFiles;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private string instanceFilter = "";
    private string? removedFile;

    private async Task ChangeRoot(string path)
    {
        instanceFilter = "";
        await vm.ChangeFolderAsync(path);
    }

    private MenuItem Menu(string title, string path, Func<Task> action)
    {
        var glyph = Glyph(path);
        glyph.Margin = default;
        glyph.Width = glyph.Height = 15;
        var item = new MenuItem { Header = LauncherText.Get(title), Icon = glyph };
        item.Click += async (_, _) => await Guard(action);
        return item;
    }

    private void FolderTabs(StackPanel tabs)
    {
        tabs.Children.Add(SectionLabel("文件夹列表", true));
        foreach (var path in Data.Folders.Prepend(vm.Root).Where(Directory.Exists).Distinct())
        {
            string name = Data.FolderNames.GetValueOrDefault(path) ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
            var tab = SideTab(name, Route.Instances, path == vm.Root, () => _ = Guard(() => ChangeRoot(path)));
            ToolTip.SetTip(tab, path);
            var rename = Edit("文件夹名称", name);
            rename.IsVisible = false;
            rename.KeyDown += (_, e) =>
            {
                if (e.Key != Avalonia.Input.Key.Escape) return;
                e.Handled = true;
                rename.Text = name;
                rename.IsVisible = false;
                tab.Focus();
            };
            Enter(rename, () =>
            {
                var text = rename.Text?.Trim();
                if (string.IsNullOrEmpty(text)) throw new IOException("请输入文件夹名称。");
                Data.FolderNames[path] = text;
                vm.Save(); vm.Redraw();
                return Task.CompletedTask;
            });
            var remove = Menu("移出列表", Filled(WorkbenchIcons.DisableIcon), async () =>
            {
                if (!await vm.Confirm("移出列表", "仅从列表移除此目录，磁盘上的文件会保留。")) return;
                var other = Data.Folders.FirstOrDefault(p => p != path && Directory.Exists(p));
                if (other == null) return;
                Data.Folders.Remove(path);
                Data.FolderNames.Remove(path);
                if (vm.Root == path) await ChangeRoot(other);
                else vm.Redraw();
                vm.Save();
            });
            remove.IsEnabled = Data.Folders.Any(p => p != path && Directory.Exists(p));
            var operations = new List<MenuItem>
            {
                Menu("打开", Icon(Route.Instances), () => { DesktopPaths.OpenFolder(path); return Task.CompletedTask; }),
                Menu("刷新", ReloadIcon, () => ChangeRoot(path)),
                Menu("重命名", Filled(LegacyBaseIcons.IconButtonEdit), () =>
                {
                    rename.IsVisible = true;
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => { rename.Focus(); rename.SelectAll(); });
                    return Task.CompletedTask;
                })
            };
            if (Data.FolderNames.ContainsKey(path))
                operations.Add(Menu("复原名称", Filled(LegacyBaseIcons.IconButtonReset), () =>
                {
                    Data.FolderNames.Remove(path);
                    vm.Save();
                    vm.Redraw();
                    return Task.CompletedTask;
                }));
            operations.Add(remove);
            var menu = new ContextMenu { Classes = { "folderMenu" }, ItemsSource = operations };
            tab.ContextMenu = menu;
            tabs.Children.Add(HoverAction(tab, Symbol(Icon(Route.GameOptions), "文件夹操作", () => menu.Open(tab))));
            tabs.Children.Add(rename);
        }
        tabs.Children.Add(SectionLabel("添加或导入"));
        var input = Edit("游戏目录的绝对路径");
        input.IsVisible = false;
        async Task Apply()
        {
            var next = input.Text?.Trim() ?? "";
            if (!Path.IsPathFullyQualified(next)) throw new IOException("请填写绝对路径。");
            Directory.CreateDirectory(Path.Combine(next, "versions"));
            await ChangeRoot(next);
        }
        Enter(input, Apply);
        tabs.Children.Add(SideTab("新建游戏文件夹", Route.Login, false, () =>
        {
            input.IsVisible = !input.IsVisible;
            if (input.IsVisible) input.Focus();
        }));
        tabs.Children.Add(input);
        tabs.Children.Add(SideTab("添加已有文件夹", Route.Instances, false, () => _ = vm.BrowseAsync()));
        tabs.Children.Add(SideTab("安装整合包", Route.Modpack, false, () => _ = Guard(async () =>
        {
            if (await Pick("安装整合包", "*.mrpack") is { } file)
                await ImportPack(vm.Root, Path.GetFileNameWithoutExtension(file), file);
        })));
    }

    private Task RescanHere()
    {
        vm.UpdateRecent();
        vm.Redraw();
        return Task.CompletedTask;
    }

    private void RequireIdle()
    {
        if (vm.Running || vm.Working) throw new InvalidOperationException("请先退出游戏并等待任务结束。");
    }

    private void InstancePage()
    {
        if (vm.Selected is not { HasDataDirectory: true } game) { Add(Nav("选择实例", Route.Instances)); return; }
        var options = Data.For(game);
        switch (vm.Page)
        {
            case Route.Overview:
                var notes = Edit("实例备注", options.Notes);
                Add(Card(Caption($"Minecraft {game.Version}  ·  {game.Loader}", game.Problem ?? $"Java {game.Java}  ·  " +
                    (game.Isolated ? "独立游戏目录" : "共用游戏目录")),
                    Hint(game.Data), Row(Btn("游戏目录", () => Open(game.Data)), Btn("实例目录", () => Open(game.Folder)),
                        AsyncBtn("启动", () => ReferenceEquals(game, vm.Selected) ? vm.StartAsync() :
                            throw new IOException("实例已切换，请重新选择。"), true))),
                    Card(Pair(notes, Btn("保存", () => { options.Notes = notes.Text?.Trim() ?? ""; vm.Save(); vm.Notify("备注已保存。"); })),
                        Check("收藏此实例", options.Pinned, v => options.Pinned = v),
                        Check("隐藏此实例", options.Hidden, v => options.Hidden = v)),
                    Card(Caption("文件校验", "检查官方游戏文件，补齐缺失项。已存在的冲突文件会保留并报告。"),
                        AsyncBtn("检查并补全", () =>
                        {
                            RequireIdle();
                            if (!ReferenceEquals(game, vm.Selected)) throw new IOException("实例已切换，请重新选择。");
                            if (game.Problem != null) throw new IOException(game.Problem);
                            return vm.Job("补全 " + game.Id, (p, ct) => Downloads.Install(game.Root, game.Id,
                                game.Version, game.Fabric, Data.Parallelism, p, ct, true), access: JobAccess.Update(game));
                        })));
                break;
            case Route.GameOptions:
                LaunchSettings(options);
                Add(Card(Caption("实例背景", options.Wallpaper ?? "跟随全局设置"),
                    Row(AsyncBtn("选择图片", async () =>
                    {
                        if (await Pick("选择背景", "*.png", "*.jpg", "*.jpeg", "*.webp") is not { } path) return;
                        using var bitmap = new Bitmap(path);
                        options.Wallpaper = path;
                        vm.ApplyGamePreferences();
                        vm.Save();
                        vm.Redraw();
                    }), Btn("跟随全局设置", () => { options.Wallpaper = null; vm.ApplyGamePreferences(); vm.Save(); vm.Redraw(); }))));
                break;
            case Route.GameModify:
                InstallPage(game);
                break;
            case Route.GameJava: JavaPage(options); break;
            case Route.Keybindings:
                var keys = GameFiles.Bindings(game);
                var filter = Edit("搜索操作或按键");
                var rows = Stack();
                Add(Card(Caption("游戏按键", "修改 options.txt，保留上次修改前的备份。共用游戏目录的实例共用按键。"), filter), rows);
                void ShowKeys()
                {
                    rows.Children.Clear();
                    foreach (var (key, binding) in keys.Where(k => (k.Key + " " + k.Value).Contains(filter.Text ?? "", StringComparison.OrdinalIgnoreCase)))
                    {
                        var field = Edit("key.keyboard.space", binding);
                        rows.Children.Add(Card(Text(key, 14, true), Pair(field, AsyncBtn("保存", async () =>
                        {
                            RequireIdle();
                            var next = field.Text?.Trim() ?? "";
                            if (next == binding) return;
                            var conflict = keys.FirstOrDefault(p => p.Value == next).Key;
                            if (next != "key.keyboard.unknown" && conflict != null &&
                                !await vm.Confirm("按键冲突", $"这个按键也用于 {conflict}，仍要保存吗？")) return;
                            GameFiles.Rebind(game, key, binding, next);
                            vm.Redraw();
                            vm.Notify("按键设置已保存。");
                        }))));
                    }
                    if (keys.Count == 0) rows.Children.Add(Hint("首次运行游戏并保存设置后可编辑。"));
                }
                filter.TextChanged += (_, _) => ShowKeys();
                ShowKeys();
                break;
            case Route.GamePersonal:
                SyncPage(game);
                break;
            case Route.GameAccount:
                var profiles = Combo(Data.Profiles.Select(p => p.Name).Prepend("跟随全局设置"), options.Profile);
                profiles.SelectionChanged += (_, _) =>
                {
                    options.Profile = profiles.SelectedIndex == 0 ? null : profiles.SelectedItem?.ToString();
                    vm.ApplyGamePreferences();
                    vm.Save();
                };
                Add(Card(Caption("首选离线档案", "切换实例时使用。已登录的正版会话优先。"), profiles, Nav("账号管理", Route.Accounts)));
                break;
            case Route.Clone:
            case Route.Export:
                var name = Edit("新实例名称", game.Id + " - 副本");
                var exports = Path.Combine(DesktopPaths.Data, "exports");
                if (vm.Page == Route.Clone) Add(Card(Caption("克隆实例", game.Isolated ? "复制实例目录及其中的存档和资源。" : "此实例与其他版本共用游戏目录，克隆后仍然共享。"),
                    Pair(name, AsyncBtn("克隆", () => {
                        RequireIdle();
                        var id = Leaf(name.Text?.Trim() ?? "");
                        return vm.Job("克隆 " + id, (_, ct) => Clone(game, id, ct), vm.AfterInstall(game.Root, id),
                            access: JobAccess.Copy(game, id));
                    }, true))));
                else Add(Card(Caption("实例目录备份", "整个实例目录将存为 ZIP，可能包含账号信息、配置和私人存档。请勿直接分享此备份。"),
                    Hint(BackupLimits),
                    Row(AsyncBtn("创建压缩包", () => {
                        RequireIdle();
                        return vm.Job("导出 " + game.Id, (_, ct) => Backup(game.Folder, exports, ct), access: JobAccess.Snapshot(game));
                    }), Btn("打开导出目录", () => Open(exports)))));
                break;
            default: FilesPage(game); break;
        }
    }

    private static void CheckWorldFile(string root, string file) => Child(root, Path.GetRelativePath(root, file));
    private void FilesPage(Instance game)
    {
        var page = vm.Page == Route.InstanceSchematics ? Route.Schematics : vm.Page;
        var (folder, patterns) = page switch
        {
            Route.Mods => ("mods", new[] { "*.jar" }),
            Route.Packs => ("resourcepacks", new[] { "*.zip" }),
            Route.Shaders => ("shaderpacks", new[] { "*.zip" }),
            Route.Schematics => ("schematics", new[] { "*.litematic", "*.schem", "*.schematic", "*.nbt" }),
            Route.Screenshots => ("screenshots", new[] { "*.png", "*.jpg", "*.jpeg" }),
            Route.Backups => ("backups", new[] { "*.zip" }),
            _ => ("saves", new[] { "*.zip" })
        };
        var directory = page == Route.Backups ? BackupFolder(game) : DataFolder(game, folder);
        bool worlds = folder == "saves";
        var search = Edit(worlds ? "搜索存档" : "搜索文件名");
        var list = Stack();
        var commands = Row(Btn("打开目录", () => Open(directory)));
        if (page != Route.Worlds)
            commands.Children.Add(AsyncBtn("导入", async () =>
            {
                if (await Pick("选择要导入的文件", patterns) is not { } path) return;
                RequireIdle();
                if (!patterns.Any(p => path.EndsWith(p[1..], StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("文件类型不匹配。");
                if (worlds) await Restore(path);
                else
                {
                    if (page == Route.Mods && !await vm.Confirm("导入 Mod", "Mod 会在游戏中运行代码，请确认文件来源可信。")) return;
                    await vm.Job("导入文件", (_, _) => { CopyNew(path, directory); return Task.CompletedTask; }, RescanHere, access: JobAccess.Update(game));
                }
            }));
        if (page == Route.Mods)
        {
            var report = Hint("");
            report.IsVisible = false;
            Add(Card(Pair(Caption(game.Loader, game.Fabric == null ? "原版不会加载 Mod，请先安装 Fabric。" : "检查本地文件的依赖关系。"),
                Row(AsyncBtn("检查依赖", async () => {
                    var ct = Token;
                    report.Text = await Task.Run(() => Dependencies.Inspect(game, ct), ct);
                    report.IsVisible = true;
                }), Nav("下载", Route.Mod))), report));
        }
        if (page == Route.Backups)
        {
            var snapshots = GameFiles.Snapshots(game);
            Add(Card(Caption("实例还原点", game.Isolated ? "备份整个实例目录，还原时创建新实例。" : "共用游戏目录的存档请单独备份。"),
                Hint(BackupLimits),
                Row(AsyncBtn("创建还原点", () =>
                {
                    RequireIdle();
                    return vm.Job("备份实例 " + game.Id, (_, ct) => Backup(game.Folder, snapshots, ct), RescanHere,
                        access: JobAccess.Snapshot(game));
                }, true), Btn("打开目录", () => Open(snapshots)))));
            foreach (var zip in Items(snapshots).Where(p => p.EndsWith(".zip")))
                Add(Card(Pair(Text(Path.GetFileName(zip)), AsyncBtn("还原为副本", async () =>
                {
                    RequireIdle();
                    var id = game.Id + "-" + DateTime.Now.ToString("MMdd-HHmmss");
                    if (!await vm.Confirm("还原实例", $"还原为 {id} 并保留原实例？")) return;
                    await vm.Job("还原 " + id, (_, ct) => GameFiles.RestoreCopy(game, zip, id, ct), vm.AfterInstall(game.Root, id),
                        access: JobAccess.Copy(game, id, restore: true));
                }))));
            Add(Card(Pair(Caption("存档还原点", "还原时创建新存档。"), Nav("管理存档", Route.Saves))));
        }
        if (page == Route.Packs) commands.Children.Add(Nav("下载", Route.ResourcePack));
        if (page == Route.Shaders) commands.Children.Add(Nav("下载", Route.Shader));
        if (worlds) commands.Children.Add(Nav("还原点", Route.Backups));
        Add(Pair(search, commands));
        if (removedFile is { } last && Path.GetDirectoryName(Path.GetDirectoryName(last)) == directory && File.Exists(last))
            Add(Btn("撤销上次移除", () => {
                RequireIdle();
                File.Move(last, Child(directory, Path.GetFileName(last)));
                removedFile = null;
                vm.Redraw();
            }));
        body.Children.Add(list);
        Task Restore(string path)
        {
            RequireIdle();
            var target = Child(DataFolder(game, "saves"), Leaf(Path.GetFileNameWithoutExtension(path)) + "-" + DateTime.Now.ToString("HHmmss"));
            return vm.Job("导入存档", (_, ct) => ExtractNew(path, target, ct), () => {
                vm.UpdateRecent();
                if (vm.Page == page) Go(Route.Saves);
                return Task.CompletedTask;
            }, access: JobAccess.Update(game));
        }

        var files = Items(directory).Where(file => worlds ? Directory.Exists(file) : File.Exists(file) &&
            (patterns.Any(p => file.EndsWith(p[1..], StringComparison.OrdinalIgnoreCase)) ||
            page == Route.Mods && file.EndsWith(".jar.disabled"))).ToArray();
        var rows = new ViewportList<string>(FileRow, 10);
        var empty = Card(Hint(files.Length == 0 ? "这里暂时没有内容。" : "没有匹配的内容。"));
        list.Children.AddRange([rows, empty]);
        var scroll = viewer;
        void Fill()
        {
            string query = search.Text ?? "";
            var found = query.Length == 0 ? files :
                files.Where(f => Path.GetFileName(f).Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            scroll.Offset = default;
            rows.ItemsSource = found;
            rows.IsVisible = found.Length > 0;
            empty.IsVisible = !rows.IsVisible;
        }
        InputChanges.Coalesce(search, Token, Fill);
        Fill();

        Control FileRow(string file)
        {
            var name = Path.GetFileName(file);
            string info;
            try
            {
                info = File.GetLastWriteTime(file).ToString("yyyy-MM-dd  HH:mm");
                if (!worlds) info += $"  ·  {new FileInfo(file).Length / 1024d:N0} KB";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return Card(Caption(name, "文件已变更，请刷新列表。"));
            }
            var actions = Row();
            var extra = Stack();
            extra.IsVisible = false;
            if (worlds)
            {
                actions.Children.Add(AsyncBtn("详情", async () =>
                {
                    if (extra.IsVisible) { extra.IsVisible = false; return; }
                    var ct = Token;
                    var details = await Task.Run(() => WorldMetadataFiles.Describe(file, CheckWorldFile, (_, _) => { }), ct);
                    var data = WorldMetadataFiles.Read(file, true, CheckWorldFile);
                    extra.Children.Clear();
                    extra.Children.Add(Text(details));
                    if (data?.Seed is long seed) extra.Children.Add(AsyncBtn("复制种子", () => Copy(seed.ToString())));
                    extra.Children.Add(Btn("打开文件夹", () => Open(file)));
                    extra.IsVisible = true;
                }));
                actions.Children.Add(AsyncBtn("备份", () =>
                {
                    RequireIdle();
                    return vm.Job("备份 " + name, (_, ct) => Backup(file, BackupFolder(game), ct), access: JobAccess.Snapshot(game));
                }));
                if (!game.Version.StartsWith("1.19") && vm.Account != null)
                    actions.Children.Add(AsyncBtn("进入", () => vm.StartAsync(name), true));
            }
            else
            {
                if (page == Route.Mods)
                {
                    bool disabled = name.EndsWith(".disabled");
                    actions.Children.Add(Btn(disabled ? "启用" : "禁用", () =>
                    {
                        RequireIdle();
                        File.Move(file, disabled ? file[..^9] : file + ".disabled");
                        vm.Redraw();
                    }));
                }
                if (page == Route.Backups) actions.Children.Add(AsyncBtn("还原", () => Restore(file)));
                if (page == Route.Screenshots)
                    actions.Children.Add(Btn("预览", () =>
                    {
                        if (extra.Children.Count == 0)
                        {
                            using var stream = File.OpenRead(file);
                            var preview = Bitmap.DecodeToWidth(stream, 850);
                            extra.Children.Add(new Image { Source = preview, Stretch = Stretch.Uniform, MaxHeight = 400 });
                            extra.DetachedFromVisualTree += (_, _) => preview.Dispose();
                        }
                        extra.IsVisible = !extra.IsVisible;
                    }));
                actions.Children.Add(AsyncBtn("路径", () => Copy(file)));
                actions.Children.Add(AsyncBtn("移除", async () =>
                {
                    RequireIdle();
                    if (!await vm.Confirm("移除文件", $"将 {name} 移至此目录下的 .pcllf-trash 文件夹？")) return;
                    var trash = Child(directory, ".pcllf-trash");
                    Directory.CreateDirectory(trash);
                    var target = Child(trash, Leaf(name));
                    File.Move(file, target);
                    removedFile = target;
                    vm.Redraw();
                }));
            }
            return Card(Pair(Caption(name, info), actions), extra);
        }
    }
}

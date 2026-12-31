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
            if (await Pick("安装整合包", "*.mrpack", "*.zip") is { } file)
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
        if (vm.Selected is not { } game) { Add(Nav("选择实例", Route.Instances)); return; }
        if (vm.Page == Route.PackUpdate) { PackUpdatePage(game); return; }
        if (!game.HasDataDirectory) { ManagedPage(game); return; }
        var options = Data.For(game);
        switch (vm.Page)
        {
            case Route.Overview: OverviewPage(game, options); break;
            case Route.GameOptions:
                LaunchSettings(options);
                Add(Card(Caption("实例背景", options.Wallpaper ?? "跟随全局设置"),
                    Row(AsyncBtn("选择图片", async () =>
                    {
                        if (await Pick("选择背景", "*.png", "*.jpg", "*.jpeg", "*.webp") is not { } path) return;
                        await Wallpaper.ValidateImageAsync(path, Token);
                        options.Wallpaper = path;
                        vm.ApplyGamePreferences();
                        vm.Save();
                        vm.Redraw();
                    }), Btn("跟随全局设置", () => { options.Wallpaper = null; vm.ApplyGamePreferences(); vm.Save(); vm.Redraw(); }))));
                break;
            case Route.GameModify:
                ModifyPage(game);
                break;
            case Route.GameJava: JavaPage(options); break;
            case Route.Keybindings: KeybindingsPage(game); break;
            case Route.GamePersonal:
                SyncPage(game);
                break;
            case Route.GameAccount: InstanceAccountPage(game); break;
            case Route.Clone: ClonePage(game); break;
            case Route.Export: ExportPage(game); break;
            case Route.Mods: LocalModsPage(game); break;
            default: FilesPage(game); break;
        }
    }

    private void FilesPage(Instance game)
    {
        if (vm.Page == Route.Worlds) Add(AsyncBtn("种子地图", ShowSeedAsync, true));
        if (!game.HasDataDirectory)
        {
            Add(Card(Caption("无法确认游戏目录", game.Problem), Nav("选择实例", Route.Instances)));
            return;
        }
        switch (vm.Page)
        {
            case Route.Backups: BackupsPage(game); break;
            case Route.Saves or Route.Worlds: SavedWorldsPage(game); break;
            case Route.Packs or Route.Shaders or Route.Screenshots or Route.InstanceSchematics or Route.Schematics:
                AssetLibraryPage(game, vm.Page); break;
            default: throw new InvalidOperationException("未知资源类型");
        }
    }
}

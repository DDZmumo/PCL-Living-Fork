// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Media;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private static ComboBox Combo(IEnumerable<string> values, string? selected = null)
    {
        var list = values.ToArray();
        return new ComboBox { ItemsSource = list, HorizontalAlignment = HorizontalAlignment.Stretch,
            SelectedItem = list.Contains(selected) ? selected : list.FirstOrDefault() };
    }

    private static async Task LoadInto(StackPanel destination, Func<Task<Control[]>> loader, CancellationToken ct, Control? loading = null)
    {
        destination.Children.Clear();
        destination.Children.Add(loading ?? new ProgressBar { IsIndeterminate = true, Height = 3 });
        try
        {
            var controls = await loader();
            if (ct.IsCancellationRequested) return;
            destination.Children.Clear();
            destination.Children.AddRange(controls);
        }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            destination.Children.Clear();
            destination.Children.Add(Card(Hint(ex.GetBaseException().Message + "  ·  按 F5 重试")));
        }
    }

    private async Task ImportPack(string root, string name, string file, CatalogFile? online = null)
    {
        RequireIdle();
        name = LibraryFiles.Leaf(name.Trim());
        if (Directory.Exists(LibraryFiles.Child(root, "versions/" + name))) throw new IOException("同名实例已存在。");
        if (!await vm.Confirm("安装整合包", $"将在 {root} 新建 {name}。整合包可能含有可执行的 Mod，请确认来源可信。")) return;
        int workers = Data.Parallelism;
        await vm.Job("安装整合包 " + name, async (progress, ct) =>
        {
            if (online != null) await Downloads.GetAsync(new Fetch(online.Url, file, online.Hash, online.Size), ct);
            await Modpacks.Install(file, root, name, workers, progress, ct);
        }, vm.AfterInstall(root, name), access: JobAccess.Install(root, name));
    }

    private bool requestFabric;
    private void InstallPage(Instance? source = null)
    {
        bool fabricRequested = source != null && requestFabric;
        requestFabric = false;
        var ct = Token;
        var root = vm.Root;
        var stage = Stack();
        stage.VerticalAlignment = VerticalAlignment.Top;
        Add(stage);
        var loaderIcon = Glyph(Icon(Route.Install));
        loaderIcon.Width = loaderIcon.Height = 36;
        loaderIcon.HorizontalAlignment = HorizontalAlignment.Center;
        var loading = Card(loaderIcon, Text("正在读取 Minecraft 版本列表", 13));
        loading.HorizontalAlignment = HorizontalAlignment.Center;
        loading.Margin = new Thickness(0, Math.Max(0, (Bounds.Height - 170) * .5), 0, 0);
        _ = LoadInto(stage, async () =>
        {
            var versions = await Downloads.BrowseVersions(ct);
            ct.ThrowIfCancellationRequested();
            Control home = null!;
            if (source != null)
            {
                if (!versions.Any(v => v.Installable && v.Id == source.Version))
                    return [Card(Hint("此版本暂不支持修改。"), Nav("浏览可安装版本", Route.Install))];
                var configuration = Stack();
                Install(source.Version, configuration);
                return [configuration];
            }
            home = Browse(versions, id => Install(id, stage));
            void Install(string id, StackPanel targetPanel)
            {
                var offset = viewer.Offset;
                void Exit()
                {
                    stage.Children.Clear();
                    stage.Children.Add(home);
                    cancelSelection = null;
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (!ct.IsCancellationRequested) viewer.Offset = offset; });
                }
                if (source == null)
                {
                    cancelSelection = Exit;
                    stage.Children.Clear();
                    viewer.Offset = default;
                    targetPanel.Children.Add(Pair(Row(Symbol("M14,5 L7,12 14,19", "返回版本列表", Exit), Text("安装游戏", 18, true)),
                        Nav("下载设置", Route.DownloadSettings)));
                }
                else
                    targetPanel.Children.Add(Card(Leading(Block(Channel.Stable, 36),
                        Caption(source.Id, $"Minecraft {source.Version}  ·  {source.Loader}")),
                        Hint("修改后的配置将安装到新的独立实例。原实例保留，存档和模组不会自动复制。")));
                var version = Combo(versions.Where(v => v.Installable).Select(v => v.Id), id);
                var name = Edit("新实例名称", version.SelectedItem?.ToString());
                var loaders = Stack();
                var fabric = new CheckBox { Content = "安装 Fabric" };
                ComboBox? choice = null;
                int revision = 0;
                void Reload()
                {
                    int count = ++revision;
                    var id = (string)version.SelectedItem!;
                    name.Text = id + (fabric.IsChecked == true ? "-Fabric" : "");
                    if (source != null && name.Text == source.Id) name.Text += "-2";
                    choice = null;
                    loaders.Children.Clear();
                    if (fabric.IsChecked != true) return;
                    var host = Stack();
                    loaders.Children.Add(host);
                    _ = LoadInto(host, async () =>
                    {
                        var rows = await Downloads.Loaders(id, ct);
                        if (count != revision || ct.IsCancellationRequested) return [];
                        if (rows.Length == 0) return [Hint("没有适用的 Fabric 版本。")];
                        choice = Combo(rows, source?.Fabric);
                        return [choice];
                    }, ct);
                }
                version.SelectionChanged += (_, _) => Reload();
                fabric.IsCheckedChanged += (_, _) => Reload();
                if (source?.Fabric != null || fabricRequested) fabric.IsChecked = true;
                else if (source != null) Reload();
                var install = AsyncBtn(source == null ? "开始安装" : "安装为新实例", () =>
                {
                    RequireIdle();
                    var id = (string)version.SelectedItem!;
                    var loader = (string?)choice?.SelectedItem;
                    if (fabric.IsChecked == true && loader == null) throw new IOException("请选择 Fabric 版本。");
                    var target = LibraryFiles.Leaf(name.Text?.Trim() ?? "");
                    var workers = Data.Parallelism;
                    bool isolated = source != null || Data.IsolateNewGame(loader != null);
                    return vm.Job("安装 " + target, (progress, token) =>
                        Downloads.Install(root, target, id, loader, workers, progress, token, isolated: isolated),
                        vm.AfterInstall(root, target), access: JobAccess.Install(root, target));
                }, true);
                targetPanel.Children.Add(Card(Leading(Block(Channel.Stable, 36), Pair(Text("Minecraft", 16, true), version)),
                    Divider(), Leading(new Image { Source = Asset("Fabric"), Width = 36, Height = 36 }, fabric), loaders));
                targetPanel.Children.Add(Card(source == null ? Pair(Text("实例名称", 15, true), Nav("更改游戏目录", Route.Instances))
                    : Text("新实例名称", 15, true), Hint(root), Pair(name, install),
                    Hint(source == null ? "遵循默认版本隔离设置，共用资源和依赖库。不会覆盖已有实例。" : "共用资源和依赖库。不会覆盖已有实例。")));
            }
            return [home];
        }, ct, loading);
    }

    private static readonly Dictionary<Route, string> Kinds = new()
    {
        [Route.Mod] = "mod", [Route.Modpack] = "modpack", [Route.ResourcePack] = "resourcepack",
        [Route.Shader] = "shader", [Route.Datapack] = "datapack", [Route.Map] = "map"
    };
    private sealed record ProjectSearch(string Query = "", string Version = "", string Loader = "", string Category = "",
        int Order = 0, int Offset = 0, int Size = Catalog.PageSize);
    private readonly Dictionary<Route, ProjectSearch> queries = new();
    private readonly Dictionary<Route, (ProjectSearch Filter, Results Results)> cached = new();
    private string favoriteQuery = "";
    private Route favoriteType = Route.Mod;
    private string collection = "";
    private string Collection => collection == "" ? Data.Collections[0] : collection;

    private void FavoriteTabs(StackPanel tabs)
    {
        var choices = new[] { $"全部收藏 ({Data.Favorites.Count})" }.Concat(Data.Collections).ToArray();
        var folders = Combo(choices, collection == "" ? choices[0] : collection);
        folders.Margin = new Thickness(6, 5, 6, 4);
        folders.SelectionChanged += (_, _) =>
        {
            if (folders.SelectedIndex < 0) return;
            collection = folders.SelectedIndex == 0 ? "" : Data.Collections[folders.SelectedIndex - 1];
            vm.Redraw();
        };
        var name = Edit("收藏夹名称");
        var edit = Stack(name, Btn("新建", () =>
        {
            var next = LibraryFiles.Leaf(name.Text?.Trim() ?? "");
            if (Data.Collections.Contains(next)) throw new IOException("已有同名收藏夹。");
            collection = next;
            Data.Collections.Add(next);
            vm.Save();
            vm.Redraw();
        }));
        if (collection != "" && collection != Data.Collections[0])
            edit.Children.Add(AsyncBtn("移除收藏夹", async () =>
            {
                if (!await vm.Confirm("移除收藏夹", "收藏的内容将移回默认收藏夹。")) return;
                Data.Favorites = Data.Favorites.Select(p => p.Folder == collection ? p with { Folder = Data.Collections[0] } : p).ToList();
                Data.Collections.Remove(collection);
                collection = Data.Collections[0];
                vm.Save();
                vm.Redraw();
            }));
        edit.IsVisible = false;
        var create = Symbol(Icon(Route.Login), "新建收藏夹", () => { edit.IsVisible = !edit.IsVisible; if (edit.IsVisible) name.Focus(); });
        var manage = Symbol("M3,11 V13 M12,11 V13 M21,11 V13", "管理收藏夹", () => edit.IsVisible = !edit.IsVisible);
        create.Width = create.Height = manage.Width = manage.Height = 26;
        tabs.Children.Add(Pair(SectionLabel("收藏夹", true), Row(create, manage)));
        tabs.Children.Add(folders);
        tabs.Children.Add(edit);
        tabs.Children.Add(SectionLabel("收藏资源"));
        foreach (var destination in Group.For(Route.Mod).Pages.Where(p => Kinds.ContainsKey(p.Page)))
        {
            tabs.Children.Add(SideTab(destination.Label, destination.Page, favoriteType == destination.Page,
                () => { favoriteType = destination.Page; favoriteQuery = ""; if (vm.Page == Route.Favorites) vm.Redraw(); else Go(Route.Favorites); }));
        }
    }

    private void DetailPage()
    {
        var project = vm.Detail!;
        var ct = Token;
        ProjectSummary(project, ct);
        if (project.Type == "map") return;
        bool pack = project.Type == "modpack";
        var game = vm.Selected;
        if (!pack && game is not { HasDataDirectory: true }) { Add(Nav("选择目标实例", Route.Instances)); return; }
        var root = vm.Root;
        var packName = Edit("新实例名称", project.Title);
        ComboBox? worlds = null;
        bool mod = project.Type == "mod";
        if (pack)
            Add(Card(Caption("安装到新的独立实例", root), packName));
        else
            Add(Card(Pair(Caption(game!.Id, $"{game.Version}  ·  {game.Loader}"), Nav("选择实例", Route.Instances))));
        if (project.Type == "datapack")
        {
            var saves = LibraryFiles.Items(LibraryFiles.DataFolder(game!, "saves"))
                .Where(p => File.Exists(Path.Combine(p, "level.dat"))).Select(p => Path.GetFileName(p)).ToArray();
            if (saves.Length == 0) { Add(Card(Hint("当前实例没有可用存档。"), Nav("管理存档", Route.Saves))); return; }
            worlds = Combo(saves);
            Add(Card(Text("选择存档", 15, true), worlds));
        }
        var include = new CheckBox { Content = "同时下载必需依赖", IsChecked = true };
        if (mod)
        {
            var options = Stack();
            if (game!.Fabric == null)
                options.Children.Add(Pair(Hint("当前是原版实例，无法加载 Mod。请选择 Fabric 实例或新建一个。"), Btn("安装 Fabric", () =>
                {
                    requestFabric = true;
                    Go(Route.GameModify);
                })));
            options.Children.Add(include);
            Add(Card(options));
        }
        var rows = Stack();
        Add(rows);
        _ = LoadInto(rows, async () =>
        {
            var matches = await Catalog.Files(project.Id, pack ? "" : game!.Version, mod, ct);
            ct.ThrowIfCancellationRequested();
            if (matches.Length == 0) return [Hint("未找到匹配当前版本的文件。")];
            var list = Stack();
            list.Spacing = 0;
            list.Margin = new Thickness(12, 0, 12, 10);
            var duplicates = matches.GroupBy(f => f.Title).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
            foreach (var file in matches)
            {
                var title = duplicates.Contains(file.Title) ? Path.GetFileNameWithoutExtension(file.Name) : file.Title;
                list.Children.Add(ProjectFile(file, title, async () =>
                {
                    RequireIdle();
                    if (pack)
                    {
                        if (!file.Name.EndsWith(".mrpack")) throw new IOException("仅支持 .mrpack 格式。");
                        var target = LibraryFiles.Child(DesktopPaths.Cache, "packs/" + LibraryFiles.Leaf(file.Name));
                        await ImportPack(root, packName.Text ?? "", target, file);
                        return;
                    }
                    var world = worlds?.SelectedItem as string;
                    if (mod && !await vm.Confirm("添加 Mod", $"将 {file.Name} 添加至 {game!.Id}。请确认你信任此项目及其依赖。")) return;
                    bool deps = include.IsChecked == true;
                    await vm.Job("下载 " + project.Title, (p, token) => Catalog.Install(project, file, game!, deps, p, token, world),
                        access: JobAccess.Update(game!));
                }));
            }
            var label = pack ? "整合包版本" : (mod ? "Fabric " : "") + game!.Version + "（所选版本）";
            return [FoldSection(label, matches.Length, list, true)];
        }, ct);
    }

    private void FavoritesPage()
    {
        var filter = Edit("搜索", favoriteQuery);
        var cards = Stack();
        var actions = Row(AsyncBtn("导入", async () =>
        {
            if (await Pick("导入收藏", "*.json") is not { } path) return;
            if (new FileInfo(path).Length > 4194304) throw new IOException("收藏文件过大。");
            var items = JsonSerializer.Deserialize<Favorite[]>(await File.ReadAllTextAsync(path, Token)) ?? [];
            foreach (var item in items.Where(i => i != null && Kinds.ContainsValue(i.Type) &&
                Regex.IsMatch(i.Id ?? "", @"\A[0-9A-Za-z]{1,64}\z") && i.Title != null && i.Note != null))
                if (Data.Favorites.All(f => f.Id != item.Id))
                {
                    var folder = string.IsNullOrWhiteSpace(item.Folder) ? Data.Collections[0] : item.Folder;
                    if (!Data.Collections.Contains(folder)) Data.Collections.Add(folder);
                    Data.Favorites.Add(item with { Folder = folder,
                        Note = string.IsNullOrWhiteSpace(item.Note) ? Data.NoteFor(item.Id) : item.Note });
                    Data.ProjectNotes.Remove(item.Id);
                }
            vm.Save();
            vm.Redraw();
        }), Btn("导出", () =>
        {
            var directory = Path.Combine(DesktopPaths.Data, "exports");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, $"favorites-{DateTime.Now:yyyyMMdd-HHmmssfff}.json");
            using (var file = File.Open(path, FileMode.CreateNew)) JsonSerializer.Serialize(file, Data.Favorites);
            Open(directory);
        }));
        actions.IsVisible = false;
        var filters = Btn("筛选设置", () => actions.IsVisible = !actions.IsVisible);
        filters.Height = 32;
        body.Children.Add(SearchBar(filter, () => { Update(); return Task.CompletedTask; }, filters));
        body.Children.Add(actions);
        cards.Spacing = 0;
        body.Children.Add(new GlassPanel { Child = cards, Padding = new Thickness(6, 4) });
        void Update()
        {
            favoriteQuery = filter.Text ?? "";
            cards.Children.Clear();
            foreach (var item in Data.Favorites.Where(i =>
                i.Type == Kinds[favoriteType] && (collection == "" || i.Folder == collection) && (i.Title + " " + i.Note).Contains(favoriteQuery, StringComparison.OrdinalIgnoreCase)))
            {
                var note = Edit("添加备注", item.Note);
                note.MaxLength = PCLCS.ResourceNoteStore.MaxLength;
                var folders = Combo(Data.Collections, item.Folder);
                folders.IsVisible = Data.Collections.Count > 1;
                var editor = Pair(note, Row(folders, Btn("保存", () =>
                    {
                        var index = Data.Favorites.FindIndex(i => i.Id == item.Id);
                        var folder = (string?)folders.SelectedItem ?? item.Folder;
                        if (index < 0) return;
                        Data.SetProjectNote(item.Id, note.Text);
                        Data.Favorites[index] = Data.Favorites[index] with { Folder = folder };
                        vm.Save();
                        if (folder != collection) vm.Redraw();
                        vm.Notify("收藏已保存。");
                    })));
                editor.IsVisible = !string.IsNullOrEmpty(item.Note);
                void EditNote() { editor.IsVisible = !editor.IsVisible; if (editor.IsVisible) note.Focus(); }
                var edit = Symbol(Filled(PCLCS.LegacyBaseIcons.IconButtonEdit), "编辑备注和收藏夹", EditNote);
                var line = Pair(ProjectRow(item, Token, true, true, true), edit);
                line.ColumnSpacing = 0;
                cards.Children.Add(Stack(line, editor));
            }
            if (cards.Children.Count != 0) return;
            var glyph = Glyph("M12,1 L22,7 21,18 12,23 3,18 2,7 Z M9,10 C9,5 17,6 15,10 L12,13 V14 M12,17 V18");
            glyph.Width = glyph.Height = 38;
            glyph.HorizontalAlignment = HorizontalAlignment.Center;
            var empty = Stack(glyph, Text(Data.Favorites.Count == 0 ? "还没有收藏。点击资源项目旁的收藏按钮即可添加。" : "没有匹配的收藏。"));
            empty.Spacing = 15;
            empty.HorizontalAlignment = HorizontalAlignment.Center;
            var surface = new GlassPanel { Child = empty, Margin = new Thickness(0, 10, 0, 0),
                MinHeight = Math.Max(226, Bounds.Height - 132) };
            cards.Children.Add(surface);
        }
        filter.TextChanged += (_, _) => { if ((filter.Text ?? "") != favoriteQuery) Update(); };
        Update();
        if (projectPosition is { Page: Route.Favorites } position)
        {
            projectPosition = null;
            var ct = Token;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (!ct.IsCancellationRequested) viewer.Offset = position.Offset;
            }, Avalonia.Threading.DispatcherPriority.Loaded);
        }
    }

    private void TasksPage()
    {
        if (vm.Working)
        {
            var progress = new ProgressBar { Height = 6 };
            progress.Bind(ProgressBar.ValueProperty, new ReflectionBinding(nameof(vm.Percent)));
            progress.Bind(ProgressBar.IsIndeterminateProperty, new ReflectionBinding(nameof(vm.Indeterminate)));
            var detail = Hint("");
            detail.Bind(TextBlock.TextProperty, new ReflectionBinding(nameof(vm.JobDetail)));
            Add(Card(Pair(Caption(vm.JobTitle), Btn("取消", () => vm.CancelTaskCommand.Execute(null))), progress, detail));
        }
        if (vm.CanRetry) Add(AsyncBtn("重试上次任务", vm.Retry));
        if (vm.Jobs.Count == 0 && !vm.Working) Add(Card(Hint("暂无任务。"), Nav("前往下载", Route.Install)));
        foreach (var record in vm.Jobs) Add(Card(Text(record)));
    }
}

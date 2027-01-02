// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using PCLCS;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using System.Text.Json;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class DownloadPages : WorkspacePage
{
    private ProjectSearch favoriteFilter = new() { Sources = PCLCS.ResourcePlatforms.Any };
    private Route favoriteType = Route.Mod;
    private string collection = "";
    private string Collection => Data.Collections.Contains(collection) ? collection : Data.Collections[0];
    private readonly HashSet<string> selectedFavorites = new();
    private Favorite[] FolderItems() => Data.Favorites.Where(item => Data.InFavoriteFolder(item, collection)).ToArray();

    private void SetFavoriteType(Route type)
    {
        if (type == favoriteType) return;
        favoriteType = type;
        favoriteFilter = new(Size: favoriteFilter.Size) { Sources = PCLCS.ResourcePlatforms.Any };
        selectedFavorites.Clear();
    }

    private void OpenFavorites(string folder)
    {
        collection = folder;
        selectedFavorites.Clear();
        favoriteFilter = favoriteFilter with { Offset = 0 };
        projectPosition = null;
        if (vm.Page == Route.Favorites) vm.Redraw(); else Go(Route.Favorites);
    }

    private async Task<string?> EditFavoriteFolder(CancellationToken ct, string? original = null)
    {
        var field = Edit("收藏夹名称", original);
        field.MaxLength = ResourceFavoriteStore.MaxGroupNameLength;
        field.Loaded += (_, _) => { field.Focus(); field.SelectAll(); };
        if (!await ResourceDialog(original == null ? "新建收藏夹" : "重命名", field, "确定", ct)) return null;
        return Data.CreateFavoriteFolder(field.Text ?? "", original);
    }

    internal void FavoriteTabs(StackPanel tabs)
    {
        var ct = Token;
        var names = Data.Collections.Prepend("").ToArray();
        if (!names.Contains(collection)) collection = "";
        var labels = names.Select(name => $"{(name == "" ? "全部收藏" : name)} ({Data.Favorites.Count(f => Data.InFavoriteFolder(f, name))})").ToArray();
        var picker = Combo(labels, labels[Array.IndexOf(names, collection)]);
        picker.Margin = new Thickness(6, 5, 6, 4);
        ToolTip.SetTip(picker, picker.SelectedItem);
        Avalonia.Automation.AutomationProperties.SetName(picker, "收藏夹");
        picker.SelectionChanged += (_, _) =>
        {
            if (!ct.IsCancellationRequested && picker.SelectedIndex >= 0) OpenFavorites(names[picker.SelectedIndex]);
        };
        var create = Symbol("M3,12 H21 M12,3 V21", "新建收藏夹", () => _ = Guard(async () =>
        {
            if (await EditFavoriteFolder(ct) is not { } next) return;
            vm.Save();
            OpenFavorites(next);
        }));
        var manage = Symbol("M3,11 V13 M12,11 V13 M21,11 V13", "管理收藏夹", () => { });
        create.Width = create.Height = manage.Width = manage.Height = 26;
        var choices = Stack();
        choices.Spacing = 1;
        choices.MinWidth = 156;
        var menu = new Flyout { Content = choices, FlyoutPresenterClasses = { "priority" } };
        manage.Flyout = menu;
        menu.Opened += (_, _) =>
        {
            if (!ct.IsCancellationRequested) Cascade(choices.Children);
        };
        void Command(string label, Func<Task> action)
        {
            var button = AsyncBtn(label, () =>
            {
                menu.Hide();
                ct.ThrowIfCancellationRequested();
                return action();
            });
            button.Classes.Clear();
            button.Classes.Add("row");
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            button.Height = 34;
            button.CornerRadius = new CornerRadius(6);
            button.Padding = new Thickness(10, 0);
            choices.Children.Add(button);
        }
        Command("导入分享码", () => ImportFavoriteCode(ct));
        Command("导出分享码", () => Copy(FavoriteCodes.Export(FolderItems())));
        Command("导入 JSON", async () =>
        {
            if (await Pick("导入收藏", "*.json") is not { } path) return;
            if (new FileInfo(path).Length > ResourceFavoriteStore.MaxBytes) throw new IOException("收藏文件过大。");
            var items = JsonSerializer.Deserialize<Favorite[]>(await File.ReadAllTextAsync(path, ct)) ?? [];
            ct.ThrowIfCancellationRequested();
            Data.ImportFavorites(items);
            vm.Save();
            OpenFavorites("");
        });
        Command("导出全部 JSON", () =>
        {
            var directory = Path.Combine(DesktopPaths.Data, "exports");
            Directory.CreateDirectory(directory);
            var path = LibraryFiles.Child(directory, $"favorites-{DateTime.Now:yyyyMMdd-HHmmssfff}.json");
            using (var file = File.Open(path, FileMode.CreateNew)) JsonSerializer.Serialize(file, Data.Favorites);
            Open(directory);
            return Task.CompletedTask;
        });
        if (collection != "" && collection != names[1])
        {
            Command("重命名", async () =>
            {
                if (await EditFavoriteFolder(ct, collection) is not { } next) return;
                vm.Save();
                OpenFavorites(next);
            });
            Command("删除收藏夹", async () =>
            {
                if (!await vm.Confirm("删除收藏夹", $"删除「{collection}」？收藏项目和备注都会保留。")) return;
                ct.ThrowIfCancellationRequested();
                Data.DeleteFavoriteFolder(collection);
                vm.Save();
                OpenFavorites("");
            });
        }
        tabs.Children.Add(Pair(SectionLabel("收藏夹", true), Row(create, manage)));
        tabs.Children.Add(picker);
        tabs.Children.Add(SectionLabel("收藏资源"));
        foreach (var destination in Group.For(Route.Mod).Pages.Where(p => Kinds.ContainsKey(p.Page)))
            tabs.Children.Add(SideTab(destination.Label, destination.Page, favoriteType == destination.Page,
                () => { SetFavoriteType(destination.Page); OpenFavorites(collection); }));
    }

    private async Task ImportFavoriteCode(CancellationToken ct)
    {
        var destination = Collection;
        var field = Edit("粘贴收藏分享码");
        field.MaxLength = 256 * 1024;
        field.Loaded += (_, _) => field.Focus();
        if (!await ResourceDialog("导入分享码", Stack(field, Hint("支持 Modrinth 和 CurseForge。读取新的 CurseForge 项目需要配置 API Key。分享码不含备注。")), "读取", ct)) return;
        vm.Notify("正在读取收藏…");
        var (items, skipped) = await FavoriteCodes.Read(field.Text ?? "", Data.Favorites, ct);
        ct.ThrowIfCancellationRequested();
        if (items.Length == 0) throw new IOException("未找到可读取的项目。请检查分享码和资源平台配置。");
        var message = $"将 {items.Length} 个项目导入「{destination}」，保留已有收藏和备注。";
        if (skipped > 0) message += $"\n有 {skipped} 个项目不支持或不可用，将跳过。";
        if (!await vm.Confirm("导入收藏", message)) return;
        ct.ThrowIfCancellationRequested();
        Data.ImportFavorites(items, destination);
        SetFavoriteType(Kinds.First(pair => pair.Value == items[0].Type).Key);
        vm.Save();
        OpenFavorites(destination == Data.Collections[0] ? "" : destination);
    }
}

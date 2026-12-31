// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PCLCS;
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private bool showFavoriteNotes = true;

    // Like GlassFavoriteNote, measure the two labels at their final widths. Only
    // the capsule changes size, so wrapped text never reflows during a toggle.
    private sealed class FavoriteNoteBody : Panel
    {
        private readonly TextBlock summary = SingleLine("备注", 13);
        private readonly TextBlock body;
        private readonly Control icon = Glyph("M4,3 H14 L19,8 V21 H4 Z M14,3 V8 H19 M8,13 H15 M8,17 H13");
        private double amount;

        public FavoriteNoteBody(string text)
        {
            ClipToBounds = true;
            icon.Width = icon.Height = 12;
            icon.Margin = default;
            summary.Classes.Add("muted");
            summary.LineHeight = 20;
            body = new TextBlock { Text = "“" + text + "”", FontSize = 13, LineHeight = 20, TextWrapping = TextWrapping.Wrap };
            Children.AddRange([icon, summary, body]);
        }

        public void Apply(double value)
        {
            amount = Motion.Unit(value);
            summary.Opacity = 1 - amount;
            body.Opacity = amount;
            InvalidateMeasure();
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var room = new Size(Math.Max(0, availableSize.Width - 41), double.PositiveInfinity);
            icon.Measure(new Size(12, 12));
            summary.Measure(room);
            body.Measure(room);
            var closed = summary.DesiredSize;
            var open = body.DesiredSize;
            return new Size(41 + closed.Width + (open.Width - closed.Width) * amount,
                11 + Math.Max(20, closed.Height + (open.Height - closed.Height) * amount));
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            icon.Arrange(new Rect(10, 9, 12, 12));
            summary.Arrange(new Rect(new Point(29, 5), summary.DesiredSize));
            body.Arrange(new Rect(new Point(29, 5), body.DesiredSize));
            return finalSize;
        }
    }

    private Button FavoriteNote(string text, List<Action<bool>> toggles)
    {
        var note = new FavoriteNoteBody(text);
        bool expanded = showFavoriteNotes;
        var button = new Button
        {
            Content = note, Padding = default, CornerRadius = new(10),
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(86, 2, 16, 8)
        };
        Avalonia.Automation.AutomationProperties.SetName(button, LauncherText.Get("备注") + " " + text);
        var motion = new Motion(note, expanded ? 1 : 0, .22, 1, note.Apply);
        void Update(bool next)
        {
            bool snap = next == expanded || !ResourceMotion;
            expanded = next;
            ToolTip.SetTip(button, LauncherText.Get(expanded ? "点击收起备注" : "点击展开备注"));
            motion.To(expanded ? 1 : 0, snap);
        }
        button.Click += (_, _) => Update(!expanded);
        toggles.Add(Update);
        Update(expanded);
        return button;
    }

    private ResourceFavoriteCompatibilityState CheckFavorite(Favorite item)
    {
        var (query, version, loader, tag, _, _, _) = favoriteFilter;
        if (!(item.Title + " " + item.Note + " " + item.Id).Contains(query, StringComparison.OrdinalIgnoreCase) ||
            tag != "" && item.Tags?.Contains(tag) != true)
            return ResourceFavoriteCompatibilityState.Mismatch;
        if (version == "" && loader == "") return ResourceFavoriteCompatibilityState.Exact;
        if (projectVersions.TryGetValue(item.Id, out var files))
            return files.Any(file => (version == "" || file.Versions.Contains(version)) &&
                (loader == "" || file.Loaders.Contains(loader)))
                ? ResourceFavoriteCompatibilityState.Exact : ResourceFavoriteCompatibilityState.Mismatch;
        if (loader != "" && !string.IsNullOrWhiteSpace(item.Loaders) && !item.Loaders.Split(" / ").Contains(loader))
            return ResourceFavoriteCompatibilityState.Mismatch;
        if (Version.TryParse(version, out var mc) && item.GameVersions?.Split(" – ") is { Length: > 0 } range &&
            Version.TryParse(range[0], out var min) && Version.TryParse(range[^1], out var max) && (mc < min || mc > max))
            return ResourceFavoriteCompatibilityState.Mismatch;
        return ResourceFavoriteCompatibilityState.Unverified;
    }

    private async Task AddFavoriteSelection(HashSet<string> ids, CancellationToken ct)
    {
        var groups = Data.Collections.Skip(1).ToArray();
        var picker = Combo(groups.Append("新建收藏夹…"));
        var name = Edit("收藏夹名称");
        name.MaxLength = ResourceFavoriteStore.MaxGroupNameLength;
        name.IsVisible = groups.Length == 0;
        picker.SelectionChanged += (_, _) => name.IsVisible = picker.SelectedIndex == groups.Length;
        if (!await ResourceDialog("添加到收藏夹", Stack(picker, name), "添加", ct)) return;
        var target = name.IsVisible ? Data.CreateFavoriteFolder(name.Text ?? "") : groups[picker.SelectedIndex];
        Data.ChangeMembership(target, ids, true);
        vm.Save();
        OpenFavorites(target);
    }

    private async Task EditFavoriteNote(Favorite item, CancellationToken ct)
    {
        var note = Edit("备注内容", item.Note);
        note.MaxLength = ResourceNoteStore.MaxLength;
        note.AcceptsReturn = true;
        note.TextWrapping = TextWrapping.Wrap;
        note.MinHeight = 80;
        note.VerticalContentAlignment = VerticalAlignment.Top;
        note.Loaded += (_, _) => { note.Focus(); note.CaretIndex = item.Note.Length; };
        if (!await ResourceDialog("编辑备注", Stack(Text(item.Title), note), "保存", ct)) return;
        Data.SetProjectNote(item.Id, note.Text);
        vm.Save();
        projectPosition = (Route.Favorites, viewer.Offset);
        vm.Redraw();
    }

    private void FavoritesPage()
    {
        var ct = Token;
        var items = FolderItems().Where(item => item.Type == Kinds[favoriteType]).ToArray();
        selectedFavorites.IntersectWith(items.Select(item => item.Id));
        var query = Edit("搜索", favoriteFilter.Query);
        var version = VersionPicker(favoriteFilter.Version, ct);
        var tags = items.SelectMany(item => item.Tags ?? []).Where(t => !string.IsNullOrWhiteSpace(t)).Distinct().ToList();
        if (favoriteFilter.Category.Length > 0 && !tags.Contains(favoriteFilter.Category)) tags.Add(favoriteFilter.Category);
        var category = Combo(tags.Prepend("全部类型"), favoriteFilter.Category);
        var loader = Combo(ProjectLoaders(favoriteType), favoriteFilter.Loader);
        loader.IsVisible = favoriteType is Route.Mod or Route.Modpack or Route.Shader;
        var fields = new Grid { ColumnDefinitions = new(loader.IsVisible ? "1.3*,*,*" : "1.3*,*"), ColumnSpacing = 8 };
        fields.Children.Add(version);
        Grid.SetColumn(category, 1);
        fields.Children.Add(category);
        if (loader.IsVisible) { Grid.SetColumn(loader, 2); fields.Children.Add(loader); }
        Action applyFilters = null!;
        var reset = Btn("重置条件", () =>
        {
            version.SelectedIndex = -1;
            version.Text = "";
            category.SelectedIndex = loader.SelectedIndex = 0;
            query.Text = "";
            applyFilters();
        });
        var options = Card(fields, Row(reset, Btn("应用筛选", () => applyFilters(), true)));
        options.IsVisible = false;
        bool filtersOpen = false;
        void Filters(bool open)
        {
            filtersOpen = open;
            Reveal(options, open);
        }
        var toggles = new List<Action<bool>>();
        var notes = new Button { Classes = { "slim" }, Content = LauncherText.Get(showFavoriteNotes ? "收起备注" : "展开备注") };
        notes.Click += (_, _) =>
        {
            showFavoriteNotes = !showFavoriteNotes;
            notes.Content = LauncherText.Get(showFavoriteNotes ? "收起备注" : "展开备注");
            foreach (var toggle in toggles) toggle(showFavoriteNotes);
        };
        notes.IsVisible = items.Any(item => !string.IsNullOrWhiteSpace(item.Note));
        var bar = SearchBar(query, () => { applyFilters(); return Task.CompletedTask; },
            Row(notes, Btn("筛选设置", () => Filters(!filtersOpen))));
        bar.Margin = new Thickness(0, 0, 0, 12);
        void Apply()
        {
            Filters(false);
            favoriteFilter = favoriteFilter with
            {
                Query = query.Text?.Trim() ?? "", Version = version.Text?.Trim() ?? "",
                Loader = loader.IsVisible && loader.SelectedIndex > 0 ? (string)loader.SelectedItem! : "",
                Category = category.SelectedIndex > 0 ? (string)category.SelectedItem! : "", Offset = 0
            };
            Render();
        }

        var visible = new Dictionary<string, CheckBox>();
        var count = Text("", 13, true);
        Action selectionChanged = null!;
        var selectPage = Symbol("M3,12 L9,18 21,5", "全选本页", () =>
        {
            selectedFavorites.UnionWith(visible.Keys);
            selectionChanged();
        });
        var batch = Symbol(Icon(Route.DownloadSettings), "批量下载", () => _ = Guard(async () =>
        {
            var game = vm.Selected;
            if (game is not { HasDataDirectory: true }) throw new IOException("请先选择目标实例。");
            if (favoriteFilter.Version != "" && game.Version != favoriteFilter.Version ||
                favoriteType == Route.Mod && favoriteFilter.Loader is not ("" or "Fabric"))
                throw new IOException("筛选条件与目标实例不匹配，请先检查版本和加载器。");
            var selected = items.Where(item => selectedFavorites.Contains(item.Id)).ToArray();
            string? world = null;
            if (favoriteType == Route.Datapack)
            {
                var worlds = DatapackWorlds(game);
                if (worlds.Length == 0) throw new IOException("当前实例没有可用存档。");
                var picker = Combo(worlds);
                if (!await ResourceDialog("选择存档", Stack(Text(game.Id), picker), "下一步", ct)) return;
                world = picker.SelectedItem as string ?? throw new IOException("请选择存档。");
            }
            await PrepareProjects(selected, game, null, true, world, ct);
        }));
        batch.IsVisible = favoriteType is Route.Mod or Route.ResourcePack or Route.Shader or Route.Datapack;
        var add = Symbol(Icon(Route.Instances), "添加到收藏夹", () => _ = Guard(() => AddFavoriteSelection([.. selectedFavorites], ct)));
        var remove = Symbol("M4,12 H20", "移出收藏夹", () =>
        {
            Data.ChangeMembership(collection, selectedFavorites, false);
            vm.Save();
            OpenFavorites(collection);
        });
        remove.IsVisible = collection != "" && collection != Data.Collections[0];
        var export = Symbol(Icon(Route.BackupSettings), "导出所选", () => _ = Guard(() =>
            Copy(FavoriteCodes.Export(items.Where(item => selectedFavorites.Contains(item.Id))))));
        var unfavorite = Symbol(Filled(LegacyBaseIcons.IconButtonDelete), "取消收藏", () => _ = Guard(async () =>
        {
            var ids = selectedFavorites.ToHashSet();
            if (!await vm.Confirm("取消收藏", $"从所有收藏夹移除 {ids.Count} 个项目？个人备注将保留。")) return;
            ct.ThrowIfCancellationRequested();
            Data.RemoveFavorites(ids);
            vm.Save();
            OpenFavorites(collection);
        }));
        var clear = Symbol("M4,4 L20,20 M4,20 L20,4", "取消选择", Clear);
        var commands = Row(count, selectPage, batch, add, remove, export, unfavorite, clear);
        commands.Spacing = 3;
        foreach (var button in commands.Children.OfType<Button>()) button.Width = button.Height = 32;
        var dock = new GlassPanel { Child = commands, Padding = new Thickness(12, 6), HorizontalAlignment = HorizontalAlignment.Center };
        dock.IsVisible = false;
        var pose = new Pose(dock);
        var slide = new Motion(dock, 0, .27, .9, value =>
        {
            dock.IsVisible = value > 0;
            pose.Apply(value, 12 * (1 - value));
        });
        bool selecting = false;
        void Clear() { selectedFavorites.Clear(); selectionChanged(); }
        void UpdateSelection()
        {
            int total = selectedFavorites.Count;
            count.Text = LauncherText.Format("已选 {0} 项", total);
            selectPage.IsEnabled = visible.Keys.Any(id => !selectedFavorites.Contains(id));
            foreach (var (id, check) in visible) check.IsChecked = selectedFavorites.Contains(id);
            if (selecting == (total > 0)) return;
            selecting = total > 0;
            dock.IsHitTestVisible = selecting;
            slide.To(selecting ? 1 : 0, !ResourceMotion);
        }
        escapeAction = () =>
        {
            if (filtersOpen) { Filters(false); return true; }
            if (!selecting) return false;
            Clear();
            return true;
        };
        ProjectListFrame(bar, options, dock);
        var cards = body;
        var list = viewer;
        selectionChanged = UpdateSelection;
        applyFilters = Apply;
        void Render()
        {
            if (ct.IsCancellationRequested) return;
            var hits = items.Select(item => (Item: item, State: CheckFavorite(item)))
                .Where(hit => hit.State != ResourceFavoriteCompatibilityState.Mismatch)
                .OrderBy(hit => hit.State == ResourceFavoriteCompatibilityState.Unverified).ToArray();
            selectedFavorites.IntersectWith(hits.Select(hit => hit.Item.Id));
            var size = favoriteFilter.Size;
            int page = Math.Clamp(favoriteFilter.Offset / size, 0, Math.Max(0, hits.Length - 1) / size);
            favoriteFilter = favoriteFilter with { Offset = page * size };
            cards.Children.Clear();
            visible.Clear();
            toggles.Clear();
            list.Offset = default;
            foreach (var (item, state) in hits.Skip(page * size).Take(size))
            {
                var check = new CheckBox { IsChecked = selectedFavorites.Contains(item.Id), VerticalAlignment = VerticalAlignment.Center,
                    Width = 28, MinHeight = 52, Margin = new Thickness(6, 0, 0, 0) };
                visible[item.Id] = check;
                Avalonia.Automation.AutomationProperties.SetName(check, "选择 " + item.Title);
                check.IsCheckedChanged += (_, _) =>
                {
                    if (check.IsChecked == true ? selectedFavorites.Add(item.Id) : selectedFavorites.Remove(item.Id)) UpdateSelection();
                };
                var edit = Symbol(Filled(LegacyBaseIcons.IconButtonEdit), "编辑备注", () => _ = Guard(() => EditFavoriteNote(item, ct)));
                var line = Pair(ProjectRow(item, ct, favoriteFilter.Version == "", favoriteFilter.Loader == "", true,
                    unverified: state == ResourceFavoriteCompatibilityState.Unverified), edit);
                line.ColumnSpacing = 0;
                cards.Children.Add(ResourceBand(Leading(check, line, 0), check));
                if (item.Note.Length > 0) cards.Children.Add(FavoriteNote(item.Note, toggles));
            }
            UpdateSelection();
            if (hits.Length == 0)
            {
                var glyph = Glyph(Icon(Route.Favorites));
                glyph.Width = glyph.Height = 38;
                glyph.HorizontalAlignment = HorizontalAlignment.Center;
                var empty = Stack(glyph, Text(Data.Favorites.Count == 0 ? "还没有收藏。点击资源项目旁的收藏按钮即可添加。" :
                    items.Length == 0 ? "此收藏夹暂无当前类型的资源。" : "没有符合当前筛选条件的收藏。"));
                empty.Margin = new Thickness(15, 70, 15, 0);
                empty.HorizontalAlignment = HorizontalAlignment.Center;
                cards.Children.Add(empty);
                return;
            }
            void Page(int next) { favoriteFilter = favoriteFilter with { Offset = next * size }; Render(); }
            var prev = Symbol("M17,3 L8,12 17,21", "上一页", () => Page(page - 1));
            var nextPage = Symbol("M7,3 L16,12 7,21", "下一页", () => Page(page + 1));
            prev.IsEnabled = page > 0;
            nextPage.IsEnabled = (page + 1) * size < hits.Length;
            var sizes = Combo(["15", "30", "50"], size.ToString());
            sizes.Width = 70;
            sizes.SelectionChanged += (_, _) =>
            {
                if (sizes.SelectedItem is not string value) return;
                favoriteFilter = favoriteFilter with { Size = int.Parse(value) };
                Render();
            };
            var pager = Row(prev, Text($"{page + 1} / {(hits.Length + size - 1) / size}"), nextPage, sizes);
            pager.Margin = new Thickness(14, 10);
            cards.Children.Add(pager);
        }
        query.TextChanged += (_, _) =>
        {
            var next = query.Text?.Trim() ?? "";
            if (ct.IsCancellationRequested || next == favoriteFilter.Query) return;
            favoriteFilter = favoriteFilter with { Query = next, Offset = 0 };
            Render();
        };
        Render();
        if (projectPosition is not { Page: Route.Favorites } position) return;
        projectPosition = null;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (!ct.IsCancellationRequested) list.Offset = position.Offset;
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }
}

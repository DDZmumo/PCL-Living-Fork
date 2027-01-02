// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Markup.Xaml.MarkupExtensions;
using PCLCS;
using PCLLF.Desktop.Backend;
using static PCLLF.Modern.WorkspaceControls;
using static PCLLF.Modern.ResourcePages;

namespace PCLLF.Modern;

internal sealed partial class DownloadPages : WorkspacePage
{
    private bool showFavoriteNotes = true;

    // Like GlassFavoriteNote, measure the two labels at their final widths. Only
    // the capsule changes size, so wrapped text never reflows during a toggle.
    private sealed class FavoriteNoteBody : Panel
    {
        private readonly TextBlock summary = SingleLine("备注", 13);
        private readonly TextBlock body;
        private readonly Avalonia.Controls.Shapes.Path icon = Glyph("M4,3 H14 L19,8 V21 H4 Z M14,3 V8 H19 M8,13 H15 M8,17 H13");
        private double amount;

        public FavoriteNoteBody(string text)
        {
            ClipToBounds = true;
            icon.Width = icon.Height = 12;
            icon.Margin = default;
            icon.StrokeThickness = 1.4;
            icon.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, new DynamicResourceExtension("GlassAccent"));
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
        button.Bind(Button.BackgroundProperty, new DynamicResourceExtension("Picked"));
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
        if (favoriteFilter.Sources != ResourcePlatforms.Any &&
            favoriteFilter.Sources != CatalogIdentity.Parse(item.Id).Platform)
            return ResourceFavoriteCompatibilityState.Mismatch;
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

    internal void FavoritesPage()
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
        query.Name = "ResourceSearchInput";
        findVersion = () => { query.Focus(); query.SelectAll(); };
        var toggles = new List<Action<bool>>();
        var notes = new Button { Classes = { "slim" }, Content = LauncherText.Get(showFavoriteNotes ? "收起备注" : "展开备注") };
        notes.Click += (_, _) =>
        {
            showFavoriteNotes = !showFavoriteNotes;
            notes.Content = LauncherText.Get(showFavoriteNotes ? "收起备注" : "展开备注");
            foreach (var toggle in toggles) toggle(showFavoriteNotes);
        };
        ToolTip.SetTip(notes, LauncherText.Get("展开或收起本页所有收藏的备注"));
        Func<Task> submit = null!;
        Action clear = null!;
        var source = ProviderPicker(favoriteFilter.Sources);
        ProjectFilters(query, version, category, loader, source, () => submit(), notes, () =>
        {
            if (selectedFavorites.Count == 0) return false;
            clear();
            return true;
        });
        Task Apply()
        {
            favoriteFilter = favoriteFilter with
            {
                Sources = SelectedProvider(source),
                Query = query.Text?.Trim() ?? "", Version = version.Text?.Trim() ?? "",
                Loader = loader.IsVisible && loader.SelectedIndex > 0 ? (string)loader.SelectedItem! : "",
                Category = category.SelectedIndex > 0 ? (string)category.SelectedItem! : "", Offset = 0
            };
            Render();
            return Task.CompletedTask;
        }

        var visible = new Dictionary<string, CheckBox>();
        var dock = new ResourceDock(this, "项目");
        Button selectPage = null!;
        selectPage = dock.Command("全选本页", Filled(LegacyBaseIcons.IconButtonCheck), () =>
        {
            selectedFavorites.UnionWith(visible.Keys);
            UpdateSelection();
            return Task.CompletedTask;
        });
        var batch = dock.Command("批量下载", Filled(PCL.GlassSidebarIcons.Download), async () =>
        {
            var game = vm.Selected;
            if (game is not { HasDataDirectory: true }) throw new IOException("请先选择目标实例。");
            if (favoriteFilter.Version != "" && game.Version != favoriteFilter.Version ||
                favoriteType == Route.Mod && favoriteFilter.Loader != "" && !favoriteFilter.Loader.Equals(game.LoaderName, StringComparison.OrdinalIgnoreCase))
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
        });
        batch.IsVisible = favoriteType is Route.Mod or Route.ResourcePack or Route.Shader or Route.Datapack;
        dock.Command("添加到收藏夹", Filled(LegacyBaseIcons.IconButtonOpen), () => AddFavoriteSelection([.. selectedFavorites], ct));
        var remove = dock.Command("移出收藏夹", Filled(WorkbenchIcons.DisableIcon), () =>
        {
            Data.ChangeMembership(collection, selectedFavorites, false);
            vm.Save();
            OpenFavorites(collection);
            return Task.CompletedTask;
        });
        remove.IsVisible = collection != "" && collection != Data.Collections[0];
        dock.Command("导出所选", Filled(LegacyBaseIcons.IconButtonSave), () =>
            Copy(FavoriteCodes.Export(items.Where(item => selectedFavorites.Contains(item.Id)))));
        var unfavorite = dock.Command("取消收藏", Filled(LegacyBaseIcons.IconButtonDelete), async () =>
        {
            var ids = selectedFavorites.ToHashSet();
            if (!await vm.Confirm("取消收藏", $"从所有收藏夹移除 {ids.Count} 个项目？个人备注将保留。")) return;
            ct.ThrowIfCancellationRequested();
            Data.RemoveFavorites(ids);
            vm.Save();
            OpenFavorites(collection);
        });
        unfavorite.Bind(Button.ForegroundProperty, new DynamicResourceExtension("DangerInk"));
        ToolTip.SetTip(unfavorite, LauncherText.Get("取消收藏会从所有收藏夹移除"));
        dock.Cancel(Clear);
        void Clear() { selectedFavorites.Clear(); UpdateSelection(); }
        void UpdateSelection()
        {
            selectPage.IsEnabled = visible.Keys.Any(id => !selectedFavorites.Contains(id));
            foreach (var (id, check) in visible) check.IsChecked = selectedFavorites.Contains(id);
            dock.Show(selectedFavorites.Count);
        }
        var cards = body;
        var list = viewer;
        submit = Apply;
        clear = Clear;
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
                var check = ResourceCheck(item.Title);
                check.Height = 52;
                check.Margin = new Thickness(6, 0, 0, 0);
                check.IsChecked = selectedFavorites.Contains(item.Id);
                visible[item.Id] = check;
                check.IsCheckedChanged += (_, _) =>
                {
                    if (check.IsChecked == true ? selectedFavorites.Add(item.Id) : selectedFavorites.Remove(item.Id)) UpdateSelection();
                };
                var edit = Symbol(Filled(LegacyBaseIcons.IconButtonEdit), "编辑备注", () => _ = Guard(() => EditFavoriteNote(item, ct)));
                var line = Pair(ProjectRow(item, ct, favoriteFilter.Version == "", favoriteFilter.Loader == "", true,
                    unverified: state == ResourceFavoriteCompatibilityState.Unverified), edit);
                line.ColumnSpacing = 0;
                cards.Children.Add(Pages.Resources.ResourceBand(Leading(check, line, 0)));
                if (item.Note.Length > 0) cards.Children.Add(FavoriteNote(item.Note, toggles));
            }
            notes.IsVisible = toggles.Count > 0;
            UpdateSelection();
            if (hits.Length == 0)
            {
                var message = Data.Favorites.Count == 0 ? "还没有收藏。点击资源项目旁的收藏按钮即可添加。" :
                    items.Length == 0 ? "此收藏夹暂无当前类型的资源。" : "没有符合当前筛选条件的收藏。";
                cards.Children.Add(ResourceStatus(message, 48, true, empty: true));
                return;
            }
            void Page(int step)
            {
                favoriteFilter = favoriteFilter with { Offset = step == 0 ? 0 : (page + step) * size };
                Render();
            }
            var (pager, sizes, number, first, prev, next) = ProjectPager(size, Page);
            first.IsEnabled = page > 1;
            prev.IsEnabled = page > 0;
            next.IsEnabled = (page + 1) * size < hits.Length;
            number.Text = (page + 1).ToString();
            ToolTip.SetTip(number, $"{page + 1} / {(hits.Length + size - 1) / size}");
            sizes.SelectionChanged += (_, _) =>
            {
                if (sizes.SelectedIndex < 0 || ProjectPageSizes[sizes.SelectedIndex] == size) return;
                favoriteFilter = favoriteFilter with { Size = ProjectPageSizes[sizes.SelectedIndex] };
                Render();
            };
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

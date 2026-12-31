// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private static string[] ProjectLoaders(Route page) => page == Route.Shader
        ? ["全部加载器", "Iris", "OptiFine", "Canvas"]
        : ["全部加载器", "Fabric", "Forge", "NeoForge", "Quilt"];

    private string[]? browserVersions;
    private ComboBox VersionPicker(string current, CancellationToken ct)
    {
        var local = vm.Versions.Select(game => game.Version).Prepend(current)
            .Where(version => !string.IsNullOrWhiteSpace(version)).Distinct().ToArray();
        var choices = new System.Collections.ObjectModel.ObservableCollection<string>(local.Concat(browserVersions ?? []).Distinct());
        var field = new ComboBox
        {
            IsEditable = true, ItemsSource = choices, Text = current, PlaceholderText = "全部版本",
            MaxDropDownHeight = 260, HorizontalAlignment = HorizontalAlignment.Stretch
        };
        Avalonia.Automation.AutomationProperties.SetName(field, "Minecraft 版本");
        bool loading = false;
        field.DropDownOpened += async (_, _) =>
        {
            if (loading || browserVersions != null || ct.IsCancellationRequested) return;
            loading = true;
            try
            {
                var versions = await Downloads.BrowseVersions(ct);
                ct.ThrowIfCancellationRequested();
                browserVersions = versions.Where(row => row.Channel == Channel.Stable).Select(row => row.Id).Distinct().ToArray();
                foreach (var id in browserVersions.Except(local)) choices.Add(id);
            }
            catch (Exception) when (ct.IsCancellationRequested) { }
            catch (Exception) { vm.Notify("版本列表暂不可用，可直接输入版本号。"); }
            finally { loading = false; }
        };
        return field;
    }

    private void ProjectListFrame(Control bar, Control options, Control? dock = null)
    {
        // Keep the query, filters and selection controls outside the scrolling rows.
        var host = documentHost;
        host.Children.Clear();
        host.RowDefinitions = new("Auto,Auto,*,Auto");
        host.Children.Add(bar);
        Grid.SetRow(options, 1);
        host.Children.Add(options);
        var plate = new GlassPanel { Margin = new Thickness(4), CornerRadius = new(18), IsHitTestVisible = false,
            Edge = false, Effect = Data.VisualMode == 2 ? null : new Avalonia.Media.BlurEffect { Radius = 10 } };
        Grid.SetRow(plate, 2);
        host.Children.Add(plate);
        Grid.SetRow(viewer, 2);
        viewer.AllowAutoHide = false;
        viewer.Margin = new Thickness(6, 4, 2, 4);
        host.Children.Add(viewer);
        body.Margin = new Thickness(0, 0, 2, 0);
        body.Spacing = 0;
        if (dock == null) return;
        Grid.SetRow(dock, 3);
        host.Children.Add(dock);
    }

    private void SearchPage()
    {
        var page = vm.Page;
        var ct = Token;
        var restore = projectPosition;
        projectPosition = null;
        var applied = queries.GetValueOrDefault(page) ?? new ProjectSearch();
        var query = Edit("搜索", applied.Query);
        query.Name = "ResourceSearchInput";
        findVersion = () => { query.Focus(); query.SelectAll(); };
        if (page == Route.Map)
        {
            Task BrowseMaps()
            {
                string keyword = Uri.EscapeDataString(query.Text?.Trim() ?? "");
                Visit("https://www.curseforge.com/minecraft/search?class=worlds&search=" + keyword);
                return Task.CompletedTask;
            }
            body.Children.Add(SearchBar(query, BrowseMaps));
            Add(Card(Leading(Glyph(Icon(page)), Caption("地图", "在 CurseForge 搜索地图，下载后可在存档管理中导入 ZIP 文件。")),
                Row(AsyncBtn("浏览地图", BrowseMaps), Nav("管理存档", Route.Saves))));
            return;
        }

        var version = VersionPicker(applied.Version, ct);
        var source = Surface(SingleLine("Modrinth", 13), "Field");
        source.Padding = new Thickness(12, 0);
        source.Height = 38;
        var categories = new[] { "" }.Concat(Catalog.Tags.Keys).ToArray();
        var type = Combo(categories.Select(k => k == "" ? "全部" : Catalog.Tags[k]),
            Catalog.Tags.GetValueOrDefault(applied.Category, "全部"));
        bool loaderFilter = page is Route.Mod or Route.Modpack or Route.Shader;
        var loader = Combo(ProjectLoaders(page), applied.Loader);
        var fields = new UniformGrid { Columns = 2 };
        void Field(string label, Control field)
        {
            Avalonia.Automation.AutomationProperties.SetName(field, label);
            var panel = Stack(Text(label, 13), field);
            panel.Spacing = 6;
            panel.Margin = new Thickness(0, 0, 12, 12);
            fields.Children.Add(panel);
        }
        Field("版本", version);
        Field("来源", source);
        Field("类型", type);
        if (loaderFilter) Field("加载器", loader);
        Func<bool, Task> apply = null!;
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        actions.Children.Add(Btn("重置条件", () =>
        {
            version.SelectedIndex = -1;
            version.Text = "";
            type.SelectedIndex = loader.SelectedIndex = 0;
            query.Text = "";
        }));
        actions.Children.Add(AsyncBtn("应用筛选", () => apply(true), true));
        if (page == Route.Modpack)
            actions.Children.Insert(0, AsyncBtn("安装已有整合包", async () =>
            {
                var root = vm.Root;
                if (await Pick("选择 Modrinth 整合包", "*.mrpack", "*.zip") is { } path)
                    await ImportPack(root, Path.GetFileNameWithoutExtension(path), path);
            }));
        foreach (var action in actions.Children) action.Margin = new Thickness(8, 2, 0, 2);
        var filterBody = Stack(fields, actions);
        filterBody.Spacing = 0;
        filterBody.Margin = new Thickness(14, 12);
        var filterScroll = Scroll(filterBody);
        var options = new GlassPanel { Name = "ResourceFilterPanel", Child = filterScroll, ClipToBounds = true,
            IsVisible = false, Height = 0, CornerRadius = new(10) };
        var host = documentHost;
        bool opened = false;
        double filterHeight = 0, position = 0;
        void ApplyFilterPose(double value)
        {
            position = Motion.Unit(value);
            options.Height = filterHeight * position;
            options.Opacity = position;
            options.IsVisible = opened || position > .001;
            options.Margin = new Thickness(0, 0, 0, 18 * position);
            filterScroll.VerticalScrollBarVisibility = opened && position > .999
                ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden;
        }
        void MeasureFilter()
        {
            filterBody.Measure(new Size(Math.Max(160, host.Bounds.Width - 2), double.PositiveInfinity));
            filterHeight = Math.Min(filterBody.DesiredSize.Height + 2, Math.Max(72, host.Bounds.Height - 156));
            ApplyFilterPose(position);
        }
        var slide = new Motion(options, 0, .28, 1, ApplyFilterPose);
        var filters = Btn("筛选设置", () => Filters(!opened));
        filters.Name = "ResourceFilterButton";
        filters.Height = 32;
        void Filters(bool open)
        {
            opened = open;
            options.IsHitTestVisible = open;
            options.IsEnabled = open;
            if (open) { options.IsVisible = true; MeasureFilter(); }
            slide.To(open ? 1 : 0, !Data.Motion || Data.VisualMode == 2);
        }
        host.SizeChanged += (_, _) => { if (opened) MeasureFilter(); };
        escapeAction = () => { if (!opened) return false; Filters(false); filters.Focus(); return true; };
        var bar = SearchBar(query, () => apply(!string.IsNullOrEmpty(query.Text)), filters);
        bar.Margin = new Thickness(0, 0, 0, 18);
        version.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || version.IsDropDownOpen) return;
            e.Handled = true;
            _ = Guard(() => apply(true));
        };

        var list = viewer;
        var results = body;
        ProjectListFrame(bar, options);

        var sorting = Combo(["相关性", "下载量", "关注数", "最新发布", "最近更新"]);
        sorting.SelectedIndex = applied.Order;
        sorting.Width = 106;
        var sizes = Combo(["15", "30", "50"], applied.Size.ToString());
        sizes.Width = 70;
        var number = Text("1");
        Action<int> paginate = null!;
        var first = Symbol("M19,3 L10,12 19,21 M10,3 L1,12 10,21", "第一页", () => paginate(0));
        var prev = Symbol("M17,3 L8,12 17,21", "上一页", () => paginate(applied.Offset - applied.Size));
        var next = Symbol("M7,3 L16,12 7,21", "下一页", () => paginate(applied.Offset + applied.Size));
        foreach (var arrow in new[] { first, prev, next })
        {
            arrow.Width = arrow.Height = 32;
            if (arrow.Content is Control shape) shape.Width = shape.Height = 13;
        }
        var pager = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
        var navigation = Row(first, prev, number, next);
        foreach (var control in new Control[] { sorting, navigation, sizes })
        {
            control.Margin = new Thickness(4, 2);
            pager.Children.Add(control);
        }
        ToolTip.SetTip(sorting, "排序方式");
        ToolTip.SetTip(sizes, "每页数量");
        pager.Margin = new Thickness(8, 12, 0, 10);
        CancellationTokenSource? running = null;
        apply = Apply;
        paginate = offset => _ = Search(applied with { Offset = Math.Max(0, offset) });
        sizes.SelectionChanged += (_, _) =>
        {
            if (sizes.SelectedItem is not string value || !int.TryParse(value, out var size) || size == applied.Size) return;
            _ = Search(applied with { Size = size, Offset = applied.Offset / size * size });
        };
        sorting.SelectionChanged += (_, _) =>
        {
            if (sorting.SelectedIndex >= 0 && sorting.SelectedIndex != applied.Order)
                _ = Search(applied with { Order = sorting.SelectedIndex, Offset = 0 });
        };

        Task Apply(bool closeFilters)
        {
            if (closeFilters) Filters(false);
            return Search(applied with
            {
                Query = query.Text?.Trim() ?? "", Version = version.Text?.Trim() ?? "", Offset = 0,
                Loader = loader.SelectedIndex > 0 ? (string)loader.SelectedItem! : "",
                Category = categories[Math.Max(0, type.SelectedIndex)]
            });
        }

        async Task Search(ProjectSearch search, bool reuse = false)
        {
            if (ct.IsCancellationRequested) return;
            running?.Cancel();
            running?.Dispose();
            var request = CancellationTokenSource.CreateLinkedTokenSource(ct);
            running = request;
            var token = request.Token;
            applied = queries[page] = search;
            var offset = search.Offset;
            number.Text = (offset / search.Size + 1).ToString();
            first.IsEnabled = prev.IsEnabled = offset > 0;
            next.IsEnabled = false;
            list.Offset = default;
            var busy = ResourceStatus("正在搜索…", 44, true);
            await LoadInto(results, async () =>
            {
                var rows = reuse && cached.TryGetValue(page, out var prior) && prior.Filter == search ? prior.Results :
                    await Catalog.Search(Kinds[page], search.Query, search.Version, offset, token, search.Order,
                        search.Loader, search.Category, search.Size);
                token.ThrowIfCancellationRequested();
                cached[page] = (search, rows);
                next.IsEnabled = offset + search.Size < rows.Total;
                ToolTip.SetTip(number, $"第 {offset / search.Size + 1} 页，共 {rows.Total} 项");
                List<Control> cards = [];
                foreach (var item in rows.Hits)
                    cards.Add(ProjectRow(item, token, search.Version == "", search.Loader == ""));
                if (cards.Count == 0)
                {
                    cards.Add(ResourceStatus("没有符合条件的结果", 48, true, empty: true));
                    if (offset == 0) return cards.ToArray();
                }
                else if (!reuse || restore == null) Cascade(cards);
                cards.Add(pager);
                return cards.ToArray();
            }, token, busy, (message, retry) => ResourceStatus(message, 48, true, retry));
            if (reuse && restore is { } prior && prior.Page == page && !token.IsCancellationRequested)
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (!token.IsCancellationRequested) list.Offset = prior.Offset;
                }, Avalonia.Threading.DispatcherPriority.Loaded);
        }
        host.DetachedFromVisualTree += (_, _) => { running?.Cancel(); running?.Dispose(); running = null; };
        _ = Search(applied, true);
    }
}

// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private void SearchPage()
    {
        var page = vm.Page;
        var ct = Token;
        var restore = projectPosition;
        projectPosition = null;
        var applied = queries.GetValueOrDefault(page) ?? new ProjectSearch();
        var query = Edit("搜索", applied.Query);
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

        var version = Edit("全部 (也可自行输入)", applied.Version);
        var source = Combo(["Modrinth"]);
        var categories = new[] { "" }.Concat(Catalog.Tags.Keys).ToArray();
        var type = Combo(categories.Select(k => k == "" ? "全部" : Catalog.Tags[k]),
            Catalog.Tags.GetValueOrDefault(applied.Category, "全部"));
        bool loaderFilter = page is Route.Mod or Route.Modpack or Route.Shader;
        string[] loaders = page == Route.Shader ? ["全部", "Iris", "OptiFine", "Canvas"] : ["全部", "Fabric", "Forge", "NeoForge", "Quilt"];
        var loader = Combo(loaders, applied.Loader);
        var fields = new Grid { ColumnDefinitions = new(loaderFilter ? "1.4*,*,*,*" : "1.4*,*,*"), ColumnSpacing = 10 };
        void Field(string label, Control field)
        {
            var panel = Stack(Hint(label), field);
            panel.Spacing = 5;
            Grid.SetColumn(panel, fields.Children.Count);
            fields.Children.Add(panel);
        }
        Field("版本", version);
        Field("来源", source);
        Field("类型", type);
        if (loaderFilter) Field("加载器", loader);
        Func<Task> apply = null!;
        var actions = Row(Btn("重置条件", () =>
        {
            version.Text = "";
            type.SelectedIndex = loader.SelectedIndex = 0;
            query.Text = "";
        }), AsyncBtn("应用筛选", () => apply(), true));
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        if (page == Route.Modpack)
            actions.Children.Insert(0, AsyncBtn("安装已有整合包", async () =>
            {
                if (await Pick("选择整合包", "*.mrpack") is { } path)
                    await ImportPack(vm.Root, Path.GetFileNameWithoutExtension(path), path);
            }));
        var options = Card(fields, actions);
        options.ClipToBounds = true;
        options.IsVisible = false;
        options.Height = 0;
        var slide = new Motion(options, 0, .28, .96, v =>
        {
            options.Height = Math.Max(0, v) * 142;
            options.Opacity = Motion.Unit(v * 1.5);
            options.IsVisible = v > 0;
        });
        bool opened = false;
        void Filters(bool open)
        {
            opened = open;
            if (open) options.IsVisible = true;
            slide.To(open ? 1 : 0, !Data.Motion);
        }
        escapeAction = () => { if (!opened) return false; Filters(false); return true; };
        var filters = Btn("筛选设置", () => Filters(!opened));
        filters.Height = 32;
        var bar = SearchBar(query, () => apply(), filters);
        bar.Margin = new Thickness(0, 0, 0, 18);
        Enter(version, () => apply());

        // Only the results and their pagination scroll. The search and filter area stays above the frosted list.
        var host = documentHost;
        var list = viewer;
        var results = body;
        host.Children.Clear();
        host.RowDefinitions = new("Auto,Auto,*");
        host.Children.Add(bar);
        Grid.SetRow(options, 1);
        host.Children.Add(options);
        var plate = new GlassPanel { Margin = new Thickness(4), CornerRadius = new(18), IsHitTestVisible = false,
            Edge = false, Effect = Data.VisualMode == 2 ? null : new Avalonia.Media.BlurEffect { Radius = 10 } };
        Grid.SetRow(plate, 2);
        host.Children.Add(plate);
        Grid.SetRow(list, 2);
        list.AllowAutoHide = false;
        list.Margin = new Thickness(6, 4, 2, 4);
        host.Children.Add(list);
        results.Margin = new Thickness(0, 0, 2, 0);
        results.Spacing = 0;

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
        var pager = Row(sorting, first, prev, number, next, sizes);
        ToolTip.SetTip(sizes, "每页数量");
        pager.Margin = new Thickness(8, 12, 0, 10);
        CancellationTokenSource? running = null;
        apply = Apply;
        paginate = offset => _ = Search(applied with { Offset = Math.Max(0, offset) });
        sizes.SelectionChanged += (_, _) => _ = Search(applied with { Size = int.Parse((string)sizes.SelectedItem!), Offset = 0 });
        sorting.SelectionChanged += (_, _) => _ = Search(applied with { Order = sorting.SelectedIndex, Offset = 0 });

        Task Apply()
        {
            Filters(false);
            return Search(applied with
            {
                Query = query.Text?.Trim() ?? "", Version = version.Text?.Trim() ?? "", Offset = 0,
                Loader = loader.SelectedIndex > 0 ? (string)loader.SelectedItem! : "",
                Category = categories[Math.Max(0, type.SelectedIndex)]
            });
        }

        async Task Search(ProjectSearch search, bool reuse = false)
        {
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
            var busy = Stack(new ProgressBar { IsIndeterminate = true, Width = 138, Height = 3 }, Text("正在搜索…", 13));
            busy.HorizontalAlignment = HorizontalAlignment.Center;
            busy.Margin = new Thickness(0, 80, 0, 0);
            await LoadInto(results, async () =>
            {
                var rows = reuse && cached.TryGetValue(page, out var prior) && prior.Filter == search ? prior.Results :
                    await Catalog.Search(Kinds[page], search.Query, search.Version, offset, token, search.Order,
                        search.Loader, search.Category, search.Size);
                token.ThrowIfCancellationRequested();
                cached[page] = (search, rows);
                next.IsEnabled = offset + search.Size < rows.Total;
                List<Control> cards = [];
                foreach (var item in rows.Hits)
                    cards.Add(ProjectRow(item, token, search.Version == "", search.Loader == ""));
                if (cards.Count == 0) cards.Add(Hint("没有找到符合条件的资源。"));
                cards.Add(pager);
                return cards.ToArray();
            }, token, busy);
            if (reuse && restore is { } prior && prior.Page == page && !token.IsCancellationRequested)
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (!token.IsCancellationRequested) list.Offset = prior.Offset;
                }, Avalonia.Threading.DispatcherPriority.Loaded);
        }
        host.DetachedFromVisualTree += (_, _) => { running?.Dispose(); running = null; };
        _ = Search(applied, true);
    }
}

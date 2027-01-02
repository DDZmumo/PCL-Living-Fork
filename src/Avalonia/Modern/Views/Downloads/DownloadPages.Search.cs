// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using PCLCS;
using PCLLF.Desktop.Backend;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class DownloadPages : WorkspacePage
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

    private void ProjectListFrame(Control bar, Control options)
    {
        // Keep the query, filters and selection controls outside the scrolling rows.
        var host = documentHost;
        host.Children.Clear();
        // Leave documentHost as one overlay plane for the shared floating selection dock.
        var frame = new Grid { RowDefinitions = new("Auto,Auto,*") };
        host.Children.Add(frame);
        frame.Children.Add(bar);
        Grid.SetRow(options, 1);
        frame.Children.Add(options);
        var plate = new GlassPanel { Margin = new Thickness(4), CornerRadius = new(18), IsHitTestVisible = false,
            Edge = false, Effect = Data.VisualMode == 2 ? null : new Avalonia.Media.BlurEffect { Radius = 10 } };
        var results = new Grid { Name = "ResourceResultsPlate", ClipToBounds = true, Children = { plate, viewer } };
        Grid.SetRow(results, 2);
        frame.Children.Add(results);
        viewer.AllowAutoHide = false;
        viewer.Margin = new Thickness(6, 4, 2, 4);
        body.Margin = new Thickness(0, 0, 2, 0);
        body.Spacing = 0;
    }

    internal void SearchPage()
    {
        var page = vm.Page;
        var ct = Token;
        var restore = projectPosition;
        projectPosition = null;
        var applied = queries.GetValueOrDefault(page) ?? new ProjectSearch();
        var query = Edit("搜索", applied.Query);
        query.Name = "ResourceSearchInput";
        findVersion = () => { query.Focus(); query.SelectAll(); };
        if (page == Route.Map && !Catalog.CurseForgeAvailable)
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

        if (page == Route.Map) applied = applied with { Sources = ResourcePlatforms.CurseForge };
        var source = ProviderPicker(applied.Sources);
        source.IsEnabled = page != Route.Map;
        var version = VersionPicker(applied.Version, ct);
        var categories = new[] { "" }.Concat(Catalog.Tags.Keys).ToArray();
        var type = Combo(categories.Select(k => k == "" ? "全部" : Catalog.Tags[k]),
            Catalog.Tags.GetValueOrDefault(applied.Category, "全部"));
        var loader = Combo(ProjectLoaders(page), applied.Loader);
        loader.IsVisible = page is Route.Mod or Route.Modpack or Route.Shader;
        var host = documentHost;
        var list = viewer;
        var results = body;
        var sorting = Combo(["相关性", "下载量", "关注数 / 评分", "最新发布", "最近更新"]);
        sorting.SelectedIndex = applied.Order;
        sorting.Width = 106;
        Action<int> navigate = null!;
        var (pager, sizes, number, first, prev, next) = ProjectPager(applied.Size, step => navigate(step), sorting);
        CancellationTokenSource? running = null;
        navigate = step => _ = Search(applied with { Offset = step == 0 ? 0 : Math.Max(0, applied.Offset + step * applied.Size) });
        void UpdateFilters()
        {
            var onlyModrinth = SelectedProvider(source) == ResourcePlatforms.Modrinth;
            type.IsEnabled = onlyModrinth;
            if (!onlyModrinth) type.SelectedIndex = 0;
            if (page == Route.Shader)
            {
                loader.IsEnabled = onlyModrinth;
                if (!onlyModrinth) loader.SelectedIndex = 0;
            }
        }
        source.SelectionChanged += (_, _) => UpdateFilters();
        UpdateFilters();
        ProjectFilters(query, version, type, loader, source, Apply);
        sizes.SelectionChanged += (_, _) =>
        {
            if (sizes.SelectedIndex < 0) return;
            int size = ProjectPageSizes[sizes.SelectedIndex];
            if (size == applied.Size) return;
            _ = Search(applied with { Size = size, Offset = applied.Offset / size * size });
        };
        sorting.SelectionChanged += (_, _) =>
        {
            if (sorting.SelectedIndex >= 0 && sorting.SelectedIndex != applied.Order)
                _ = Search(applied with { Order = sorting.SelectedIndex, Offset = 0 });
        };

        Task Apply() => Search(applied with
        {
            Query = query.Text?.Trim() ?? "", Version = version.Text?.Trim() ?? "", Offset = 0,
            Loader = loader.SelectedIndex > 0 ? (string)loader.SelectedItem! : "",
            Category = categories[Math.Max(0, type.SelectedIndex)], Sources = SelectedProvider(source)
        });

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
            first.IsEnabled = offset > search.Size;
            prev.IsEnabled = offset > 0;
            next.IsEnabled = false;
            list.Offset = default;
            var busy = ResourceStatus("正在搜索…", 44, true);
            await LoadInto(results, async () =>
            {
                var rows = reuse && cached.TryGetValue(page, out var prior) && prior.Filter == search ? prior.Results :
                    await Catalog.Search(Kinds[page], search.Query, search.Version, offset, token, search.Order,
                        search.Loader, search.Category, search.Size, search.Sources);
                token.ThrowIfCancellationRequested();
                cached[page] = (search, rows);
                next.IsEnabled = offset + search.Size < rows.Total;
                ToolTip.SetTip(number, $"第 {offset / search.Size + 1} 页，共 {rows.Total} 项");
                List<Control> cards = [];
                foreach (var item in rows.Hits)
                    cards.Add(Pages.Resources.ResourceBand(ProjectRow(item, token, search.Version == "", search.Loader == "")));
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

    private static ComboBox ProviderPicker(ResourcePlatforms current)
    {
        var box = Combo(["Modrinth", "CurseForge", "全部平台"]);
        box.SelectedIndex = current switch { ResourcePlatforms.Any => 2, ResourcePlatforms.CurseForge => 1, _ => 0 };
        return box;
    }

    private static ResourcePlatforms SelectedProvider(ComboBox control) => control.SelectedIndex switch
    {
        2 => ResourcePlatforms.Any, 1 => ResourcePlatforms.CurseForge, _ => ResourcePlatforms.Modrinth
    };

    private void ProjectFilters(TextBox query, ComboBox version, ComboBox type, ComboBox loader, ComboBox source,
        Func<Task> apply, Button? notes = null, Func<bool>? escape = null)
    {
        var fields = new UniformGrid { Columns = 2 };
        void Field(string label, Control field)
        {
            AutomationProperties.SetName(field, LauncherText.Get(label));
            var panel = Stack(Text(label, 13), field);
            panel.Spacing = 6;
            panel.Margin = new Thickness(0, 0, 12, 12);
            fields.Children.Add(panel);
        }
        Field("版本", version);
        Field("来源", source);
        Field("类型", type);
        if (loader.IsVisible) Field("加载器", loader);
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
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
        actions.Children.Add(Btn("重置条件", () =>
        {
            version.SelectedIndex = -1;
            version.Text = "";
            if (source.IsEnabled) source.SelectedIndex = notes == null ? 0 : 2;
            type.SelectedIndex = loader.SelectedIndex = 0;
            query.Text = "";
            if (notes != null) _ = Guard(() => Submit(true));
        }));
        actions.Children.Add(AsyncBtn("应用筛选", () => Submit(true), true));
        if (vm.Page == Route.Modpack)
        {
            actions.Children.Insert(0, AsyncBtn("恢复 MMC 导入", RestoreManagedImport));
            actions.Children.Insert(0, AsyncBtn("安装已有整合包", async () =>
            {
                var root = vm.Root;
                if (await Pick("选择 Modrinth、CurseForge、MMC 或 Prism 整合包", "*.mrpack", "*.zip") is { } path)
                    await ImportPack(root, Path.GetFileNameWithoutExtension(path), path);
            }));
        }
        foreach (var action in actions.Children) action.Margin = new Thickness(8, 2, 0, 2);
        var filters = Btn("筛选设置", () => Filters(!opened));
        filters.Name = "ResourceFilterButton";
        filters.Height = filters.MinHeight = 32;
        void Filters(bool open)
        {
            opened = open;
            options.IsHitTestVisible = options.IsEnabled = open;
            if (open) { options.IsVisible = true; MeasureFilter(); }
            slide.To(open ? 1 : 0, !ResourceMotion);
        }
        Task Submit(bool close)
        {
            if (close) Filters(false);
            return apply();
        }
        host.SizeChanged += (_, _) => { if (opened) MeasureFilter(); };
        escapeAction = () =>
        {
            if (!opened) return escape?.Invoke() == true;
            Filters(false);
            filters.Focus();
            return true;
        };
        var tools = Row(filters);
        tools.Spacing = 12;
        if (notes != null)
        {
            notes.Height = notes.MinHeight = 32;
            tools.Children.Add(notes);
        }
        var bar = SearchBar(query, () => Submit(notes != null || !string.IsNullOrEmpty(query.Text)), tools);
        bar.Margin = new Thickness(0, 0, 0, 18);
        AutomationProperties.SetName(query, LauncherText.Get("搜索资源"));
        version.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || version.IsDropDownOpen) return;
            e.Handled = true;
            _ = Guard(() => Submit(true));
        };
        ProjectListFrame(bar, options);
    }

    private static readonly int[] ProjectPageSizes = [15, 30, 50];

    private (WrapPanel Panel, ComboBox Sizes, TextBlock Number, Button First, Button Prev, Button Next)
        ProjectPager(int size, Action<int> navigate, ComboBox? sorting = null)
    {
        var sizes = Combo(ProjectPageSizes.Select(n => $"{n} 条/页"), $"{size} 条/页");
        sizes.Width = 106;
        sizes.Padding = new Thickness(10, 0, 29, 0);
        sizes.Margin = new Thickness(0, 0, 10, 0);
        AutomationProperties.SetName(sizes, LauncherText.Get("每页条数"));
        ToolTip.SetTip(sizes, LauncherText.Get("每页条数"));
        var number = SingleLine("1");
        number.MinWidth = 34;
        number.TextAlignment = TextAlignment.Center;
        Button Step(string path, string label, int step)
        {
            var arrow = Symbol(path, LauncherText.Get(label), () => navigate(step));
            arrow.Width = 38;
            arrow.Height = 34;
            if (arrow.Content is Control shape) shape.Width = shape.Height = 14;
            return arrow;
        }
        var first = Step("M8,2 L3,8 8,14 M14,2 L9,8 14,14", "第一页", 0);
        var prev = Step("M10,2 L4,8 10,14", "上一页", -1);
        var next = Step("M5,2 L11,8 5,14", "下一页", 1);
        var pager = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(8, 13, 4, 8), LineSpacing = 4 };
        if (sorting != null)
        {
            sorting.Margin = new Thickness(0, 0, 10, 0);
            ToolTip.SetTip(sorting, LauncherText.Get("排序方式"));
            AutomationProperties.SetName(sorting, LauncherText.Get("排序方式"));
            pager.Children.Add(sorting);
        }
        var navigation = Row(first, prev, number, next);
        navigation.Spacing = 0;
        pager.Children.AddRange([sizes, navigation]);
        return (pager, sizes, number, first, prev, next);
    }
}

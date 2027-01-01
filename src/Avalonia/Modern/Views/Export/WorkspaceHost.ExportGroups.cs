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

internal sealed partial class WorkspaceLayout : WorkspacePage
{
    private Control ExportGroupRow(Instance game, ExportCatalog catalog, ExportGroup group, ExportItem[] members, HashSet<string> selected,
        Action updateSummary, CancellationToken token)
    {
        const int pageSize = 4;
        bool required = group == ExportGroup.GameSettings;
        var (title, route) = group switch
        {
            ExportGroup.GameSettings => ("游戏本体", Route.Overview),
            ExportGroup.Mods => ("模组", Route.Mods),
            ExportGroup.DisabledMods => ("已禁用的 Mod", Route.Mods),
            ExportGroup.ModSettings => ("Mod 设置", Route.GameOptions),
            ExportGroup.PackData => ("整合包重要数据", Route.Datapack),
            ExportGroup.ResourcePacks => ("资源包", Route.Packs),
            ExportGroup.ShaderPacks => ("光影包", Route.Shaders),
            ExportGroup.ShaderSettings => ("光影包设置", Route.GameOptions),
            ExportGroup.License => ("协议", Route.Help),
            ExportGroup.Saves => ("单人游戏存档", Route.Saves),
            ExportGroup.Screenshots => ("截图", Route.Screenshots),
            ExportGroup.Schematics => ("导出的结构", Route.Schematics),
            ExportGroup.Replays => ("录像回放", Route.Backups),
            ExportGroup.Servers => ("多人游戏服务器列表", Route.Link),
            ExportGroup.Maps => ("已绘制的地图", Route.Map),
            _ => ("个人偏好与历史记录", Route.GamePersonal)
        };
        static bool HasArtwork(ExportItem item) => item.Group is ExportGroup.Mods or ExportGroup.DisabledMods or
            ExportGroup.ResourcePacks or ExportGroup.ShaderPacks or ExportGroup.Saves;
        static string Label(ExportGroup category) => category switch
        {
            ExportGroup.GameSettings => "游戏本体设置",
            ExportGroup.ModSettings => "Mod 设置",
            ExportGroup.DisabledMods => "已禁用的 Mod",
            ExportGroup.PackData => "整合包重要数据",
            ExportGroup.ShaderSettings => "光影包设置",
            _ => ""
        };
        var cache = new Dictionary<string, byte[]?>();
        Image Thumbnail(ExportItem item, int size = 32)
        {
            var image = new Image { Source = size == 32 ? Asset("NoIcon") : null, Width = size, Height = size,
                Stretch = Stretch.UniformToFill, Clip = new RectangleGeometry(new Rect(0, 0, size, size), 7, 7) };
            ViewportImage.Load(image, token, async ct =>
            {
                if (cache.TryGetValue(item.Key, out var cached)) return cached;
                await iconSlots.WaitAsync(ct);
                try
                {
                    if (cache.TryGetValue(item.Key, out cached)) return cached;
                    var bytes = await Task.Run(() => catalog.ReadIcon(item, ct) is { } raw ? DecodeThumbnail(raw) : null, ct);
                    ct.ThrowIfCancellationRequested();
                    if (cache.Count >= 64) cache.Remove(cache.Keys.First());
                    return cache[item.Key] = bytes;
                }
                finally { iconSlots.Release(); }
            });
            return image;
        }

        var fallback = Glyph(group switch
        {
            ExportGroup.Servers => Filled(LegacyBaseIcons.IconButtonServer),
            ExportGroup.GameSettings => Icon(Route.Install),
            ExportGroup.License => Filled(LegacyBaseIcons.IconButtonList),
            _ => Icon(route)
        });
        fallback.Width = fallback.Height = 17;
        fallback.HorizontalAlignment = HorizontalAlignment.Center;
        fallback.Margin = default;
        var art = new Grid { Height = 32, MinWidth = 32, IsHitTestVisible = false };
        var subtitle = SingleLine("", 12);
        subtitle.Classes.Add("muted");
        var count = Chip("", 12);
        count.Padding = new Thickness(8, 2);
        count.MinHeight = 22;
        var arrow = ExportArrow();
        var toggle = new ToggleButton { Classes = { "switch" } };
        var mandatory = Chip("必选", 12);
        mandatory.Width = 44;
        mandatory.Padding = new Thickness(7, 2);
        mandatory.MinHeight = 22;
        AutomationProperties.SetName(toggle, "选择" + title);
        var filter = Edit("按文件名筛选");
        var rows = new UniformGrid { Columns = 1 };
        rows.SizeChanged += (_, e) => rows.Columns = e.NewSize.Width >= 500 ? 2 : 1;
        int page = 0;
        var number = Hint("");
        var previous = new Button { Content = LauncherText.Get("上一页"), Classes = { "slim" } };
        var next = new Button { Content = LauncherText.Get("下一页"), Classes = { "slim" } };
        var pager = Row(previous, number, next);
        pager.HorizontalAlignment = HorizontalAlignment.Center;
        var noMatches = Hint("没有匹配的文件");
        filter.Height = 38;
        filter.IsVisible = members.Length > pageSize;
        var options = new UniformGrid { Columns = 1 };
        options.SizeChanged += (_, e) => options.Columns = e.NewSize.Width >= 500 ? 2 : 1;
        var panel = Lines(7, Divider(), options, filter, rows, noMatches, pager);
        panel.Margin = new Thickness(29, 0, 56, 10);
        panel.VerticalAlignment = VerticalAlignment.Top;
        // Include bottom padding inside the reveal. Collapsing the viewport must
        // not release a final strip of margin on the last frame.
        var viewport = new Border { Child = panel, IsVisible = false, VerticalAlignment = VerticalAlignment.Top };
        var header = new Button { Classes = { "row" }, MinHeight = 48 };
        var turn = ExportChevron(header, arrow);
        // Expansion is the user's intent, independent of the shrinking viewport's
        // visibility. Leave the rows mounted until a close finishes. A reversal then
        // retains its search, keyboard selection, decoded icons and spring velocity.
        bool open = false, mounted = false;
        int coverLimit = 3;
        ExportItem[]? previousCovers = null;
        bool updating = false;
        var visibleItems = new Dictionary<ExportItem, CheckBox>();
        var categories = members.GroupBy(item => item.Group).Where(g => g.Key != group)
            .ToDictionary(g => g.Key, g => g.ToArray());
        var categoryToggles = new Dictionary<ExportGroup, CheckBox>();
        void SyncChecks()
        {
            updating = true;
            try
            {
                foreach (var (item, checkbox) in visibleItems) checkbox.IsChecked = selected.Contains(item.Key);
                foreach (var (kind, checkbox) in categoryToggles)
                {
                    var all = categories[kind];
                    int chosen = all.Count(x => selected.Contains(x.Key));
                    checkbox.IsChecked = chosen == 0 ? false : chosen == all.Length ? true : null;
                }
            }
            finally { updating = false; }
        }
        foreach (var (kind, files) in categories)
        {
            var check = new CheckBox { Content = Text(Label(kind), 13) };
            AutomationProperties.SetName(check, Label(kind));
            check.IsCheckedChanged += (_, _) =>
            {
                if (updating || token.IsCancellationRequested) return;
                foreach (var item in files)
                    if (check.IsChecked == true) selected.Add(item.Key); else selected.Remove(item.Key);
                SyncChecks();
                UpdateHeader();
                updateSummary();
            };
            options.Children.Add(check);
            categoryToggles.Add(kind, check);
        }
        options.IsVisible = options.Children.Count > 0;
        void ReleaseRows()
        {
            if (open || viewport.IsVisible) return;
            mounted = false;
            rows.Children.Clear();
            visibleItems.Clear();
            arrow.IsVisible = members.Length > 0 && group != ExportGroup.Servers && (required || toggle.IsChecked == true);
        }
        viewport.PropertyChanged += (_, e) =>
        {
            if (e.Property == Control.IsVisibleProperty && !viewport.IsVisible) ReleaseRows();
        };
        void Expand(bool expanded)
        {
            if (open == expanded || token.IsCancellationRequested) return;
            open = expanded;
            bool firstFrame = open && !mounted;
            if (open)
            {
                arrow.IsVisible = true;
                if (firstFrame) Render();
                else SyncChecks();
            }
            else if (panel.IsKeyboardFocusWithin) header.Focus();
            turn.To(open ? 1 : 0, !Data.Motion || Data.VisualMode == 2);
            Reveal(viewport, open);
            if (firstFrame)
                Cascade(options.Children.Concat(rows.Children));
            else if (!open) ReleaseRows();
        }
        var heading = Text(title, 14, true);
        var actions = Row(count, arrow);
        actions.Spacing = 12;
        header.Content = Pair(Leading(art, Lines(2, heading, subtitle), 10), actions);
        AutomationProperties.SetName(header, title + " · 查看文件");
        previous.Click += (_, _) => { page--; Render(); Cascade(rows.Children); };
        next.Click += (_, _) => { page++; Render(); Cascade(rows.Children); };
        header.Click += (_, _) =>
        {
            if (group == ExportGroup.Servers)
            {
                toggle.IsChecked = toggle.IsChecked != true;
                SelectGroup();
            }
            else if (members.Length > 0) Expand(!open);
        };
        header.KeyDown += (_, e) =>
        {
            if (members.Length == 0 || group == ExportGroup.Servers || e.Key is not (Key.Left or Key.Right)) return;
            Expand(e.Key == Key.Right);
            e.Handled = true;
        };
        panel.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || !open) return;
            if (filter.IsKeyboardFocusWithin && !string.IsNullOrEmpty(filter.Text)) filter.Clear();
            else Expand(false);
            e.Handled = true;
        };
        InputChanges.Coalesce(filter, token, () => { page = 0; Render(); });
        header.SizeChanged += (_, e) =>
        {
            int limit = e.NewSize.Width switch { < 230 => 1, < 310 => 3, _ => 5 };
            panel.Margin = e.NewSize.Width < 260 ? new Thickness(0, 0, 0, 10) : new Thickness(29, 0, 56, 10);
            actions.Spacing = e.NewSize.Width < 260 ? 5 : 12;
            // Choose columns before first measure, so the spring does not start
            // with the height of four rows when two columns will be displayed.
            rows.Columns = options.Columns = e.NewSize.Width - panel.Margin.Left >= 500 ? 2 : 1;
            if (limit == coverLimit) return;
            coverLimit = limit;
            UpdateHeader();
        };
        toggle.Click += (_, _) => SelectGroup();
        void SelectGroup()
        {
            bool on = toggle.IsChecked == true;
            bool onlyDisabled = members.All(x => x.Group == ExportGroup.DisabledMods);
            foreach (var item in members)
                if (on && (item.Group != ExportGroup.DisabledMods || onlyDisabled))
                    selected.Add(item.Key);
                else selected.Remove(item.Key);
            if (!on) Expand(false);
            else if (group == ExportGroup.Saves && !open) Expand(true);
            else if (open) SyncChecks();
            UpdateHeader();
            updateSummary();
        }
        void UpdateHeader()
        {
            var chosen = members.Where(x => selected.Contains(x.Key)).ToArray();
            bool on = required || chosen.Length > 0;
            toggle.IsChecked = on;
            bool expandable = members.Length > 0 && group != ExportGroup.Servers;
            // Non-expandable WPF headers have 6 DIP margins around a 36 DIP row.
            header.Padding = new Thickness(0, expandable && on ? 9 : 6);
            header.IsHitTestVisible = expandable || group == ExportGroup.Servers;
            header.Focusable = header.IsHitTestVisible;
            header.Opacity = on ? 1 : .72;
            arrow.IsVisible = expandable && (on || open || viewport.IsVisible);
            count.IsVisible = on && expandable && coverLimit > 1;
            var sample = chosen.Where(item => HasArtwork(item)).ToArray();
            ((TextBlock)count.Child!).Text = group switch
            {
                ExportGroup.Mods when sample.Length > 0 => $"{sample.Length} 个模组",
                ExportGroup.Mods or ExportGroup.GameSettings => $"设置 {chosen.Length} / {members.Length}",
                _ => $"已选 {chosen.Length} / {members.Length}"
            };
            subtitle.Text = group switch
            {
                ExportGroup.GameSettings => game.Version + " · " + game.LoaderName,
                ExportGroup.Servers => "包含已保存的服务器地址",
                ExportGroup.Mods when on && sample.Length == 0 => "Mod 设置与整合包数据",
                _ when on && sample.Length > 0 => string.Join("、", sample.Take(2).Select(f => group == ExportGroup.Mods
                    ? Path.GetFileNameWithoutExtension(f.Key) : Path.GetFileName(f.Key))) + (sample.Length > 2 ? "…" : ""),
                _ => ""
            };
            subtitle.IsVisible = !string.IsNullOrWhiteSpace(subtitle.Text);
            ToolTip.SetTip(header, required ? $"Minecraft {game.Version} · {game.Loader} · 导入时下载" :
                subtitle.IsVisible ? subtitle.Text : title);
            var covers = group == ExportGroup.Saves ? Array.Empty<ExportItem>() : sample.Take(coverLimit).ToArray();
            if (previousCovers != null && covers.SequenceEqual(previousCovers)) return;
            previousCovers = covers;
            art.Children.Clear();
            fallback.IsVisible = true;
            art.Children.Add(fallback);
            if (covers.Length == 0) return;
            var tiles = new List<Border>();
            void Fit()
            {
                int index = 0;
                foreach (var tile in tiles)
                {
                    tile.IsVisible = tile.Child is Image { Source: not null };
                    if (tile.IsVisible) tile.Margin = new Thickness(19 * index++, 0, 0, 0);
                }
                fallback.IsVisible = index == 0;
            }
            foreach (var item in covers)
            {
                var picture = Thumbnail(item, 26);
                var tile = Surface(picture, "Sheet", 9);
                tile.BorderThickness = new Thickness(2);
                tile.HorizontalAlignment = HorizontalAlignment.Left;
                tile.ZIndex = 5 - tiles.Count;
                tiles.Add(tile);
                picture.PropertyChanged += (_, e) =>
                {
                    if (e.Property == Image.SourceProperty && art.Children.Contains(tile)) Fit();
                };
                art.Children.Add(tile);
            }
            Fit();
        }
        void Render()
        {
            if (!open || token.IsCancellationRequested) return;
            var query = filter.Text?.Trim() ?? "";
            mounted = true;
            var matches = query.Length == 0 ? members : members.Where(item =>
                item.Key.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            int pages = (matches.Length + pageSize - 1) / pageSize;
            page = Math.Clamp(page, 0, Math.Max(0, pages - 1));
            number.Text = $"{page + 1} / {pages}";
            previous.IsEnabled = page > 0;
            next.IsEnabled = page < pages - 1;
            noMatches.IsVisible = matches.Length == 0;
            pager.IsVisible = pages > 1;
            rows.Children.Clear();
            visibleItems.Clear();
            foreach (var item in matches.Skip(page * pageSize).Take(pageSize))
            {
                var size = InstanceResourceDetailsRules.FormatSize(item.Size);
                var thumbnails = HasArtwork(item);
                var info = SingleLine(item.Count == 1 ? size : $"{item.Count} 个文件 · {size}", 12);
                info.Classes.Add("muted");
                var labels = Lines(1, SingleLine(thumbnails ? Path.GetFileName(item.Key) : item.Key, 13, true), info);
                var check = new CheckBox
                {
                    IsChecked = selected.Contains(item.Key),
                    Content = thumbnails ? Leading(Thumbnail(item), labels, 8) : labels,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Margin = new Thickness(0, 3, 8, 3)
                };
                ToolTip.SetTip(check, item.Key);
                AutomationProperties.SetName(check, item.Key);
                check.IsCheckedChanged += (_, _) =>
                {
                    if (updating || token.IsCancellationRequested) return;
                    if (check.IsChecked == true) selected.Add(item.Key); else selected.Remove(item.Key);
                    UpdateHeader();
                    if (item.Group != group) SyncChecks();
                    updateSummary();
                };
                visibleItems.Add(item, check);
                rows.Children.Add(check);
            }
            SyncChecks();
        }
        UpdateHeader();
        var row = Pair(header, required ? mandatory : toggle);
        row.ColumnSpacing = 12;
        return Lines(0, row, viewport);
    }
}

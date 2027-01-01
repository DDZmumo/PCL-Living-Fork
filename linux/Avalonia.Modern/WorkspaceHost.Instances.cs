// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using PCLCS;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using PCLLF.UI.Shared;
using static PCLLF.Desktop.Backend.LibraryFiles;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private readonly Dictionary<string, bool> expandedCopies = new();
    private string? copiesSelection;

    // An occluded window can keep its next compositor callback queued indefinitely.
    // Retire the callback on detach so that queue never retains an obsolete catalog.
    private sealed class InstanceFrame
    {
        internal Action<TimeSpan>? Pending;
        internal void Invoke(TimeSpan time) => Pending?.Invoke(time);
    }

    // The WPF grid starts one frame clock per reveal. Only the already realized, visible
    // families participate. Recycling a container while scrolling must not start a new wave.
    private void RevealInstances(Grid layout, ScrollViewer viewport, CancellationToken lifetime)
    {
        if (!Data.Motion || Data.VisualMode == 2 || lifetime.IsCancellationRequested || !string.IsNullOrWhiteSpace(instanceFilter)) return;
        void Ready(object? sender, EventArgs args)
        {
            layout.LayoutUpdated -= Ready;
            if (lifetime.IsCancellationRequested || !Data.Motion || Data.VisualMode == 2 || !layout.IsEffectivelyVisible ||
                !string.IsNullOrWhiteSpace(instanceFilter) || TopLevel.GetTopLevel(layout) is not { IsVisible: true } root)
                return;
            var active = new List<(Control Card, Entrance Motion)>();
            foreach (var lane in layout.Children.OfType<ViewportList<Instance[]>>())
            foreach (var container in lane.GetRealizedContainers())
            {
                if (container is not Border { Child: { } card }) continue;
                int index = lane.IndexFromContainer(container);
                if (index < 0) continue;
                if (!card.IsEffectivelyVisible || card.Bounds.Height <= 0 ||
                    card.TranslatePoint(default, viewport) is not { } point ||
                    point.Y >= viewport.Bounds.Height || point.Y + card.Bounds.Height <= 0) continue;
                double delay = layout.Children.Count == 1 ? index * .026 : Grid.GetColumn(lane) * .055 + index * .014;
                if (entrances.TryGetValue(card, out var previous)) previous.Restore();
                var entrance = new Entrance(card, Math.Min(.21, delay));
                entrances.Remove(card);
                entrances.Add(card, entrance);
                active.Add((card, entrance));
            }
            if (active.Count == 0) return;
            TimeSpan? last = null;
            double elapsed = 0;
            var frame = new InstanceFrame();
            void End()
            {
                frame.Pending = null;
                layout.DetachedFromVisualTree -= Detached;
                root.PropertyChanged -= VisibilityChanged;
                foreach (var (_, entrance) in active) entrance.Restore();
                active.Clear();
            }
            void Detached(object? source, VisualTreeAttachmentEventArgs args) => End();
            void VisibilityChanged(object? source, AvaloniaPropertyChangedEventArgs args)
            {
                if (args.Property == Visual.IsVisibleProperty && !root.IsVisible) End();
            }
            void Frame(TimeSpan now)
            {
                if (last.HasValue) elapsed += Math.Clamp((now - last.Value).TotalSeconds, 0, .025);
                last = now;
                bool finish = lifetime.IsCancellationRequested || !Data.Motion || Data.VisualMode == 2 || !root.IsVisible ||
                    !layout.IsEffectivelyVisible || TopLevel.GetTopLevel(layout) != root;
                for (int i = active.Count - 1; i >= 0; i--)
                {
                    var (card, entrance) = active[i];
                    if (!entrance.Advance(finish || card.IsKeyboardFocusWithin ? 1 : elapsed)) active.RemoveAt(i);
                }
                if (active.Count > 0) root.RequestAnimationFrame(frame.Invoke);
                else End();
            }
            frame.Pending = Frame;
            layout.DetachedFromVisualTree += Detached;
            root.PropertyChanged += VisibilityChanged;
            root.RequestAnimationFrame(frame.Invoke);
        }
        layout.LayoutUpdated += Ready;
    }

    private async Task TrashInstance(Instance game)
    {
        RequireIdle();
        if (game.ManagedId != null) throw new IOException("请通过受管实例操作删除此实例。");
        var ct = Token;
        var path = Child(game.Root, "versions/" + Leaf(game.Id));
        MmcInstanceCapabilities.RequireLegacy(path, "删除实例");
        if (!await vm.Confirm("删除实例", $"将「{game.Id}」的整个实例目录移入回收站？\n{path}\n其中的存档、模组和设置也会移走。共用目录的文件会保留。")) return;
        ct.ThrowIfCancellationRequested();
        RequireIdle();
        if (vm.Root != game.Root || !vm.Versions.Contains(game) || !Directory.Exists(path)) return;
        await vm.Job("删除实例", (_, token) =>
        {
            MmcInstanceCapabilities.RequireLegacy(path, "删除实例");
            return MoveToTrash(Child(game.Root, "versions/" + Leaf(game.Id)), token);
        },
            async () =>
            {
                Data.Games.Remove(game.Folder);
                if (Data.Selections.GetValueOrDefault(game.Root) == game.Id) Data.Selections.Remove(game.Root);
                await vm.RefreshAsync();
                vm.Save();
            }, retryable: false, access: JobAccess.Delete(game));
    }

    internal Image InstanceIcon(Instance? game, int size, CancellationToken lifetime = default)
    {
        var logo = (game != null && Data.Games.TryGetValue(game.Folder, out var local) && !string.IsNullOrEmpty(local.DisplayIcon)
            ? local.DisplayIcon : game?.Logo)?.Replace('\\', '/');
        var fallback = game?.Problem != null ? "RedstoneBlock" : game?.Fabric != null ? "Fabric" : "Grass";
        if (logo?.StartsWith("Blocks/", StringComparison.Ordinal) == true &&
            logo.EndsWith(".png", StringComparison.Ordinal) && logo[7..^4] is
                "Anvil" or "CobbleStone" or "CommandBlock" or "Egg" or "Fabric" or "GoldBlock" or "Grass" or
                "GrassPath" or "NeoForge" or "OptiFabric" or "RedstoneBlock" or "RedstoneLampOff" or "RedstoneLampOn")
            fallback = logo[7..^4];
        else if (logo is "ReleaseTypes/Alpha.png" or "ReleaseTypes/Beta.png" or "ReleaseTypes/Release.png")
            fallback = logo[13..^4];
        var image = new Image { Source = Asset(fallback), Width = size, Height = size };
        RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
        if (logo is { Length: 70 } && logo.StartsWith("local:", StringComparison.Ordinal) && logo[6..].All(Uri.IsHexDigit))
        {
            var icon = Child(DesktopPaths.Data, "instance-icons/" + logo[6..] + ".png");
            ViewportImage.Load(image, lifetime, ct => Task.Run(() => DecodeUserIcon(icon, ct), ct));
        }
        else if (game != null && string.Equals(logo, "PCL/Logo.png", StringComparison.OrdinalIgnoreCase))
            ViewportImage.Load(image, lifetime, async ct =>
            {
                await iconSlots.WaitAsync(ct);
                try
                {
                    return await Task.Run(() =>
                    {
                        var bytes = PCLCS.Applications.InstanceCatalogService.ReadLocalLogo(game.Folder, ct);
                        return bytes == null ? null : DecodeThumbnail(bytes);
                    }, ct);
                }
                finally { iconSlots.Release(); }
            });
        return image;
    }

    private Control InstanceRow(CloneBranch item, bool expanded, Action toggle, Action refresh)
    {
        var game = item.Game;
        var options = Data.For(game);
        bool current = game == vm.Selected, broken = !game.HasDataDirectory, tiles = Data.InstanceGrid && item.Depth == 0;
        void Setup() => vm.PickGame(game, true);
        var star = Symbol(Filled(options.Pinned ? LegacyBaseIcons.IconButtonLikeFill : LegacyBaseIcons.IconButtonLikeLine),
            options.Pinned ? "取消收藏" : "收藏", () =>
            {
                options.Pinned = !options.Pinned;
                if (vm.TrySave()) refresh();
                else options.Pinned = !options.Pinned;
            });
        var trash = Symbol(Filled(LegacyBaseIcons.IconButtonDelete), "删除", () => _ = Guard(() => TrashInstance(game)));
        trash.IsVisible = game.ManagedId == null;
        var settings = Symbol(Icon(Route.GameOptions), broken ? "查看详情" : "设置", Setup);
        var actions = Row(star, trash, settings);
        actions.Spacing = 0;
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        actions.VerticalAlignment = tiles ? VerticalAlignment.Bottom : VerticalAlignment.Center;
        actions.Margin = new Thickness(0, 0, 8, tiles ? 9 : 0);
        foreach (var action in actions.Children) action.Width = action.Height = 30;

        var iconSize = item.Depth > 0 ? 28 : tiles ? 42 : 34;
        var image = InstanceIcon(game, iconSize, Token);
        image.Clip = new RectangleGeometry(new Rect(0, 0, iconSize, iconSize), 8, 8);
        var prefix = item.Origin + " - ";
        var shortName = item.Depth > 0 && game.Id.StartsWith(prefix + "测试", StringComparison.OrdinalIgnoreCase)
            ? game.Id[prefix.Length..] : game.Id;
        var title = SingleLine(shortName, tiles ? 16 : 14, true);
        var origin = item.Origin == null ? "" : "来源：" + item.Origin;
        var notes = game.Problem ?? options.Notes;
        if (item.Origin != null && notes == "测试副本 · 来自 " + item.Origin) notes = "";
        var info = Hint(item.Depth == 0 && string.IsNullOrWhiteSpace(notes) ? origin : notes);
        info.MaxLines = 1;
        info.TextTrimming = TextTrimming.CharacterEllipsis;
        info.IsVisible = !string.IsNullOrEmpty(info.Text);
        var labels = Stack(title, info);
        labels.Spacing = 3;
        var description = Leading(image, labels);
        if (current || broken)
        {
            var badge = Chip(game.ManagedId != null ? "MMC" : broken ? "需要修复" : "已选择", 12);
            badge.Padding = new Thickness(8, 2);
            badge.CornerRadius = new CornerRadius(6);
            badge.MinHeight = 22;
            badge.Bind(Border.BackgroundProperty, new DynamicResourceExtension(broken ? "Picked" : "Action"));
            ((TextBlock)badge.Child!).Bind(TextBlock.ForegroundProperty,
                new DynamicResourceExtension(broken ? "WarningInk" : "Contrast"));
            description = Pair(description, badge);
            description.ColumnSpacing = 6;
        }

        var loader = Chip(game.Fabric == null ? "原版" : "Fabric", 12, true);
        var label = loader.Child!;
        loader.Child = null;
        var dot = new Avalonia.Controls.Shapes.Ellipse { Width = 7, Height = 7, Fill =
            new SolidColorBrush(Color.Parse(game.Fabric == null ? "#50A677" : "#BE995F")) };
        loader.Child = Row(dot, label);
        var version = Chip(game.Version, 12, true);
        version.MaxWidth = 139;
        loader.Padding = version.Padding = new Thickness(8, 2);
        loader.CornerRadius = version.CornerRadius = new CornerRadius(6);
        loader.MinHeight = version.MinHeight = 22;
        var chips = new WrapPanel
        {
            ItemSpacing = 6, LineSpacing = 4, Children = { version, loader },
            MinHeight = 26, VerticalAlignment = VerticalAlignment.Center, IsVisible = !broken
        };
        var content = new Grid { RowDefinitions = new("*,Auto"), ColumnDefinitions = new("*,Auto") };
        content.Children.Add(description);
        content.Children.Add(chips);
        var button = Btn(game.Id, () => vm.PickGame(game, false));
        button.Classes.Clear();
        button.Classes.Add("row");
        button.MinHeight = tiles ? 100 : 56;
        button.Padding = tiles ? new Thickness(14, 10, 10, 7) : new Thickness(12, 5, 10, 5);
        button.Content = content;
        button.VerticalContentAlignment = VerticalAlignment.Stretch;
        button.CornerRadius = new CornerRadius(11);
        button.Background = Brushes.Transparent;
        Avalonia.Automation.AutomationProperties.SetName(button, game.Label);
        ToolTip.SetTip(button, string.Join(Environment.NewLine, new[] { game.Id, origin, options.Notes, game.Folder }
            .Where(s => !string.IsNullOrWhiteSpace(s))));
        var plate = Surface(new Border(), current ? "Picked" : "Field", 11);
        plate.BorderThickness = new Thickness(current ? 1.5 : .8);
        if (current) plate.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("Action"));
        var highlight = Surface(new Border(), "Hover", 11, false);
        plate.IsHitTestVisible = highlight.IsHitTestVisible = false;
        highlight.Opacity = 0;
        var row = new Grid { Children = { plate, highlight, button, actions }, VerticalAlignment = VerticalAlignment.Top };
        var hover = new Motion(row, 0, .21, 1, p => highlight.Opacity = Motion.Unit(p));
        void Hover() => hover.To(row.IsPointerOver || row.IsKeyboardFocusWithin ? 1 : 0, !Data.Motion || Data.VisualMode == 2);
        row.PointerEntered += (_, _) => Hover();
        row.PointerExited += (_, _) => Hover();
        row.GotFocus += (_, _) => Hover();
        row.LostFocus += (_, _) => Hover();
        Button? copies = null;
        TextBlock? copiesText = null;
        if (item.Copies > 0)
        {
            copiesText = SingleLine("副本", 12);
            var caption = LauncherText.Format(expanded ? "收起测试副本（{0}）" : "展开测试副本（{0}）", item.Copies);
            copies = Btn(caption, toggle);
            copies.Classes.Clear();
            copies.Classes.Add("segment");
            copies.Padding = new Thickness(7, 2);
            copies.Height = 26;
            copies.HorizontalAlignment = HorizontalAlignment.Right;
            copies.CornerRadius = new CornerRadius(6);
            copies.Bind(Button.BackgroundProperty, new DynamicResourceExtension("Picked"));
            var copyIcon = Glyph("M5,5 H15 V15 H5 Z M2,11 V2 H11");
            copyIcon.Width = copyIcon.Height = 12;
            var arrow = Glyph(expanded ? "M2 7 L6 3 10 7" : "M2 3 L6 7 10 3");
            arrow.Width = 9;
            arrow.Height = 6;
            arrow.Margin = copyIcon.Margin = default;
            var copyLabel = Row(copyIcon, copiesText, SingleLine(item.Copies.ToString(), 12), arrow);
            copyLabel.Spacing = 4;
            copies.Content = copyLabel;
            ToolTip.SetTip(copies, caption);
            Avalonia.Automation.AutomationProperties.SetName(copies, caption);
            row.Children.Add(copies);
        }
        void Arrange(double width)
        {
            bool inline = !tiles && width >= 560;
            bool narrow = width < 330 && (item.Depth > 0 || copies != null);
            foreach (var action in actions.Children) action.Width = narrow ? 25 : 30;
            version.Padding = loader.Padding = new Thickness(narrow ? 5 : 8, 2);
            double reserved = (narrow ? 25 : 30) * (trash.IsVisible ? 3 : 2) + 5;
            double titleSpace = 0;
            if (copies != null && copiesText != null)
            {
                version.MaxWidth = 139;
                loader.Measure(Size.Infinity);
                version.Measure(Size.Infinity);
                var free = width - 24 - reserved - loader.DesiredSize.Width - version.DesiredSize.Width - chips.ItemSpacing;
                copiesText.IsVisible = !narrow && free >= 94;
                copies.Measure(Size.Infinity);
                var extra = copies.DesiredSize.Width - copies.Margin.Right + 5;
                bool above = tiles && extra > free;
                copies.VerticalAlignment = above ? VerticalAlignment.Top : actions.VerticalAlignment;
                copies.Margin = above ? new Thickness(0, 14, 12, 0) : new Thickness(0, 0, reserved + 8, actions.Margin.Bottom);
                if (above) titleSpace = extra + 4;
                else reserved += extra;
            }
            Grid.SetColumn(chips, inline ? 1 : 0);
            Grid.SetRow(chips, inline ? 0 : 1);
            chips.Margin = new Thickness(inline ? 10 : tiles ? 0 : item.Depth > 0 ? 40 : 46, tiles ? 7 : 0, reserved, 0);
            description.Margin = new Thickness(0, 0, !tiles && (!inline || broken) ? reserved : titleSpace, 0);
            version.MaxWidth = Math.Clamp(width - reserved - 125, 56, 139);
        }
        Arrange(0);
        button.SizeChanged += (_, e) => Arrange(e.NewSize.Width);
        button.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Right) return;
            e.Handled = true;
            Setup();
        };
        if (item.Depth == 0) return row;
        var branch = Glyph("M1,0 V6 Q1,10 5,10 H12 M8,6 L12,10 8,14");
        branch.Width = 14;
        branch.Height = 16;
        branch.StrokeThickness = 1.4;
        branch.Margin = new Thickness(5 + Math.Min(4, item.Depth - 1) * 9, 0, 5, 0);
        return Leading(branch, row, 0);
    }

    private Control InstanceGroup(CloneCategory group, Grid layout, bool expanded, Action<bool> changed, Action reveal)
    {
        var arrow = Glyph("M7,4 L15,12 7,20");
        arrow.Width = arrow.Height = 9;
        arrow.Margin = default;
        var rotation = new RotateTransform(expanded ? 90 : 0);
        arrow.RenderTransform = rotation;
        var circle = Surface(arrow, "Picked", 13, false);
        circle.Width = circle.Height = 26;
        var separator = Divider();
        separator.Margin = new Thickness(0, 0, 0, 8);
        var inner = Stack(separator, layout);
        inner.Spacing = 0;
        inner.VerticalAlignment = VerticalAlignment.Top;
        var clip = new Border { Child = inner, ClipToBounds = true, IsVisible = expanded };
        var slide = new Motion(clip, expanded ? 1 : 0, .22, 1, v => rotation.Angle = 90 * v);
        var header = Btn(group.Title, () =>
        {
            expanded = !expanded;
            changed(expanded);
            Reveal(clip, expanded);
            slide.To(expanded ? 1 : 0, !Data.Motion || Data.VisualMode == 2);
            if (expanded) reveal();
        });
        header.Classes.Clear();
        header.Classes.Add("row");
        header.Height = 44;
        header.Padding = default;
        var count = Chip(group.Count.ToString(), 12, true);
        count.Padding = new Thickness(8, 2);
        count.MinHeight = 22;
        count.CornerRadius = new CornerRadius(6);
        count.IsVisible = group.Title != "收藏夹";
        var controls = Row(count, circle);
        controls.Spacing = 12;
        header.Content = Pair(SingleLine(group.Title, 15, true), controls);
        Avalonia.Automation.AutomationProperties.SetName(header, $"{group.Title} ({group.Count})");
        var panel = Stack(header, clip);
        panel.Spacing = 0;
        return new GlassPanel { Child = panel, CornerRadius = new(14), Padding = new Thickness(15, 10) };
    }

    private void InstancesPage()
    {
        var lifetime = Token;
        var games = vm.Versions;
        var catalog = new CloneCatalog();
        var searchExpansions = new Dictionary<string, bool>();
        var groupExpansions = new Dictionary<string, bool>();
        if (copiesSelection != vm.Selected?.Folder)
        {
            expandedCopies.Clear();
            copiesSelection = vm.Selected?.Folder;
        }
        var search = Edit("搜索实例、版本或加载器", instanceFilter);
        var viewport = viewer;
        var list = Stack();
        list.Spacing = 12;
        var controls = Row();
        controls.Spacing = 0;
        var changeView = new List<Action<bool>>();
        var viewMarks = new List<(Border Mark, bool Grid)>();
        void View(string name, string path, bool grid)
        {
            var button = Symbol(Filled(path), name, () =>
            {
                if (lifetime.IsCancellationRequested || Data.InstanceGrid == grid) return;
                Data.InstanceGrid = grid;
                if (!vm.TrySave()) { Data.InstanceGrid = !grid; return; }
                foreach (var (mark, mode) in viewMarks) mark.IsVisible = mode == grid;
                // Keep search, focus, folder selection and open category headers alive.
                foreach (var change in changeView) change(grid);
            });
            button.Width = 35; button.Height = 30; button.CornerRadius = new(6);
            var mark = Surface(new Border(), "Picked", 6, false);
            mark.IsHitTestVisible = false;
            mark.IsVisible = grid == Data.InstanceGrid;
            viewMarks.Add((mark, grid));
            controls.Children.Add(new Grid { Children = { mark, button } });
        }
        View("卡片视图", "M1,1H8V8H1Z M12,1H19V8H12Z M1,12H8V19H1Z M12,12H19V19H12Z", true);
        View("列表视图", "M1,2H4V5H1Z M7,2H19V5H7Z M1,9H4V12H1Z M7,9H19V12H7Z M1,16H4V19H1Z M7,16H19V19H7Z", false);
        var switcher = Surface(controls, "Sheet");
        switcher.Padding = new Thickness(3);
        // InputChanges below owns the live search, including edits made just
        // before Enter. Do not rebuild a second time on the key event.
        var toolbar = SearchBar(search, () => Task.CompletedTask, switcher, live: true);
        search.Height = 36;
        toolbar.Margin = new Thickness(0, 10, 0, 2);
        if (toolbar is Grid tools) tools.ColumnSpacing = 10;
        documentHost.RowDefinitions = new("Auto,*");
        Grid.SetRow(viewer, 1);
        documentHost.Children.Add(toolbar);
        body.Margin = new Thickness(0, 10, 0, 10);
        body.Children.Add(list);
        var empty = Card(Text("未找到游戏实例", 18, true), Text(vm.Status),
            Row(Btn("下载游戏", () => Go(Route.Install), true), Btn("重试", Refresh)));
        empty.VerticalAlignment = VerticalAlignment.Top;
        empty.Margin = new Thickness(0, 8, 0, 0);
        var noMatch = Hint("没有匹配的实例");
        noMatch.FontSize = 14;
        noMatch.HorizontalAlignment = HorizontalAlignment.Center;
        var loader = new KeybindingLoader();
        var loaderBox = new Viewbox { Width = 48, Height = 48, Child = loader, HorizontalAlignment = HorizontalAlignment.Center };
        var loading = new GlassPanel { Padding = new Thickness(28, 20, 28, 21), CornerRadius = new(18),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel { Spacing = 12, Children = { loaderBox, Text("正在读取本地游戏实例") } } };
        foreach (var element in new Control[] { empty, noMatch, loading })
        {
            Grid.SetRow(element, 1);
            element.IsVisible = false;
            documentHost.Children.Add(element);
        }
        void ShowLoading()
        {
            dismissFolderMenu?.Invoke(false);
            toolbar.IsVisible = viewport.IsVisible = empty.IsVisible = noMatch.IsVisible = false;
            loading.IsVisible = true;
            loader.Start(Data.Motion && Data.VisualMode != 2);
        }
        var model = vm;
        void OnScan(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            // RefreshCatalogAsync always replaces the document on completion. Hide stale commands immediately.
            if (e.PropertyName == nameof(Workbench.Scanning) && model.Scanning) ShowLoading();
        }
        model.PropertyChanged += OnScan;
        lifetime.Register(() => { model.PropertyChanged -= OnScan; loader.Stop(); });
        escapeAction = () =>
        {
            if (dismissFolderMenu is { } dismiss) { dismiss(true); return true; }
            if (!search.IsKeyboardFocusWithin || string.IsNullOrEmpty(search.Text)) return false;
            search.Clear();
            return true;
        };
        findVersion = () => { search.Focus(); search.SelectAll(); };
        void Fill()
        {
            if (lifetime.IsCancellationRequested || vm.Scanning) return;
            changeView.Clear();
            list.Children.Clear();
            if (instanceFilter != search.Text)
            {
                searchExpansions.Clear();
                viewport.Offset = default;
            }
            instanceFilter = search.Text ?? "";
            var groups = catalog.Filter(games, Data, vm.Selected, Data.ShowHidden || vm.RevealHidden, instanceFilter);
            bool filtering = !string.IsNullOrWhiteSpace(instanceFilter);
            var expansion = filtering ? searchExpansions : expandedCopies;
            foreach (var group in groups)
            {
                string Key(CloneBranch b) => group.Title + "/" + b.Game.Folder;
                bool Expanded(CloneBranch b) => expansion.GetValueOrDefault(Key(b),
                    filtering || b.ContainsSelection && !b.Selected);
                var branches = group.Roots.SelectMany(b => b.Flatten(_ => true)).ToDictionary(b => b.Game.Folder);
                var tiles = Data.InstanceGrid;
                int Columns(double width) => Data.InstanceGrid
                    ? Math.Clamp((int)((width + 10) / 288), 1, Math.Min(4, group.Roots.Count)) : 1;
                int columns = Columns(viewport.Bounds.Width - 30);
                var layout = new Grid { ColumnSpacing = 10 };
                void Reflow()
                {
                    layout.Children.Clear();
                    layout.ColumnDefinitions.Clear();
                    // Keep columns independent: expanding a family moves only the rows below its source.
                    // Each column is virtualized, including arbitrarily long runs of expanded copies.
                    var lanes = Enumerable.Range(0, columns).Select(_ => new List<CloneBranch>()).ToArray();
                    for (int i = 0; i < group.Roots.Count; i++) lanes[i % columns].Add(group.Roots[i]);
                    foreach (var roots in lanes)
                    {
                        ViewportList<Instance[]> lane = null!;
                        lane = new ViewportList<Instance[]>(Render) { VerticalAlignment = VerticalAlignment.Top };
                        void Populate() => lane.ItemsSource = roots.SelectMany(b => b.Flatten(Expanded))
                            .Select(b => new[] { b.Game }).ToArray();
                        Control Render(Instance[] item)
                        {
                            var branch = branches[item[0].Folder];
                            var card = InstanceRow(branch, Expanded(branch), () =>
                            {
                                expansion[Key(branch)] = !Expanded(branch);
                                Populate();
                            }, Fill);
                            if (branch != roots[0])
                                card.Margin = new Thickness(0, tiles && branch.Depth == 0 ? 10 : 4, 0, 0);
                            return card;
                        }
                        Populate();
                        Grid.SetColumn(lane, layout.Children.Count);
                        layout.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
                        layout.Children.Add(lane);
                    }
                }
                Reflow();
                RevealInstances(layout, viewport, lifetime);
                changeView.Add(grid =>
                {
                    tiles = grid;
                    columns = Columns(layout.Bounds.Width);
                    Reflow();
                    RevealInstances(layout, viewport, lifetime);
                });
                layout.SizeChanged += (_, e) =>
                {
                    int next = Columns(e.NewSize.Width);
                    if (next == columns || lifetime.IsCancellationRequested) return;
                    columns = next;
                    Reflow();
                };
                bool initial = groups.Count == 1 || group.Title is not ("错误的版本" or "不常用版本" or "愚人节版本")
                    || group.Roots.Any(b => b.ContainsSelection);
                var states = filtering ? searchExpansions : groupExpansions;
                list.Children.Add(InstanceGroup(group, layout, states.GetValueOrDefault(group.Title, filtering || initial),
                    expanded => states[group.Title] = expanded, () => RevealInstances(layout, viewport, lifetime)));
            }
            empty.IsVisible = games.Count == 0;
            toolbar.IsVisible = !empty.IsVisible;
            viewport.IsVisible = groups.Count > 0;
            noMatch.IsVisible = !empty.IsVisible && !viewport.IsVisible;
        }
        if (vm.Scanning) { ShowLoading(); return; }
        InputChanges.Coalesce(search, lifetime, Fill);
        Fill();
        if (games.Count > 0) _ = Guard(async () =>
        {
            var tree = await Task.Run(() => CloneCatalog.Read(games, lifetime), lifetime);
            if (lifetime.IsCancellationRequested || !tree.HasCopies) return;
            catalog = tree;
            Fill();
        });
    }
}

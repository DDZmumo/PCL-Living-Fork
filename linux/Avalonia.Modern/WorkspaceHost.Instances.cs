// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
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
    private void RevealInstances(ViewportList<Instance[]> layout, ScrollViewer viewport, CancellationToken lifetime)
    {
        if (!Data.Motion || Data.VisualMode == 2 || lifetime.IsCancellationRequested || !string.IsNullOrWhiteSpace(instanceFilter)) return;
        void Ready(object? sender, EventArgs args)
        {
            layout.LayoutUpdated -= Ready;
            if (lifetime.IsCancellationRequested || !Data.Motion || Data.VisualMode == 2 || !layout.IsEffectivelyVisible ||
                !string.IsNullOrWhiteSpace(instanceFilter) || TopLevel.GetTopLevel(layout) is not { IsVisible: true } root)
                return;
            var active = new List<(Control Card, Entrance Motion)>();
            foreach (var container in layout.GetRealizedContainers())
            {
                if (container is not Border { Child: UniformGrid row }) continue;
                int index = layout.IndexFromContainer(container);
                if (index < 0) continue;
                for (int column = 0; column < row.Children.Count; column++)
                {
                    var card = row.Children[column];
                    if (!card.IsEffectivelyVisible || card.Bounds.Height <= 0 ||
                        card.TranslatePoint(default, viewport) is not { } point ||
                        point.Y >= viewport.Bounds.Height || point.Y + card.Bounds.Height <= 0) continue;
                    double delay = row.Columns == 1 ? index * .026 : column * .055 + index * .014;
                    if (entrances.TryGetValue(card, out var previous)) previous.Restore();
                    var entrance = new Entrance(card, Math.Min(.21, delay));
                    entrances.Remove(card);
                    entrances.Add(card, entrance);
                    active.Add((card, entrance));
                }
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
        var info = Hint(string.Join(" · ", new[] { game.Problem ?? options.Notes, item.Depth == 0 ? origin : "" }
            .Where(s => !string.IsNullOrWhiteSpace(s))));
        info.MaxLines = 1;
        info.TextTrimming = TextTrimming.CharacterEllipsis;
        info.IsVisible = !string.IsNullOrEmpty(info.Text);
        var labels = Stack(title, info);
        labels.Spacing = 3;
        var description = Leading(image, labels);
        if (current || broken)
        {
            var badge = Chip(game.ManagedId != null ? "MMC" : broken ? "需要修复" : "已选择", 11);
            badge.Padding = new Thickness(8, 2);
            badge.Bind(Border.BackgroundProperty, new DynamicResourceExtension(broken ? "Picked" : "Action"));
            ((TextBlock)badge.Child!).Bind(TextBlock.ForegroundProperty,
                new DynamicResourceExtension(broken ? "WarningInk" : "Contrast"));
            description = Pair(description, badge);
            description.ColumnSpacing = 6;
        }

        var loader = Chip(game.Fabric == null ? "原版" : "Fabric");
        var label = loader.Child!;
        loader.Child = null;
        var dot = new Avalonia.Controls.Shapes.Ellipse { Width = 7, Height = 7, Fill =
            new SolidColorBrush(Color.Parse(game.Fabric == null ? "#50A677" : "#BE995F")) };
        loader.Child = Row(dot, label);
        var version = Chip(game.Version, 11);
        version.MaxWidth = 139;
        loader.Padding = version.Padding = new Thickness(8, 2);
        loader.CornerRadius = version.CornerRadius = new CornerRadius(10);
        var chips = Row(version, loader);
        chips.MinHeight = 26;
        chips.IsVisible = !broken;
        var content = new Grid { RowDefinitions = new("Auto,Auto,Auto"), ColumnDefinitions = new("*,Auto") };
        content.Children.Add(description);
        content.Children.Add(chips);
        var button = Btn(game.Id, () => vm.PickGame(game, false));
        button.Classes.Clear();
        button.Classes.Add("row");
        button.MinHeight = tiles ? 100 : 56;
        button.Padding = tiles ? new Thickness(14, 10, 10, 7) : new Thickness(12, 5, 10, 5);
        button.Content = content;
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
        var row = new Grid { Children = { plate, highlight, button, actions },
            Margin = new Thickness(tiles ? 5 : 4, tiles ? 5 : 2), VerticalAlignment = VerticalAlignment.Top };
        var hover = new Motion(row, 0, .21, 1, p => highlight.Opacity = Motion.Unit(p));
        void Hover() => hover.To(row.IsPointerOver || row.IsKeyboardFocusWithin ? 1 : 0, !Data.Motion || Data.VisualMode == 2);
        row.PointerEntered += (_, _) => Hover();
        row.PointerExited += (_, _) => Hover();
        row.GotFocus += (_, _) => Hover();
        row.LostFocus += (_, _) => Hover();
        Button? copies = null;
        if (item.Copies > 0)
        {
            var caption = LauncherText.Format(expanded ? "收起测试副本（{0}）" : "展开测试副本（{0}）", item.Copies);
            copies = Btn(caption, toggle);
            copies.Classes.Clear();
            copies.Classes.Add("segment");
            copies.Padding = new Thickness(7, 2);
            copies.Height = 26;
            copies.HorizontalAlignment = HorizontalAlignment.Left;
            copies.VerticalAlignment = VerticalAlignment.Bottom;
            copies.Margin = new Thickness(tiles ? 14 : 57, 0, 0, 7);
            copies.Content = Row(SingleLine($"{LauncherText.Get("副本")} {item.Copies}", 11, true),
                SingleLine(expanded ? "⌃" : "⌄", 12));
            ToolTip.SetTip(copies, caption);
            Avalonia.Automation.AutomationProperties.SetName(copies, caption);
            content.RowDefinitions[2].Height = new GridLength(30);
            row.Children.Add(copies);
        }
        void Arrange(double width)
        {
            bool inline = !tiles && width >= 560;
            bool narrow = width < 330;
            foreach (var action in actions.Children) action.Width = narrow ? 25 : 30;
            version.Padding = loader.Padding = new Thickness(narrow ? 5 : 8, 2);
            var reserved = (narrow ? 25 : 30) * (trash.IsVisible ? 3 : 2) + 5;
            Grid.SetColumn(chips, inline ? 1 : 0);
            Grid.SetRow(chips, inline ? 0 : 1);
            chips.Margin = new Thickness(inline ? 10 : tiles || narrow ? 0 : 46, tiles ? 7 : 0,
                tiles && copies != null ? 0 : reserved, 0);
            description.Margin = new Thickness(0, 0, !tiles && (!inline || broken) ? reserved : 0, 0);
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
        var branch = Glyph("M4,2 V13 Q4,18 9,18 H20");
        branch.Width = branch.Height = 13;
        branch.Margin = new Thickness(4 + Math.Min(4, item.Depth - 1) * 9, 0, 0, 6);
        return Leading(branch, row, 1);
    }

    private void InstancesPage()
    {
        var lifetime = Token;
        var games = vm.Versions;
        var catalog = new CloneCatalog();
        var searchExpansions = new Dictionary<string, bool>();
        if (copiesSelection != vm.Selected?.Folder)
        {
            expandedCopies.Clear();
            copiesSelection = vm.Selected?.Folder;
        }
        var search = Edit("搜索实例、版本或加载器", instanceFilter);
        var viewport = viewer;
        var list = Stack();
        var controls = Row();
        controls.Spacing = 1;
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
        switcher.Padding = new Thickness(1);
        var toolbar = SearchBar(search, () => { Fill(); return Task.CompletedTask; }, switcher, live: true);
        toolbar.Margin = new Thickness(0, 0, 0, 12);
        documentHost.RowDefinitions = new("Auto,*");
        Grid.SetRow(viewer, 1);
        documentHost.Children.Add(toolbar);
        body.Children.Add(list);
        escapeAction = () =>
        {
            if (!search.IsKeyboardFocusWithin || string.IsNullOrEmpty(search.Text)) return false;
            search.Clear();
            return true;
        };
        findVersion = () => { search.Focus(); search.SelectAll(); };
        void Fill()
        {
            if (lifetime.IsCancellationRequested) return;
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
                int columns = Columns(viewport.Bounds.Width - 16);
                ViewportList<Instance[]> layout = null!;
                layout = new ViewportList<Instance[]>(Render) { Margin = new Thickness(8, 0, 8, 8) };
                Control Line(CloneBranch branch) => InstanceRow(branch, Expanded(branch), () =>
                {
                    expansion[Key(branch)] = !Expanded(branch);
                    Reflow();
                }, Fill);
                Control Render(Instance[] chunk)
                {
                    var row = new UniformGrid { Columns = columns, Rows = 1 };
                    foreach (var game in chunk)
                    {
                        var branch = branches[game.Folder];
                        Control card = Line(branch);
                        if (tiles && branch.Copies > 0 && Expanded(branch))
                        {
                            // Keep a family's copies in the source column. A long branch is itself virtualized.
                            var nested = new ViewportList<Instance[]>(part => Line(branches[part[0].Folder]))
                            {
                                ItemsSource = branch.Flatten(Expanded).Skip(1).Select(b => new[] { b.Game }).ToArray()
                            };
                            card = new StackPanel { VerticalAlignment = VerticalAlignment.Top, Children = { card, nested } };
                        }
                        row.Children.Add(card);
                    }
                    return row;
                }
                void Reflow()
                {
                    IEnumerable<CloneBranch> members = tiles ? group.Roots : group.Roots.SelectMany(b => b.Flatten(Expanded));
                    layout.ItemsSource = members.Select(b => b.Game).Chunk(columns).ToArray();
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
                list.Children.Add(FoldSection(group.Title, group.Count, layout,
                    groups.Count == 1 || group.Title != "错误的版本" || filtering || group.Roots.Any(b => b.ContainsSelection)));
                if (layout.Parent is Border clip)
                    clip.PropertyChanged += (_, e) =>
                    {
                        if (e.Property == Visual.IsVisibleProperty && clip.IsVisible)
                            RevealInstances(layout, viewport, lifetime);
                    };
            }
            if (list.Children.Count == 0)
            {
                var empty = vm.Versions.Count == 0;
                var message = Hint(empty ? vm.Status : "没有匹配的实例");
                message.HorizontalAlignment = HorizontalAlignment.Center;
                var status = Stack(message);
                if (empty) status.Children.Add(Btn("下载游戏", () => Go(Route.Install), true));
                status.HorizontalAlignment = HorizontalAlignment.Center;
                status.Margin = new Thickness(0, 42);
                list.Children.Add(status);
            }
        }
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

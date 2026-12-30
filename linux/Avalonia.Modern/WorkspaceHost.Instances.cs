// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using PCLCS;
using PCLLF.Desktop.Backend;
using PCLLF.UI.Shared;
using static PCLLF.Desktop.Backend.LibraryFiles;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private async Task TrashInstance(Instance game)
    {
        RequireIdle();
        var ct = Token;
        var path = Child(game.Root, "versions/" + Leaf(game.Id));
        if (!await vm.Confirm("删除实例", $"将「{game.Id}」的整个实例目录移入回收站？\n{path}\n其中的存档、模组和设置也会移走。共用目录的文件会保留。")) return;
        ct.ThrowIfCancellationRequested();
        RequireIdle();
        if (vm.Root != game.Root || !vm.Versions.Contains(game) || !Directory.Exists(path)) return;
        await vm.Job("删除实例", (_, token) => MoveToTrash(Child(game.Root, "versions/" + Leaf(game.Id)), token),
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
        var logo = game?.Logo?.Replace('\\', '/');
        var fallback = game?.Problem != null ? "RedstoneBlock" : game?.Fabric != null ? "Fabric" : "Grass";
        if (game?.Problem == null && logo?.StartsWith("Blocks/", StringComparison.Ordinal) == true &&
            logo.EndsWith(".png", StringComparison.Ordinal) && logo[7..^4] is
                "Anvil" or "CobbleStone" or "CommandBlock" or "Egg" or "Fabric" or "GoldBlock" or "Grass" or
                "GrassPath" or "NeoForge" or "OptiFabric" or "RedstoneBlock" or "RedstoneLampOff" or "RedstoneLampOn")
            fallback = logo[7..^4];
        var image = new Image { Source = Asset(fallback), Width = size, Height = size };
        RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
        if (game?.HasDataDirectory == true && string.Equals(logo, "PCL/Logo.png", StringComparison.OrdinalIgnoreCase))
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

    private Control InstanceRow(Instance game, Action refresh)
    {
        var options = Data.For(game);
        bool current = game == vm.Selected, broken = game.Problem != null, tiles = Data.InstanceGrid;
        void Setup()
        {
            if (broken) Open(game.Folder);
            else vm.PickGame(game, true);
        }
        var star = Symbol(Filled(options.Pinned ? LegacyBaseIcons.IconButtonLikeFill : LegacyBaseIcons.IconButtonLikeLine),
            options.Pinned ? "取消收藏" : "收藏", () => { options.Pinned = !options.Pinned; vm.Save(); refresh(); });
        var trash = Symbol(Filled(LegacyBaseIcons.IconButtonDelete), "删除", () => _ = Guard(() => TrashInstance(game)));
        var settings = Symbol(Icon(broken ? Route.Instances : Route.GameOptions), broken ? "打开文件夹" : "设置", Setup);
        var actions = Row(star, trash, settings);
        actions.Spacing = 0;
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        actions.VerticalAlignment = tiles ? VerticalAlignment.Bottom : VerticalAlignment.Center;
        actions.Margin = new Thickness(0, 0, 8, tiles ? 9 : 0);
        foreach (var action in actions.Children) action.Width = action.Height = 30;

        var iconSize = tiles ? 42 : 34;
        var image = InstanceIcon(game, iconSize, Token);
        image.Clip = new RectangleGeometry(new Rect(0, 0, iconSize, iconSize), 8, 8);
        var title = SingleLine(game.Id, tiles ? 16 : 14, true);
        var info = Hint(game.Problem ?? options.Notes);
        info.MaxLines = 1;
        info.IsVisible = !string.IsNullOrEmpty(info.Text);
        var labels = Stack(title, info);
        labels.Spacing = 3;
        var description = Leading(image, labels);
        if (current || broken)
        {
            var badge = Chip(broken ? "需要修复" : "已选择", 11);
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
        var chips = Row(version, loader);
        chips.IsVisible = !broken;
        var content = new Grid { RowDefinitions = new("Auto,Auto"), ColumnDefinitions = new("*,Auto") };
        content.Children.Add(description);
        content.Children.Add(chips);
        var button = Btn(game.Id, () => vm.PickGame(game, false));
        button.Classes.Clear();
        button.Classes.Add("row");
        button.MinHeight = tiles ? 100 : 56;
        button.Padding = tiles ? new Thickness(14, 10, 10, 7) : new Thickness(12, 5, 10, 5);
        button.Content = content;
        button.Bind(Button.BackgroundProperty, new DynamicResourceExtension(current ? "Picked" : "Field"));
        Avalonia.Automation.AutomationProperties.SetName(button, game.Label);
        ToolTip.SetTip(button, game.Folder);
        void Arrange(double width)
        {
            bool inline = !tiles && width >= 560;
            Grid.SetColumn(chips, inline ? 1 : 0);
            Grid.SetRow(chips, inline ? 0 : 1);
            chips.Margin = new Thickness(inline ? 10 : tiles ? 0 : 46, tiles ? 7 : 0, 94, 0);
            description.Margin = new Thickness(0, 0, !tiles && (!inline || broken) ? 94 : 0, 0);
        }
        Arrange(0);
        button.SizeChanged += (_, e) => Arrange(e.NewSize.Width);
        button.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Right) return;
            e.Handled = true;
            Setup();
        };
        var row = new Grid { Children = { button, actions }, Margin = new Thickness(4) };
        if (Data.Motion)
        {
            var pose = new Pose(row);
            row.Loaded += (_, _) => new Motion(row, 0, .32, .9, v => pose.Apply(v, 10 * (1 - v), .98 + .02 * v)).To(1);
        }
        return row;
    }

    private void InstancesPage()
    {
        var search = Edit("搜索实例、版本或加载器", instanceFilter);
        var list = Stack();
        var controls = Row();
        controls.Spacing = 1;
        void View(string name, string path, bool grid)
        {
            var button = Symbol(Filled(path), name, () =>
            {
                if (Data.InstanceGrid == grid) return;
                Data.InstanceGrid = grid;
                vm.Save();
                vm.Redraw();
            });
            button.Width = 35; button.Height = 30; button.CornerRadius = new(6);
            if (grid == Data.InstanceGrid) button.Bind(Button.BackgroundProperty, new DynamicResourceExtension("Picked"));
            controls.Children.Add(button);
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
            list.Children.Clear();
            instanceFilter = search.Text ?? "";
            var games = vm.Versions.Where(g => (Data.ShowHidden || vm.RevealHidden || !Data.For(g).Hidden) &&
                $"{g.Label} {g.Version} {Data.For(g).Notes}".Contains(instanceFilter.Trim(), StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(g => Data.For(g).Pinned);
            foreach (var group in games.GroupBy(g => Data.For(g).Hidden ? "隐藏的版本" : Data.For(g).Pinned ?
                "收藏夹" : g.Problem != null ? "错误的版本" : g.Fabric == null ? "常规版本" : "Fabric 版本"))
            {
                var members = group.ToArray();
                int columns = 1;
                var layout = new ViewportList<Instance[]>(chunk =>
                {
                    var row = new UniformGrid { Columns = columns, Rows = 1 };
                    foreach (var game in chunk) row.Children.Add(InstanceRow(game, Fill));
                    return row;
                }) { Margin = new Thickness(8, 0, 8, 8), ItemsSource = members.Chunk(columns).ToArray() };
                if (Data.InstanceGrid)
                    layout.SizeChanged += (_, e) =>
                    {
                        int next = Math.Clamp((int)((e.NewSize.Width + 8) / 288), 1, Math.Min(4, members.Length));
                        if (next == columns) return;
                        columns = next;
                        layout.ItemsSource = members.Chunk(columns).ToArray();
                    };
                list.Children.Add(FoldSection(group.Key, members.Length, layout,
                    group.Key != "错误的版本" || instanceFilter.Length > 0));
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
        InputChanges.Coalesce(search, Token, Fill);
        Fill();
    }
}

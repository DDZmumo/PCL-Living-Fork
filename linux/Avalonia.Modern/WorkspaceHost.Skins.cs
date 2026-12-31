// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private PlayerWardrobe? wardrobe;
    private PlayerWardrobe Wardrobe => wardrobe ??= new PlayerWardrobe(Data,
        new SkinLibraryStore(Path.Combine(DesktopPaths.Data, "skins"), png =>
        {
            using var decoded = SkiaSharp.SKBitmap.Decode(png);
            if (decoded == null) throw new IOException("无法解码这张 PNG。");
        }));

    private void ShowSkinLibrary(Grid grid, Group group)
    {
        var gallery = new SkinGallery(this);
        var side = gallery.Side();
        var header = gallery.Header();
        var stage = gallery.Scene();
        Grid.SetRowSpan(side, 2);
        Grid.SetColumn(header, 2);
        Grid.SetColumn(stage, 2);
        Grid.SetRow(stage, 1);
        grid.Children.AddRange([side, header, stage]);
        escapeAction = gallery.Back;
        Switch(new Scene(grid, side, header, stage, group, Route.Skins));
        _ = Guard(gallery.OpenAsync);
    }

    private sealed class SkinGallery(WorkspaceHost host)
    {
        private const string ImportIcon = "M12,16 V3 M6,9 L12,3 18,9 M3,15 V21 H21 V15";
        private const string FolderIcon = "M2,6 Q2,4 4,4 H9 L12,7 H20 Q22,7 22,9 V18 Q22,20 20,20 H4 Q2,20 2,18 Z M2,10 H22";
        private const string RefreshIcon = "M20,10 A8,8 0 1 0 19,16 M20,4 V10 H14";
        private readonly PlayerWardrobe wardrobe = host.Wardrobe;
        private SkinLibraryStore Store => wardrobe.Store;
        private readonly CancellationToken token = host.Token;
        private readonly SkinView preview = new() { MaxHeight = 250 };
        private readonly StackPanel controls = Stack(), models = Row(), tabs = Row();
        private readonly TextBlock name = IdentityText("", 19, 8, true), meta = IdentityText("", 12.5, 3);
        private readonly Grid stage = new();
        private readonly WrapPanel tiles = new() { Margin = new(4, 4, 0, 12) };
        private ScrollViewer? list;
        private readonly Dictionary<SkinTextureKind, string?> selected = [];
        private readonly Dictionary<string, Border> borders = [];
        private readonly Dictionary<string, TextBlock> labels = [];
        private IReadOnlyList<SkinLibraryEntry> entries = [];
        private SkinTextureKind kind;
        private bool IsSkin => kind == SkinTextureKind.Skin;
        private string? Selected => selected.GetValueOrDefault(kind);
        private Profile Player => host.Data.Profiles.FirstOrDefault(p => p.Name == host.skinName) ?? host.Data.Profiles[0];
        private bool Animated => host.Data.Motion;
        private Action? cancelRename;
        private int revision, selection;

        internal bool Back()
        {
            if (cancelRename != null) cancelRename();
            else host.Go(Route.Accounts);
            return true;
        }

        internal Task OpenAsync()
        {
            foreach (var k in Enum.GetValues<SkinTextureKind>()) selected[k] = wardrobe.Assigned(Player, k);
            return Reload();
        }

        internal Control Side()
        {
            var panel = new Grid { RowDefinitions = new("Auto,*,Auto") };
            var back = host.RoundAction("M14,6 L8,12 14,18", "返回游戏账号", () => Back(), 32, 14);
            back.Margin = new Thickness(-4, 0, 4, 0);
            panel.Children.Add(Row(back, Text("皮肤库", 20, true)));
            // SkinView renders into the arranged size and has no intrinsic image
            // size. Stretch both the star row and its child, even in a short window.
            var column = new Grid { RowDefinitions = new("*,Auto"), Margin = new Thickness(0, 6, 0, 10),
                MaxHeight = 359 };
            ToolTip.SetTip(preview, "拖动旋转，双击复位");
            models.HorizontalAlignment = HorizontalAlignment.Center;
            models.Margin = new Thickness(0, 12, 0, 0);
            var details = Stack(name, meta, models);
            details.Spacing = 0;
            Grid.SetRow(details, 1);
            column.Children.AddRange([preview, details]);
            Grid.SetRow(column, 1);
            Grid.SetRow(controls, 2);
            controls.Spacing = 8;
            panel.Children.AddRange([column, controls]);
            return new GlassPanel { Child = panel, Subtle = true, Padding = new Thickness(16, 18, 16, 14) };
        }

        internal Control Header()
        {
            var header = new Grid { ColumnDefinitions = new("Auto,Auto,*,Auto"), Margin = new Thickness(4, 0, 4, 12) };
            var title = Text("皮肤库", 22, true);
            title.Margin = new Thickness(0, 0, 16, 0);
            tabs.Spacing = 3;
            var bar = Row(
                host.RoundAction(ImportIcon, "导入 PNG", () => _ = host.Guard(PickFiles), 34),
                host.RoundAction(Icon(Route.Accounts), "导入当前账号的皮肤", () => _ = host.Guard(ImportCurrent), 34),
                host.RoundAction(FolderIcon, "打开文件夹", () => Open(Store.DirectoryFor(kind)), 34),
                host.RoundAction(RefreshIcon, "刷新", () => _ = host.Guard(Reload), 34));
            bar.Spacing = 4;
            foreach (Button button in bar.Children) button.Background = Brushes.Transparent;
            var stripe = Surface(tabs, "Sheet", 22);
            var actions = Surface(bar, "Sheet", 22);
            stripe.Padding = actions.Padding = new Thickness(3);
            stripe.VerticalAlignment = actions.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(stripe, 1);
            Grid.SetColumn(actions, 3);
            header.Children.AddRange([title, stripe, actions]);
            header.SizeChanged += (_, e) => title.IsVisible = e.NewSize.Width >= 390;
            return header;
        }

        internal Control Scene()
        {
            DragDrop.SetAllowDrop(stage, true);
            stage.Background = Brushes.Transparent;
            stage.AddHandler(DragDrop.DragOverEvent, (_, args) => {
                args.DragEffects = args.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
                args.Handled = true;
            });
            stage.AddHandler(DragDrop.DropEvent, (_, args) => {
                args.Handled = true;
                if (args.DataTransfer.TryGetFiles() is { } files) _ = host.Guard(() => Import(files));
            });
            return stage;
        }

        private async Task PickFiles()
        {
            var result = await TopLevel.GetTopLevel(host)!.StorageProvider.OpenFilePickerAsync(new() {
                Title = "导入 PNG", AllowMultiple = true,
                FileTypeFilter = [new FilePickerFileType("PNG") { Patterns = ["*.png"] }]
            });
            if (!token.IsCancellationRequested && result.Count > 0) await Import(result);
        }

        private async Task Import(IEnumerable<IStorageItem> items)
        {
            string[] files = items.OfType<IStorageFile>().Select(file => file.TryGetLocalPath()).OfType<string>()
                .Where(file => file.EndsWith(".png", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (files.Length == 0) throw new IOException("请选择本地 PNG 文件。");
            var target = kind;
            var result = await Task.Run(() => Store.Import(files, target), token);
            if (token.IsCancellationRequested) return;
            if (result.Entries.Count > 0)
            {
                selected[target] = result.Entries[^1].Id;
                if (kind == target) await Reload();
            }
            host.vm.Notify(result.Errors.Count > 0 ? string.Join("\n", result.Errors.Take(3).Select(e => e.File + " · " + e.Message)) :
                $"已导入 {result.Entries.Count} 个{(target == SkinTextureKind.Skin ? "皮肤" : "披风")}");
        }

        private async Task ImportCurrent()
        {
            using var official = host.accountKind == AccountKind.Microsoft ? host.vm.Account?.OpenSkin() : null;
            var current = Player;
            byte[] png;
            var model = SkinModel.Classic;
            if (official != null)
            {
                model = host.vm.Account!.Slim ? SkinModel.Slim : SkinModel.Classic;
                using var bytes = new MemoryStream();
                await official.CopyToAsync(bytes, token);
                png = bytes.ToArray();
            }
            else if (host.accountKind == AccountKind.Site)
                throw new IOException("外置登录角色请从皮肤站下载 PNG 后导入。");
            else if (host.accountKind == AccountKind.Microsoft)
                throw new IOException("当前正版账号没有可用的皮肤。");
            else if (wardrobe.Assigned(current, SkinTextureKind.Skin) is { } id)
            {
                var snapshot = Store.ReadTexture(id);
                png = snapshot.Png;
                model = snapshot.Model;
            }
            else
            {
                using var fallback = AssetLoader.Open(new Uri("avares://PCLLF.Avalonia.Modern/Assets/Steve.png"));
                using var bytes = new MemoryStream();
                await fallback.CopyToAsync(bytes, token);
                png = bytes.ToArray();
            }
            string player = official != null ? host.vm.Account!.Name : current.Name;
            var added = await Task.Run(() => Store.ImportTexture(player, png, SkinTextureKind.Skin, model), token);
            if (token.IsCancellationRequested) return;
            kind = SkinTextureKind.Skin;
            selected[kind] = added.Id;
            await Reload();
        }

        private async Task Reload()
        {
            cancelRename?.Invoke();
            int turn = ++revision;
            var requested = kind;
            tabs.Children.Clear();
            foreach (var k in Enum.GetValues<SkinTextureKind>())
            {
                var pill = ShapePill(host.Btn(k == SkinTextureKind.Skin ? "皮肤" : "披风", () => {
                    if (kind == k) return;
                    kind = k;
                    if (list != null) list.Offset = default;
                    _ = host.Guard(Reload);
                }), k == kind);
                pill.Padding = new Thickness(13, 0);
                if (k != kind) pill.Background = Brushes.Transparent;
                tabs.Children.Add(pill);
            }
            stage.Children.Clear();
            var waiting = new ProgressBar { Height = 3, IsIndeterminate = true, VerticalAlignment = VerticalAlignment.Top };
            stage.Children.Add(waiting);
            controls.Children.Clear();
            IReadOnlyList<SkinLibraryEntry> result;
            try { result = await Task.Run(() => Store.List(requested), token); }
            finally { stage.Children.Remove(waiting); }
            if (turn != revision || token.IsCancellationRequested) return;
            entries = result;
            if (!entries.Any(e => e.Id == Selected)) selected[kind] = entries.FirstOrDefault()?.Id;
            tiles.Children.Clear();
            labels.Clear();
            borders.Clear();
            if (entries.Count == 0)
            {
                var hint = Text(IsSkin ? "导入 64×64 或 64×32 的 PNG 皮肤，也可以直接拖到这里" :
                    "导入 64×32（或其整数倍）的 PNG 披风", 12.5);
                hint.TextAlignment = TextAlignment.Center;
                var intro = Card(IdentityText(IsSkin ? "皮肤库是空的" : "还没有披风", 18, 0, true), hint,
                    ShapePill(host.AsyncBtn("导入", PickFiles), true));
                intro.Padding = new Thickness(32, 26);
                intro.MaxWidth = 396;
                intro.VerticalAlignment = VerticalAlignment.Center;
                intro.HorizontalAlignment = HorizontalAlignment.Center;
                stage.Children.Add(intro);
            }
            else
            {
                if (list == null)
                {
                    list = Scroll(tiles);
                    host.SmoothScroll(list);
                }
                stage.Children.Add(list);
                int index = 0;
                foreach (var entry in entries)
                {
                    var card = Tile(entry, turn);
                    // Animate only the first visible rows. Loading a large gallery
                    // must not create one perpetual animation per skin.
                    if (Animated && index < 12)
                    {
                        var delay = index * .025;
                        card.Opacity = 0;
                        card.Loaded += (_, _) => new Motion(card, 0, .38, .88,
                            t => card.Opacity = Motion.Unit((t - delay) / (1 - delay))).To(1);
                    }
                    tiles.Children.Add(card);
                    index++;
                }
            }
            await UpdatePreview();
        }

        private async Task UpdatePreview()
        {
            int id = ++selection, turn = revision;
            var target = Player;
            var active = wardrobe.Assigned(target, kind);
            var entry = entries.FirstOrDefault(e => e.Id == Selected);
            foreach (var tile in entries)
            {
                bool chosen = tile == entry;
                borders[tile.Id].BorderThickness = new Thickness(chosen ? 2 : 0);
                var model = IsSkin ? (tile.Model == SkinModel.Slim ? "纤细" : "经典") + " · " : "";
                labels[tile.Id].Text = (tile.Id == active ? "使用中 · " : "") + model + $"{tile.Width}×{tile.Height}";
            }
            name.Text = entry?.Name ?? (IsSkin ? "还没有皮肤" : "还没有披风");
            meta.Text = entry == null ? "" : (IsSkin ? "" : "披风 · ") + $"{entry.Width}×{entry.Height}" +
                (entry.Id == active ? " · 使用中" : "");
            meta.IsVisible = entry != null;
            models.Children.Clear();
            models.IsVisible = IsSkin && entry != null;
            if (IsSkin && entry != null)
            {
                foreach (var model in Enum.GetValues<SkinModel>())
                {
                    var toggle = ShapePill(host.AsyncBtn(model == SkinModel.Slim ? "纤细" : "经典", async () => {
                        if (entry.Model == model) return;
                        Store.SetModel(entry.Id, model);
                        await Reload();
                    }), entry.Model == model);
                    toggle.Padding = new Thickness(12, 0);
                    models.Children.Add(toggle);
                }
            }
            controls.Children.Clear();
            var role = ShapePill(host.Btn("", () => { }), false);
            role.Content = SingleLine($"离线角色 · {target.Name} ▾", 13);
            var choices = new ContextMenu { Classes = { "folderMenu" }, Placement = PlacementMode.Bottom,
                ItemsSource = host.Data.Profiles.Select(p => host.Menu("角色 " + p.Name, Icon(Route.Accounts), async () => {
                    host.skinName = p.Name;
                    var companion = IsSkin ? SkinTextureKind.Cape : SkinTextureKind.Skin;
                    selected[companion] = wardrobe.Assigned(p, companion);
                    await UpdatePreview();
                })).ToList() };
            role.ContextMenu = choices;
            role.Click += (_, _) => choices.Open(role);
            var apply = ShapePill(host.AsyncBtn(entry != null && entry.Id == active ? "使用中" : "应用到此角色",
                () => Apply(target.Name, entry!.Id)), true);
            apply.HorizontalAlignment = HorizontalAlignment.Stretch;
            apply.Height = 38;
            apply.IsEnabled = entry != null && entry.Id != active;
            ToolTip.SetTip(apply, "只影响启动器内的离线角色预览");
            controls.Children.AddRange([role, apply]);
            if (active != null)
                controls.Children.Add(ShapePill(host.AsyncBtn(IsSkin ? "恢复默认皮肤" : "隐藏披风",
                    () => Apply(target.Name, null)), false));
            if (host.accountKind == AccountKind.Microsoft && host.vm.Account is { } session)
            {
                if (IsSkin && entry != null)
                {
                    var upload = ShapePill(host.AsyncBtn("上传到正版账号", () =>
                        ChangeMicrosoft(session, "将「" + entry.Name + "」设为此账号的公开皮肤？",
                            session.PrepareSkinUpload(Store, entry.Id))), false);
                    controls.Children.Insert(0, upload);
                }
                if (!IsSkin)
                {
                    var owned = ShapePill(host.Btn("正版披风 ▾", () => { }), false);
                    var items = session.Capes.Select(cape => host.Menu((cape.Active ? "✓ " : "") + cape.Name,
                        Icon(Route.Skins), () => ChangeMicrosoft(session, $"显示披风「{cape.Name}」？",
                            ct => session.SetCapeAsync(cape.Id, ct)))).ToList();
                    items.Add(host.Menu("不显示披风", Icon(Route.Skins),
                        () => ChangeMicrosoft(session, "隐藏此账号的正版披风？", ct => session.SetCapeAsync(null, ct))));
                    var options = new ContextMenu { Classes = { "folderMenu" }, Placement = PlacementMode.Bottom, ItemsSource = items };
                    owned.ContextMenu = options;
                    owned.Click += (_, _) => options.Open(owned);
                    controls.Children.Insert(0, owned);
                }
            }
            if (host.accountKind == AccountKind.Site && host.vm.External is { } external &&
                SkinLibraryService.WardrobeFor(new(AccountProvider.Auth, external.Name, external.Id, external.Server)) is { } closet)
                controls.Children.Insert(0, ShapePill(host.Btn("前往皮肤站衣柜", () => Visit(closet.AbsoluteUri)), false));

            var skin = selected[SkinTextureKind.Skin];
            var cape = selected[SkinTextureKind.Cape];
            var textures = await Task.Run(() => wardrobe.Preview(skin, cape), token);
            if (turn != revision || selection != id || token.IsCancellationRequested) return;
            preview.Show(textures.Skin, textures.Cape, !IsSkin);
            if (entry != null && (IsSkin ? textures.Skin == null : textures.Cape == null))
            {
                meta.Text = LauncherText.Get("预览加载失败，请检查 PNG 文件后刷新。");
                apply.IsEnabled = false;
            }
        }

        private async Task ChangeMicrosoft(MicrosoftSession session, string description, Func<CancellationToken, Task> action)
        {
            host.RequireIdle();
            if (token.IsCancellationRequested || host.vm.Account != session ||
                !await host.vm.Confirm("确认修改正版外观", $"Microsoft · {session.Name}\n{description}")) return;
            token.ThrowIfCancellationRequested();
            host.RequireIdle();
            if (host.vm.Account != session) throw new IOException("游戏账号或角色已切换，请重新选择。");
            var job = host.vm.JobQueue.Enqueue(new("修改正版外观", (_, ct) => action(ct), Retryable: false));
            using var cancel = token.Register(() => host.vm.JobQueue.Cancel(job));
            await job.Completion;
            if (job.State != DesktopJobState.Succeeded || token.IsCancellationRequested || host.vm.Account != session) return;
            host.vm.LoadAvatar(null);
            await UpdatePreview();
        }

        private async Task Apply(string player, string? id)
        {
            host.RequireIdle();
            token.ThrowIfCancellationRequested();
            wardrobe.Apply(player, kind, id);
            selected[kind] = id;
            Save();
            host.vm.Notify(id == null ? "已还原角色外观" : $"已应用到 {player} 的启动器预览");
            await UpdatePreview();
        }

        private void Save()
        {
            host.vm.Save();
            if (host.vm.EffectiveMethod == LoginMethod.Offline)
                host.vm.LoadAvatar(host.Data.Profiles.FirstOrDefault(p => p.Name == host.vm.Player)?.Skin);
        }

        private static readonly SemaphoreSlim Decoders = new(2);
        private async Task Thumbnail(SkinLibraryEntry entry, Border slot, int turn)
        {
            await Decoders.WaitAsync(token);
            try
            {
                if (turn != revision) return;
                var data = await Task.Run(() => Store.ReadTexture(entry.Id, entry.Kind), token);
                if (turn != revision || token.IsCancellationRequested) return;
                if (entry.Kind == SkinTextureKind.Skin)
                {
                    var figure = new SkinView { Width = 62, Height = 120 };
                    figure.Show(data, tile: true);
                    slot.Child = figure;
                }
                else
                {
                    var bitmap = new Bitmap(new MemoryStream(data.Png, false));
                    int ux = bitmap.PixelSize.Width / 64, uy = bitmap.PixelSize.Height / 32;
                    var picture = new Image { Width = 60, Height = 96,
                        Source = new CroppedBitmap(bitmap, new PixelRect(ux, uy, 10 * ux, 16 * uy)) };
                    picture.DetachedFromVisualTree += (_, _) => bitmap.Dispose();
                    RenderOptions.SetBitmapInterpolationMode(picture, BitmapInterpolationMode.None);
                    slot.Child = picture;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (turn == revision && !token.IsCancellationRequested) slot.Child = Hint("预览加载失败，请检查 PNG 文件后刷新。");
            }
            finally { Decoders.Release(); }
        }

        private Control Tile(SkinLibraryEntry entry, int turn)
        {
            var slot = new Border { Height = IsSkin ? 120 : 96 };
            slot.Loaded += (_, _) => _ = host.Guard(() => Thumbnail(entry, slot, turn));
            var label = IdentityText(entry.Name, 13.5, 10, true);
            var info = IdentityText("", 11.5, 2);
            labels[entry.Id] = info;
            var stack = Stack(slot, label, info);
            stack.Spacing = 0;
            var select = host.AsyncBtn(entry.Name, async () => {
                cancelRename?.Invoke();
                selected[kind] = entry.Id;
                await UpdatePreview();
            });
            select.Classes.Clear();
            select.Padding = new Thickness(10, 14, 10, 12);
            select.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            select.HorizontalAlignment = HorizontalAlignment.Stretch;
            select.Content = stack;
            select.Background = Brushes.Transparent;
            ToolTip.SetTip(select, entry.Name);
            var outline = new Border { CornerRadius = new(12), IsHitTestVisible = false };
            outline.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("Action"));
            borders[entry.Id] = outline;
            var inner = new Grid { Background = Brushes.Transparent, Children = { select, outline } };
            var card = new GlassPanel { Width = 132, Margin = new Thickness(0, 0, 12, 12), Child = inner };
            var move = new TranslateTransform();
            card.RenderTransform = move;
            var edit = host.RoundAction(AccountEdit, "重命名", () => Rename(entry, inner), 30, 14);
            var remove = host.RoundAction(Filled(LegacyBaseIcons.IconButtonDelete), "删除", null, 30, 14);
            edit.HorizontalAlignment = HorizontalAlignment.Left;
            remove.HorizontalAlignment = HorizontalAlignment.Right;
            foreach (var tool in new[] { edit, remove })
            {
                tool.VerticalAlignment = VerticalAlignment.Top;
                tool.Margin = new Thickness(7);
                tool.Opacity = 0;
                tool.IsHitTestVisible = tool.IsTabStop = false;
                inner.Children.Add(tool);
            }
            var lift = new Motion(card, 0, .30, .8, t => move.Y = -3 * t);
            var reveal = new Motion(card, 0, .28, 1, t => {
                foreach (var tool in new[] { edit, remove }) {
                    tool.Opacity = Motion.Unit(t);
                    tool.IsHitTestVisible = tool.IsTabStop = t > .5;
                }
            });
            var reset = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            string? savedText = null;
            void Disarm()
            {
                reset.Stop();
                if (savedText == null) return;
                info.Text = savedText;
                savedText = null;
                info.ClearValue(TextBlock.ForegroundProperty);
            }
            reset.Tick += (_, _) => Disarm();
            card.PointerEntered += (_, _) => { lift.To(1, !Animated); reveal.To(1, !Animated); };
            card.PointerExited += (_, _) => { lift.To(0, !Animated); reveal.To(0, !Animated); Disarm(); };
            card.DetachedFromVisualTree += (_, _) => Disarm();
            remove.Click += (_, _) => {
                if (savedText == null)
                {
                    savedText = info.Text;
                    info.Text = "确认删除？";
                    info.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("DangerInk"));
                    reset.Start();
                    return;
                }
                Disarm();
                _ = host.Guard(async () => { wardrobe.Remove(entry); Save(); await Reload(); });
            };
            return card;
        }

        private void Rename(SkinLibraryEntry entry, Grid container)
        {
            cancelRename?.Invoke();
            var box = Edit("名称", entry.Name);
            box.Margin = new Thickness(7, 0, 7, 22);
            box.VerticalAlignment = VerticalAlignment.Bottom;
            container.Children.Add(box);
            void Done() { container.Children.Remove(box); cancelRename = null; }
            cancelRename = Done;
            host.Enter(box, async () => {
                var replacement = wardrobe.Rename(entry, box.Text?.Trim() ?? "");
                if (Selected == entry.Id) selected[kind] = replacement.Id;
                Done();
                Save();
                await Reload();
            });
            box.Focus();
            box.SelectAll();
        }
    }
}

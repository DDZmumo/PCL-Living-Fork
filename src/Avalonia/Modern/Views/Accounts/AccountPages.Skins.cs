// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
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
using static PCLLF.Modern.WorkspaceControls;
using static PCLLF.Modern.LivingPage;
using static PCLLF.Modern.WorkspaceLayout;

namespace PCLLF.Modern;

internal sealed partial class AccountPages : WorkspacePage
{
    private PlayerWardrobe? wardrobe;
    private (string Owner, string? Skin, string? Cape)? skinPreview;
    private PlayerWardrobe Wardrobe => wardrobe ??= new PlayerWardrobe(Data, PlayerWardrobe.OpenStore());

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
        Pages.Layout.Switch(new Scene(grid, side, header, stage, group, Route.Skins));
        _ = Guard(gallery.OpenAsync);
    }

    private sealed class SkinGallery(AccountPages host)
    {
        private const string ImportIcon = "M12,4 V15 M7,10 L12,15 L17,10 M5,19 H19";
        private const string FolderIcon = "M3,7 V18 A1,1 0 0 0 4,19 H20 A1,1 0 0 0 21,18 V9 A1,1 0 0 0 20,8 H12 L10,5 H4 A1,1 0 0 0 3,6 Z";
        private const string RefreshIcon = "M19,8 A8,8 0 1 0 20,13 M19,3 V8 H14";
        private const string AccountIcon = "M12,12 A4,4 0 1 0 12,4 A4,4 0 1 0 12,12 M4,20 A8,6 0 0 1 20,20";
        private readonly PlayerWardrobe wardrobe = host.Wardrobe;
        private SkinLibraryStore Store => wardrobe.Store;
        private readonly CancellationToken token = host.Token;
        private readonly SkinView preview = new() { MaxHeight = 250 };
        private readonly StackPanel controls = Stack(), models = Row(), tabs = Row();
        private readonly TextBlock name = IdentityText("", 19, 8, true), meta = IdentityText("", 12.5, 3);
        private readonly Grid stage = new();
        private readonly WrapPanel tiles = new() { Margin = new(4, 2, 4, 12) };
        private ScrollViewer? list;
        private Button? importButton;
        private readonly Dictionary<SkinTextureKind, string?> selected = [];
        private readonly Dictionary<string, Border> borders = [];
        private readonly Dictionary<string, TextBlock> labels = [];
        private IReadOnlyList<SkinLibraryEntry> entries = [];
        private SkinTextureKind kind;
        private bool IsSkin => kind == SkinTextureKind.Skin;
        private string? Selected => selected.GetValueOrDefault(kind);
        private Profile Player => host.Data.Profiles.FirstOrDefault(p => p.Name == host.skinName) ?? host.Data.Profiles[0];
        private bool Animated => host.Data.Motion;
        private MicrosoftSession? Official => host.accountKind == AccountKind.Microsoft ? host.vm.Account : null;
        private ExternalSession? Site => host.accountKind == AccountKind.Site ? host.SelectedSite : null;
        private string Owner => Official is { } ms ? "msa:" + ms.Id :
            Site is { } external ? ExternalKey(external.Server, external.Id) : "offline:" + Player.Name;
        private bool Offline => host.accountKind != AccountKind.Site && Official == null;
        private Border? noCapeBorder;
        private TextBlock? noCapeLabel;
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
            foreach (var k in Enum.GetValues<SkinTextureKind>()) selected[k] = Offline ? wardrobe.Assigned(Player, k) : null;
            if (host.skinPreview is { } previous && previous.Owner == Owner)
            {
                selected[SkinTextureKind.Skin] = previous.Skin ?? selected[SkinTextureKind.Skin];
                selected[SkinTextureKind.Cape] = previous.Cape ?? selected[SkinTextureKind.Cape];
            }
            return Reload();
        }

        internal Control Side()
        {
            AutomationProperties.SetAutomationId(preview, "Skin.Preview");
            AutomationProperties.SetAutomationId(name, "Skin.Name");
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
            var header = new Grid { ColumnDefinitions = new("Auto,Auto,*,Auto"), RowDefinitions = new("Auto,Auto"),
                Margin = new Thickness(4, 6, 4, 14) };
            var title = host.AccountHeading("皮肤库");
            title.Margin = new Thickness(0, 0, 6, 0);
            tabs.Spacing = 6;
            importButton = host.RoundAction(ImportIcon, "导入 PNG", () => _ = host.Guard(PickFiles), 34);
            var bar = Row(importButton,
                host.RoundAction(AccountIcon, "导入当前账号的皮肤", () => _ = host.Guard(ImportCurrent), 34),
                host.RoundAction(FolderIcon, "打开文件夹", () => host.Open(Store.DirectoryFor(kind)), 34),
                host.RoundAction(RefreshIcon, "刷新", () => _ = host.Guard(Reload), 34));
            AutomationProperties.SetAutomationId(bar, "Skin.Tools");
            bar.Spacing = 4;
            foreach (Button button in bar.Children) button.Background = Brushes.Transparent;
            var stripe = new GlassPanel { Child = tabs, CornerRadius = new(21) };
            var actions = new GlassPanel { Child = bar, CornerRadius = new(21) };
            stripe.Padding = actions.Padding = new Thickness(4);
            stripe.VerticalAlignment = actions.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(stripe, 1);
            Grid.SetColumn(actions, 3);
            header.Children.AddRange([title, stripe, actions]);
            // The 128 × 48 caption controls overlap the first 13 px of this
            // workspace. Keep WPF's 116 px clearance or put the tools below
            // the caption entirely. Measure the translated pills, not a fixed
            // Chinese title width, when deciding whether the row still fits.
            double titleWidth = 0;
            void ArrangeTools()
            {
                var width = header.Bounds.Width;
                if (width <= 0 || stripe.Bounds.Width <= 0 || bar.Bounds.Width <= 0) return;
                if (title.IsVisible) titleWidth = Math.Max(titleWidth, title.DesiredSize.Width);
                const double clearance = 112; // 4 px outer margin + 112 px here
                var tabWidth = stripe.DesiredSize.Width;
                var toolWidth = bar.DesiredSize.Width + 8;
                var oneLine = titleWidth + tabWidth + 8 + toolWidth;
                bool belowCaption = width < oneLine + clearance;
                bool stacked = width < tabWidth + 8 + toolWidth;
                title.IsVisible = width >= (stacked ? titleWidth + tabWidth : oneLine);
                header.Margin = new Thickness(4, belowCaption ? 18 : 6, 4, 14);
                Grid.SetRow(actions, stacked ? 1 : 0);
                Grid.SetColumn(actions, stacked ? 0 : 3);
                Grid.SetColumnSpan(actions, stacked ? 4 : 1);
                actions.HorizontalAlignment = stacked ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                actions.Margin = new Thickness(0, stacked ? 8 : 0, belowCaption ? 0 : clearance, 0);
            }
            header.SizeChanged += (_, _) => ArrangeTools();
            stripe.SizeChanged += (_, _) => ArrangeTools();
            bar.SizeChanged += (_, _) => ArrangeTools();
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
            var result = await TopLevel.GetTopLevel(host.deck)!.StorageProvider.OpenFilePickerAsync(new() {
                Title = "导入 PNG", AllowMultiple = true,
                FileTypeFilter = [new FilePickerFileType("PNG") { Patterns = ["*.png"] }]
            });
            if (!token.IsCancellationRequested && result.Count > 0) await Import(result);
        }

        private async Task Import(IEnumerable<IStorageItem> items)
        {
            if (!IsSkin && Official != null) throw new IOException("正版披风只能从账号拥有的披风中选择。");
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
            var owner = host.vm.CaptureSelection();
            var microsoft = Official;
            var site = Site;
            var current = Player;
            var source = Owner;
            bool StillSelected() => !token.IsCancellationRequested && owner() && source == Owner &&
                microsoft == Official && site == Site;
            using var official = microsoft?.OpenSkin();
            string player = microsoft?.Name ?? site?.Name ?? current.Name;
            byte[] png;
            var model = SkinModel.Classic;
            if (official != null)
            {
                model = microsoft!.Slim ? SkinModel.Slim : SkinModel.Classic;
                using var bytes = new MemoryStream();
                await official.CopyToAsync(bytes, token);
                png = bytes.ToArray();
            }
            else if (host.accountKind == AccountKind.Site)
            {
                if (site == null) throw new IOException("请先选择外置登录角色。");
                var texture = site.CurrentSkin();
                if (texture == null)
                {
                    if (!StillSelected() || !await site.RefreshAppearanceAsync(token) || !StillSelected()) return;
                    if (host.vm.External == site) host.vm.LoadAvatar(null);
                    texture = site.CurrentSkin() ?? throw new IOException("该角色没有可导入的皮肤。");
                }
                png = texture.Png;
                model = texture.Model;
            }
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
            if (!StillSelected()) return;
            var added = await Task.Run(() => Store.ImportTexture(player, png, SkinTextureKind.Skin, model), token);
            if (!StillSelected()) return;
            kind = SkinTextureKind.Skin;
            selected[kind] = added.Id;
            await Reload();
        }

        private async Task Reload()
        {
            cancelRename?.Invoke();
            int turn = ++revision;
            var requested = kind;
            if (importButton != null) importButton.IsEnabled = IsSkin || Official == null;
            tabs.Children.Clear();
            foreach (var k in Enum.GetValues<SkinTextureKind>())
            {
                var pill = ShapePill(host.Btn(k == SkinTextureKind.Skin ? "皮肤" : "披风", () => {
                    if (kind == k) return;
                    kind = k;
                    preview.TurnToBack(!IsSkin);
                    if (list != null) list.Offset = default;
                    _ = host.Guard(Reload);
                }), k == kind);
                AutomationProperties.SetAutomationId(pill, "Skin.Tab." + k);
                pill.Padding = new Thickness(13, 0);
                if (k != kind) pill.Background = Brushes.Transparent;
                tabs.Children.Add(pill);
            }
            stage.Children.Clear();
            var waiting = new ProgressBar { Height = 3, IsIndeterminate = Animated, VerticalAlignment = VerticalAlignment.Top };
            stage.Children.Add(waiting);
            controls.Children.Clear();
            IReadOnlyList<SkinLibraryEntry> result;
            try { result = !IsSkin && Official != null ? [] : await Task.Run(() => Store.List(requested), token); }
            finally { stage.Children.Remove(waiting); }
            if (turn != revision || token.IsCancellationRequested) return;
            entries = result;
            if (!entries.Any(e => e.Id == Selected)) selected[kind] = IsSkin ? entries.FirstOrDefault()?.Id : null;
            tiles.Children.Clear();
            labels.Clear();
            borders.Clear();
            noCapeBorder = null;
            noCapeLabel = null;
            if (entries.Count == 0 && (IsSkin || Official == null))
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
                Reveal([intro]);
            }
            else
            {
                if (list == null)
                {
                    list = Scroll(tiles);
                    host.SmoothScroll(list);
                }
                stage.Children.Add(list);
                if (!IsSkin && Official is { } session)
                {
                    tiles.Children.Add(CapeChoice(null, !session.Capes.Any(c => c.Active), session));
                    foreach (var cape in session.Capes) tiles.Children.Add(CapeChoice(cape, cape.Active, session));
                }
                else if (!IsSkin && Offline)
                    tiles.Children.Add(CapeChoice(null, wardrobe.Assigned(Player, kind) == null, null));
                foreach (var entry in entries)
                    tiles.Children.Add(new Border { Child = Tile(entry, turn) });
                Reveal(tiles.Children.Take(18));
            }
            await UpdatePreview();
        }

        private void Reveal(IEnumerable<Control> controls)
        {
            if (!Animated || TopLevel.GetTopLevel(host.deck) is not { } root) return;
            var turn = revision;
            var poses = controls.Select(card => new Pose(card)).ToArray();
            foreach (var pose in poses) pose.Apply(0, 14, .96);
            TimeSpan? last = null;
            double elapsed = 0;
            void Frame(TimeSpan timestamp)
            {
                if (token.IsCancellationRequested || turn != revision) return;
                if (last.HasValue) elapsed += Math.Clamp((timestamp - last.Value).TotalMilliseconds, 1, 25);
                last = timestamp;
                bool pending = false;
                for (int i = 0; i < poses.Length; i++)
                {
                    double t = Animated ? Motion.Unit((elapsed - 30 * Math.Min(i, 12)) / 330) : 1;
                    double rest = (1 - t) * (1 - t) * (1 - t);
                    poses[i].Apply(1 - rest, rest * 14, 1 - .04 * rest);
                    pending |= t < 1;
                }
                if (pending) root.RequestAnimationFrame(Frame);
            }
            root.RequestAnimationFrame(Frame);
        }

        private Control CapeChoice(MicrosoftCape? cape, bool active, MicrosoftSession? session)
        {
            var title = cape?.Name ?? "不显示披风";
            var caption = IdentityText(active ? "使用中" : cape == null ? "隐藏披风" : "正版披风", 11.5, 2);
            var glyph = AgentIcon(cape == null ? "M7,7 L17,17 M17,7 L7,17" : "M6,3 H18 L21,21 L12,18 L3,21 Z", 18);
            glyph.HorizontalAlignment = HorizontalAlignment.Center;
            var slot = Surface(glyph, "Field", 8);
            slot.Width = 60;
            slot.Height = 96;
            slot.HorizontalAlignment = HorizontalAlignment.Center;
            var stack = Stack(slot, IdentityText(title, 13.5, 10, true), caption);
            stack.Spacing = 0;
            int turn = revision;
            var button = host.AsyncBtn(title, async () =>
            {
                if (token.IsCancellationRequested || revision != turn || IsSkin) return;
                if (session == null) await Apply(Player.Name, null);
                else if (!active)
                    await ChangeMicrosoft(session, cape == null ? "隐藏此账号的正版披风？" : $"显示披风「{cape.Name}」？",
                        ct => session.SetCapeAsync(cape?.Id, ct));
            });
            button.Classes.Remove("slim");
            button.HorizontalAlignment = button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Background = Brushes.Transparent;
            button.Padding = new Thickness(12, 14, 12, 12);
            button.Content = stack;
            var border = new Border { CornerRadius = new(12), BorderThickness = new Thickness(active ? 2 : 0), IsHitTestVisible = false };
            border.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("Action"));
            if (session == null) { noCapeBorder = border; noCapeLabel = caption; }
            var card = new GlassPanel { Width = 132, Margin = new Thickness(0, 0, 12, 12),
                Child = new Grid { Children = { button, border } } };
            var move = new TranslateTransform();
            card.RenderTransform = move;
            var lift = new Motion(card, 0, .3, .8, t => move.Y = -3 * t);
            card.PointerEntered += (_, _) => lift.To(1, !Animated);
            card.PointerExited += (_, _) => lift.To(0, !Animated);
            return new Border { Child = card };
        }

        private async Task UpdatePreview()
        {
            int id = ++selection, turn = revision;
            var target = Player;
            var wornSkin = Offline ? wardrobe.Assigned(target, SkinTextureKind.Skin) : null;
            var wornCape = Offline ? wardrobe.Assigned(target, SkinTextureKind.Cape) : null;
            var active = IsSkin ? wornSkin : wornCape;
            if (noCapeBorder != null && noCapeLabel != null)
            {
                noCapeBorder.BorderThickness = new Thickness(active == null && Selected == null ? 2 : 0);
                noCapeLabel.Text = LauncherText.Get(active == null ? "使用中" : "隐藏披风");
            }
            var entry = entries.FirstOrDefault(e => e.Id == Selected);
            foreach (var tile in entries)
            {
                bool chosen = tile == entry;
                borders[tile.Id].BorderThickness = new Thickness(chosen ? 2 : 0);
                var model = IsSkin ? (tile.Model == SkinModel.Slim ? "纤细" : "经典") + " · " : "";
                labels[tile.Id].Text = (tile.Id == active ? "使用中 · " : "") + model + $"{tile.Width}×{tile.Height}";
            }
            name.Text = entry?.Name ?? LauncherText.Get(IsSkin ? "还没有皮肤" : entries.Count == 0 ? "还没有披风" : "选择一个披风");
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
                    toggle.Height = 30;
                    models.Children.Add(toggle);
                }
            }
            controls.Children.Clear();
            var role = ShapePill(host.Btn("", () => { }), false);
            role.Content = SingleLine($"离线角色 · {target.Name} ▾", 13);
            AutomationProperties.SetAutomationId(role, "Skin.Role");
            ToolTip.SetTip(role, target.Name);
            var choices = new ContextMenu { Classes = { "folderMenu", "choiceMenu" }, Placement = PlacementMode.Bottom };
            foreach (var p in host.Data.Profiles)
            {
                var option = host.Menu("角色 " + p.Name, Icon(Route.Accounts), async () => {
                    if (token.IsCancellationRequested || target.Name == p.Name) return;
                    host.skinName = p.Name;
                    // Like GlassSkinLibrary.RefreshAccount, change both slots
                    // together. A preview belongs only to the previous role.
                    foreach (var slot in Enum.GetValues<SkinTextureKind>()) selected[slot] = wardrobe.Assigned(p, slot);
                    await Reload();
                });
                option.IsChecked = target.Name == p.Name;
                choices.Items.Add(option);
            }
            role.ContextMenu = choices;
            role.Click += (_, _) => choices.Open(role);
            var apply = ShapePill(host.AsyncBtn(entry != null && entry.Id == active ? "使用中" : "应用到此角色",
                () => Apply(target.Name, entry!.Id)), true);
            apply.HorizontalAlignment = HorizontalAlignment.Stretch;
            AutomationProperties.SetAutomationId(apply, "Skin.Apply");
            apply.Height = 38;
            apply.IsEnabled = entry != null && entry.Id != active;
            ToolTip.SetTip(apply, "下次用这个离线角色启动时，在本机游戏中应用。需要 Java 8 或更高版本。");
            if (Offline) controls.Children.AddRange([role, apply]);
            if (IsSkin && active != null)
                controls.Children.Add(ShapePill(host.AsyncBtn("恢复默认皮肤",
                    () => Apply(target.Name, null)), false));
            if (host.accountKind == AccountKind.Microsoft && host.vm.Account is { } session)
            {
                if (IsSkin)
                {
                    var upload = ShapePill(host.AsyncBtn("上传到正版账号", () =>
                        ChangeMicrosoft(session, "将「" + entry!.Name + "」设为此账号的公开皮肤？",
                            session.PrepareSkinUpload(Store, entry.Id))), true);
                    upload.IsEnabled = entry != null;
                    upload.HorizontalAlignment = HorizontalAlignment.Stretch;
                    upload.Height = 38;
                    controls.Children.Add(upload);
                }
                else
                {
                    name.Text = LauncherText.Get("正版披风");
                    meta.Text = LauncherText.Get("在右侧选择要显示的披风");
                    meta.IsVisible = true;
                }
                controls.Children.Add(IdentityText($"应用到：{session.Name} · 正版", 12, 0));
            }
            if (Site is { } external)
            {
                var closet = SkinLibraryService.WardrobeFor(new(AccountProvider.Auth, external.Name, external.Id, external.Server));
                if (closet != null) controls.Children.Add(ShapePill(host.Btn("在网站衣柜中上传", () => host.Visit(closet.AbsoluteUri)), true));
                else controls.Children.Add(Hint("该外置登录站点未配置皮肤衣柜。"));
                controls.Children.Add(IdentityText($"应用到：{external.Name} · 外置登录", 12, 0));
            }

            var skin = selected[SkinTextureKind.Skin];
            var selectedCape = selected[SkinTextureKind.Cape];
            var cape = IsSkin && Offline ? wornCape : selectedCape;
            // Remember manual previews only. On reopening the library the
            // current role may already be wearing a different texture.
            host.skinPreview = (Owner, skin == wornSkin ? null : skin, selectedCape == wornCape ? null : selectedCape);
            var textures = await Task.Run(() => wardrobe.Preview(skin, cape), token);
            if (turn != revision || selection != id || token.IsCancellationRequested) return;
            var character = textures.Skin;
            if (!IsSkin && character == null && Official is { } current)
            {
                using var stream = current.OpenSkin();
                if (stream is MemoryStream bytes)
                    character = new SkinLibraryTexture(bytes.ToArray(), current.Slim ? SkinModel.Slim : SkinModel.Classic);
            }
            if (!IsSkin && character == null) character = Site?.CurrentSkin(standardSizeOnly: true);
            preview.Show(character, textures.Cape, !IsSkin);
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
            if (IsSkin) await UpdatePreview();
            else await Reload();
        }

        private async Task Apply(string player, string? id)
        {
            host.RequireIdle();
            token.ThrowIfCancellationRequested();
            wardrobe.Apply(player, kind, id);
            selected[kind] = id;
            Save();
            host.vm.Notify(id == null ? "已还原角色外观" : $"已为 {player} 保存，下次离线启动时应用");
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
                if (turn != revision || token.IsCancellationRequested || kind != entry.Kind) return;
                cancelRename?.Invoke();
                selected[kind] = entry.Id;
                await UpdatePreview();
            });
            select.Classes.Clear();
            select.Padding = new Thickness(12, 14, 12, 12);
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
            var remove = host.RoundAction("M5,7 H19 M10,7 V5 H14 V7 M7,7 L8,20 H16 L17,7", "删除", null, 30, 14);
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
            void Hover(bool over)
            {
                lift.To(over && Animated ? 1 : 0, !Animated);
                reveal.To(over ? 1 : 0, !Animated);
                if (!over) Disarm();
            }
            card.PointerEntered += (_, _) => Hover(true);
            card.PointerExited += (_, _) => { Disarm(); Hover(card.IsKeyboardFocusWithin); };
            card.GotFocus += (_, _) => Hover(true);
            card.LostFocus += (_, _) => Hover(card.IsPointerOver || card.IsKeyboardFocusWithin);
            card.DetachedFromVisualTree += (_, _) => Disarm();
            remove.Click += (_, _) => {
                if (savedText == null)
                {
                    savedText = info.Text;
                    info.Text = LauncherText.Get("再点一次删除");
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

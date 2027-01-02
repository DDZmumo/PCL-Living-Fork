// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using PCLCS;
using PCLLF.Desktop.Backend;
using System.Text.RegularExpressions;
using static PCLLF.Modern.WorkspaceControls;
using static PCLLF.Modern.LivingPage;

namespace PCLLF.Modern;

internal sealed partial class AccountPages : WorkspacePage
{
    private (AccountKind Kind, string? Server)? displayedDeck;
    private sealed class AccountFace
    {
        internal Grid Content { get; } = new();
        internal Border Shade { get; } = new() { Background = Brushes.Black, IsHitTestVisible = false };
        internal StackPanel Body { get; } = Stack();
        internal List<Control> FrontOnly { get; } = [];
        internal StackPanel? Footer { get; set; }
        internal TranslateTransform FooterShift { get; } = new();
        internal Border Frame { get; }
        internal Pose Pose { get; }

        internal AccountFace()
        {
            Body.Spacing = 0;
            Body.Margin = new Thickness(22, 25);
            Content.Children.Add(Body);
            // The optional card picture sits over a window-aligned glass sample.
            var frost = new GlassPanel { CornerRadius = new(18), IsHitTestVisible = false };
            AutomationProperties.SetAutomationId(frost, "Account.CardFrost");
            Frame = new Border
            {
                Background = Brushes.Transparent, CornerRadius = new(18),
                Child = new Grid { Children = { frost, Content, Shade } }
            };
            Frame.UseLayoutRounding = false;
            Frame.ClipToBounds = true;
            Frame.BoxShadow = BoxShadows.Parse("0 6 24 0 #38000000");
            Frame.HorizontalAlignment = HorizontalAlignment.Center;
            Frame.VerticalAlignment = VerticalAlignment.Center;
            Pose = new Pose(Frame);
        }

        internal void Place(AccountCarousel layout, double rank, int fromFront, double presence)
        {
            var distance = Math.Abs(rank);
            var opacity = Motion.Unit(AccountCarousel.Depth + 1 - distance) * Motion.Unit(presence);
            Frame.IsVisible = opacity > .01;
            if (!Frame.IsVisible) return;
            double depth = Math.Min(AccountCarousel.Depth, distance);
            Frame.Width = layout.Width;
            Frame.Height = layout.Height;
            // With the rail expanded the last 25 DIP of the normal 192 DIP
            // minimum may be unavailable. Keep both UUID actions on the card.
            bool compact = layout.Width < 192;
            Body.Margin = new Thickness(compact ? 12 : 22, 25);
            Pose.Offset.X = Math.Sign(rank) * layout.Shift(depth);
            Pose.Apply(opacity, 120 * (1 - presence), AccountCarousel.Scale(depth));
            Frame.ZIndex = 1001 - Math.Abs(fromFront);
            Frame.IsHitTestVisible = opacity > .05 && distance < AccountCarousel.Depth + .5;
            Shade.Opacity = .06 * Math.Min(depth, 3);
            Content.IsEnabled = Content.IsHitTestVisible = fromFront == 0;
            Body.Opacity = layout.Preview(distance);
            if (Footer != null)
            {
                double inset = compact ? 6 : AccountCarousel.UuidInset;
                Footer.Margin = new Thickness(inset, 0, inset, 9);
                FooterShift.X = Motion.Unit(rank) * Math.Max(0, layout.Width - Footer.Bounds.Width - 2 * inset);
                Footer.Opacity = Body.Opacity;
            }
            foreach (var part in FrontOnly) part.Opacity = Motion.Unit(1 - 2 * distance);
        }
    }

    private Grid IdentityDeck(Grid header)
    {
        var site = accountKind == AccountKind.Site ? SiteAccount : null;
        var entries = site != null ? site.Roles.Select(role => new Identity(null, null, role, site.Server)).ToList() :
            accountKind == AccountKind.Microsoft
            ? signedAccounts.Select(ms => new Identity(null, ms)).ToList()
            : Data.Profiles.Select(profile => new Identity(profile, null)).ToList();
        int last = entries.Count;
        int selected = focusedAccount == "add" ? last : entries.FindIndex(x => x.Key == focusedAccount);
        if (selected < 0 && vm.PickingDefault)
            selected = entries.FindIndex(x => x.Local != null ? x.Local.Name == Data.ProfileName :
                x.Session != null ? x.Session == vm.DefaultMicrosoft :
                x.Server == vm.DefaultExternal?.Server && x.Id == vm.DefaultExternal?.Id);
        if (selected < 0) selected = Math.Max(0, entries.FindIndex(x => x.Current(vm)));
        var cards = entries.Select(ProfileCard).Append(site == null ? NewAccountCard() : SiteCard()).ToArray();
        var stage = new Grid { ColumnDefinitions = new("50,*,50"), MaxHeight = AccountCarousel.MaxHeight + 2 * AccountCarousel.Inset };
        stage.SizeChanged += (_, e) =>
        {
            var gutter = new GridLength(e.NewSize.Width < 292 ? 42 : 50);
            stage.ColumnDefinitions[0].Width = stage.ColumnDefinitions[2].Width = gutter;
        };
        var lane = new Grid { Background = Brushes.Transparent, Focusable = true, Margin = new Thickness(0, AccountCarousel.Inset) };
        Grid.SetColumn(lane, 1);
        double position = selected;
        var deckKey = (accountKind, site?.Server);
        bool animate = Data.Motion && Pages.Layout.VisiblePage != Route.Skins && (Pages.Layout.VisiblePage != Route.Accounts || displayedDeck != deckKey);
        displayedDeck = deckKey;
        var lifetime = Token;
        var presence = Enumerable.Repeat(1d, cards.Length).ToArray();
        int initial = selected;
        if (animate)
            for (int i = Math.Max(0, initial - AccountCarousel.Depth); i <= Math.Min(last, initial + AccountCarousel.Depth); i++)
                presence[i] = 0;
        double widest = 0;
        AccountCarousel fit = default;
        void Layout(double value)
        {
            if (lifetime.IsCancellationRequested) return;
            position = value;
            var front = AccountCarousel.Front(value, last);
            for (int i = 0; i <= last; i++) cards[i].Place(fit, i - value, i - front, presence[i]);
        }
        var slide = new Motion(lane, position, .42, .82, Layout);
        var dots = Row();
        var back = RoundAction("M14,6 L8,12 14,18", "上一个", null, 40, 18);
        var next = RoundAction("M10,6 L16,12 10,18", "下一个", null, 40, 18);
        back.Click += (_, _) => Move(selected - 1);
        next.Click += (_, _) => Move(selected + 1);
        foreach (var arrow in new[] { back, next })
        {
            arrow.Background = Brushes.Transparent;
            var frame = new GlassPanel { Child = arrow, CornerRadius = new(21), Padding = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            Grid.SetColumn(frame, arrow == back ? 0 : 2);
            stage.Children.Add(frame);
        }
        stage.Children.Add(lane);
        dots.Spacing = 0;
        var indicator = new GlassPanel { Child = dots, CornerRadius = new(11) };
        indicator.HorizontalAlignment = HorizontalAlignment.Center;
        indicator.VerticalAlignment = VerticalAlignment.Top;
        indicator.Margin = new Thickness(0, 11, 0, 0);
        indicator.Padding = new Thickness(8, 0);
        var heading = header.Children[0];
        void AlignIndicator()
        {
            var width = header.Bounds.Width;
            if (width <= 0) return;
            var label = heading.DesiredSize.Width + 12;
            var marker = indicator.DesiredSize.Width;
            // Centre over the cards when possible. An expanded rail, a long
            // translated heading or eleven dots may leave too little room.
            bool stacked = width < label + marker;
            bool centred = stacked || width >= 2 * Math.Max(label, 116) + marker;
            Grid.SetRow(indicator, stacked ? 1 : 0);
            indicator.HorizontalAlignment = centred ? HorizontalAlignment.Center : HorizontalAlignment.Right;
            indicator.Margin = stacked ? new Thickness(0, 0, 0, 8) : new Thickness(0, centred ? 11 : 16, 0, 0);
        }
        heading.SizeChanged += (_, _) => AlignIndicator();
        header.SizeChanged += (_, _) => AlignIndicator();
        indicator.SizeChanged += (_, _) => AlignIndicator();
        header.Children.Add(indicator);
        for (int i = 0; i <= last; i++)
        {
            int target = i;
            var label = i == last ? site != null ? "切换验证服务器" : "添加账号" : entries[i].Name;
            var dot = Btn(label, () => Move(target));
            dot.Classes.Remove("slim");
            dot.Content = Surface(new Border { Width = 6, Height = 6 }, "Ink", 3, false);
            dot.Width = 12;
            dot.Height = 18;
            dot.Padding = default;
            dot.Background = Brushes.Transparent;
            Avalonia.Automation.AutomationProperties.SetName(dot, label);
            ToolTip.SetTip(dot, label);
            dots.Children.Add(dot);
        }
        void Move(int index)
        {
            if (lifetime.IsCancellationRequested) return;
            index = Math.Clamp(index, 0, last);
            if (selected != index)
            {
                escapeAction?.Invoke();
                // A swipe owns the stack immediately. A delayed entrance must
                // not hide a card again after the user has brought it forward.
                if (animate)
                {
                    animate = false;
                    Array.Fill(presence, 1d);
                    Layout(position);
                }
            }
            selected = index;
            focusedAccount = selected == last ? "add" : entries[selected].Key;
            back.IsEnabled = selected > 0;
            next.IsEnabled = selected < last;
            back.Opacity = back.IsEnabled ? 1 : .36;
            next.Opacity = next.IsEnabled ? 1 : .36;
            int first = Math.Clamp(selected - 5, 0, Math.Max(0, last - 10));
            for (int i = 0; i <= last; i++)
            {
                var dot = dots.Children[i];
                dot.IsVisible = i >= first && i < first + 11;
                dot.Opacity = selected == i ? 1 : .36;
            }
            slide.To(selected, !Data.Motion);
        }
        for (int i = 0; i <= last; i++)
        {
            lane.Children.Add(cards[i].Frame);
            int target = i;
            // Layout runs before the footer is measured on the first frame. Update
            // its side offset once its natural width (including the edit icon) is known.
            if (cards[i].Footer is { } footer) footer.SizeChanged += (_, _) =>
            {
                widest = Math.Max(widest, footer.Bounds.Width);
                fit = AccountCarousel.Fit(lane.Bounds.Width, lane.Bounds.Height, widest);
                Layout(position);
            };
            cards[i].Frame.AddHandler(Control.PointerPressedEvent, (_, e) => {
                if (target == selected || !e.GetCurrentPoint(lane).Properties.IsLeftButtonPressed) return;
                Move(target);
                e.Handled = true;
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        }
        lane.SizeChanged += (_, e) => {
            fit = AccountCarousel.Fit(e.NewSize.Width, e.NewSize.Height, widest);
            Layout(position);
        };
        if (animate) lane.Loaded += async (_, _) =>
        {
            var order = Enumerable.Range(0, cards.Length).Where(i => presence[i] == 0)
                .OrderBy(i => AccountCarousel.EnterOrder(i, initial, last)).ToArray();
            try
            {
                foreach (var index in order)
                {
                    if (!animate || lifetime.IsCancellationRequested) return;
                    new Motion(lane, 0, .48, .82, t =>
                    {
                        if (!animate || lifetime.IsCancellationRequested) return;
                        presence[index] = t;
                        cards[index].Place(fit, index - position, index - AccountCarousel.Front(position, last), t);
                    }).To(1, !Data.Motion);
                    if (Data.Motion) await Task.Delay(50, lifetime);
                }
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        };
        stage.PointerWheelChanged += (_, e) => {
            var delta = e.Delta.Y != 0 ? e.Delta.Y : e.Delta.X;
            if (delta == 0) return;
            Move(selected - Math.Sign(delta));
            e.Handled = true;
        };
        stage.KeyDown += (_, e) => {
            if (e.Key is not (Key.Left or Key.Right) || e.Source is TextBox) return;
            Move(selected + (e.Key == Key.Left ? -1 : 1));
            e.Handled = true;
        };
        Point? start = null;
        double origin = 0;
        bool dragging = false;
        lane.PointerPressed += (_, e) => {
            if (!e.GetCurrentPoint(lane).Properties.IsLeftButtonPressed ||
                e.Source is Visual source && source.GetSelfAndVisualAncestors().Any(c => c is Button or TextBox)) return;
            lane.Focus();
            start = e.GetPosition(lane);
            origin = position;
            slide.To(position, true);
            e.Pointer.Capture(lane);
            e.Handled = true;
        };
        lane.PointerMoved += (_, e) => {
            if (start == null || fit.Width <= 0) return;
            var dx = e.GetPosition(lane).X - start.Value.X;
            if (!dragging && Math.Abs(dx) < 8) return;
            if (animate) { animate = false; Array.Fill(presence, 1d); }
            dragging = true;
            slide.To(Math.Clamp(origin - dx / fit.DragStep, -.4, last + .4), true);
        };
        void Release()
        {
            start = null;
            Move(dragging ? AccountCarousel.Front(position, last) : selected);
            dragging = false;
        }
        lane.PointerCaptureLost += (_, _) => Release();
        lane.PointerReleased += (_, e) => {
            if (start == null) return;
            Release();
            e.Pointer.Capture(null);
            e.Handled = true;
        };
        Move(selected);
        return stage;
    }

    private AccountFace NewAccountCard()
    {
        bool offline = accountKind == AccountKind.Offline;
        var card = new AccountFace();
        var plus = Surface(AgentIcon(Icon(Route.Login), 24), "Field", 36);
        plus.Background = Brushes.Transparent;
        plus.Width = plus.Height = 72;
        plus.BorderThickness = new Thickness(1.4);
        plus.HorizontalAlignment = HorizontalAlignment.Center;
        var hint = Text(offline ? "输入游戏用户名，建议只使用英文、数字和下划线。" : "使用 Microsoft 账号登录，登录完成后会出现在这里。", 12.5);
        hint.TextAlignment = TextAlignment.Center;
        hint.Margin = new Thickness(8, 6, 8, 0);
        hint.Opacity = .85;
        card.Body.Children.AddRange([plus, IdentityText(offline ? "添加离线账号" : "添加正版账号", 18, 16, true), hint]);
        var form = Stack();
        form.Margin = new Thickness(0, 18, 0, 0);
        form.Spacing = 16;
        if (offline)
        {
            var input = Edit("用户名");
            input.MaxLength = 16;
            void AddProfile()
            {
                RequireIdle();
                var name = input.Text?.Trim() ?? "";
                if (name.Length == 0) return;
                if (!Regex.IsMatch(name, @"\A[A-Za-z0-9_]{1,16}\z")) throw new IOException("仅限 1 到 16 位字母、数字或下划线。");
                var profile = Data.Profiles.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                var added = profile == null;
                if (added) Data.Profiles.Add(profile = new Profile(name));
                bool saved = false;
                try
                {
                    focusedAccount = null;
                    saved = vm.SelectIdentity(profile, null, null);
                }
                finally
                {
                    if (added && !saved) Data.Profiles.Remove(profile!);
                }
            }
            Enter(input, () => { AddProfile(); return Task.CompletedTask; });
            var login = ShapePill(Btn("登录", AddProfile), true);
            ToolTip.SetTip(login, "添加离线账号");
            form.Children.AddRange([input, login]);
        }
        else
        {
            form.Spacing = 8;
            form.Margin = new Thickness(0, 22, 0, 0);
            var login = ShapePill(AsyncBtn("登录 Microsoft", async () => {
                RequireIdle();
                Go(Route.Login);
                if (ApplicationId.Length > 0) await SignIn();
            }), true);
            var diagnose = ShapePill(AsyncBtn("登录网络诊断", LoginDiagnostics), false);
            Avalonia.Automation.AutomationProperties.SetAutomationId(diagnose, "Account.NetworkDiagnostics");
            form.Children.Add(login);
            form.Children.Add(ShapePill(Nav(vm.Services.Credentials != null || Data.SavedMicrosoft.Count > 0 ?
                "记住或恢复登录" : "配置 Microsoft 应用", Route.Login), false));
            form.Children.Add(diagnose);
        }
        card.Body.Children.Add(form);
        card.FrontOnly.AddRange([form, hint]);
        return card;
    }

    private AccountFace ProfileCard(Identity entry)
    {
        var card = new AccountFace();
        var loading = Token;
        var expired = entry.Session?.Expires <= DateTimeOffset.UtcNow ||
            entry.Role != null && entry.Current(vm) && vm.External?.Expires <= DateTimeOffset.UtcNow;
        var current = entry.Current(vm) && vm.PickingAccount == null && !expired &&
            (entry.Role == null || SiteAccount?.Owns(vm.External) == true);
        var name = IdentityText(entry.Name, 19, 16, true);
        ToolTip.SetTip(name, entry.Name);
        var action = current ? "正在使用" : expired ? "重新登录" : entry.Role != null ? "选择此角色" :
            vm.PickingAccount != null && entry.Local != null ? "使用此角色" : "使用此账号";
        var use = ShapePill(AsyncBtn(action, async () => {
            if (loading.IsCancellationRequested) return;
            RequireIdle();
            if (entry.Role != null) await SelectRole(entry);
            else if (entry.Local != null) vm.UseProfile(entry.Local, true);
            else if (entry.Session is { } ms)
            {
                if (ms.Expires <= DateTimeOffset.UtcNow) { Go(Route.Login); return; }
                vm.SelectIdentity(null, ms, null);
            }
        }), !current);
        use.Margin = new Thickness(0, 22, 0, 0);
        Avalonia.Automation.AutomationProperties.SetAutomationId(use, "Account.Use");
        use.IsEnabled = !current;
        if (current) use.Opacity = .7;
        var kind = IdentityText(entry.Kind, 12.5, 4);
        var portrait = entry.Role != null && SelectedSite is { } site &&
            entry.Server == site.Server && entry.Id == site.Id ? site : null;
        card.Body.Children.AddRange([PixelHead(entry.Local, entry.Session, portrait), name, kind, use]);
        var top = new Grid { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(15, 16) };
        if (!entry.Current(vm) && vm.PickingAccount == null && entry.Role == null && (entry.Session != null || Data.Profiles.Count > 1))
            top.Children.Add(DeleteAccountButton(entry));
        var id = entry.Id;
        var copy = AsyncBtn("UUID  " + (id.Length > 11 ? id[..4] + "..." + id[^4..] : id), () => Copy(id));
        copy.Classes.Remove("slim");
        copy.Background = Brushes.Transparent;
        copy.FontSize = 11;
        copy.FontFamily = App.InterfaceFont;
        copy.Padding = new Thickness(4, 0);
        copy.Height = 26;
        copy.Opacity = .85;
        AutomationProperties.SetAutomationId(copy, "Account.CopyUuid");
        ToolTip.SetTip(copy, LauncherText.Get("复制 UUID") + Environment.NewLine + id);
        var footer = Row(copy);
        card.Footer = footer;
        footer.HorizontalAlignment = HorizontalAlignment.Left;
        footer.RenderTransform = card.FooterShift;
        footer.VerticalAlignment = VerticalAlignment.Bottom;
        footer.Margin = new Thickness(16, 0, 16, 9);
        if (entry.Local is { } local)
        {
            var edit = RoundAction(AccountEdit, "修改 UUID", () => EditPlayerId(card, local), 24, 12);
            AutomationProperties.SetAutomationId(edit, "Account.EditUuid");
            footer.Children.Add(edit);
        }
        card.Content.Children.AddRange([top, footer]);
        card.FrontOnly.AddRange([top, use]);
        AccountPicture(card, entry.Key, name, kind, copy, top, loading);
        return card;
    }

    private static readonly SemaphoreSlim BackgroundReaders = new(2);

    // The picture belongs to the existing card. Replacing it must not rebuild
    // the deck or restart a swipe, including when a file picker returns late.
    private void AccountPicture(AccountFace card, string key, TextBlock name, TextBlock kind, Button uuid,
        Grid top, CancellationToken page)
    {
        var layer = new Border { CornerRadius = new(17), ClipToBounds = true, IsHitTestVisible = false };
        card.Content.Children.Insert(0, layer);
        int revision = 0;
        Bitmap? shown = null;
        Button clear = null!;
        clear = RoundAction("M4,6 H20 V18 H4 Z M4,15 L9,10 L13,14 M3,3 L21,21", "去掉自定义背景", Clear, 32, 14);
        clear.IsVisible = Data.AccountPictures.ContainsKey(key);
        if (vm.PickingAccount == null)
        {
            var pick = RoundAction("M4,6 H20 V18 H4 Z M4,15 L9,10 L13,14 L16,11 L20,15 M15.5,8.2 A1.3,1.3 0 1 1 15.49,8.2",
                "自定义卡片背景", () => _ = Guard(async () =>
                {
                    if (await Pick("选择卡片背景", "*.png", "*.jpg", "*.jpeg", "*.webp") is { } file && !page.IsCancellationRequested)
                        await Load(file, true);
                }), 32, 14);
            pick.RightTapped += (_, e) => { Clear(); e.Handled = true; };
            var tools = Row(pick, clear);
            tools.HorizontalAlignment = HorizontalAlignment.Left;
            top.Children.Add(tools);
        }
        void Clear()
        {
            if (page.IsCancellationRequested) return;
            revision++;
            if (Data.AccountPictures.Remove(key, out var previous) && !vm.TrySave())
            {
                Data.AccountPictures[key] = previous;
                return;
            }
            clear.IsVisible = false;
            layer.Child = null;
            shown?.Dispose();
            shown = null;
            foreach (var label in new[] { name, kind })
            {
                label.ClearValue(TextBlock.ForegroundProperty);
                label.Effect = null;
            }
            uuid.ClearValue(Button.ForegroundProperty);
        }
        async Task Load(string path, bool replace)
        {
            int ticket = ++revision;
            Bitmap? bitmap = null;
            await BackgroundReaders.WaitAsync(page);
            try
            {
                if (ticket != revision) return;
                bitmap = await Task.Run(() => AccountBackground(path), page);
                if (page.IsCancellationRequested || ticket != revision) return;
                if (replace)
                {
                    var previous = Data.AccountPictures.GetValueOrDefault(key);
                    Data.AccountPictures[key] = path;
                    if (!vm.TrySave())
                    {
                        if (previous == null) Data.AccountPictures.Remove(key);
                        else Data.AccountPictures[key] = previous;
                        return;
                    }
                }
                var image = new Image { Source = bitmap, Stretch = Stretch.UniformToFill, Margin = new Thickness(-28),
                    Effect = Data.VisualMode == 2 ? null : new BlurEffect { Radius = 14 } };
                var shade = new Border { Background = new LinearGradientBrush {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                    GradientStops = { new(Color.Parse("#26000000"), 0), new(Color.Parse("#4D000000"), .45),
                        new(Color.Parse("#BF000000"), 1) } } };
                layer.Child = new Grid { Children = { image, new Border { Background = Brush.Parse("#1AFFFFFF") }, shade } };
                shown?.Dispose();
                shown = bitmap;
                bitmap = null;
                clear.IsVisible = true;
                uuid.Foreground = Brushes.White;
                foreach (var label in new[] { name, kind })
                {
                    label.Foreground = Brushes.White;
                    if (Data.VisualMode != 2)
                        label.Effect = new DropShadowEffect { OffsetX = 0, OffsetY = 0, BlurRadius = label == name ? 8 : 6,
                            Color = Colors.Black, Opacity = .55 };
                }
                layer.Opacity = 0;
                new Motion(layer, 0, .3, 1, t => layer.Opacity = Motion.Unit(t)).To(1, !Data.Motion);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                if (!page.IsCancellationRequested && ticket == revision) vm.Notify("卡片图片读取失败 · " + error.Message);
            }
            finally { bitmap?.Dispose(); BackgroundReaders.Release(); }
        }
        if (Data.AccountPictures.TryGetValue(key, out var path) && File.Exists(path))
            layer.Loaded += (_, _) => _ = Guard(() => Load(path, false));
        layer.DetachedFromVisualTree += (_, _) => { revision++; shown?.Dispose(); shown = null; };
    }

    private static Bitmap AccountBackground(string path)
    {
        if (new FileInfo(path).Length > 16 * 1024 * 1024) throw new IOException("请选择 16 MB 以内的图片。");
        using var stream = File.OpenRead(path);
        using var codec = SkiaSharp.SKCodec.Create(stream);
        if (codec == null || (long)codec.Info.Width * codec.Info.Height > 24_000_000)
            throw new IOException("图片无效或分辨率过高。");
        using var file = File.OpenRead(path);
        return codec.Info.Height > 1080 ? Bitmap.DecodeToHeight(file, 1080) : new Bitmap(file);
    }

    private Grid DeleteAccountButton(Identity entry)
    {
        var bin = RoundAction(Filled(LegacyBaseIcons.IconButtonDelete), "删除账号", null, 32, 14);
        var confirm = ShapePill(new Button { Content = LauncherText.Get("确认删除"), Classes = { "toolDanger" } }, false);
        confirm.Height = 30;
        confirm.Opacity = 0;
        confirm.IsEnabled = confirm.IsTabStop = confirm.IsHitTestVisible = false;
        bin.HorizontalAlignment = confirm.HorizontalAlignment = HorizontalAlignment.Right;
        var actions = new Grid { HorizontalAlignment = HorizontalAlignment.Right, Children = { confirm, bin } };
        var stretch = new ScaleTransform(.3, 1);
        confirm.RenderTransform = stretch;
        confirm.RenderTransformOrigin = new RelativePoint(1, .5, RelativeUnit.Relative);
        var spring = new Motion(actions, 0, .32, .78, value => {
            stretch.ScaleX = .3 + .7 * Math.Clamp(value, 0, 1.1);
            confirm.Opacity = Motion.Unit(value * 1.6 - .2);
            bin.Opacity = Motion.Unit(1 - value * 2);
        });
        var timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        Func<bool>? cancel = null;
        void Arm(bool show)
        {
            var (visible, hidden) = show ? (confirm, bin) : (bin, confirm);
            visible.IsEnabled = visible.IsTabStop = visible.IsHitTestVisible = true;
            if (hidden.IsKeyboardFocusWithin) visible.Focus();
            hidden.IsEnabled = hidden.IsTabStop = hidden.IsHitTestVisible = false;
            spring.To(show ? 1 : 0, !Data.Motion);
            timer.Stop();
            if (show)
            {
                escapeAction = cancel = () => { Arm(false); return true; };
                timer.Start();
            }
            else if (escapeAction == cancel) escapeAction = null;
        }
        // Holding Enter on the trash button must never confirm deletion.
        bool held = false;
        actions.AddHandler(Control.KeyDownEvent, (_, e) => {
            if (e.Key != Key.Enter) return;
            if (held) e.Handled = true;
            held = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        actions.AddHandler(Control.KeyUpEvent, (_, e) => { if (e.Key == Key.Enter) held = false; },
            Avalonia.Interactivity.RoutingStrategies.Tunnel);
        actions.LostFocus += (_, _) => { if (!actions.IsKeyboardFocusWithin) held = false; };
        timer.Tick += (_, _) => Arm(false);
        actions.DetachedFromVisualTree += (_, _) => timer.Stop();
        bin.Click += (_, _) => { if (bin.IsEnabled) Arm(true); };
        confirm.Click += (_, _) => {
            if (!confirm.IsEnabled) return;
            Arm(false);
            _ = Guard(() => RemoveAccount(entry));
        };
        return actions;
    }

    private async Task RemoveAccount(Identity entry)
    {
        RequireIdle();
        if (entry.Current(vm)) return;
        if (entry.Local is { } profile)
        {
            if (Data.Profiles.Count == 1) return;
            Data.Profiles.Remove(profile);
            foreach (var game in Data.Games.Values.Where(game => game.Profile == profile.Name)) game.Profile = null;
            if (Data.ProfileName == profile.Name) Data.ProfileName = Data.Profiles[0].Name;
        }
        else if (entry.Session != null)
        {
            await ForgetMicrosoftAsync(entry.Session);
        }
        Data.AccountPictures.Remove(entry.Key);
        focusedAccount = null;
        vm.Save();
        vm.Redraw();
    }

    private void EditPlayerId(AccountFace card, Profile profile)
    {
        var input = Edit("UUID", profile.PlayerId);
        input.TextWrapping = TextWrapping.Wrap;
        input.FontSize = 12;
        input.FontFamily = App.InterfaceFont;
        input.MaxLength = 36;
        input.MinHeight = 58;
        var original = card.Content.Children.ToArray();
        void Close()
        {
            foreach (var part in original) part.IsVisible = true;
            card.Content.Children.RemoveAt(original.Length);
            escapeAction = null;
        }
        void SaveId()
        {
            RequireIdle();
            if (!OfflinePlayerUuid.TryNormalize(input.Text?.Trim(), out var id)) throw new IOException("UUID 格式无效。");
            Data.Profiles[Data.Profiles.IndexOf(profile)] = profile with { Uuid = id == OfflinePlayerUuid.GetDefault(profile.Name) ? null : id };
            vm.Save();
            vm.Redraw();
        }
        Enter(input, () => { SaveId(); return Task.CompletedTask; });
        var editor = Stack(Text("修改 UUID", 16, true), input, Hint("修改可能影响存档中玩家数据的识别。"),
            Btn("恢复默认值", () => input.Text = OfflinePlayerUuid.GetDefault(profile.Name)), AccountCommands(Btn("取消", Close), Btn("保存", SaveId, true)));
        editor.Margin = new Thickness(15);
        foreach (var part in original) part.IsVisible = false;
        card.Content.Children.Add(editor);
        escapeAction = () => { Close(); return true; };
        input.Focus();
    }
}

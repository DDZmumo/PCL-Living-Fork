// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using PCLCS;
using PCLLF.Desktop.Backend;
using System.Text.RegularExpressions;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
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
            Body.Margin = new Thickness(22, 16);
            Content.Children.Add(Body);
            Frame = Surface(new Grid { Children = { Content, Shade } }, "Sheet", 18);
            Frame.UseLayoutRounding = false;
            Frame.ClipToBounds = true;
            Frame.BoxShadow = BoxShadows.Parse("0 8 18 0 #42000000");
            Frame.HorizontalAlignment = HorizontalAlignment.Center;
            Frame.VerticalAlignment = VerticalAlignment.Center;
            Pose = new Pose(Frame);
        }

        internal void Place(AccountCarousel layout, double rank, bool active, double presence)
        {
            var distance = Math.Abs(rank);
            Frame.IsVisible = distance < AccountCarousel.Depth + 1;
            if (!Frame.IsVisible) return;
            double depth = Math.Min(AccountCarousel.Depth, distance);
            Frame.Width = layout.Width;
            Frame.Height = layout.Height;
            Pose.Offset.X = Math.Sign(rank) * layout.Shift(depth);
            Pose.Apply(Motion.Unit(AccountCarousel.Depth + 1 - distance) * presence, 120 * (1 - presence), AccountCarousel.Scale(depth));
            Frame.ZIndex = 1001 - (int)Math.Round(distance);
            Shade.Opacity = .06 * Math.Min(depth, 3);
            Content.IsEnabled = Content.IsHitTestVisible = active;
            Body.Opacity = layout.Preview(distance);
            if (Footer != null)
            {
                FooterShift.X = Motion.Unit(rank) * Math.Max(0, layout.Width - Footer.Bounds.Width - 30);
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
        var stage = new Grid { ColumnDefinitions = new("50,*,50"), Margin = new Thickness(4, 12, 4, 12), MaxHeight = 564 };
        var lane = new Grid { Background = Brushes.Transparent, Focusable = true };
        Grid.SetColumn(lane, 1);
        double position = selected;
        double presence = scene?.Page == Route.Accounts || !Data.Motion ? 1 : 0;
        AccountCarousel fit = default;
        void Layout(double value)
        {
            position = value;
            for (int i = 0; i <= last; i++) cards[i].Place(fit, i - value, i == selected, presence);
        }
        var slide = new Motion(lane, position, .42, .82, Layout);
        var dots = Row();
        var back = RoundAction("M14,6 L8,12 14,18", "上一个账号", null, 42, 18);
        var next = RoundAction("M10,6 L16,12 10,18", "下一个账号", null, 42, 18);
        back.Click += (_, _) => Move(selected - 1);
        next.Click += (_, _) => Move(selected + 1);
        foreach (var arrow in new[] { back, next })
        {
            arrow.Bind(Button.BackgroundProperty, new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("TitleShade"));
            arrow.HorizontalAlignment = arrow == back ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        }
        Grid.SetColumn(next, 2);
        stage.Children.AddRange([lane, back, next]);
        dots.Spacing = 0;
        var indicator = Surface(dots, "TitleShade", 11);
        indicator.HorizontalAlignment = HorizontalAlignment.Center;
        indicator.VerticalAlignment = VerticalAlignment.Top;
        indicator.Margin = new Thickness(0, 11, 0, 0);
        indicator.Padding = new Thickness(8, 0);
        header.SizeChanged += (_, e) => indicator.HorizontalAlignment = e.NewSize.Width < 530 ?
            HorizontalAlignment.Right : HorizontalAlignment.Center;
        header.Children.Add(indicator);
        void Move(int index)
        {
            if (selected != index && focusedAccount != null) escapeAction?.Invoke();
            selected = Math.Clamp(index, 0, last);
            focusedAccount = selected == last ? "add" : entries[selected].Key;
            back.IsEnabled = selected > 0;
            next.IsEnabled = selected < last;
            back.Opacity = back.IsEnabled ? 1 : .36;
            next.Opacity = next.IsEnabled ? 1 : .36;
            dots.Children.Clear();
            int count = Math.Min(last + 1, 11);
            int first = Math.Clamp(selected - count / 2, 0, last + 1 - count);
            for (int i = first; i < first + count; i++)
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
                dot.Opacity = selected == i ? 1 : .36;
                Avalonia.Automation.AutomationProperties.SetName(dot, label);
                ToolTip.SetTip(dot, label);
                dots.Children.Add(dot);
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
                cards[target].Place(fit, target - position, target == selected, presence);
            cards[i].Frame.PointerPressed += (_, e) => {
                if (target == selected || !e.GetCurrentPoint(lane).Properties.IsLeftButtonPressed) return;
                Move(target);
                e.Handled = true;
            };
        }
        lane.SizeChanged += (_, e) => {
            fit = AccountCarousel.Fit(e.NewSize.Width, e.NewSize.Height);
            Layout(position);
        };
        if (presence == 0) lane.Loaded += (_, _) =>
            new Motion(lane, 0, .48, .82, t => { presence = t; Layout(position); }).To(1);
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
            e.Pointer.Capture(lane);
            e.Handled = true;
        };
        lane.PointerMoved += (_, e) => {
            if (start == null || fit.Width <= 0) return;
            var dx = e.GetPosition(lane).X - start.Value.X;
            if (!dragging && Math.Abs(dx) < 8) return;
            dragging = true;
            slide.To(Math.Clamp(origin - dx / fit.DragStep, -.4, last + .4), true);
        };
        void Release()
        {
            start = null;
            if (dragging) Move((int)Math.Round(position));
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
                if (MicrosoftSession.Configured) await SignIn();
            }), true);
            var diagnose = ShapePill(AsyncBtn("登录网络诊断", LoginDiagnostics), false);
            Avalonia.Automation.AutomationProperties.SetAutomationId(diagnose, "Account.NetworkDiagnostics");
            form.Children.AddRange([login, diagnose]);
        }
        card.Body.Children.Add(form);
        card.FrontOnly.AddRange([form, hint]);
        return card;
    }

    private AccountFace ProfileCard(Identity entry)
    {
        var card = new AccountFace();
        var expired = entry.Session?.Expires <= DateTimeOffset.UtcNow ||
            entry.Role != null && entry.Current(vm) && vm.External?.Expires <= DateTimeOffset.UtcNow;
        var current = entry.Current(vm) && vm.PickingAccount == null && !expired &&
            (entry.Role == null || SiteAccount?.Owns(vm.External) == true);
        var name = IdentityText(entry.Name, 19, 16, true);
        ToolTip.SetTip(name, entry.Name);
        var action = current ? "正在使用" : expired ? "重新登录" :
            entry.Role != null ? "选择此角色" : vm.PickingAccount != null ? "选择此账号" : "使用此账号";
        var use = ShapePill(AsyncBtn(action, async () => {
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
        use.IsEnabled = !current;
        if (current) use.Opacity = .7;
        card.Body.Children.AddRange([PixelHead(entry.Local, entry.Session), name, IdentityText(entry.Kind, 12.5, 4), use]);
        var loading = Token;
        bool hasPicture = Data.AccountPictures.TryGetValue(entry.Key, out var path) && File.Exists(path);
        if (hasPicture)
        {
            try
            {
                var bitmap = AccountBackground(path!);
                var image = new Image { Source = bitmap, Stretch = Stretch.UniformToFill, Opacity = vm.Dark ? .35 : .28 };
                image.DetachedFromVisualTree += (_, _) => bitmap.Dispose();
                card.Content.Children.Insert(0, image);
            }
            catch (Exception e) { vm.Notify("卡片图片读取失败 · " + e.Message); }
        }
        var picture = RoundAction("M3,5H21V20H3Z M3,17L10,10L14,15L17,12L21,17 M17,9 A1,1 0 1 1 15,9 A1,1 0 1 1 17,9",
            hasPicture ? "更换卡片背景，右键还原" : "设置卡片背景", () => _ = Guard(async () => {
                if (await Pick("选择卡片背景", "*.png", "*.jpg", "*.jpeg", "*.webp") is not { } file || loading.IsCancellationRequested) return;
                using var bitmap = AccountBackground(file);
                Data.AccountPictures[entry.Key] = file;
                vm.Save();
                vm.Redraw();
            }), 32, 14);
        if (hasPicture) picture.RightTapped += (_, e) => {
            Data.AccountPictures.Remove(entry.Key);
            vm.Save();
            vm.Redraw();
            e.Handled = true;
        };
        picture.HorizontalAlignment = HorizontalAlignment.Left;
        var top = new Grid { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(14, 15), Children = { picture } };
        if (!entry.Current(vm) && vm.PickingAccount == null && entry.Role == null && (entry.Session != null || Data.Profiles.Count > 1))
            top.Children.Add(DeleteAccountButton(entry));
        var id = entry.Id;
        var copy = AsyncBtn("UUID  " + (id.Length > 11 ? id[..4] + "..." + id[^4..] : id), () => Copy(id));
        copy.Classes.Remove("slim");
        copy.Background = Brushes.Transparent;
        copy.FontSize = 11;
        copy.FontFamily = new FontFamily("DejaVu Sans Mono,monospace");
        copy.Padding = new Thickness(4, 0);
        copy.Height = 26;
        copy.Opacity = .85;
        ToolTip.SetTip(copy, "复制 UUID");
        var footer = Row(copy);
        card.Footer = footer;
        footer.HorizontalAlignment = HorizontalAlignment.Left;
        footer.RenderTransform = card.FooterShift;
        footer.VerticalAlignment = VerticalAlignment.Bottom;
        footer.Margin = new Thickness(15, 0, 6, 9);
        if (entry.Local is { } local)
            footer.Children.Add(RoundAction(AccountEdit, "修改 UUID", () => EditPlayerId(card, local), 24, 12));
        card.Content.Children.AddRange([top, footer]);
        card.FrontOnly.AddRange([top, use]);
        return card;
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
        actions.AddHandler(KeyDownEvent, (_, e) => {
            if (e.Key != Key.Enter) return;
            if (held) e.Handled = true;
            held = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        actions.AddHandler(KeyUpEvent, (_, e) => { if (e.Key == Key.Enter) held = false; },
            Avalonia.Interactivity.RoutingStrategies.Tunnel);
        actions.LostFocus += (_, _) => { if (!actions.IsKeyboardFocusWithin) held = false; };
        timer.Tick += (_, _) => Arm(false);
        actions.DetachedFromVisualTree += (_, _) => timer.Stop();
        bin.Click += (_, _) => { if (bin.IsEnabled) Arm(true); };
        confirm.Click += (_, _) => {
            if (!confirm.IsEnabled) return;
            Arm(false);
            _ = Guard(() => { RemoveAccount(entry); return Task.CompletedTask; });
        };
        return actions;
    }

    private void RemoveAccount(Identity entry)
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
            signedAccounts.Remove(entry.Session);
            vm.ForgetSession(entry.Session);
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
        input.FontFamily = new FontFamily("DejaVu Sans Mono,monospace");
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
            Btn("恢复默认值", () => input.Text = OfflinePlayerUuid.GetDefault(profile.Name)), Row(Btn("取消", Close), Btn("保存", SaveId, true)));
        editor.Margin = new Thickness(15);
        foreach (var part in original) part.IsVisible = false;
        card.Content.Children.Add(editor);
        escapeAction = () => { Close(); return true; };
        input.Focus();
    }
}

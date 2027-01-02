// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Markup.Xaml.MarkupExtensions;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using static PCLLF.Modern.WorkspaceControls;
using static PCLLF.Modern.InstancePages;
using static PCLLF.Modern.LivingPage;
using static PCLLF.Modern.WorkspaceLayout;

namespace PCLLF.Modern;

internal sealed partial class AccountPages : WorkspacePage
{
    internal AccountPages(WorkspacePages pages) : base(pages) { }

    private enum AccountKind { Microsoft, Offline, Site }
    private AccountKind accountKind;
    private readonly List<MicrosoftSession> signedAccounts = [];
    internal MicrosoftSession? LastSignedAccount => signedAccounts.LastOrDefault();
    private string? focusedAccount;
    private string? skinName;
    private (AccountKind Kind, string Name)? displayedIdentity;
    private const string AccountEdit = "M4,20 H8 L19,9 15,5 4,16 Z M13,7 L17,11";
    private const string AccountExit = "M14,4 H19 A1,1 0 0 1 20,5 V19 A1,1 0 0 1 19,20 H14 M10,8 L6,12 10,16 M6,12 H15";
    internal const string AccountGrid = "M3,3 H10 V10 H3 Z M14,3 H21 V10 H14 Z M3,14 H10 V21 H3 Z M14,14 H21 V21 H14 Z";

    private sealed record Identity(Profile? Local, MicrosoftSession? Session, ExternalRole? Role = null, string? Server = null)
    {
        internal string Name => Role?.Name ?? Local?.Name ?? Session!.Name;
        internal string Key => Role != null ? ExternalKey(Server!, Role.Id) :
            Local == null ? "msa:" + Session!.Id : "offline:" + Local.Name;
        internal string Id => Role?.Id ?? Local?.PlayerId ?? Session!.Id;
        internal string Kind => Role != null ? new Uri(Server!).IdnHost + " · 外置登录" :
            Local == null ? "正版账号" : "离线账号";
        internal bool Current(Workbench model) => Role != null ? model.External?.Server == Server && model.External?.Id == Id :
            Local == null ? model.Account == Session : model.EffectiveMethod == LoginMethod.Offline && model.Player == Local.Name;
    }

    internal void ShowAccountWorkspace(Group group)
    {
        if (Pages.Layout.VisiblePage is not { } previousPage || !ShellNavigation.IsAccount(previousPage))
        {
            focusedAccount = null;
            var initial = vm.PickingDefault ? vm.DefaultMethod : vm.PickingAccount?.Method ?? vm.EffectiveMethod;
            accountKind = initial switch
            {
                LoginMethod.Microsoft => AccountKind.Microsoft,
                LoginMethod.External => AccountKind.Site,
                _ => AccountKind.Offline
            };
            skinName = vm.Player;
            siteForm = null;
            displayedSite = (vm.PickingDefault ? vm.DefaultExternal : vm.External)?.Server;
        }
        if (vm.Page == Route.Login) accountKind = AccountKind.Microsoft;
        if (vm.Account is { } ms && !signedAccounts.Contains(ms)) signedAccounts.Add(ms);
        var grid = new Grid { ColumnDefinitions = new("280,24,*"), RowDefinitions = new("Auto,*") };
        columns = grid;
        sidebarWidth = 0;
        Pages.Layout.UpdateWidth();
        if (vm.Page == Route.Skins)
        {
            ShowSkinLibrary(grid, group);
            return;
        }
        var side = AccountPanel();
        Grid.SetRowSpan(side, 2);
        var heading = new Grid { RowDefinitions = new("54,Auto") };
        var label = vm.Page switch
        {
            Route.Login => "添加正版账号",
            _ when accountKind == AccountKind.Site => SiteAccount == null ? "外置登录服务器" :
                vm.PickingAccount != null || vm.External == null ? "选择角色" : "切换角色",
            _ => vm.PickingAccount != null ? "选择账号" : "切换账号"
        };
        var title = AccountHeading(label);
        title.Margin = new Thickness(4, 6, 0, 18);
        heading.Children.Add(title);
        Control stage = vm.Page switch
        {
            Route.Login => MicrosoftLogin(),
            _ when accountKind == AccountKind.Site && SiteAccount == null => LoginServers(),
            _ => IdentityDeck(heading)
        };
        if (vm.Page != Route.Accounts)
            escapeAction = () => { Go(Route.Accounts); return true; };
        else if (accountKind == AccountKind.Site && siteForm != null)
            escapeAction = () => { ShowSites(); return true; };
        Grid.SetColumn(heading, 2);
        Grid.SetColumn(stage, 2);
        Grid.SetRow(stage, 1);
        grid.Children.AddRange([side, heading, stage]);
        Pages.Layout.Switch(new Scene(grid, side, heading, stage, group, vm.Page));
    }

    private Grid AccountHeading(string text)
    {
        var title = SingleLine(text, 22, true);
        var backdrop = Frost();
        AutomationProperties.SetAutomationId(backdrop, "Account.TitleFrost");
        return new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
            Children = { backdrop, title }
        };
    }

    private static Button ShapePill(Button b, bool chosen)
    {
        b.Classes.Remove("slim");
        if (chosen) b.Classes.Add("primary");
        b.CornerRadius = new(17);
        b.Height = 34;
        b.Padding = new Thickness(16, 0);
        b.FontSize = 13.5;
        b.FontWeight = chosen ? FontWeight.SemiBold : FontWeight.Normal;
        b.HorizontalAlignment = HorizontalAlignment.Center;
        return b;
    }

    private Button RoundAction(string glyph, string label, Action? click, int size = 38, int icon = 17)
    {
        // Navigation arrows set their own enabled state synchronously on each
        // turn. Do not let AsyncBtn's finally block re-enable an end arrow.
        var b = click == null ? new Button { Classes = { "icon" }, VerticalAlignment = VerticalAlignment.Center } :
            Symbol(glyph, label, click);
        Avalonia.Automation.AutomationProperties.SetName(b, label);
        ToolTip.SetTip(b, label);
        b.Width = b.Height = size;
        b.CornerRadius = new(size / 2d);
        b.Padding = default;
        b.Content = AgentIcon(glyph, icon, 1.7);
        b.Bind(Button.BackgroundProperty, new DynamicResourceExtension("Picked"));
        return b;
    }

    private static TextBlock IdentityText(string label, double font, int gap, bool bold = false)
    {
        var block = SingleLine(label, font, bold);
        block.TextAlignment = TextAlignment.Center;
        block.Margin = new Thickness(0, gap, 0, 0);
        if (!bold) block.Opacity = .85;
        return block;
    }

    internal static Control PixelHead(Profile? local, MicrosoftSession? account, ExternalSession? external = null)
    {
        var head = new Grid { Width = AccountCarousel.AvatarSize, Height = AccountCarousel.AvatarSize, HorizontalAlignment = HorizontalAlignment.Center };
        using var stream = account?.OpenSkin() ?? external?.OpenSkin();
        void Layer(CroppedBitmap face, int size)
        {
            var image = new Image { Source = face, Width = size, Height = size, Stretch = Stretch.Fill };
            RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.None);
            head.Children.Add(image);
        }
        if (stream != null || File.Exists(local?.Skin))
        {
            try
            {
                var skin = stream != null ? new Bitmap(stream) : new Bitmap(local!.Skin!);
                head.DetachedFromVisualTree += (_, _) => skin.Dispose();
                int unit = skin.PixelSize.Width / 8;
                Layer(new CroppedBitmap(skin, new PixelRect(unit, unit, unit, unit)), 76);
                Layer(new CroppedBitmap(skin, new PixelRect(5 * unit, unit, unit, unit)), 84);
            }
            catch (Exception e) { System.Diagnostics.Debug.WriteLine(e.Message); }
        }
        if (head.Children.Count == 0)
        {
            if (local == null) head.Children.Add(Surface(AgentIcon(Icon(Route.Accounts), 41), "Picked", 18, false));
            else Layer((CroppedBitmap)Application.Current!.FindResource("Face")!, 80);
        }
        return head;
    }

    private void ChooseKind(AccountKind kind)
    {
        if (vm.Page == Route.Accounts && accountKind == kind &&
            (kind != AccountKind.Site || displayedSite == null && siteForm == null)) return;
        if (kind == AccountKind.Site) { siteForm = null; displayedSite = null; }
        accountKind = kind;
        focusedAccount = null;
        if (vm.Page == Route.Accounts) vm.Redraw();
        else Go(Route.Accounts);
    }

    private GlassPanel AccountPanel()
    {
        var layout = new Grid { RowDefinitions = new("Auto,*,38") };
        var types = Row();
        foreach (var (label, kind) in new[] { ("正版", AccountKind.Microsoft), ("离线", AccountKind.Offline), ("外置登录", AccountKind.Site) })
        {
            if (vm.PickerMethod != LoginMethod.Follow && vm.PickerMethod != (kind switch {
                AccountKind.Site => LoginMethod.External, AccountKind.Offline => LoginMethod.Offline, _ => LoginMethod.Microsoft
            })) continue;
            var button = ShapePill(Btn(label, () => ChooseKind(kind)), accountKind == kind);
            AutomationProperties.SetAutomationId(button, "Account.Provider." + kind);
            types.Children.Add(button);
        }
        if (vm.PickerMethod != LoginMethod.Follow)
        {
            var locked = AgentIcon(InstanceLockIcon, 16);
            ToolTip.SetTip(locked, "登录方式已固定，可切换同一方式下的账号或角色。");
            types.Children.Add(locked);
        }
        var kindStrip = new ScrollViewer { Content = types, Focusable = false, Margin = new Thickness(4, 0, 10, 0),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        double destination = 0;
        var pan = new Motion(kindStrip, 0, .42, 1, t => kindStrip.Offset = new Vector(t, 0));
        kindStrip.AddHandler(Control.PointerWheelChangedEvent, (_, e) =>
        {
            var delta = e.Delta.Y == 0 ? e.Delta.X : e.Delta.Y;
            double limit = Math.Max(0, kindStrip.Extent.Width - kindStrip.Viewport.Width);
            if (limit == 0 || delta == 0) return;
            destination = Math.Clamp(destination - Math.Sign(delta) * Math.Max(80, kindStrip.Viewport.Width * .6), 0, limit);
            pan.To(destination, !Data.Motion);
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        void RevealProvider()
        {
            types.Children.OfType<Button>().FirstOrDefault(b => b.Classes.Contains("primary"))?.BringIntoView();
            destination = kindStrip.Offset.X;
            pan.To(destination, true);
        }
        kindStrip.SizeChanged += (_, e) =>
        {
            double pad = Math.Clamp((e.NewSize.Width - 120) / 6, 4, 16);
            foreach (var b in types.Children.OfType<Button>()) b.Padding = new Thickness(pad, 0);
            // The primary pill can move beyond the viewport after expanding
            // the rail. Scroll after the new padding has been measured.
            if (kindStrip.IsLoaded)
                Avalonia.Threading.Dispatcher.UIThread.Post(RevealProvider, Avalonia.Threading.DispatcherPriority.Loaded);
        };
        kindStrip.Loaded += (_, _) => RevealProvider();
        var top = Stack(Text("游戏账号", 20, true), kindStrip);
        top.Spacing = 14;
        layout.Children.Add(top);
        bool official = accountKind == AccountKind.Microsoft;
        var local = Data.Profiles.FirstOrDefault(p => p.Name == (!vm.PickingDefault && vm.EffectiveMethod == LoginMethod.Offline ? vm.Player : Data.ProfileName)) ?? Data.Profiles[0];
        var activeMicrosoft = vm.PickingDefault ? vm.DefaultMicrosoft : vm.Account;
        var name = official ? activeMicrosoft?.Name ?? "未登录" : local.Name;
        var method = official ? activeMicrosoft == null ? "正版账号 · 未登录" : "正版账号 · Microsoft" : "离线账号";
        Control middle;
        if (accountKind == AccountKind.Site)
        {
            name = siteForm ?? displayedSite ?? "";
            middle = ServerForm();
        }
        else
        {
            var player = IdentityText(name, 19, 14, true);
            ToolTip.SetTip(player, name);
            var identity = Stack(PixelHead(official ? null : local, official ? activeMicrosoft : null),
                player, IdentityText(method, 12.5, 4));
            identity.Spacing = 0;
            if (!official) ToolTip.SetTip(identity, vm.NeedsDemoChoice ? "首次离线启动需正版验证或选择试玩" : "离线登录");
            middle = identity;
        }
        if (Data.Motion && Pages.Layout.VisiblePage == Route.Accounts && displayedIdentity != (accountKind, name))
        {
            var stage = new Pose(middle);
            stage.Apply(0, 12, .9);
            middle.Loaded += (_, _) => new Motion(middle, 0, .42, .86, t =>
                stage.Apply(t, 12 * (1 - t), .9 + .1 * t)).To(1);
        }
        displayedIdentity = (accountKind, name);
        Grid.SetRow(middle, 1);
        layout.Children.Add(middle);
        // Only reserve the two corner buttons when they exist. In selection
        // mode the translated cancel command needs the entire sidebar width.
        var actions = new Grid { ColumnDefinitions = new(vm.PickingAccount == null ? "38,*,38" : "0,*,0") };
        var library = RoundAction("M9,4 L12,6 L15,4 L20,7 L18,11 L16,10 V20 H8 V10 L6,11 L4,7 Z", "皮肤库", () => {
            skinName = local.Name;
            Go(Route.Skins);
        });
        // The server list and sign-in form have no role of their own. Opening
        // the wardrobe here would silently target an offline or unrelated role.
        library.IsVisible = accountKind != AccountKind.Site || SelectedSite != null;
        var center = Row(library);
        center.HorizontalAlignment = HorizontalAlignment.Center;
        center.Spacing = 10;
        Grid.SetColumn(center, 1);
        actions.Children.Add(center);
        if (vm.PickingAccount != null)
        {
            center.Children.Clear();
            center.Children.Add(ShapePill(Btn("取消选择", () => Go(Route.GameAccount)), false));
        }
        else if (accountKind == AccountKind.Site && SiteAccount != null)
        {
            var exit = RoundAction(AccountExit, "退出外置登录", () => _ = Guard(() => ForgetSite(false)));
            Grid.SetColumn(exit, 2);
            actions.Children.Add(exit);
        }
        else if (official && vm.Account != null)
        {
            actions.Children.Add(RoundAction(AccountGrid, "皮肤与披风", () => Visit("https://www.minecraft.net/msaprofile/mygames/editskin")));
            center.Children.Add(RoundAction(AccountEdit, "修改信息", () => Visit("https://www.minecraft.net/msaprofile/mygames/editprofile")));
            var exit = RoundAction(AccountExit, "退出登录", () => _ = Guard(async () => {
                if (vm.Account is not { } current || !await vm.Confirm("退出登录", $"结束 {current.Name} 的 Microsoft 会话并移除本机保存的授权？")) return;
                RequireIdle();
                await ForgetMicrosoftAsync(current);
                focusedAccount = null;
                if (!vm.AccountMethodLocked) accountKind = AccountKind.Offline;
                vm.Redraw();
            }));
            Grid.SetColumn(exit, 2);
            actions.Children.Add(exit);
        }
        Grid.SetRow(actions, 2);
        layout.Children.Add(actions);
        return new GlassPanel { Subtle = true, Padding = new Thickness(16, 18, 16, 14), Child = layout };
    }

    private Control MicrosoftLogin()
    {
        var prompt = vm.Prompt;
        var form = Stack();
        void Cancel()
        {
            vm.CancelDeviceLogin?.Invoke();
            Go(Route.Accounts);
        }
        if (prompt != null && vm.CancelDeviceLogin != null)
        {
            form.Children.AddRange([Caption("在浏览器中完成 Microsoft 登录", prompt.Url),
                Text(prompt.Code, 24, true), AccountCommands(AsyncBtn("复制代码", () => Copy(prompt.Code)),
                Btn("打开浏览器", () => Visit(prompt.Url), true), Btn("取消", Cancel))]);
        }
        else if (vm.CancelDeviceLogin != null)
        {
            form.Children.AddRange([Text("正在连接 Microsoft 登录服务…", 15, true),
                new ProgressBar { IsIndeterminate = true, Height = 4 }, Btn("取消", Cancel)]);
        }
        else
        {
            bool remember = false;
            var client = ApplicationId;
            bool configured = client.Length > 0;
            var signIn = AsyncBtn("使用 Microsoft 登录", () => SignIn(remember), true);
            signIn.IsEnabled = configured && !vm.Working;
            form.Children.Add(Caption("正版登录", configured ? "使用浏览器授权，默认仅本次启动有效。" :
                "请先配置 Microsoft 应用。"));
            form.Children.Add(ApplicationSettings());
            if (vm.Services.Credentials is { } vault && configured)
            {
                var optIn = Check("在此设备记住账号 · " + vault.Name, false, selected => remember = selected);
                AutomationProperties.SetAutomationId(optIn, "Account.Remember");
                form.Children.Add(optIn);
            }
            form.Children.Add(signIn);
            foreach (var saved in Data.SavedMicrosoft.ToArray())
            {
                var use = AsyncBtn("恢复登录 · " + saved.Name, () => SignIn(restore: saved));
                use.IsEnabled = saved.Uses(client) && vm.Services.Credentials != null && !vm.Working;
                if (!saved.Uses(client)) ToolTip.SetTip(use, "请先切换到保存此账号时的授权应用。");
                var forget = AsyncBtn("移除授权", async () =>
                {
                    RequireIdle();
                    var page = Token;
                    if (!await vm.Confirm("移除授权", $"从此设备移除 {saved.Name} 的登录授权？") || page.IsCancellationRequested) return;
                    await ForgetSavedAsync(saved);
                    if (!page.IsCancellationRequested) vm.Redraw();
                });
                form.Children.Add(AccountCommands(use, forget));
            }
        }
        if (vm.CancelDeviceLogin == null)
            form.Children.Add(AccountCommands(Nav("返回切换账号", Route.Accounts), AsyncBtn("登录网络诊断", LoginDiagnostics)));
        var card = Card(new ScrollViewer { Content = form });
        card.VerticalAlignment = VerticalAlignment.Center;
        return card;
    }

    private static WrapPanel AccountCommands(params Button[] buttons)
    {
        var row = new WrapPanel { ItemSpacing = 6, LineSpacing = 6 };
        row.Children.AddRange(buttons);
        return row;
    }
}

// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using PCLLF.Desktop.Backend;
using System.Security.Cryptography;
using System.Text;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class AccountPages : WorkspacePage
{
    private readonly Dictionary<string, ExternalAccount> siteSessions = new(StringComparer.Ordinal);
    private string? displayedSite, siteForm;
    private ExternalAccount? SiteAccount => displayedSite == null ? null : siteSessions.GetValueOrDefault(displayedSite);
    private ExternalSession? SelectedSite
    {
        get
        {
            var identity = vm.PickingDefault ? vm.DefaultExternal : vm.External;
            return SiteAccount?.Owns(identity) == true ? identity : null;
        }
    }
    private static string ExternalKey(string server, string id) =>
        "external:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(server))) + ":" + id;
    private bool MayUseServer(string server) => vm.PickingAccount != null || vm.FixedMethod == LoginMethod.Follow ||
        vm.Selected != null && PCLCS.AuthlibEndpoint.Same(Data.For(vm.Selected).LoginServer, server);

    private void ShowSites(string? form = null)
    {
        displayedSite = null;
        focusedAccount = null;
        siteForm = form;
        vm.Redraw();
    }

    private async Task ForgetSite(bool remove, string? site = null)
    {
        string? server = site ?? displayedSite;
        if (server == null) return;
        var token = Token;
        RequireSiteIdle();
        var current = siteSessions.GetValueOrDefault(server);
        string action = current != null ? "移除本机授权，并请求此验证服务器注销当前会话？" : "移除此站点在本机保存的授权？";
        if (!await vm.Confirm(remove ? "移除验证服务器" : "退出外置登录", action + "\n" + server) ||
            token.IsCancellationRequested) return;
        RequireSiteIdle();
        editingSiteCredential = true;
        try
        {
            await ClearSiteGrant(server);
            rememberSites.Remove(server);
            vm.ForgetSession(null, server);
            siteSessions.Remove(server);
            if (remove) Data.LoginSites.RemoveAll(s => PCLCS.AuthlibEndpoint.Same(s, server));
            vm.Save();
            if (!token.IsCancellationRequested) ShowSites();
            if (current != null)
            {
                try { await current.InvalidateAsync(vm.Lifetime.Token); }
                catch (IOException) { vm.Notify("已移除本机授权。未能确认服务器注销，请在验证站点检查会话。"); }
            }
        }
        finally { editingSiteCredential = false; }
    }

    private Control ServerForm()
    {
        var page = Token;
        if (SiteAccount is { } account)
        {
            var active = SelectedSite;
            var heading = IdentityText(active?.Name ?? "等待选择角色", 19, 14, true);
            if (active != null) ToolTip.SetTip(heading, active.Name);
            var site = IdentityText(new Uri(account.Server).IdnHost, 12.5, 4);
            ToolTip.SetTip(site, account.Server);
            Control appearance = IdentityText("在右侧选择要使用的角色", 12, 12);
            if (active != null)
            {
                appearance = ShapePill(AsyncBtn("刷新头像", async () =>
                {
                    var owner = vm.CaptureSelection();
                    if (page.IsCancellationRequested || SelectedSite != active ||
                        !await active.RefreshAppearanceAsync(page)) return;
                    if (page.IsCancellationRequested || !owner() || SelectedSite != active) return;
                    if (vm.External == active) vm.LoadAvatar(null);
                    vm.Redraw();
                }), false);
                ToolTip.SetTip(appearance, "仅从此验证站点读取当前角色的外观，不发送登录凭据。");
                Avalonia.Automation.AutomationProperties.SetAutomationId(appearance, "Account.RefreshPortrait");
            }
            var panel = Stack(PixelHead(null, null, active), heading, site, appearance,
                ShapePill(Btn("切换验证服务器", () => ShowSites()), false));
            panel.Spacing = 4;
            return panel;
        }
        if (siteForm == null)
        {
            var label = IdentityText("验证服务器", 17, 12, true);
            var add = ShapePill(Btn("添加验证服务器", () => ShowSites(""), true), true);
            Avalonia.Automation.AutomationProperties.SetAutomationId(add, "Account.AddServer");
            return Stack(PixelHead(null, null), label, IdentityText("在右侧选择要登录的站点", 12, 0), add);
        }
        var address = Edit("HTTPS API 地址", siteForm);
        address.MaxLength = 2048;
        address.IsReadOnly = siteForm.Length > 0;
        var user = Edit("邮箱或用户名");
        user.MaxLength = 320;
        var password = Edit("外置登录密码");
        password.PasswordChar = '●';
        password.IsUndoEnabled = false;
        password.MaxLength = 512;
        password.DetachedFromVisualTree += (_, _) => password.Text = "";
        var status = Hint("仅登录可信的皮肤站。请勿输入 Microsoft 密码。");
        var form = Stack(Text("Yggdrasil 外置登录", 15, true), address, user, password, status);
        bool remember = false;
        if (vm.Services.Credentials is { } store)
            form.Children.Add(Check("记住选中的角色 · " + store.Name, false, value => remember = value));
        var busy = new ProgressBar { Height = 3, IsVisible = false, IsIndeterminate = true };
        DesktopJobItem? current = null;
        async Task Authenticate()
        {
            RequireSiteIdle();
            var server = ExternalAccount.Endpoint(address.Text ?? "");
            if (!MayUseServer(server)) throw new IOException("此实例已固定其他验证服务器。");
            var username = user.Text?.Trim() ?? "";
            var secret = password.Text ?? "";
            if (username.Length == 0 || secret.Length == 0) throw new IOException("请填写外置账号和密码。");
            password.Text = "";
            if (!await vm.Confirm("确认外置登录接收方",
                "账号和密码将发送给以下验证服务器。仅在信任该站点时继续。\n" + server +
                (remember ? "\n选择角色后将授权保存在系统凭据中，替换此站点上次记住的角色。不会保存密码。" :
                    "\n仅保存服务器地址，本次授权不会写入系统凭据。")) || page.IsCancellationRequested) return;
            RequireSiteIdle();
            var owner = vm.CaptureSelection();
            ExternalAccount? result = null;
            busy.IsVisible = true;
            form.IsEnabled = false;
            try
            {
                current = vm.JobQueue.Enqueue(new("外置登录", async (_, token) =>
                {
                    result = await ExternalAccount.SignInAsync(server, username, secret, token);
                    token.ThrowIfCancellationRequested();
                }, Retryable: false));
                using var cancel = page.Register(() => { if (current != null) vm.JobQueue.Cancel(current); });
                await current.Completion;
                if (page.IsCancellationRequested || current.State != DesktopJobState.Succeeded || result == null ||
                    !owner() || !MayUseServer(server)) return;
                siteSessions[server] = result;
                if (remember) rememberSites.Add(server);
                else rememberSites.Remove(server);
                Data.LoginSites.RemoveAll(s => PCLCS.AuthlibEndpoint.Same(s, server));
                Data.LoginSites.Add(server);
                displayedSite = server;
                siteForm = focusedAccount = null;
                vm.Save();
                vm.Redraw();
            }
            finally
            {
                secret = "";
                current = null;
                form.IsEnabled = true;
                busy.IsVisible = false;
            }
        }
        Enter(password, Authenticate);
        var login = ShapePill(AsyncBtn("登录", Authenticate, true), true);
        if (siteForm.Length == 0)
        {
            var save = ShapePill(Btn("仅保存地址", () =>
            {
                var server = ExternalAccount.Endpoint(address.Text ?? "");
                if (!MayUseServer(server)) throw new IOException("此实例已固定其他验证服务器。");
                if (!Data.LoginSites.Any(s => PCLCS.AuthlibEndpoint.Same(s, server))) Data.LoginSites.Add(server);
                vm.Save();
                ShowSites();
            }), false);
            save.Padding = login.Padding = new Thickness(9, 0);
            var actions = AccountCommands(save, login);
            actions.HorizontalAlignment = HorizontalAlignment.Center;
            form.Children.Add(actions);
        }
        else form.Children.Add(login);
        var back = ShapePill(Btn("返回服务器列表", () => ShowSites()), false);
        var body = Stack(form, busy, back);
        body.Spacing = 4;
        var scroll = Scroll(body);
        scroll.VerticalAlignment = VerticalAlignment.Center;
        return scroll;
    }

    private Control LoginServers()
    {
        var sites = Stack();
        sites.VerticalAlignment = VerticalAlignment.Top;
        var servers = Data.LoginSites.ToList();
        if (vm.FixedMethod == LoginMethod.External && vm.Selected != null && Data.For(vm.Selected).LoginServer is { } pinned)
            servers.Add(pinned);
        var rendered = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in servers)
        {
            string server;
            try { server = ExternalAccount.Endpoint(value); }
            catch (Exception e) when (e is IOException or UriFormatException or ArgumentException) { continue; }
            if (!MayUseServer(server) || !rendered.Add(server)) continue;
            var known = siteSessions.TryGetValue(server, out var signed);
            var go = Btn(known ? "选择角色" : "登录", () =>
            {
                if (!known) { ShowSites(server); return; }
                displayedSite = server;
                siteForm = focusedAccount = null;
                vm.Redraw();
            }, true);
            var options = AccountCommands(go);
            if (Data.RememberedSites.Contains(server))
            {
                var restore = AsyncBtn("恢复登录", () => RestoreSite(server));
                restore.IsEnabled = vm.Services.Credentials != null;
                options.Children.Add(restore);
                if (!known) options.Children.Add(AsyncBtn("移除授权", () => ForgetSite(false, server)));
            }
            options.Children.Add(RoundAction("M9,5 H4 V20 H19 V15 M13,4 H20 V11 M20,4 L10,14",
                "在浏览器中打开验证服务器", () => Visit(server), 32, 14));
            if (known) options.Children.Add(RoundAction(AccountEdit, "重新登录", () => ShowSites(server), 32, 14));
            if (vm.PickingAccount == null && vm.PickerMethod == LoginMethod.Follow)
                options.Children.Add(RoundAction(Filled(PCLCS.LegacyBaseIcons.IconButtonDelete), "删除验证服务器",
                    () => _ = Guard(() => ForgetSite(true, server)), 32, 14));
            var title = SingleLine(new Uri(server).IdnHost, 16, true);
            var note = SingleLine(server, 12);
            ToolTip.SetTip(note, server);
            var info = Stack(title, note);
            var content = new Grid { ColumnDefinitions = new("*,Auto"), RowDefinitions = new("Auto,Auto"),
                Children = { info, options } };
            Grid.SetColumn(options, 1);
            content.SizeChanged += (_, e) =>
            {
                // Keep the server name and endpoint legible when the extra
                // sign-in and delete commands would consume the whole row.
                var commands = options.Children.Sum(b => b.DesiredSize.Width) + 6 * (options.Children.Count - 1);
                bool narrow = e.NewSize.Width < commands + 144;
                Grid.SetColumnSpan(info, narrow ? 2 : 1);
                Grid.SetRow(options, narrow ? 1 : 0);
                Grid.SetColumn(options, narrow ? 0 : 1);
                Grid.SetColumnSpan(options, narrow ? 2 : 1);
                options.Margin = narrow ? new Thickness(0, 10, 0, 0) : new Thickness(10, 0, 0, 0);
            };
            var card = Card(content);
            if (signed != null) ToolTip.SetTip(title, $"{signed.Roles.Count} 个角色");
            sites.Children.Add(card);
        }
        if (sites.Children.Count == 0)
            sites.Children.Add(Card(Caption("还没有添加验证服务器", "请使用可信的皮肤站提供的完整 HTTPS Yggdrasil API 地址。"),
                ShapePill(Btn("添加验证服务器", () => ShowSites(""), true), true)));
        var scroll = Scroll(sites);
        SmoothScroll(scroll);
        return scroll;
    }

    private AccountFace SiteCard()
    {
        var card = new AccountFace();
        var button = ShapePill(Btn("切换验证服务器", () => ShowSites(), true), true);
        button.Margin = new Thickness(0, 18, 0, 0);
        card.Body.Children.AddRange([PixelHead(null, null), IdentityText("外置登录", 19, 16, true), button]);
        card.FrontOnly.Add(button);
        return card;
    }

    private async Task SelectRole(Identity entry)
    {
        RequireSiteIdle();
        if (SiteAccount is not { } account || entry.Role == null || account.Server != entry.Server ||
            !MayUseServer(account.Server)) throw new IOException("验证服务器已改变，请重新选择。");
        var page = Token;
        var owner = vm.CaptureSelection();
        ExternalSession? bound = null;
        var item = vm.JobQueue.Enqueue(new("切换外置角色", async (_, token) =>
        {
            bound = await account.SelectAsync(entry.Role, token);
        }, Retryable: false));
        using var cancel = page.Register(() => vm.JobQueue.Cancel(item));
        await item.Completion;
        if (page.IsCancellationRequested || item.State != DesktopJobState.Succeeded || bound == null || !owner()) return;
        focusedAccount = entry.Key;
        if (vm.SelectIdentity(null, null, bound)) await SaveSelectedRole(account, bound);
    }
}

// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using PCLCS.Applications;
using PCLLF.Agent.Core.Bridges;
using LoginType = PCL.ModLaunch.McLoginType;

namespace PCL;

/// <summary>
/// Connects PCLLF.Agent.Core's dedicated account tools to LauncherApplicationServices.Accounts,
/// LauncherAccountSession, and GlassSkinSites while guaranteeing OAuth tokens and passwords never enter LLM context.
/// </summary>
internal sealed class LauncherAgentAccountBridge : ILauncherAccountBridge
{
    private readonly Func<string, string, (string? Username, string? Password)>? _promptSkinSiteCredentials;
    private readonly Func<Uri, Uri, bool>? _approveSkinSiteCrossOrigin;
    private readonly HttpClient? _skinSiteHttpClient;
    private readonly Action<string, string, string, string?, SkinSiteAccount>? _persistSkinSiteAccount;

    internal LauncherAgentAccountBridge(
        Func<string, string, (string? Username, string? Password)>? promptSkinSiteCredentials = null,
        Func<Uri, Uri, bool>? approveSkinSiteCrossOrigin = null,
        HttpClient? skinSiteHttpClient = null,
        Action<string, string, string, string?, SkinSiteAccount>? persistSkinSiteAccount = null)
    {
        _promptSkinSiteCredentials = promptSkinSiteCredentials;
        _approveSkinSiteCrossOrigin = approveSkinSiteCrossOrigin;
        _skinSiteHttpClient = skinSiteHttpClient;
        _persistSkinSiteAccount = persistSkinSiteAccount;
    }
    public Task<LauncherAccountsSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return LauncherAgentSettingsBridge.InvokeUiAsync(() =>
        {
            AccountApplicationSnapshot appSnap = LauncherApplicationServices.Accounts.ReadSnapshot();
            string activeProvider = appSnap.Provider.ToString();
            string? activeName = string.IsNullOrWhiteSpace(appSnap.DisplayName) ? null : appSnap.DisplayName;

            var accounts = new List<LauncherAccountSummary>();

            // Saved Microsoft accounts (names only; never expose refresh/access tokens)
            string? currentMsName = LauncherAccountSession.MicrosoftSignedIn
                ? Settings.AccountSnapshot("CacheMsV2").GetValueOrDefault("CacheMsV2Name") as string
                : null;
            string? currentMsUuid = LauncherAccountSession.MicrosoftSignedIn
                ? Settings.AccountSnapshot("CacheMsV2").GetValueOrDefault("CacheMsV2Uuid") as string
                : null;

            foreach (string msName in LauncherAccountSession.SavedMicrosoftNames())
            {
                bool isCurrent = string.Equals(msName, currentMsName, StringComparison.OrdinalIgnoreCase);
                accounts.Add(new LauncherAccountSummary(
                    "microsoft",
                    msName,
                    isCurrent ? currentMsUuid : null,
                    isCurrent && LauncherAccountSession.Current == LoginType.Ms,
                    isCurrent ? "Signed in" : "Saved"));
            }

            // Offline player names
            string rawOffline = Settings.Get<string>("LoginLegacyName") ?? string.Empty;
            string[] offlineProfiles = rawOffline
                .Split('¨', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            string currentOffline = LauncherAccountSession.OfflineName;
            if (!string.IsNullOrEmpty(currentOffline))
            {
                accounts.Add(new LauncherAccountSummary(
                    "offline",
                    currentOffline,
                    null,
                    LauncherAccountSession.Current == LoginType.Legacy));
            }

            // Third-party Yggdrasil skin sites (metadata only; never expose passwords or tokens)
            List<SkinSite> sites = GlassSkinSites.Load();
            SkinSiteCharacter? currentExternal = GlassSkinSites.Current(sites);
            var siteSummaries = sites.Select(site => new LauncherSkinSiteSummary(
                string.IsNullOrWhiteSpace(site.Name) ? site.Server : site.Name,
                site.Server,
                currentExternal is not null && GlassSkinSites.SameServer(site.Server, currentExternal.Site.Server))).ToList();

            foreach (SkinSite site in sites)
            {
                foreach (SkinSiteCharacter ch in GlassSkinSites.Characters(site))
                {
                    bool isActive = currentExternal is not null
                        && LauncherAccountSession.Current == LoginType.Auth
                        && GlassSkinSites.SameCharacter(ch, currentExternal);
                    accounts.Add(new LauncherAccountSummary(
                        "skinsite",
                        ch.Profile.Name,
                        ch.Profile.Id,
                        isActive,
                        site.Name));
                }
            }

            return new LauncherAccountsSnapshot(
                activeProvider,
                activeName,
                accounts,
                offlineProfiles,
                siteSummaries);
        });
    }

    public async Task<LauncherAccountActionResult> SwitchAccountAsync(
        string provider,
        string accountIdentifier,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (provider.Equals("offline", StringComparison.OrdinalIgnoreCase))
        {
            return await ManageOfflineProfileAsync("select", accountIdentifier, cancellationToken).ConfigureAwait(false);
        }

        if (provider.Equals("microsoft", StringComparison.OrdinalIgnoreCase))
        {
            return await LauncherAgentSettingsBridge.InvokeUiAsync(() =>
                SelectMicrosoftAsync(accountIdentifier.Trim(), cancellationToken)).Unwrap().ConfigureAwait(false);
        }

        if (provider.Equals("skinsite", StringComparison.OrdinalIgnoreCase))
        {
            List<SkinSite> sites = await LauncherAgentSettingsBridge.InvokeUiAsync(GlassSkinSites.Load).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            SkinSiteCharacter? target = sites
                .SelectMany(GlassSkinSites.Characters)
                .FirstOrDefault(ch =>
                    string.Equals(ch.Profile.Name, accountIdentifier, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(ch.Profile.Id, accountIdentifier, StringComparison.OrdinalIgnoreCase));

            if (target is null)
            {
                return new LauncherAccountActionResult(false, $"未找到已登录的外置皮肤站角色：{accountIdentifier}");
            }

            return await ActivateCharacterAsync(target, cancellationToken).ConfigureAwait(false);
        }

        return new LauncherAccountActionResult(false, $"不支持的账号类型：{provider}");
    }

    private async Task<LauncherAccountActionResult> ActivateCharacterAsync(SkinSiteCharacter target, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (System.Windows.Application.Current?.Dispatcher is not { } dispatcher)
            {
                return new LauncherAccountActionResult(false, "WPF Dispatcher 不可用，无法切换外置皮肤站角色。");
            }

            var owner = new object();
            bool ok = await LauncherAgentSettingsBridge.InvokeUiAsync(() =>
                LauncherAccountSession.SelectExternalCharacterAsync(owner, target, dispatcher, () => false, _skinSiteHttpClient, cancellationToken)
            ).Unwrap().ConfigureAwait(false);

            return ok
                ? new LauncherAccountActionResult(true, $"已切换到外置皮肤站角色：{target.Profile.Name}（{target.Site.Name}）", target.Profile.Name)
                : new LauncherAccountActionResult(false, "切换外置皮肤站角色被取消或失败。");
        }
        catch (SkinSiteException)
        {
            return new(false, "皮肤站角色验证失败，请重新登录。");
        }
    }

    internal static SkinSiteCharacter? ResolveSiteSelection(List<SkinSite> sites, string? name, string? address)
    {
        bool named = !string.IsNullOrWhiteSpace(name);
        bool addressed = !string.IsNullOrWhiteSpace(address);
        if (!named && !addressed) return null;
        var matches = sites.Where(s => (!named || string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)) &&
            (!addressed || GlassSkinSites.SameServer(s.Server, address!))).Take(2).ToArray();
        if (matches.Length == 0 && !addressed)
        {
            // Older callers supplied a profile name or ID to skin_site_manage.
            var profiles = sites.SelectMany(GlassSkinSites.Characters).Where(ch =>
                string.Equals(ch.Profile.Name, name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(ch.Profile.Id, name, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            return profiles.Length == 1 ? profiles[0] : null;
        }
        if (matches.Length != 1) return null;
        var characters = GlassSkinSites.Characters(matches[0]).ToArray();
        if (characters.Length == 1) return characters[0];
        var preferred = characters.Where(ch => ch.Profile.Id.Length != 0 && ch.Profile.Id == ch.Account.PreferredProfileId).Take(2).ToArray();
        return preferred.Length == 1 ? preferred[0] : null;
    }

    private static async Task<LauncherAccountActionResult> SelectMicrosoftAsync(string identifier, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (LauncherApplicationServices.IsLaunchActive() || LauncherApplicationServices.IsAccountOperationActive() ||
            InstanceLogin.Picking != null || !InstanceLogin.AllowSwitch(LoginType.Ms))
            return new(false, "当前正在启动游戏、切换账号或实例已固定其他登录方式。");

        var cache = Settings.AccountSnapshot("CacheMsV2");
        string? current = cache.GetValueOrDefault("CacheMsV2Name") as string;
        if (!string.IsNullOrEmpty(current) && !string.IsNullOrEmpty(cache.GetValueOrDefault("CacheMsV2OAuthRefresh") as string)
            && (string.Equals(identifier, current, StringComparison.OrdinalIgnoreCase) ||
                Guid.TryParse(identifier, out var requested) && Guid.TryParse(cache.GetValueOrDefault("CacheMsV2Uuid") as string, out var active) && requested == active))
            return LauncherAccountSession.SelectPrimary(LoginType.Ms)
                ? new(true, $"已切换到微软账号 {current}。", current) : new(false, "当前无法切换账号。");

        // Saved entries are keyed by name. Only the current session has a known UUID.
        var input = new ModLaunch.McLoginMs();
        string json = Settings.Get<string>("LoginMsJson");
        if (string.IsNullOrWhiteSpace(json) || identifier.Length == 0) return new(false, "未找到指定的微软账号。");
        var entry = Newtonsoft.Json.Linq.JObject.Parse(json).Property(identifier, StringComparison.OrdinalIgnoreCase);
        if (entry?.Value is not Newtonsoft.Json.Linq.JValue { Value: string refresh } || string.IsNullOrWhiteSpace(refresh))
            return new(false, "未找到指定的微软账号，请检查账号名称。");

        // Use the saved account's own refresh input. Leave the old session intact until
        // the provider publishes its replacement, including a possible profile rename.
        var request = new InstanceLogin.AgentSwitch(token);
        input.UserName = entry.Name;
        input.OAuthRefreshToken = refresh;
        input.AgentSwitch = request;
        input.SelectProviderOnCommit = InstanceLogin.Active.Method == null && Settings.StoredLoginType != LoginType.Ms;
        var loader = ModLaunch.McLoginMsLoader;
        try
        {
            if (!ModLaunch.TryStartMicrosoft(input, out var pending, token) || !await pending.ConfigureAwait(false)) {
                token.ThrowIfCancellationRequested();
                return new(false, "微软账号验证失败或已取消。");
            }
        }
        catch (Exception)
        {
            token.ThrowIfCancellationRequested();
            return new(false, "微软账号验证失败或已取消。");
        }
        return await LauncherAgentSettingsBridge.InvokeUiAsync(() =>
        {
            token.ThrowIfCancellationRequested();
            string name = Settings.Get<string>("CacheMsV2Name");
            if (request.IsCanceled || !ReferenceEquals(loader.Input, input) || loader.State != ModBase.LoadState.Finished ||
                string.IsNullOrWhiteSpace(name) || name != loader.Output.Name ||
                Settings.Get<string>("CacheMsV2Uuid") != loader.Output.Uuid || Settings.Get<LoginType>("LoginType") != LoginType.Ms)
                return new LauncherAccountActionResult(false, "微软账号切换未完成。");
            return new LauncherAccountActionResult(true, $"已切换到微软账号 {name}。", name);
        }).ConfigureAwait(false);
    }

    public Task<LauncherAccountActionResult> ManageOfflineProfileAsync(
        string action,
        string playerName,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return LauncherAgentSettingsBridge.InvokeUiAsync(() =>
        {
            if (action == "remove")
            {
                bool removed = LauncherAccountSession.RemoveSavedAccount(playerName, microsoft: false);
                return removed
                    ? new LauncherAccountActionResult(true, $"已移除离线玩家名：{playerName}")
                    : new LauncherAccountActionResult(false, "当前状态不允许移除离线账号。");
            }

            string validation = OfflineLoginPolicy.ValidateName(playerName, () =>
                LauncherApplicationServices.ReadLaunchInstance() is { } inst && inst.Version.Valid ? inst.Version.Vanilla : null);
            if (!string.IsNullOrEmpty(validation))
            {
                return new LauncherAccountActionResult(false, $"离线玩家名不合法：{validation}");
            }

            if (!LauncherAccountSession.SelectPrimary(LoginType.Legacy))
            {
                return new LauncherAccountActionResult(false, "当前正在启动游戏或执行账号操作，暂无法切换离线模式。");
            }

            LauncherAccountSession.SelectOffline(playerName);
            return new LauncherAccountActionResult(true, $"已{(action == "add" ? "添加并切换" : "切换")}到离线账号：{playerName}", playerName);
        });
    }

    public Task<LauncherAccountActionResult> StartMicrosoftSignInAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return LauncherAgentSettingsBridge.InvokeUiAsync(() =>
        {
            if (InstanceLogin.Picking != null || !InstanceLogin.AllowSwitch(LoginType.Ms) ||
                LauncherApplicationServices.IsLaunchActive() || LauncherApplicationServices.IsAccountOperationActive())
                return new LauncherAccountActionResult(false, "当前无法发起微软登录（可能已有进行中的启动或账号任务）。");
            var input = new ModLaunch.McLoginMs {
                SelectProviderOnCommit = InstanceLogin.Active.Method == null && Settings.StoredLoginType != LoginType.Ms,
                AgentSwitch = new InstanceLogin.AgentSwitch(cancellationToken)
            };
            bool started = ModLaunch.TryStartMicrosoft(input, out _, cancellationToken);
            return started
                ? new LauncherAccountActionResult(true, "已在本地启动器拉起微软 OAuth 授权流程，请在浏览器/授权提示中完成登录。")
                : new LauncherAccountActionResult(false, "微软登录未能启动，请检查账号页状态。");
        });
    }

    public Task<LauncherAccountActionResult> SignOutMicrosoftAsync(
        string? accountIdentifier = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return LauncherAgentSettingsBridge.InvokeUiAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (LauncherApplicationServices.IsLaunchActive() || LauncherApplicationServices.IsAccountOperationActive())
                return new LauncherAccountActionResult(false, "登录或启动任务尚未结束，暂无法退出账号。");

            var cache = Settings.AccountSnapshot("CacheMsV2");
            string? current = cache.GetValueOrDefault("CacheMsV2Name") as string;
            bool signedIn = !string.IsNullOrEmpty(cache.GetValueOrDefault("CacheMsV2OAuthRefresh") as string);
            string? identifier = accountIdentifier?.Trim();
            bool explicitTarget = !string.IsNullOrEmpty(identifier);
            bool currentTarget = signedIn && (!explicitTarget || string.Equals(current, identifier, StringComparison.OrdinalIgnoreCase)
                || Guid.TryParse(identifier, out var requested) && Guid.TryParse(cache.GetValueOrDefault("CacheMsV2Uuid") as string, out var active) && requested == active);
            string? saved = explicitTarget ? LauncherAccountSession.SavedMicrosoftNames().FirstOrDefault(
                entry => string.Equals(entry, currentTarget ? current : identifier, StringComparison.OrdinalIgnoreCase)) : null;

            if (!currentTarget && saved == null)
                return new LauncherAccountActionResult(false, "未找到指定的微软账号。");
            if (saved != null && !LauncherAccountSession.RemoveSavedAccount(saved, microsoft: true))
                return new LauncherAccountActionResult(false, "当前无法移除已保存的微软账号。");
            if (currentTarget) LauncherApplicationServices.Accounts.SignOut(AccountProvider.Microsoft);
            return new LauncherAccountActionResult(true, $"已退出微软账号（{saved ?? current}）。");
        });
    }

    public async Task<LauncherAccountActionResult> ManageSkinSiteAsync(
        string action,
        string? name,
        string? apiUrl,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (action == "remove")
        {
            return await LauncherAgentSettingsBridge.InvokeUiAsync(() =>
            {
                List<SkinSite> sites = GlassSkinSites.Load();
                cancellationToken.ThrowIfCancellationRequested();
                if (InstanceLogin.Picking != null || LauncherApplicationServices.IsLaunchActive() || LauncherApplicationServices.IsAccountOperationActive())
                    return new LauncherAccountActionResult(false, "登录或启动任务尚未结束，暂无法删除皮肤站。");

                bool hasName = !string.IsNullOrWhiteSpace(name);
                bool hasAddress = !string.IsNullOrWhiteSpace(apiUrl);
                var matches = sites.Where(site => (hasName || hasAddress)
                    && (!hasName || string.Equals(site.Name, name, StringComparison.OrdinalIgnoreCase))
                    && (!hasAddress || GlassSkinSites.SameServer(site.Server, apiUrl!))).Take(2).ToArray();
                if (matches.Length > 1)
                    return new LauncherAccountActionResult(false, "有多个匹配的皮肤站，请指定唯一的站点地址。");
                if (matches.Length == 0)
                {
                    return new LauncherAccountActionResult(false, "未找到匹配的外置皮肤站。");
                }

                cancellationToken.ThrowIfCancellationRequested();
                if (GlassSkinSites.RemoveSite(sites, matches[0]) && InstanceLogin.Active.Method == null)
                    LauncherAccountSession.ApplyExternalSelection();
                return new LauncherAccountActionResult(true, "已移除 1 个外置皮肤站配置。");
            }).ConfigureAwait(false);
        }

        if (action == "add")
        {
            try
            {
                var (server, serverName, _) = await GlassSkinSites.Resolve(apiUrl!, _skinSiteHttpClient, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                string finalName = !string.IsNullOrWhiteSpace(name) ? name! : (string.IsNullOrWhiteSpace(serverName) ? server : serverName);
                return new LauncherAccountActionResult(
                    true,
                    $"已校验 Yggdrasil 验证服务器「{finalName}」（{server}）。下一步请调用 skin_site_manage(action='signin', apiUrl='{server}') 唤起本地凭据窗完成登录。");
            }
            catch (Exception ex)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return new LauncherAccountActionResult(false, $"解析外置皮肤站失败：{ex.Message}");
            }
        }

        if (action == "signin")
        {
            // Local prompts can carry a credential between two dialogs or await a redirect decision.
            // Keep their original modal owner until that short, nontransferable interaction is over.
            using var interaction = _promptSkinSiteCredentials is null
                ? LauncherAgentRuntimeHost.Current.Conversation.BeginInteraction() : null;
            string? endpoint = apiUrl;
            if (string.IsNullOrWhiteSpace(endpoint) && !string.IsNullOrWhiteSpace(name))
            {
                List<SkinSite> existing = await LauncherAgentSettingsBridge.InvokeUiAsync(GlassSkinSites.Load).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                endpoint = existing.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))?.Server;
            }

            if (string.IsNullOrWhiteSpace(endpoint))
            {
                return new LauncherAccountActionResult(false, "请提供外置皮肤站的 apiUrl 或已保存站点名。");
            }

            // Collect credentials strictly via native local UI dialogs so passwords never touch LLM chat history.
            (string? username, string? password) = _promptSkinSiteCredentials is not null
                ? _promptSkinSiteCredentials(name ?? endpoint, endpoint)
                : await LauncherAgentSettingsBridge.InvokeUiAsync(() =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!AgentUi.HasModalHost) return ((string?)null, (string?)null);
                    string? user = ModMain.MyMsgBoxInput("外置皮肤站账号（本地直连，不会发送给 AI）", $"登录 {name ?? endpoint}", "", Button1: LauncherText.Get("下一步"), Button2: LauncherText.Get("取消"));
                    cancellationToken.ThrowIfCancellationRequested();
                    if (string.IsNullOrWhiteSpace(user)) return ((string?)null, (string?)null);
                    string? pass = ModMain.MyMsgBoxInput("外置皮肤站密码（仅发往皮肤站认证服，不会进入对话记录）", $"输入 {user} 的密码", "", Button1: LauncherText.Get("登录"), Button2: LauncherText.Get("取消"));
                    return (user.Trim(), pass);
                }).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
            {
                return new LauncherAccountActionResult(false, "用户取消了本地凭据输入。");
            }

            bool ApproveCrossOrigin(Uri original, Uri destination)
            {
                try
                {
                    if (_approveSkinSiteCrossOrigin is not null)
                        return _approveSkinSiteCrossOrigin(original, destination);
                    return LauncherAgentSettingsBridge.InvokeUiAsync(
                        () => !cancellationToken.IsCancellationRequested && GlassSkinSites.ConfirmCrossOriginDestination(original, destination)).GetAwaiter().GetResult();
                }
                catch
                {
                    return false;
                }
            }

            try
            {
                var signed = await GlassSkinSites.SignIn(
                    endpoint,
                    username,
                    password,
                    rememberPassword: true,
                    approveCrossOrigin: ApproveCrossOrigin,
                    transport: _skinSiteHttpClient,
                    cancellationToken: cancellationToken).ConfigureAwait(false);

                cancellationToken.ThrowIfCancellationRequested();
                if (signed is null)
                {
                    return new LauncherAccountActionResult(false, "皮肤站跨域跳转未获批准，登录中止，未发送密码也未保存账号。");
                }

                var (server, serverName, register, account) = signed.Value;
                string? firstProfile = account.Profiles.FirstOrDefault()?.Name;

                if (_persistSkinSiteAccount is not null)
                {
                    _persistSkinSiteAccount(server, serverName, register, name, account);
                }
                else
                {
                    await LauncherAgentSettingsBridge.InvokeUiAsync(() =>
                    {
                        List<SkinSite> sites = GlassSkinSites.Load();
                        SkinSite? site = sites.FirstOrDefault(s => GlassSkinSites.SameServer(s.Server, server));
                        if (site is null)
                        {
                            site = new SkinSite { Name = string.IsNullOrWhiteSpace(name) ? serverName : name!, Server = server, Register = register };
                            sites.Add(site);
                        }

                        cancellationToken.ThrowIfCancellationRequested();
                        InstanceLogin.ReplaceSiteAccount(site, account);
                        GlassSkinSites.Save(sites);
                        return true;
                    }).ConfigureAwait(false);
                }

                return new LauncherAccountActionResult(
                    true,
                    $"外置皮肤站「{(string.IsNullOrWhiteSpace(name) ? serverName : name)}」登录成功，已本地加密保存（角色：{firstProfile ?? "未选"}）。",
                    firstProfile);
            }
            catch (Exception ex)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return new LauncherAccountActionResult(false, $"外置皮肤站认证失败：{ex.Message}");
            }
        }

        if (action == "select")
        {
            var sites = await LauncherAgentSettingsBridge.InvokeUiAsync(GlassSkinSites.Load).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var target = ResolveSiteSelection(sites, name, apiUrl);
            if (target == null)
                return new(false, "无法唯一确定皮肤站及角色，请指定准确的站点地址或通过账号切换选择角色。");
            return await ActivateCharacterAsync(target, cancellationToken).ConfigureAwait(false);
        }

        return new LauncherAccountActionResult(false, $"无效的外置皮肤站操作：{action}");
    }

    public Task<LauncherAccountActionResult> ResetCredentialsAsync(
        string provider,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return LauncherAgentSettingsBridge.InvokeUiAsync(() =>
        {
            if (provider is "microsoft" or "all")
            {
                LauncherApplicationServices.Accounts.SignOut(AccountProvider.Microsoft);
                Settings.UpdateMicrosoftAccounts(accounts => accounts.RemoveAll());
            }

            if (provider is "skinsite" or "all")
            {
                GlassSkinSites.Deactivate();
                GlassSkinSites.Save(new List<SkinSite>());
                LauncherAccountSession.ApplyExternalSelection();
            }

            return new LauncherAccountActionResult(true, $"已重置本地登录缓存（{provider}）。");
        });
    }
}

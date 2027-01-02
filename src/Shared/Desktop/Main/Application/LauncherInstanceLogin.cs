// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using MeloongCore;
using PCLCS;
using Instance = PCL.ModMinecraft.McInstance;
using Provider = PCL.ModLaunch.McLoginType;

namespace PCL;

/// <summary>One instance chooses a method. Accounts, tokens and server URLs stay in LF's account store.</summary>
internal sealed record InstanceLogin(Provider? Method, string? SiteId = null)
{
    internal const string Setting = "VersionLoginMethod";
    internal static readonly InstanceLogin Follow = new((Provider?)null);
    private static volatile InstanceLogin active = Follow;
    internal static InstanceLogin Active => active;
    private static volatile AccountChoice? pending;
    internal static AccountChoice? Picking => pending;
    // Re-selecting A after A → B must not revive a request started on A. The
    // loader retains this small token, never a reference to the old instance.
    private static volatile object selectionToken = new();
    internal sealed class AgentSwitch(System.Threading.CancellationToken cancellation)
    {
        private readonly object _selection = selectionToken;
        internal bool IsCanceled => cancellation.IsCancellationRequested || !ReferenceEquals(_selection, selectionToken)
            || Picking != null || !Active.Allows(Provider.Ms);
    }
    internal static bool Fixed => (pending?.Original ?? active).Method != null;
    internal Provider EffectiveMethod => Method ?? (Settings.GlobalSiteActive ? Provider.Auth : Settings.StoredLoginType);

    internal string Value => Method switch {
        Provider.Ms => "microsoft",
        Provider.Legacy => "offline",
        Provider.Auth => SiteId == null ? "external" : "external:" + SiteId,
        _ => ""
    };

    internal static InstanceLogin Parse(string? value) => value switch {
        "microsoft" => new(Provider.Ms),
        "offline" => new(Provider.Legacy),
        "external" => new(Provider.Auth),
        { Length: 73 } when value.StartsWith("external:", StringComparison.Ordinal) &&
            value.AsSpan(9).IndexOfAnyExcept("0123456789ABCDEF") < 0 => new(Provider.Auth, value[9..]),
        _ => Follow
    };

    internal static string? SiteKey(string? server)
    {
        if (!AuthlibEndpoint.TryParse(server, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return null;
        // Preserve case in the API path, just like AuthlibEndpoint.Same.
        string key = uri.GetLeftPart(UriPartial.Authority).ToLowerInvariant() + uri.AbsolutePath.TrimEnd('/');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    }

    internal bool Allows(Provider provider, string? server = null) =>
        Method == null || (provider == Method && (provider != Provider.Auth ||
            server == null || SiteId != null && SiteId == SiteKey(server)));

    internal static bool AllowSwitch(Provider provider, string? server = null)
    {
        if (Active.Allows(provider, server)) return true;
        ModMain.Hint(LauncherText.Get("此实例已固定登录方式。请在实例设置的「登录方式」中更改。"), ModMain.HintType.Red);
        return false;
    }

    internal static bool AllowExternalServer(string address) =>
        Picking is { Current: true, Method: Provider.Auth, ChooseServer: true } || AllowSwitch(Provider.Auth, address);

    // Do not overwrite the global primary tab or the external-login activation flag.
    // This also covers legacy account readers, launch preflight, MMC and skin requests.
    internal static object? Override(string key)
    {
        if (key is not ("LoginType" or "LfSkinSiteActive") || Active.Method is not { } method) return null;
        return key switch {
            "LoginType" => method,
            "LfSkinSiteActive" => method == Provider.Auth ? 1 : 0,
            _ => null
        };
    }

    internal SkinSiteCharacter? ResolveSite(List<SkinSite> sites, SkinSiteCharacter? selected)
    {
        if (Method != Provider.Auth) return selected;
        if (SiteId == null) return null; // The user has not confirmed a server and role yet.
        var choices = sites.Where(site => SiteKey(site.Server) == SiteId)
            .SelectMany(GlassSkinSites.Characters).ToList();
        var preferred = choices.Where(c => c.Profile.Id.Length > 0 && c.Profile.Id == c.Account.PreferredProfileId).Take(2).ToArray();
        if (preferred.Length == 1) return preferred[0];
        if (selected != null && Allows(Provider.Auth, selected.Site.Server)) return selected;
        // A site with multiple accounts or characters needs an explicit choice. Never
        // silently pick the first account, nor send credentials to an imported address.
        var chosen = choices.Where(c => c.Profile.Id.Length > 0 && c.Profile.Id == c.Account.SelectedId).Take(2).ToArray();
        if (chosen.Length == 1 && choices.All(c => ReferenceEquals(c.Account, chosen[0].Account))) return chosen[0];
        return choices.Count == 1 ? choices[0] : null;
    }

    internal static InstanceLogin Read(Instance? instance) =>
        instance == null ? Follow : Parse(Settings.Get<string>(Setting, instance));

    // Only the UI that initiated a choice may finish it. The provider is previewed
    // by the account pages, but persistence waits for an explicit, successful choice.
    internal sealed class AccountChoice
    {
        private readonly Instance _owner;
        private readonly object _stamp;
        internal InstanceLogin Original { get; }
        internal Provider Method { get; }
        internal bool ChooseServer { get; }
        internal bool Current => ReferenceEquals(pending, this) && ReferenceEquals(_owner, ModMinecraft.McInstanceSelected)
            && Equals(_stamp, _owner.Config.ContextStamp);

        private AccountChoice(Instance owner, InstanceLogin requested, bool chooseServer)
        {
            _owner = owner;
            _stamp = owner.Config.ContextStamp;
            Original = Read(owner);
            Method = requested.EffectiveMethod;
            ChooseServer = Method == Provider.Auth && (chooseServer || requested.Method == Provider.Auth && requested.SiteId == null);
        }

        internal static AccountChoice? Begin(InstanceLogin requested, bool chooseServer = false)
        {
            if (pending != null || ModMinecraft.McInstanceSelected is not { } owner ||
                LauncherApplicationServices.IsLaunchActive() || LauncherApplicationServices.IsAccountOperationActive() ||
                GlassSkinSites.RoleSelectionPending || ModMinecraft.McInstanceLock.IsLocked(owner)) return null;
            var request = new AccountChoice(owner, requested, chooseServer);
            pending = request;
            Apply(requested);
            return request;
        }

        internal bool Accept()
        {
            if (!Current || LauncherApplicationServices.IsLaunchActive() || ModMinecraft.McInstanceLock.IsLocked(_owner) ||
                Active.EffectiveMethod != Method) return false;
            try {
                var chosen = Active;
                if (chosen.Method == Provider.Auth && chosen.SiteId == null) return false;
                if (Read(_owner) != Original) throw new InvalidOperationException();
                if (chosen != Original) {
                    Settings.Set(Setting, chosen.Value, _owner);
                    if (Read(_owner) != chosen) throw new InvalidOperationException();
                }
                pending = null;
                return true;
            } catch (Exception error) {
                Logger.Warn(error, "无法保存实例账号选择", LogBehavior.None);
                ModMain.Hint(LauncherText.Get("登录方式未能保存，请重新打开实例设置。"), ModMain.HintType.Red);
                return false;
            }
        }

        internal void Cancel()
        {
            if (!ReferenceEquals(pending, this)) return;
            pending = null;
            Selected(ModMinecraft.McInstanceSelected);
        }
    }

    // Only an explicit selection in the account UI can replace the bound server.
    // A late authentication response is never applied to the next selected instance.
    internal sealed class SiteChoice(AccountChoice selection, Instance owner)
    {
        private readonly InstanceLogin _choice = Active;

        internal static SiteChoice? Capture() =>
            Active.Method == Provider.Auth && Picking is { Current: true, ChooseServer: true } selection &&
            ModMinecraft.McInstanceSelected is { } owner ? new(selection, owner) : null;

        internal void Validate() {
            if (!selection.Current || !ReferenceEquals(_choice, Active) || Read(owner) != selection.Original ||
                LauncherApplicationServices.IsLaunchActive() || ModMinecraft.McInstanceLock.IsLocked(owner) ||
                PackGuard.ProtectsSetting(Setting))
                throw new OperationCanceledException();
        }

        internal void Complete(string server) {
            Validate();
            string key = SiteKey(server) ?? throw new SkinSiteException(LauncherText.Get("外置登录需要有效的 HTTPS 验证地址。"));
            if (_choice.SiteId == key) return;
            Apply(new InstanceLogin(Provider.Auth, key));
        }
    }

    // The site account list is already encrypted. Record the last choice for that
    // site here, not in the instance or the global current-account selection.
    internal static bool RememberSelection(SkinSiteCharacter saved, bool siteOnly)
    {
        bool changed = false;
        foreach (var account in saved.Site.Accounts) {
            // SelectedId follows token refreshes, including launches of a default instance.
            string? preferred = siteOnly && ReferenceEquals(account, saved.Account) ? saved.Profile.Id : null;
            if (account.PreferredProfileId == preferred) continue;
            account.PreferredProfileId = preferred;
            changed = true;
        }
        return changed;
    }

    internal static void ReplaceSiteAccount(SkinSite site, SkinSiteAccount account)
    {
        // Re-authenticating refreshes credentials before the user confirms a role.
        bool Matches(SkinSiteAccount old) => string.Equals(old.Username, account.Username, StringComparison.OrdinalIgnoreCase);
        string? previous = site.Accounts.Find(Matches)?.PreferredProfileId;
        account.PreferredProfileId = account.Profiles.Any(p => p.Id == previous) ? previous : null;
        site.Accounts.RemoveAll(Matches);
        site.Accounts.Add(account);
    }

    internal static void Selected(Instance? instance)
    {
        selectionToken = new object();
        if (pending is { } request) {
            if (request.Current) return;
            pending = null;
        }
        var session = LauncherApplicationServices.Session;
        if (!session.IsSwitching) session.Accounts.InstanceSelectionChanged();
        InstanceLogin next;
        try { next = Read(instance); }
        catch (Exception error) {
            // A detached MMC instance cannot supply settings. Never inherit the previous instance's method.
            Logger.Warn(error, "无法读取实例登录方式", LogBehavior.None);
            next = Follow;
        }
        Apply(next);
    }

    private static void Apply(InstanceLogin next)
    {
        var previous = active;
        active = next;
        if (next == previous || LauncherApplicationServices.Session.IsSwitching) return;
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted) return;
        void Refresh()
        {
            if (active != next || ModMain.FrmMain == null || LauncherApplicationServices.Session.IsSwitching) return;
            try { RefreshAccount(); }
            catch (Exception error) { Logger.Warn(error, "刷新实例登录页失败", LogBehavior.None); }
        }
        if (dispatcher.CheckAccess()) Refresh();
        else dispatcher.InvokeAsync(Refresh);
    }

    private static void RefreshAccount()
    {
#if PCLLF_CLASSIC
        if (ModMain.FrmLaunchLeft is not { } source) return;
        var provider = Settings.Get<Provider>("LoginType");
        if (provider == Provider.Ms) source.RadioLoginType5.Checked = true;
        if (provider == Provider.Legacy) source.RadioLoginType0.Checked = true;
        source.RefreshPage(true, false);
        foreach (var panel in source.PanInput.Children.OfType<ClassicAccountPanel>()) panel.Refresh();
#else
        FormMain.RefreshLaunchAccount(true, false);
        if (ModMain.FrmMain.IsLoaded && ModMain.FrmMain.GlassInitialSelectionComplete)
            LauncherAccountSession.LoadActiveSkin();
#endif
    }
}

public partial class Settings
{
    private static bool ChangesAccount(string key) => key is "LoginType" or "LoginMsJson" or "LoginLegacyName" or
        "CacheMsV2OAuthRefresh" or "CacheMsV2Access" or "CacheMsV2Uuid" or "CacheMsV2Name" or
        "LfSkinSiteActive" or "LfSkinSiteSelection";

    private static void ChangeAccountSetting(string key, Action write) {
        LauncherApplicationServices.Session.Accounts.ChangeIf(() => {
            var previous = Backend.Get(key);
            write();
            // Mounting a replacement can set a tab to its already persisted value.
            // A no-op (or a failed legacy Set) does not supersede an active login.
            return !Equals(previous, Backend.Get(key));
        });
    }

    internal static bool GlobalSiteActive => Backend.Get("LfSkinSiteActive") is 1;
    internal static Provider StoredLoginType => Microsoft.VisualBasic.CompilerServices.Conversions.ToGenericParameter<Provider>(Backend.Get("LoginType"));

    internal static void SaveRemovedSite(List<SkinSite> sites, bool clearGlobal)
    {
        string json = sites.Count == 0 ? "" : Newtonsoft.Json.JsonConvert.SerializeObject(sites);
        if (!clearGlobal) {
            Backend.WriteAccountValues(new Dictionary<string, object?> { ["LfSkinSites"] = json });
            return;
        }
#if PCLLF_CLASSIC
        const Provider primary = Provider.Legacy;
#else
        var primary = LauncherAccountSession.Primary;
#endif
        Backend.WriteWithoutSelectedSite(json, StoredLoginType == Provider.Auth ? primary : null);
    }
}

internal static partial class GlassSkinSites
{
    // Credential forms can require local approval of an off-origin destination
    // followed by an explicit character choice. Neither action may be inferred.
    private static int pendingConsent;
    internal static bool HasPendingConsent => Volatile.Read(ref pendingConsent) > 0;
    internal sealed class InteractiveConsent : IDisposable {
        internal InteractiveConsent() => Interlocked.Increment(ref pendingConsent);
        public void Dispose() => Interlocked.Decrement(ref pendingConsent);
    }

    internal static async Task<ModLaunch.McLoginResult> LoginForLaunch(SkinSiteCharacter requested, Func<bool> canceled,
        HttpClient? transport = null, long? generation = null, CancellationToken cancellation = default) {
        using var request = LauncherApplicationServices.Session.Accounts.TryBegin(
            new(PCLCS.Applications.AccountProvider.Auth, requested.Profile.Id), generation, cancellation)
            ?? throw new OperationCanceledException();
        try {
            var character = CurrentForLaunch();
            if (character is null || !SameCharacter(character, requested))
                throw new SkinSiteException(LauncherText.Get("外置登录角色已改变，请重新启动。"));
            if (canceled()) throw new OperationCanceledException();
            string previousAccess = character.Account.AccessToken, previousClient = character.Account.ClientToken;
            request.ReportProgress(.1);
            await Select(character.Site, character.Account, character.Profile, transport, request.Token).ConfigureAwait(false);
            request.ReportProgress(.95);
            request.Commit(() => CommitCharacter(character, previousAccess, previousClient, activate: false, canceled));
            return new ModLaunch.McLoginResult { Type = "Auth", Name = character.Profile.Name, Uuid = character.Profile.Id,
                AccessToken = character.Account.AccessToken, ClientToken = character.Account.ClientToken };
        } catch (Exception error) {
            if (!canceled()) request.Fail(error);
            throw;
        }
    }

    // An instance pin masks the effective provider and can select a different site.
    // Only the persisted global identity decides whether its selection must be reset.
    internal static bool RemoveSite(List<SkinSite> sites, SkinSite target)
    {
        lock (StoreGate) {
            if (!sites.Remove(target)) return false;
            var raw = Settings.Get<string>("LfSkinSiteSelection");
            Selection? global = string.IsNullOrEmpty(raw) ? null :
                Newtonsoft.Json.JsonConvert.DeserializeObject<Selection>(raw);
            bool clearGlobal = global != null && SameServer(global.Server, target.Server);
            Settings.SaveRemovedSite(sites, clearGlobal);
            return clearGlobal;
        }
    }
}

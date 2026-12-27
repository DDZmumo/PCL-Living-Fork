// SPDX-License-Identifier: MPL-2.0
extern alias classic;
using System.Net.Http;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Newtonsoft.Json.Linq;
using PCL;
using PCLCS;
using PCLLF.Wpf.Glass;
using Classic = classic::PCL;
using Application = System.Windows.Application;
using Instance = PCL.ModMinecraft.McInstance;
using Provider = PCL.ModLaunch.McLoginType;

namespace PCLLF.Native.Facade.Tests;

using WpfInput = System.Windows.Input;

internal static class InstanceLoginChecks {
    private const string FirstSite = "https://example.invalid/root";
    private const string SecondSite = "https://example.invalid/alternate";
    private static readonly string Sites = new JArray(new[] { FirstSite, SecondSite }.Select((server, i) =>
        new JObject {
            ["Server"] = server, ["Name"] = "示例皮肤站 " + (i + 1),
            ["Accounts"] = new JArray(new JObject {
                ["Username"] = "synthetic-user", ["SelectedId"] = "id" + i,
                ["Profiles"] = new JArray(new JObject { ["Id"] = "id" + i, ["Name"] = i == 0 ? "Player" : "Alex" })
            })
        })).ToString();

    private static void CheckServerDeleteFocus() {
        using var view = new GlassLauncherView();
        using var accounts = new GlassAccountWorkspace(view);
        var row = (Grid)Native.Call(typeof(GlassAccountWorkspace), "ServerRow", accounts, GlassSkinSites.Load().First(), false)!;
        var main = (Button)row.Children[0];
        var badge = (Button)row.Children[1];
        var outside = new Button();
        using var display = new Display(new StackPanel { Children = { row, outside } }, false);
        Window.GetWindow(row)!.Activate();
        void Hidden() {
            Native.Check(!badge.IsTabStop && !badge.IsEnabled && !badge.Focus(), "A hidden server delete button accepted focus.");
            badge.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            badge.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Native.Check(Settings.Get<string>("LfSkinSites") == Sites, "Hidden server deletion changed saved accounts.");
        }
        outside.Focus();
        Hidden();
        for (int attempt = 0; attempt < 2; attempt++) {
            Native.Check(main.Focus() && main.MoveFocus(new WpfInput.TraversalRequest(WpfInput.FocusNavigationDirection.Next)) &&
                badge.IsKeyboardFocused && badge.Opacity > .5, "Tab reached an invisible server delete action.");
            badge.RaiseEvent(new WpfInput.KeyEventArgs(WpfInput.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(badge)!, Environment.TickCount, WpfInput.Key.Return) { RoutedEvent = WpfInput.Keyboard.KeyDownEvent });
            Native.Check(Settings.Get<string>("LfSkinSites") == Sites, "One Enter deleted a server or reused an old confirmation.");
            outside.Focus();
            Hidden();
        }
    }

    internal static void Run(FixtureEnvironment environment) {
        using var scope = new FileTaskScope(environment);
        string root = Path.Combine(scope.Root, "login");
        scope.SelectMinecraft(root);
        Instance Create(string name) {
            string path = Path.Combine(root, "versions", name);
            Directory.CreateDirectory(path);
            return new Instance(path) { IsLoaded = true, Version = new McVersion("1.21.1") };
        }
        var primary = Create("Fabric 1.21.1");
        var other = Create("second");
        var prior = LauncherInstanceContext.Instance;
        var oldAnimation = ModAnimation.AniControlEnabled;
        var host = Native.Get(Native.Field(typeof(Settings), "Backend").GetValue(null)!, "host")!;
        var read = Native.Get(host, "ReadRegistry");
        var write = Native.Get(host, "WriteRegistry");
        var saved = new[] { "LfSkinSites", "LfSkinSiteActive", "LfSkinSiteSelection" }
            .ToDictionary(k => k, k => Settings.Entries[k].ValueCache.GetValueOrDefault(""));
        int writes = 0;
        try {
            Native.Set(host, "ReadRegistry", new Func<string, string, string?, string?>((_, key, fallback) =>
                key == LfRegistryStorage.LoginTypeName ? "5" : fallback));
            Native.Set(host, "WriteRegistry", new Action<string, string, string?>((_, _, _) => writes++));
            Native.Cache("LfSkinSites", Sites);
            Native.Cache("LfSkinSiteActive", 0);
            Native.Cache("LfSkinSiteSelection", $$"""{"Server":"{{FirstSite}}","Username":"synthetic-user","ProfileId":"id0"}""");
            ModAnimation.AniControlEnabled = 1;
            LauncherInstanceContext.Instance = primary;
            ModMinecraft.McInstanceSelected = other;
            Native.Check(LauncherAccountSession.Current == Provider.Ms && InstanceLogin.Active == InstanceLogin.Follow,
                "Unconfigured instance should follow the stored primary method.");
            CheckServerDeleteFocus();
            var page = new PageInstanceLogin();
            var opened = new List<Provider>();
            page.OpenAccounts = opened.Add;
            using var preview = new Display(page, false);
            preview.Pick("Legacy");
            Native.Check(InstanceLogin.Read(primary) == InstanceLogin.Follow && LauncherAccountSession.Current == Provider.Ms &&
                opened.Count == 0 && ReferenceEquals(ModMinecraft.McInstanceSelected, other),
                "Picking a method changed the current instance before confirmation.");
            preview.Confirm();
            Native.Check(ReferenceEquals(ModMinecraft.McInstanceSelected, primary) && opened.SequenceEqual([Provider.Legacy]) &&
                LauncherAccountSession.Current == Provider.Legacy && ModLaunch.McLoginInput() is ModLaunch.McLoginLegacy,
                "Selected instance did not change the real launch input.");
            Native.Check(InstanceLogin.Read(primary) == InstanceLogin.Follow && InstanceLogin.Picking?.Accept() == true,
                "Confirm saved an unverified method or failed to apply a selected offline role.");
            page.Refresh();
            var denied = new OnboardingBackend().SignInMicrosoftAsync(_ => throw new InvalidOperationException("Unexpected sign-in prompt."),
                CancellationToken.None);
            VisualAssetChecks.Pump(() => denied.IsCompleted, "Checking onboarding against a fixed provider.");
            Native.Check(denied.Result is { Success: false } && denied.Result.Message.Contains("固定") && writes == 0,
                "Onboarding attempted to replace the global session before checking the fixed provider.");
            Settings.Set("LoginType", Provider.Legacy);
            Native.Check(!LauncherAccountSession.SelectPrimary(Provider.Ms) && writes == 0,
                "A conflicting selection overwrote the global method.");
            preview.Pick("Ms");
            Native.Check(InstanceLogin.Active.Method == Provider.Legacy, "A draft changed login immediately.");
            preview.Confirm();
            Native.Check(ModLaunch.McLoginInput() is ModLaunch.McLoginMs && !GlassSkinSites.IsActive, "Microsoft method not applied.");
            var canceled = InstanceLogin.Picking!;
            canceled.Cancel();
            page.Refresh();
            Native.Check(preview.Selected("Legacy") && !canceled.Accept() && InstanceLogin.Active.Method == Provider.Legacy,
                "Canceling an account selection changed the stored preference or permitted delayed completion.");
            preview.Pick("Ms");
            preview.Confirm();
            Native.Check(InstanceLogin.Picking?.Accept() == true, "Explicit Microsoft selection failed.");
            page.Refresh();
            preview.Pick("Auth");
            VisualAssetChecks.Observe(550);
            preview.Capture("pending");
            preview.Confirm();
            Native.Check(opened.SequenceEqual([Provider.Legacy, Provider.Ms, Provider.Ms, Provider.Auth]) &&
                !InstanceLogin.Active.Allows(Provider.Auth, FirstSite) && GlassSkinSites.CurrentForLaunch() == null,
                "Unconfirmed external selection used the global role or allowed another account path to bypass the chooser.");
            using (var view = new GlassLauncherView())
            using (var accounts = new GlassAccountWorkspace(view)) {
                accounts.Open();
                accounts.ShowInstanceSelection(Provider.Auth);
                Native.Check(Native.Get(accounts, "_sideMode")!.ToString() == "Servers",
                    "External confirmation did not show the server chooser.");
            }
            Native.Check(InstanceLogin.Picking == null && InstanceLogin.Read(primary).Method == Provider.Ms &&
                !GlassSkinSites.IsActive, "Closing the chooser persisted an unconfirmed server.");
            page.Refresh();
            preview.Pick("Auth");
            preview.Confirm();
            var late = InstanceLogin.SiteChoice.Capture()!;
            ModMinecraft.McInstanceSelected = other;
            try {
                late.Complete(SecondSite);
                throw new InvalidOperationException("A late role selection modified a different instance.");
            } catch (OperationCanceledException) { }
            ModMinecraft.McInstanceSelected = primary;
            page.Refresh();
            preview.Pick("Auth");
            preview.Confirm();
            InstanceLogin.SiteChoice.Capture()!.Complete(SecondSite);
            Native.Check(InstanceLogin.Read(primary).Method == Provider.Ms && InstanceLogin.Picking?.Accept() == true,
                "Server pin was written outside its owner selection.");
            page.Refresh();
            Native.Check(GlassSkinSites.CurrentForLaunch()?.Profile.Name == "Alex" &&
                ModLaunch.McLoginInput() is ModLaunch.McLoginServer login && login.BaseUrl == SecondSite + "/authserver",
                "External server pin selected another server.");
            string stored = Settings.Get<string>(InstanceLogin.Setting, primary);
            Native.Check(InstanceLogin.SiteChoice.Capture() == null && !InstanceLogin.AllowExternalServer(FirstSite) &&
                InstanceLogin.AllowExternalServer(SecondSite), "An unsolicited server could replace the saved selection.");
            Native.Check(stored == "external:" + InstanceLogin.SiteKey(SecondSite) &&
                InstanceLogin.SiteKey(SecondSite) == InstanceLogin.SiteKey(SecondSite.ToUpperInvariant().Replace("/ALTERNATE", "/alternate") + "/") &&
                InstanceLogin.SiteKey(SecondSite) != InstanceLogin.SiteKey(SecondSite.ToUpperInvariant()) &&
                InstanceLogin.Parse("https://untrusted.invalid") == InstanceLogin.Follow,
                "The instance contained an editable credential endpoint or mismatched a case-sensitive path.");
            var skin = new BitmapImage(new Uri(ModBase.PathImage + "Skins/Alex.png"));
            var head = GlassSkinHead.Render(new CroppedBitmap(skin, new Int32Rect(8, 8, 8, 8)),
                new CroppedBitmap(skin, new Int32Rect(40, 8, 8, 8)))!;
            var request = LauncherSkinSessions.SkinSiteRequest(GlassSkinSites.CurrentForLaunch()!);
            GlassSkinHead.NotifyAvatar("Auth", request, head);
            GlassSkinHead.NotifyAvatar("Auth", request with { Server = FirstSite }, skin);
            preview.CheckLayout(head);
            preview.ClickAccount();
            Native.Check(InstanceLogin.Picking is { Method: Provider.Auth, ChooseServer: false } && InstanceLogin.SiteChoice.Capture() == null &&
                GlassSkinSites.CurrentForLaunch()?.Profile.Name == "Alex",
                "The instance account shortcut reopened the server picker or chose another role.");
            InstanceLogin.Picking!.Cancel();
            page.Refresh();
            GlassSkinHead.Remember("Auth", request, head);
            CheckDraggedSite(primary, other);
            CheckWorkbenchPicker(head);
            var contact = GlassSkinSites.Load();
            var otherSite = new SkinSiteAccount { Username = "a different account", SelectedId = "other",
                Profiles = [new SkinSiteProfile { Id = "other", Name = "Another" }] };
            contact[1].Accounts.Add(otherSite);
            var chosen = GlassSkinSites.Characters(contact[1]).Last();
            Native.Check(InstanceLogin.Active.ResolveSite(contact, null) == null,
                "An ambiguous skin site chose a player without user selection.");
            Native.Check(InstanceLogin.RememberSelection(chosen, true) &&
                InstanceLogin.Active.ResolveSite(contact, null)?.Profile.Id == "other" &&
                !InstanceLogin.Active.Allows(Provider.Auth, FirstSite) &&
                InstanceLogin.Active.Allows(Provider.Auth, SecondSite), "The last site choice was lost or bypassed its server.");
            var reauthenticated = new SkinSiteAccount { Username = otherSite.Username.ToUpperInvariant(), Profiles = otherSite.Profiles };
            InstanceLogin.ReplaceSiteAccount(contact[1], reauthenticated);
            Native.Check(reauthenticated.PreferredProfileId == "other" && InstanceLogin.Active.ResolveSite(contact, null)?.Profile.Id == "other",
                "Signing in again discarded a site's preferred profile.");
            Native.Check(InstanceLogin.RememberSelection(chosen, false) && reauthenticated.PreferredProfileId == null,
                "The global site choice did not supersede an older choice.");
            Native.Cache("LfSkinSites", "[]");
            Native.Check(LauncherAccountSession.Current == Provider.Auth && GlassSkinSites.CurrentForLaunch() == null &&
                !string.IsNullOrEmpty(ModLaunch.McLoginAble()), "A removed server silently selected a different provider.");
            Native.Cache("LfSkinSites", Sites);
            ModMinecraft.McInstanceSelected = other;
            Native.Check(LauncherAccountSession.Current == Provider.Ms && !GlassSkinSites.IsActive,
                "Switching back did not recover the original default.");
            ModMinecraft.McInstanceSelected = primary;
            Native.Check(GlassSkinSites.CurrentForLaunch()?.Profile.Name == "Alex", "Returning to the pinned instance lost its login.");
            preview.Pick("Default");
            preview.Confirm();
            Native.Check(opened.Count == 7 && InstanceLogin.Active == InstanceLogin.Follow && !GlassSkinSites.IsActive && writes == 0,
                "Restoring default did not leave the global selection intact.");
            Native.Cache("LfSkinSiteActive", 1);
            preview.Pick("Legacy");
            preview.Confirm();
            Native.Check(GlassSkinSites.CurrentForLaunch() == null && Settings.GlobalSiteActive,
                "An offline preference either used the global site or deactivated it.");
            Native.Check(InstanceLogin.Picking?.Accept() == true, "Could not confirm offline selection with global site active.");
            page.Refresh();
            preview.Pick("Default");
            preview.Confirm();
            Native.Check(GlassSkinSites.CurrentForLaunch()?.Profile.Name == "Player",
                "Leaving a fixed provider lost the default external character.");
            Native.Cache("LfSkinSiteActive", 0);
            Settings.Set(InstanceLogin.Setting, "offline", primary);
            Settings.Entries[InstanceLogin.Setting].ValueCache.Clear();
            Native.Check(InstanceLogin.Read(new Instance(primary.PathVersion)).Method == Provider.Legacy,
                "The setting was not persisted per instance.");
            var store = Native.State(typeof(ModMinecraft), "_McInstanceSelected");
            store.SetValue(null, new Instance(primary.PathVersion));
            Native.Check(InstanceLogin.Active.Method == Provider.Legacy, "A folder scan did not restore the stored method.");
            store.SetValue(null, null);
            Native.Check(InstanceLogin.Active == InstanceLogin.Follow, "A cleared instance kept the previous method.");
            CheckClassic(primary.PathVersion);
        } finally {
            InstanceLogin.Picking?.Cancel();
            InstanceLogin.Selected(null);
            Native.Set(host, "ReadRegistry", read);
            Native.Set(host, "WriteRegistry", write);
            foreach (var item in saved) {
                if (item.Value == null) Settings.Entries[item.Key].ValueCache.TryRemove("", out _);
                else Native.Cache(item.Key, item.Value);
            }
            LauncherInstanceContext.Instance = prior;
            ModAnimation.AniControlEnabled = oldAnimation;
        }
        environment.AssertNoForbiddenIo();
        Console.WriteLine("PASS instance login: actual launch inputs, provider pinning, saved-site boundaries, both shells and global selection preservation.");
    }

    private static void CheckWorkbenchPicker(ImageSource avatar) {
        using var view = new GlassLauncherView();
        using var accounts = new GlassAccountWorkspace(view);
        CheckDeleteConfirmation(accounts);
        view.SetAccountWorkspace(accounts.Side, accounts.Scene);
        var state = new GlassLauncherViewState { AccountName = "Alex", AccountAvatar = avatar, AccountMethod = "示例皮肤站 2",
            AccountMethodLocked = true, InstanceName = "Fabric 1.21.1", HasInstance = true };
        view.SetState(state);
        using var display = new Display(view, false, shell: true);
        VisualAssetChecks.Observe(360);
        display.CaptureIdentity(view.HomeIdentityElement, "home-lock");
        var rail = AccountUiChecks.Part<Button>(view, "AccountButton");
        var railLock = AccountUiChecks.Part<FrameworkElement>(view, "AccountMethodLock");
        view.SetLeftExpansionAllowance(GlassLauncherView.RailExpandDelta + GlassLauncherView.RailOvershootHeadroom);
        view.SetRailExpansionAvailable(true);
        view.SetRailExpanded(true, immediate: true);
        VisualAssetChecks.Observe(300);
        Native.Check(railLock.Visibility == Visibility.Visible && railLock.Opacity > .95,
            "An expanded rail did not show the login method lock.");
        display.CaptureIdentity(rail, "rail-expanded");
        view.SetRailExpanded(false, immediate: true);
        VisualAssetChecks.Observe(300);
        Native.Check(railLock.Opacity < .05 || !railLock.IsVisible, "The collapsed rail covered the account avatar.");
        display.CaptureIdentity(rail, "rail-collapsed");
        view.SetState(state with { IsHome = false, PageTitle = "实例设置" });
        var page = new PageInstanceLogin { OpenAccounts = method => {
            Native.Check(accounts.ShowInstanceSelection(method), "Instance preview could not open the account picker.");
            view.SetAccountWorkspaceOpen(true, immediate: true);
        } };
        view.SetPageContent(page);
        VisualAssetChecks.Observe(380);
        display.ClickAccount();
        Native.Check(!page.IsEnabled && view.IsAccountWorkspaceOpen && InstanceLogin.Picking is { ChooseServer: false } &&
            Native.Get(accounts, "_sideMode")!.ToString() == "Identity", "Pinned external shortcut did not go directly to roles.");
        var cards = (List<FrameworkElement>)Native.Get(accounts, "_cards")!;
        Native.Check(cards.Count == 1 && AutomationProperties.GetName(cards[0]) == "Alex", "A different site's profile appeared.");
        display.UseCurrent();
        Native.Check(!view.IsAccountWorkspaceOpen && InstanceLogin.Picking == null && page.IsEnabled && display.Selected("Auth") &&
            ReferenceEquals(view.PageContentHost.Content, page), "The account overlay did not reactivate the original instance page.");
        display.Pick("Ms");
        display.Confirm();
        Native.Check(InstanceLogin.Picking is { Method: Provider.Ms } && !page.IsEnabled, "Confirm did not start the requested selection.");
        view.SetAccountWorkspaceOpen(false, immediate: true);
        Native.Check(page.IsEnabled && display.Selected("Auth") && InstanceLogin.Active.Method == Provider.Auth,
            "Backing out kept the draft or left the page disabled.");
    }

    private static void CheckDraggedSite(Instance primary, Instance other) {
        using var view = new GlassLauncherView();
        using var accounts = new GlassAccountWorkspace(view);
        view.SetAccountWorkspace(accounts.Side, accounts.Scene);
        accounts.Open();
        Native.Check(!accounts.TryOpenDraggedSite(FirstSite) && accounts.TryOpenDraggedSite(SecondSite),
            "A fixed external instance must only accept drops for its own server.");
        view.SetAccountWorkspaceOpen(true, immediate: true);
        var site = GlassSkinSites.Load().Single(item => item.Server == SecondSite);
        Native.Call(typeof(GlassAccountWorkspace), "BeginChoosing", accounts, site, site.Accounts.Single());
        view.SetAccountWorkspaceOpen(false, immediate: true);
        Native.Check(LauncherApplicationServices.IsLaunchAccountPending && accounts.OpenFromLauncher() &&
            InstanceLogin.Picking == null && Native.Get(accounts, "_sideMode")!.ToString() == "Characters",
            "The rail could not resume the hidden role choice for a dropped, pinned server.");
        view.SetAccountWorkspaceOpen(true, immediate: true);
        var chooser = (Grid)Native.Get(accounts, "_stageCurrent")!;
        chooser.Children.OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Native.Check(!LauncherApplicationServices.IsLaunchAccountPending && GlassSkinSites.CurrentForLaunch()?.Profile.Name == "Alex",
            "Canceling the resumed choice did not restore the previous launch account.");
        view.SetAccountWorkspaceOpen(false, immediate: true);

        var reply = new DeferredLogin();
        using var client = new HttpClient(reply);
        accounts.Open();
        Native.Check(accounts.TryOpenDraggedSite(SecondSite, client), "Could not reopen the dropped server form.");
        view.SetAccountWorkspaceOpen(true, immediate: true);
        var form = (StackPanel)Native.Get(accounts, "_stageCurrent")!;
        var fields = form.Children.OfType<Grid>().SelectMany(row => row.Children.OfType<Control>()).ToList();
        fields.OfType<TextBox>().Last().Text = "synthetic-user";
        fields.OfType<PasswordBox>().Single().Password = "fixture";
        var submit = form.Children.OfType<Button>().Single();
        submit.Dispatcher.BeginInvoke(new Action(() => submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent))));
        VisualAssetChecks.Pump(() => reply.Started, "Wait for the dropped server sign-in request");
        view.SetAccountWorkspaceOpen(false, immediate: true);
        try {
            ModMinecraft.McInstanceSelected = other;
            reply.Finish();
            VisualAssetChecks.Pump(() => submit.IsEnabled, "Complete the previous instance's sign-in");
            Native.Check(!LauncherApplicationServices.IsLaunchAccountPending && Native.Get(accounts, "_choosing") == null &&
                Settings.Get<string>("LfSkinSites") == Sites && InstanceLogin.Active == InstanceLogin.Follow,
                "A late login from the previous instance saved an account or started a new role choice.");
        } finally { ModMinecraft.McInstanceSelected = primary; }
    }

    private sealed class DeferredLogin : HttpMessageHandler {
        private readonly TaskCompletionSource<HttpResponseMessage> response = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Started { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
            if (request.Method == HttpMethod.Get && request.RequestUri?.AbsoluteUri == SecondSite)
                return Task.FromResult(new HttpResponseMessage { Content = new StringContent("""{"meta":{}}""") });
            Native.Check(request.Method == HttpMethod.Post && request.RequestUri?.AbsoluteUri == SecondSite + "/authserver/authenticate",
                "Unexpected dropped server sign-in endpoint.");
            Started = true;
            return response.Task.WaitAsync(cancellationToken);
        }
        internal void Finish() => response.SetResult(new HttpResponseMessage { Content = new StringContent(
            """{"accessToken":"fixture","clientToken":"client","availableProfiles":[{"id":"id1","name":"Alex"}]}""") });
    }

    private static void CheckClassic(string path) {
        var resources = Application.Current.Resources;
        var host = Native.Get(Native.Field(typeof(Classic.Settings), "Backend").GetValue(null)!, "host")!;
        var store = new ClassicAccountStore();
        var original = new Dictionary<string, object?>();
        void Replace(string name, Delegate value) {
            original.Add(name, Native.Get(host, name));
            Native.Set(host, name, value);
        }
        var old = Classic.PageInstanceLeft.Instance;
        var selection = Native.State(typeof(Classic.ModMinecraft), "_McInstanceSelected");
        var oldSelection = selection.GetValue(null);
        try {
            Replace("Identify", new Func<string>(() => "classic-sign-in-fixture"));
            Replace("ReadRegistry", new Func<string, string, string?, string?>((_, key, fallback) => store.GetValue(key, fallback) as string));
            Replace("WriteRegistry", new Action<string, string, string?>((_, key, value) => store.SetValue(key, value ?? "", RegistryValueKind.String)));
            Replace("HasRegistry", new Func<string, string, bool>((_, key) => store.GetValue(key) != null));
            Replace("OpenRegistry", new Func<string, bool, bool, ILegacySettingsStore?>((_, _, _) => store));
            Replace("ReadIni", new Func<string, string, string?, string?>((_, _, fallback) => fallback));
            Replace("WriteIni", new Action<string, string, string?>((_, _, _) => { }));
            Classic.Settings.SaveAccountGroup(new Dictionary<string, object> {
                ["LoginMsJson"] = """{"SkyPlayer":"synthetic-session"}""", ["CacheMsV2OAuthRefresh"] = "synthetic-session",
                ["CacheMsV2Uuid"] = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", ["CacheMsV2Name"] = "SkyPlayer",
                ["LoginLegacyName"] = "Alex¨Steve", ["CacheMsV2Migrated"] = true
            });
            Application.Current.Resources = new Classic.ClassicApplicationResources();
            var owner = Classic.PageInstanceLeft.Instance = new Classic.ModMinecraft.McInstance(path);
            selection.SetValue(null, owner);
            var left = new Classic.PageInstanceLeft();
            const Classic.FormMain.PageSubType route = Classic.FormMain.PageSubType.InstanceLogin;
            Native.Check(left.NavigationItem(route).Title == "登录方式", "Classic instance navigation has no login page.");
            var page = (Classic.PageInstanceLogin)left.PageGet(route);
            var opened = new List<Classic.ModLaunch.McLoginType>();
            page.OpenAccounts = opened.Add;
            using var preview = new Display(page, true);
            Native.Check(preview.Selected("Legacy"), "Classic and modern did not share the instance preference.");
            preview.Pick("Ms");
            Native.Check(opened.Count == 0 && Classic.InstanceLogin.Active.Method == Classic.ModLaunch.McLoginType.Legacy,
                "A classic draft switched account providers.");
            preview.Confirm();
            Native.Check(Classic.Settings.Get<Classic.ModLaunch.McLoginType>("LoginType") == Classic.ModLaunch.McLoginType.Ms,
                "Classic launch provider did not follow its setting.");
            Native.Check(Classic.InstanceLogin.Read(owner).Method == Classic.ModLaunch.McLoginType.Legacy &&
                Classic.InstanceLogin.Picking?.Accept() == true, "Classic provider saved before an explicit account selection.");
            Native.Check(!Classic.InstanceLogin.AllowExternalServer(FirstSite), "Classic server drag could override the pinned provider.");
            page.Refresh();
            preview.Capture("classic");
            preview.ClickAccount();
            Native.Check(Classic.InstanceLogin.Picking is { Method: Classic.ModLaunch.McLoginType.Ms },
                "Classic instance account row did not open a provider-specific picker.");
            Classic.InstanceLogin.Picking!.Cancel();
            page.Refresh();
            preview.Pick("Auth");
            preview.Confirm();
            Native.Check(opened.SequenceEqual([Classic.ModLaunch.McLoginType.Ms, Classic.ModLaunch.McLoginType.Ms, Classic.ModLaunch.McLoginType.Auth]),
                "Classic confirmation did not open the requested account section.");
            Classic.InstanceLogin.Picking!.Cancel();
            page.Refresh();
            Native.Check(preview.Selected("Ms"), "Classic cancellation did not restore the previous sign-in method.");
            CheckClassicPicker();
            preview.Pick("Default");
            preview.Confirm();
            Native.Check(Classic.InstanceLogin.Read(owner) == Classic.InstanceLogin.Follow, "Classic default was not restored.");
        } finally {
            Classic.InstanceLogin.Picking?.Cancel();
            selection.SetValue(null, oldSelection);
            Classic.PageInstanceLeft.Instance = old;
            Application.Current.Resources = resources;
            foreach ((string key, var value) in original) Native.Set(host, key, value);
        }
    }

    private static void CheckDeleteConfirmation(GlassAccountWorkspace accounts) {
        int deletes = 0;
        var panel = (Grid)Native.Call(typeof(GlassAccountWorkspace), "DeleteButton", accounts, new Action(() => deletes++))!;
        using var display = new Display(panel, false);
        var confirm = (Button)panel.Children[0];
        var trash = (Button)panel.Children[1];
        void Enter(Button button) => button.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(button)!, Environment.TickCount, Key.Return) { RoutedEvent = Keyboard.KeyDownEvent });
        void CheckCollapsed() {
            Native.Check(!confirm.IsTabStop && !confirm.IsEnabled && !confirm.Focus() && trash.IsEnabled && trash.IsTabStop,
                "Hidden delete confirmation was available to the keyboard.");
            confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Native.Check(deletes == 0, "A hidden confirmation deleted an account.");
        }
        CheckCollapsed();
        Enter(trash);
        Native.Check(confirm.IsEnabled && confirm.IsTabStop && !trash.IsEnabled && !trash.IsTabStop,
            "Keyboard activation did not expose the confirmation button.");
        VisualAssetChecks.Pump(() => !confirm.IsEnabled, "Expire account delete confirmation");
        CheckCollapsed();
        Enter(trash);
        Enter(confirm);
        Enter(confirm);
        Native.Check(deletes == 1 && !confirm.IsEnabled && trash.IsEnabled,
            "An explicit keyboard confirmation must delete exactly once.");
    }

    private sealed class ClassicAccountStore : ILegacySettingsStore {
        private readonly Dictionary<string, object> entries = new();
        public object? GetValue(string name, object? defaultValue = null, bool doNotExpandEnvironmentNames = false) =>
            entries.GetValueOrDefault(name, defaultValue!);
        public void SetValue(string name, object value, RegistryValueKind kind) => entries[name] = value;
        public RegistryValueKind GetValueKind(string name) => RegistryValueKind.String;
        public void DeleteValue(string name, bool throwOnMissingValue) => entries.Remove(name);
        public void Dispose() { }
    }

    private static void CheckClassicRoleLifetime(Classic.ClassicAccountsPage page) {
        var type = typeof(Classic.ClassicAccountsPage).GetNestedType("ExternalView", Native.Flags)!;
        var view = (Classic.ClassicAccountsPage.ISectionView)Activator.CreateInstance(type, Native.Flags, null, [page, SecondSite], null)!;
        var token = ((CancellationTokenSource)Native.Get(view, "_roleLifetime")!).Token;
        var pending = new Classic.SkinSiteCharacter(new() { Server = SecondSite }, new() { Username = "fixture" },
            new() { Id = "id1", Name = "Alex" }) { SelectionLifetime = token };
        Native.Check(!token.IsCancellationRequested, "The classic external login view started canceled.");
        view.Leave();
        string before = Classic.Settings.Get<string>("LfSkinSites");
        try {
            Native.Call(typeof(Classic.GlassSkinSites), "CommitCharacter", null, pending, "old-access", "client", true, null, false);
            throw new InvalidOperationException("A late role response committed after leaving the classic login page.");
        } catch (OperationCanceledException canceled) when (canceled.CancellationToken == token) { }
        Native.Check(token.IsCancellationRequested && Classic.Settings.Get<string>("LfSkinSites") == before,
            "Leaving the classic login page did not invalidate the pending role switch.");
    }

    private static void CheckClassicPicker() {
        var main = Classic.ModMain.FrmMain;
        var left = Classic.ModMain.FrmLaunchLeft;
        var right = Classic.ModMain.FrmLaunchRight;
        var settings = Classic.ModMain.FrmInstanceLeft;
        var signedIn = Classic.ModMain.FrmLoginMsSkin;
        var selector = Classic.ModMain.FrmLoginMs;
        Classic.FormMain? window = null;
        try {
            window = new Classic.FormMain(host => {
                host.ReadInteger = key => key == "SystemLastVersionReg" ? host.VersionCode : Classic.Settings.Get<int>(key);
                host.HasSaved = _ => true;
                host.ThemeRefresh = _ => { };
                host.IsAdmin = () => false;
                host.IsDebug = () => false;
                host.ApplyPackVisibility = _ => { };
                host.StartFolderLoader = () => { };
                host.Hint = (_, _) => { };
                host.Animations.Code = (work, _, _) => { work(); return default; };
                host.Animations.Start = (_, _, _) => { };
                host.Animations.Stop = _ => { };
                host.Animations.Opacity = (_, _, _, _, _, _) => default;
                host.Animations.X = (_, _, _, _, _, _) => default;
                host.Animations.Width = (_, _, _, _, _, _) => default;
                host.Animations.Double = (_, _, _, _, _, _) => default;
            });
            var source = Classic.ModMain.FrmLaunchLeft;
            source.PanLogin.Children.Clear();
            source.PanLogin.Children.Add(Classic.ModMain.FrmLoginMsSkin = new Classic.PageLoginMsSkin());
            var panel = source.PanInput.Children.OfType<Classic.ClassicAccountPanel>().Single();
            panel.Refresh();
            Native.Check(((FrameworkElement)Native.Get(panel, "_methodLock")!).Visibility == Visibility.Visible,
                "The classic account title did not show a lock.");
            window.PageChange(Classic.FormMain.PageType.InstanceSetup, Classic.FormMain.PageSubType.InstanceLogin);
            Native.Check(window.PageRight is Classic.PageInstanceLogin, "Classic sign-in navigation did not reach instance settings.");
            var request = Classic.InstanceLogin.AccountChoice.Begin(Classic.InstanceLogin.Active)!;
            Classic.ClassicAccountsPage.OpenForInstance(window, request.Method);
            Native.Check(window.PageRight is Classic.ClassicAccountsPage && request.Current, "Classic picker did not open.");
            var picker = (Classic.ClassicAccountsPage)window.PageRight;
            CheckClassicRoleLifetime(picker);
            var items = (Dictionary<Classic.ClassicAccountsPage.Section, Classic.MyListItem>)Native.Get(picker, "_items")!;
            Native.Check(items.Values.Count(item => item.Visibility == Visibility.Visible) == 1, "Another login method remained accessible.");
            bool prepared = false;
            Native.Call(typeof(Classic.ClassicAccountOps), "ViaLoginPage", null, source,
                new Action<Classic.PageLoginMs>(form => prepared = form.ComboAccounts.Items.OfType<Classic.MyListItem>().Any(row => row.Title == "SkyPlayer")), null);
            Native.Check(prepared && Classic.ClassicAccountOps.MicrosoftSignedIn(source),
                "Preparing another classic account discarded the active Microsoft session.");
            var use = (Classic.MyButton)Native.Get(Native.Get(picker, "_view")!, "_login")!;
            Native.Check(use.Text == "使用此账号" && use.Visibility == Visibility.Visible, "Classic signed-in account lacks an explicit confirmation.");
            use.PerformClick();
            Native.Check(Classic.InstanceLogin.Picking == null && window.PageRight is Classic.PageInstanceLogin &&
                Classic.ClassicAccountOps.MicrosoftSignedIn(source), "Classic account confirmation did not return to instance settings.");
            CheckClassicReauthentication(picker);
        } finally {
            if (window != null) {
                window.Closing -= (System.ComponentModel.CancelEventHandler)Delegate.CreateDelegate(
                    typeof(System.ComponentModel.CancelEventHandler), window, Native.Method(typeof(Classic.FormMain), "FormMain_Closing"));
                window.Close();
            }
            Classic.ModMain.FrmMain = main;
            Classic.ModMain.FrmLaunchLeft = left;
            Classic.ModMain.FrmLaunchRight = right;
            Classic.ModMain.FrmInstanceLeft = settings;
            Classic.ModMain.FrmLoginMsSkin = signedIn;
            Classic.ModMain.FrmLoginMs = selector;
        }
    }

    private static void CheckClassicReauthentication(Classic.ClassicAccountsPage page) {
        Native.Call(page.GetType(), "Show", page, Classic.ClassicAccountsPage.Section.External, false);
        var view = (Classic.ClassicAccountsPage.ISectionView)Native.Get(page, "_view")!;
        var site = new Classic.SkinSite { Server = SecondSite, Accounts = [new Classic.SkinSiteAccount {
            Username = "fixture", Profiles = [new Classic.SkinSiteProfile { Id = "id1", Name = "Alex" }] }] };
        var current = Classic.GlassSkinSites.Characters(site).Single();
        Classic.MyListItem Row() => (Classic.MyListItem)Native.Call(view.GetType(), "CharacterRow", view, current, true, false)!;
        Native.Check(!Row().HasClickAction, "An active role offered a redundant switch outside a chooser.");
        try {
            Classic.GlassSkinSites.BeginRoleSelection(view);
            Native.Set(view, "_choosing", true);
            Native.Set(view, "_choosingAccount", current.Account);
            var row = Row();
            Native.Check(row.HasClickAction && row.Type == Classic.MyListItem.CheckType.Clickable && row.Info.Contains("使用此角色"),
                "Signing in again left the only active character unavailable for confirmation.");
        } finally { view.Leave(); }
        Native.Check(!Classic.GlassSkinSites.RoleSelectionPending, "Leaving the reauthentication chooser kept launch blocked.");
    }

    private sealed class Display : IDisposable {
        private readonly FrameworkElement page;
        private readonly Window window;
        internal Display(FrameworkElement content, bool classicShell, bool shell = false) {
            page = content;
            window = new Window { Content = page, Width = shell ? 1140 : 730, Height = shell ? 700 : 510,
                Left = -26000, Top = -26000, WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false,
                Background = classicShell ? Brushes.WhiteSmoke : new SolidColorBrush(Color.FromRgb(29, 30, 34)) };
            if (!classicShell) {
                page.Resources[GlassTheme.ResourceKey] = GlassTheme.For(true);
                PCLLF.Wpf.Glass.GlassMaterial.SetFallbackColor(window, Color.FromRgb(42, 45, 52));
            }
            window.Show();
            window.UpdateLayout();
        }
        internal void Confirm() {
            var action = Children(page).Single(c => AutomationProperties.GetAutomationId(c) == "Instance.Login.Confirm");
            if (action is Classic.MyButton classic) classic.PerformClick();
            else ((Button)action).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
        }
        private static IEnumerable<DependencyObject> Children(DependencyObject root) {
            yield return root;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                foreach (var item in Children(VisualTreeHelper.GetChild(root, i))) yield return item;
        }
        private DependencyObject Row(string key) => Children(page).Single(c => AutomationProperties.GetAutomationId(c) == "Instance.Login." + key);
        internal void ClickAccount() {
            if (Row("Account") is Classic.MyListItem classic) classic.PerformClick();
            else ((Button)Row("Account")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
        }
        internal void UseCurrent() {
            Children(page).OfType<Button>().Single(c => AutomationProperties.GetAutomationId(c) == "Account.Use" && c.IsEnabled)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
        }
        internal bool Selected(string key) => Row(key) is Classic.MyListItem item ? item.Checked : ((RadioButton)Row(key)).IsChecked == true;
        internal void Pick(string key) {
            if (Row(key) is Classic.MyListItem classicRow) classicRow.SetChecked(true, true, false);
            else ((RadioButton)Row(key)).IsChecked = true;
            window.UpdateLayout();
            Native.Check(Selected(key), "Did not select " + key);
        }
        internal void CheckLayout(ImageSource avatar) {
            VisualAssetChecks.Observe(550);
            Point At(string name) => ((FrameworkElement)Row(name)).TranslatePoint(new Point(), page);
            Native.Check(Children(Row("Account")).OfType<Image>().Any(item => ReferenceEquals(item.Source, avatar)),
                "A late avatar either did not refresh the account or leaked across servers.");
            Native.Check(At("Ms").X > At("Default").X && Math.Abs(At("Ms").Y - At("Default").Y) < 2 &&
                AutomationProperties.GetName(Row("Account")).Contains("Alex") && At("Account").X > 200,
                "The wide view lost its second column or showed the wrong player.");
            Capture("modern");
            window.Width = 432;
            window.Height = 770;
            window.UpdateLayout();
            VisualAssetChecks.Observe(120);
            Native.Check(At("Ms").Y > At("Default").Y && Math.Abs(At("Ms").X - At("Default").X) < 2 &&
                Selected("Auth") && At("Account").X < 120 && ((Button)Row("Account")).IsVisible &&
                Children(page).OfType<Button>().Any(b => AutomationProperties.GetAutomationId(b) == "Instance.Login.Confirm" && b.IsVisible),
                "Narrow view did not reflow the four sign-in choices.");
            Capture("modern-narrow");
            window.Width = 730;
            window.Height = 510;
            page.Resources[GlassTheme.ResourceKey] = GlassTheme.For(false);
            PCLLF.Wpf.Glass.GlassMaterial.SetFallbackColor(window, Color.FromRgb(243, 246, 250));
            window.Background = Brushes.WhiteSmoke;
            ((PageInstanceLogin)page).RefreshPalette();
            window.UpdateLayout();
            VisualAssetChecks.Observe(380);
            Capture("modern-light");
        }
        internal void CaptureIdentity(FrameworkElement control, string name) {
            if (Environment.GetEnvironmentVariable("PCLLF_LOGIN_PREVIEW") is not { Length: > 0 } dir) return;
            window.UpdateLayout();
            var origin = control.TranslatePoint(new Point(), window);
            var full = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            full.Render(window);
            var crop = new CroppedBitmap(full, new Int32Rect((int)origin.X - 4, (int)origin.Y - 4,
                (int)control.ActualWidth + 8, (int)control.ActualHeight + 8));
            VisualAssetChecks.Save(crop, Path.Combine(dir, name + ".png"));
        }
        internal void Capture(string tag) {
            if (Environment.GetEnvironmentVariable("PCLLF_LOGIN_PREVIEW") is not { Length: > 0 } dir) return;
            window.UpdateLayout();
            var result = new System.Windows.Media.Imaging.RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            result.Render(window);
            VisualAssetChecks.Save(result, Path.Combine(dir, tag + ".png"));
        }
        public void Dispose() { window.Close(); VisualAssetChecks.Drain(); }
    }
}

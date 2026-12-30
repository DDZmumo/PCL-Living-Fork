extern alias classic;
using Classic = classic::PCL;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Newtonsoft.Json.Linq;
using PCL;
using PCLLF.Presentation.Launch;
using PCLLF.Wpf.Glass;

namespace PCLLF.Native.Facade.Tests;

// LF f4aa0fae62c3ee8af24c81e61844c8fdd13c8983 and LF main50
// 50b028da5fcad2226d74d901a41d8c43a249bfb2 Pages/PageLaunch/PageLoginMs*,
// PageLaunchLeft and Modules/Minecraft/ModLaunch are the behavior sources.
// LF LICENCE. Synthetic transport/store are existing platform seams, never a
// second account/login implementation. No CE policy or real authorization.
internal static class AccountUiChecks
{
    internal static T Part<T>(FrameworkElement owner, string name) where T : class =>
        owner.FindName(name) as T ?? throw new MissingMemberException(owner.GetType().FullName, name);

    internal static void Run(FixtureEnvironment environment, bool pinned = false) => RunGlass(environment, pinned);

    private static void RunGlass(FixtureEnvironment environment, bool pinned) {
        Native.Cache("UiShellStyle", 1);
        CheckUuidActions();
        if (Environment.GetEnvironmentVariable("PCLLF_UUID_PREVIEW") is { Length: > 0 } folder) {
            CheckUuidEditor(environment, folder);
            environment.AssertNoForbiddenIo();
            return;
        }
        using var scope = new AccountUiChecksScope(environment, createLegacyPage: false);
        using var view = new GlassLauncherView();
        LoginNetworkViewChecks.Run(view);
        Type type = Native.Type("PCL.GlassAccountWorkspace");
        using var workspace = (IDisposable)Activator.CreateInstance(type, Native.Flags, null, [view], null)!;
        var accountPage = (GlassAccountWorkspace)workspace;
        ModMinecraft.McInstance? owner = null;
        try {
            if (pinned) {
                string path = Path.Combine(environment.Data, "login-choice", "versions", "fixed-ms");
                Directory.CreateDirectory(path);
                owner = new ModMinecraft.McInstance(path);
                Settings.Set(InstanceLogin.Setting, "microsoft", owner);
                Native.State(typeof(ModMinecraft), "_McInstanceSelected").SetValue(null, owner);
                Native.Check(InstanceLogin.Active.Method == ModLaunch.McLoginType.Ms, "The sample instance did not force Microsoft login.");
            }
            Native.Call(type, "UseMethod", workspace, ModLaunch.McLoginType.Ms);
            Native.Call(type, "Open", workspace);
            var methods = (Panel)Native.Get(workspace, "_types")!;
            Native.Check(methods.Children.Count == (pinned ? 1 : 3), "The account page offered a disallowed method.");
            CheckIdleWorkspace(accountPage);
            CheckNoLegacyLoginControls();

            if (pinned) {
                view.SetAccountWorkspace(accountPage.Side, accountPage.Scene);
                view.AccountRequested += (_, _) => {
                    if (!view.IsAccountWorkspaceOpen) Native.Check(accountPage.OpenFromLauncher(), "Could not show the account picker.");
                };
                BeginPicker();
            }
            scope.BeginScenario(AccountUiChecksScope.Scenario.Success);
            Task login = SignIn("FixtureB");
            scope.AwaitRequest();
            if (!pinned) {
                var source = LauncherApplicationServices.Accounts.ReadSnapshot();
                var target = Classic.LauncherApplicationServices.Accounts.ReadSnapshot();
                Native.Check(ReferenceEquals(source.Task, target.Task) && source.Task.CanCancel &&
                    Classic.ClassicAccountOps.MicrosoftLoginProgress() == source.Task.Progress &&
                    !Classic.LauncherApplicationServices.HasPendingAccountDecision &&
                    !Classic.LauncherApplicationServices.Accounts.SignIn(new Classic.ModLaunch.McLoginMs()) &&
                    Classic.ModLaunch.McLoginMsLoader.State == Classic.ModBase.LoadState.Waiting,
                    "A second frontend missed the running provider or started a second authorization.");
            }
            Native.Check(scope.Loader.Input.UserName == "FixtureB" && scope.Loader.Input.OAuthRefreshToken == "fixture-refresh-b",
                "The native workspace did not send the saved account to the real provider loader.");
            scope.ReleaseRequest();
            scope.AwaitCompletion(ModBase.LoadState.Finished, () => login.IsCompleted);
            login.GetAwaiter().GetResult();
            var saved = (ModLaunch.McLoginMs)Native.Static("PCL.LauncherAccountSession", "MicrosoftLaunchInput")!;
            Native.Check(scope.RequestCount == 6 && saved.UserName == "FixtureBUpdated" && saved.OAuthRefreshToken == "fixture-refresh-new" &&
                saved.AccessToken == "fixture-minecraft-access" && saved.Uuid == AccountUiChecksScope.ProfileId &&
                JToken.DeepEquals(JObject.Parse(saved.ProfileJson), JObject.Parse(AccountUiChecksScope.Profile)),
                "The native launch input did not read the completed provider session.");
            CheckNoLegacyLoginControls();
            var namedSites = Newtonsoft.Json.JsonConvert.DeserializeObject<List<SkinSite>>("""
                [{"Name":"Library","Server":"https://library.invalid/api","Accounts":[{"Profiles":[{"Id":"1","Name":"Alice"}]}]},
                 {"Name":"Other","Server":"https://other.invalid/api","Accounts":[{"Profiles":[{"Id":"2","Name":"Library"}]}]}]
                """)!;
            SkinSiteCharacter? Choose(string name, string? address = null) =>
                LauncherAgentAccountBridge.ResolveSiteSelection(namedSites, name, address);
            Native.Check(Choose("Library")?.Profile.Id == "1" && Choose("Alice")?.Profile.Id == "1" &&
                Choose("Library", namedSites[1].Server) == null, "Site selection matched a role on another server.");
            namedSites[1].Name = "Library";
            Native.Check(Choose("Library") == null && Choose("Library", namedSites[1].Server)?.Profile.Id == "2",
                "An ambiguous site was selected without an address.");
            namedSites[1].Accounts[0].Profiles.Add(new SkinSiteProfile { Id = "3", Name = "Charlie" });
            Native.Check(Choose("Library", namedSites[1].Server) == null, "Multiple roles were silently resolved by order.");
            namedSites[1].Accounts[0].PreferredProfileId = "3";
            Native.Check(Choose("Library", namedSites[1].Server)?.Profile.Id == "3", "The preferred role was ignored.");
            scope.AssertPurchaseHintSaved();
            if (!pinned) {
                var target = Classic.LauncherApplicationServices.Accounts.ReadSnapshot();
                Native.Check(target.Task.IsSettled && target.Authenticated && target.DisplayName == saved.UserName &&
                    Classic.ModLaunch.StoredMicrosoftInput().Uuid == saved.Uuid &&
                    Classic.ClassicAccountOps.MicrosoftLoginProgress() == null,
                    "The receiving frontend used stale credentials or required another login.");
                // Hold the final real provider response. Cancellation must keep the
                // old session and cannot release the request ahead of its worker.
                foreach (bool cancel in new[] { false, true }) {
                    var original = scope.Store.Snapshot();
                    scope.BeginScenario(cancel ? AccountUiChecksScope.Scenario.LateProfile : AccountUiChecksScope.Scenario.Failure);
                    var attempted = SignIn("FixtureA");
                    scope.AwaitRequest();
                    Native.Check(LauncherAccountSession.MicrosoftSignedIn && scope.Store.EqualsSnapshot(original),
                        "An ordinary account switch cleared the existing session before authentication.");
                    if (cancel) {
                        Classic.LauncherApplicationServices.Accounts.RequestCancellation();
                        Classic.LauncherApplicationServices.Accounts.RequestCancellation();
                        Native.Check(LauncherApplicationServices.Accounts.ReadSnapshot().Task is {
                            IsSettled: false, CanCancel: false, WorkloadActive: true
                        }, "Cancellation from a replacement frontend prematurely settled the provider.");
                    }
                    scope.ReleaseRequest();
                    scope.AwaitCompletion(cancel ? ModBase.LoadState.Canceled : ModBase.LoadState.Failed, () => attempted.IsCompleted);
                    attempted.GetAwaiter().GetResult();
                    Native.Check(scope.Store.EqualsSnapshot(original) &&
                        Classic.LauncherApplicationServices.Accounts.ReadSnapshot() is { Authenticated: true, Task.IsSettled: true } snapshot &&
                        snapshot.DisplayName == saved.UserName, "A failed switch displaced the current Microsoft session.");
                }
            }
            if (pinned) {
                Native.Check(!view.IsAccountWorkspaceOpen && InstanceLogin.Picking == null,
                    $"The Microsoft login completed without returning to the page that requested it. Open={view.IsAccountWorkspaceOpen}, request={InstanceLogin.Picking?.Current}, active={InstanceLogin.Active.Method}, signedIn={LauncherAccountSession.MicrosoftSignedIn}.");
                CheckCardEntrances(saved.UserName);
                BeginPicker();
                var priorSession = scope.Store.Snapshot();
                scope.BeginScenario(AccountUiChecksScope.Scenario.Failure);
                var failedSwitch = SignIn("FixtureA");
                scope.AwaitRequest();
                scope.ReleaseRequest();
                scope.AwaitCompletion(ModBase.LoadState.Failed, () => failedSwitch.IsCompleted);
                failedSwitch.GetAwaiter().GetResult();
                Native.Check(view.IsAccountWorkspaceOpen && scope.Store.EqualsSnapshot(priorSession) &&
                    LauncherAccountSession.MicrosoftSignedIn && Settings.Get<string>("CacheMsV2Name") == saved.UserName,
                    "Trying a different account signed the player out before the replacement session was ready.");
                view.SetAccountWorkspaceOpen(false, immediate: true);
                foreach (bool changeInstance in new[] { false, true }) {
                    BeginPicker();
                    scope.BeginScenario(AccountUiChecksScope.Scenario.LateProfile);
                    var lateSwitch = SignIn("FixtureA");
                    scope.AwaitRequest();
                    Native.Check(scope.RequestCount == 6, "Did not hold the final Microsoft profile response.");
                    var selected = Native.State(typeof(ModMinecraft), "_McInstanceSelected");
                    if (changeInstance) {
                        string path = Path.Combine(environment.Data, "login-choice", "versions", "other-ms");
                        Directory.CreateDirectory(path);
                        var other = new ModMinecraft.McInstance(path);
                        Settings.Set(InstanceLogin.Setting, "microsoft", other);
                        selected.SetValue(null, other);
                        accountPage.Refresh();
                    } else view.SetAccountWorkspaceOpen(false, immediate: true);
                    Native.Check(InstanceLogin.Picking == null && !view.IsAccountWorkspaceOpen,
                        "The abandoned picker still owns the login request.");
                    scope.ReleaseRequest();
                    scope.AwaitCompletion(ModBase.LoadState.Canceled, () => lateSwitch.IsCompleted);
                    lateSwitch.GetAwaiter().GetResult();
                    Native.Check(scope.Store.EqualsSnapshot(priorSession) && LauncherAccountSession.MicrosoftSignedIn &&
                        Settings.Get<string>("CacheMsV2Name") == saved.UserName,
                        "A late Microsoft profile displaced the current player after dismissing the picker or changing instances.");
                    if (changeInstance) selected.SetValue(null, owner);
                }
                Native.Check(LauncherAccountSession.Current == ModLaunch.McLoginType.Ms &&
                    !scope.Store.Writes.Contains(PCLCS.LfRegistryStorage.LoginTypeName), "The pinned login changed the global sign-in method.");
                Native.State(typeof(ModMinecraft), "_McInstanceSelected").SetValue(null, null);
                // The original avatar / role tests deliberately switch freely between providers.
                Native.Call(type, "UseMethod", workspace, ModLaunch.McLoginType.Ms);
            }
            CheckAvatars(environment, saved.UserName, saved.Uuid);

            if (!pinned) {
                var agent = new LauncherAgentAccountBridge();
                var accounts = JObject.Parse(Settings.Get<string>("LoginMsJson"));
                var beforeSignOut = scope.Store.Snapshot();
                Native.Check(!agent.SignOutMicrosoftAsync("Unknown").GetAwaiter().GetResult().Success &&
                    scope.Store.EqualsSnapshot(beforeSignOut), "An unknown account cleared the active Microsoft session.");
                Native.Check(agent.SignOutMicrosoftAsync("fixturea").GetAwaiter().GetResult().Success &&
                    !LauncherAccountSession.SavedMicrosoftNames().Contains("FixtureA") &&
                    LauncherAccountSession.MicrosoftSignedIn && Settings.Get<string>("CacheMsV2Name") == saved.UserName,
                    "Removing an inactive Microsoft account also signed out the active one.");
                Settings.UpdateMicrosoftAccounts(items => items["FixtureA"] = accounts["FixtureA"]);
            }
            JObject history = JObject.Parse(Settings.Get<string>("LoginMsJson"));
            Native.Call(type, "SignOut", workspace);
            Native.Check(!LauncherApplicationServices.Accounts.ReadSnapshot().Authenticated &&
                JToken.DeepEquals(history, JObject.Parse(Settings.Get<string>("LoginMsJson"))),
                "Native sign-out retained the active session or removed saved accounts.");

            foreach (var scenario in new[] { AccountUiChecksScope.Scenario.Failure, AccountUiChecksScope.Scenario.Cancel, AccountUiChecksScope.Scenario.XstsRefusal }) {
                if (pinned) {
                    Native.State(typeof(ModMinecraft), "_McInstanceSelected").SetValue(null, owner);
                    BeginPicker();
                }
                var before = scope.Store.Snapshot();
                scope.BeginScenario(scenario);
                login = SignIn("FixtureA");
                scope.AwaitRequest();
                if (scenario == AccountUiChecksScope.Scenario.Cancel) scope.Loader.Cancel();
                else scope.ReleaseRequest();
                var terminal = scenario == AccountUiChecksScope.Scenario.Cancel ? ModBase.LoadState.Canceled : ModBase.LoadState.Failed;
                scope.AwaitCompletion(terminal, () => login.IsCompleted);
                login.GetAwaiter().GetResult();
                Native.Check(scope.RequestCount == (scenario == AccountUiChecksScope.Scenario.XstsRefusal ? 5 : 1) &&
                    scope.Store.EqualsSnapshot(before),
                    "A failed or canceled native sign-in changed saved sessions.");
                if (scenario == AccountUiChecksScope.Scenario.XstsRefusal) {
                    Native.Check(ModMain.WaitingMyMsgBox.TryDequeue(out var dialog) &&
                        dialog.ContentFactory?.Invoke() is MicrosoftLoginDialog failure &&
                        failure.ReportText().Contains("xsts.auth.xboxlive.com:443") && failure.ReportText().Contains("拒绝") &&
                        !failure.ReportText().Contains("fixture-") && !failure.ReportText().Contains("WaitForExit") &&
                        ModMain.WaitingMyMsgBox.IsEmpty, "A real failed login must show just one redacted, stage-specific dialog.");
                }
                if (pinned) {
                    Native.Check(view.IsAccountWorkspaceOpen && InstanceLogin.Picking is { Current: true },
                        "Failed or canceled authentication falsely accepted the account.");
                    view.SetAccountWorkspaceOpen(false, immediate: true);
                    Native.Check(InstanceLogin.Picking == null, "Dismissed picker prevented a later selection.");
                    Native.State(typeof(ModMinecraft), "_McInstanceSelected").SetValue(null, null);
                }
                CheckNoLegacyLoginControls();
            }
            if (!pinned) {
                var agent = new LauncherAgentAccountBridge();
                var original = scope.Store.Snapshot();
                Native.Check(!agent.SwitchAccountAsync("microsoft", "Missing").GetAwaiter().GetResult().Success &&
                    scope.Store.EqualsSnapshot(original), "Unknown Microsoft account reported success or changed the active provider.");
                scope.BeginScenario(AccountUiChecksScope.Scenario.LateProfile);
                var switching = agent.SwitchAccountAsync("microsoft", "fixturea");
                scope.AwaitRequest();
                Native.Check(scope.Loader.Input.UserName == "FixtureA" && scope.Loader.Input.OAuthRefreshToken == "fixture-refresh-a" &&
                    !switching.IsCompleted, "Agent did not wait for the specified Microsoft account.");
                scope.ReleaseRequest();
                scope.AwaitCompletion(ModBase.LoadState.Finished, () => switching.IsCompleted);
                Native.Check(switching.Result is { Success: true, ActiveDisplayName: "FixtureA" } &&
                    Settings.Get<string>("CacheMsV2Name") == "FixtureA" &&
                    agent.SwitchAccountAsync("microsoft", AccountUiChecksScope.ProfileId).GetAwaiter().GetResult().Success,
                    "Agent reported a different Microsoft account from the published session.");
                var keepSession = scope.Store.Snapshot();
                scope.BeginScenario(AccountUiChecksScope.Scenario.Failure);
                var rejected = agent.SwitchAccountAsync("microsoft", saved.UserName);
                scope.AwaitRequest();
                scope.ReleaseRequest();
                scope.AwaitCompletion(ModBase.LoadState.Failed, () => rejected.IsCompleted);
                Native.Check(!rejected.Result.Success && scope.Store.EqualsSnapshot(keepSession),
                    "A rejected agent switch cleared the previous session.");
                foreach (bool shown in new[] { false, true }) {
                    using var cancel = new CancellationTokenSource();
                    scope.BeginScenario(AccountUiChecksScope.Scenario.DeviceCancel);
                    var pending = agent.SwitchAccountAsync("microsoft", saved.UserName, cancel.Token);
                    scope.AwaitRequest();
                    var queue = ModMain.WaitingMyMsgBox;
                    Native.Check(queue.TryPeek(out var prompt) && prompt.Type == ModMain.MyMsgBoxType.Login,
                        "Agent fallback did not queue the expected device prompt.");
                    int closed = 0;
                    if (shown) {
                        queue.TryDequeue(out _);
                        prompt!.Button3Action = () => { ++closed; prompt.Dismiss(new OperationCanceledException()); };
                    }
                    var other = new ModMain.MyMsgBoxConverter { Type = ModMain.MyMsgBoxType.Login };
                    queue.Enqueue(other);
                    cancel.Cancel();
                    scope.AwaitCompletion(ModBase.LoadState.Canceled, () => pending.IsCompleted && prompt!.IsExited);
                    Native.Check(pending.IsCanceled && prompt!.Result is OperationCanceledException && !other.IsExited &&
                        closed == (shown ? 1 : 0) && scope.Store.EqualsSnapshot(keepSession),
                        "Canceling device authorization left a pending request, closed another prompt or changed the active account.");
                    queue.Clear();
                }
                scope.BeginScenario(AccountUiChecksScope.Scenario.DeviceMismatch);
                var wrong = agent.SwitchAccountAsync("microsoft", saved.UserName);
                scope.AwaitCompletion(ModBase.LoadState.Canceled, () => wrong.IsCompleted);
                Native.Check(scope.RequestCount == 8 && !wrong.Result.Success && scope.Store.EqualsSnapshot(keepSession),
                    "Reauthorizing a different profile replaced the requested Microsoft account.");
                scope.BeginScenario(AccountUiChecksScope.Scenario.LateProfile);
                var late = agent.SwitchAccountAsync("microsoft", saved.UserName);
                scope.AwaitRequest();
                string path = Path.Combine(environment.Data, "login-choice", "versions", "agent-offline");
                Directory.CreateDirectory(path);
                var offline = new ModMinecraft.McInstance(path);
                Settings.Set(InstanceLogin.Setting, "offline", offline);
                var selection = Native.State(typeof(ModMinecraft), "_McInstanceSelected");
                selection.SetValue(null, offline);
                try {
                    // Force the delayed refresh to run while the picker is closed and
                    // the unconfirmed login still belongs to a previous instance.
                    Native.Check(!view.IsAccountWorkspaceOpen, "The background login unexpectedly opened the picker.");
                    Native.Call(type, "ScheduleSettle", workspace);
                    VisualAssetChecks.Observe(250);
                    scope.ReleaseRequest();
                    scope.AwaitCompletion(ModBase.LoadState.Canceled, () => late.IsCompleted);
                    Native.Check(!late.Result.Success && scope.Store.EqualsSnapshot(keepSession),
                        "The old instance's agent request published a session after the active instance changed.");
                } finally { selection.SetValue(null, null); }
                Native.Call(type, "SignOut", workspace);
            }
            AccountRoleSwitchChecks.Run(scope, owner);
            if (!pinned) {
                var bridge = new LauncherAgentAccountBridge();
                Native.Cache("LfSkinSites", """
                    [{"Name":"Shared","Server":"https://one.invalid/api","Accounts":[{"Username":"one"}]},
                     {"Name":"Shared","Server":"https://two.invalid/api","Accounts":[{"Username":"two","Profiles":[{"Name":"Two","Id":"b"}]}]},
                     {"Name":"Other","Server":"https://other.invalid/api","Accounts":[{"Username":"other"}]}]
                    """);
                Native.Cache("LfSkinSiteActive", 1);
                Native.Cache("LfSkinSiteSelection", """{"Server":"https://two.invalid/api","Username":"two","ProfileId":"b"}""");
                var beforeRemoval = scope.Store.Snapshot();
                bool Remove(string name, string? url) =>
                    bridge.ManageSkinSiteAsync("remove", name, url).GetAwaiter().GetResult().Success;
                Native.Check(!Remove("Shared", null) && !Remove("Other", "https://one.invalid/api") &&
                    scope.Store.EqualsSnapshot(beforeRemoval), "An ambiguous or mismatched site removal changed the store.");
                Native.Check(Remove("Shared", "https://one.invalid/api") &&
                    GlassSkinSites.CurrentForLaunch()?.Profile.Id == "b" &&
                    GlassSkinSites.Load().Select(site => site.Server).SequenceEqual(["https://two.invalid/api", "https://other.invalid/api"]),
                    "Removing a named site also deleted a different server.");
                string globalSites = Settings.Get<string>("LfSkinSites");
                string globalRole = Settings.Get<string>("LfSkinSiteSelection");
                var selection = Native.State(typeof(ModMinecraft), "_McInstanceSelected");
                foreach (string pin in new[] { "microsoft", "offline" }) {
                    Settings.WriteSkinSiteAccounts(globalSites);
                    Settings.Set("LfSkinSiteActive", 1);
                    Settings.Set("LfSkinSiteSelection", globalRole);
                    Settings.Set("LoginType", ModLaunch.McLoginType.Auth);
                    string path = Path.Combine(environment.Data, "site-removal", "versions", pin);
                    Directory.CreateDirectory(path);
                    var instance = new ModMinecraft.McInstance(path);
                    Settings.Set(InstanceLogin.Setting, pin, instance);
                    selection.SetValue(null, instance);
                    try {
                        Native.Check(!GlassSkinSites.IsActive && Settings.GlobalSiteActive, "The pin did not mask the global site.");
                        Native.Check(Remove("Other", "https://other.invalid/api") && Settings.GlobalSiteActive &&
                            Settings.Get<string>("LfSkinSiteSelection") == globalRole && Settings.StoredLoginType == ModLaunch.McLoginType.Auth,
                            "An unrelated site removal discarded the hidden global selection.");
                        Native.Check(Remove("Shared", "https://two.invalid/api") && InstanceLogin.Active.Value == pin &&
                            !Settings.GlobalSiteActive && Settings.Get<string>("LfSkinSiteSelection") == "" &&
                            Settings.StoredLoginType == LauncherAccountSession.Primary, "Deleting the hidden global site left a stale login.");
                    } finally { selection.SetValue(null, null); }
                    Native.Check(LauncherAccountSession.Current != ModLaunch.McLoginType.Auth && GlassSkinSites.CurrentForLaunch() == null,
                        "Returning to defaults reactivated a removed site.");
                }
            }
            scope.AssertIdle();
            Console.WriteLine("PASS glass-account-ui: saved account, real provider loader, encrypted session, avatar identity, sign-out, error and cancellation without the old login controls.");
        } catch (Exception error) { scope.ReportPrimary(error); throw; }
        finally { if (pinned) { InstanceLogin.Picking?.Cancel(); InstanceLogin.Selected(null); } }

        void BeginPicker() {
            var request = InstanceLogin.AccountChoice.Begin(InstanceLogin.Active);
            Native.Check(request != null && accountPage.ShowInstanceSelection(request.Method), "Account selection did not start.");
            view.SetAccountWorkspaceOpen(true, immediate: true);
        }

        void CheckCardEntrances(string name) {
            var identity = (Button)view.HomeIdentityElement;
            var rail = Part<Button>(view, "AccountButton");
            var glyph = ((DockPanel)identity.Content).Children.OfType<FrameworkElement>().Single(
                c => AutomationProperties.GetAutomationId(c) == "Home.Login.Lock");
            void Show(bool locked) => view.SetState(new GlassLauncherViewState {
                AccountName = name, AccountMethod = "正版登录", AccountMethodLocked = locked, IsHome = true
            });
            Show(false);
            Native.Check(glyph.Visibility == Visibility.Collapsed, "The default account was marked as locked.");
            Show(true);
            Native.Check(glyph.Visibility == Visibility.Visible && rail.ToolTip?.ToString()?.Contains("固定") == true,
                "Locking the same provider did not refresh the title and rail tooltip.");
            int requests = scope.RequestCount;
            var before = scope.Store.Snapshot();
            foreach (var source in new[] { identity, rail }) {
                source.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Native.Check(view.IsAccountWorkspaceOpen && InstanceLogin.Picking is { Method: ModLaunch.McLoginType.Ms } &&
                    ((Panel)Native.Get(workspace, "_types")!).Children.Count == 1, "A home entry bypassed the fixed login method.");
                Native.Check(((Button)Native.Get(workspace, "_libraryButton")!).Visibility == Visibility.Visible,
                    "The only skin library shortcut disappeared on a fixed instance.");
                var cards = (List<FrameworkElement>)Native.Get(workspace, "_cards")!;
                var current = cards.Single(card => AutomationProperties.GetName(card) == name);
                var button = FindUse(current);
                Native.Check(button is { IsEnabled: true }, "An already signed-in account was not explicitly selectable.");
                button!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Native.Check(!view.IsAccountWorkspaceOpen && InstanceLogin.Picking == null &&
                    scope.Store.EqualsSnapshot(before) && scope.RequestCount == requests && LauncherAccountSession.MicrosoftSignedIn,
                    "Reusing the signed-in account reauthenticated, rewrote the session or failed to return.");
            }
            Show(false);
            Native.Check(glyph.Visibility == Visibility.Collapsed, "Removing a pin left the lock on the header.");
        }

        static Button? FindUse(DependencyObject root) {
            if (root is Button button && AutomationProperties.GetAutomationId(button) == "Account.Use") return button;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                if (FindUse(VisualTreeHelper.GetChild(root, i)) is { } result) return result;
            return null;
        }

        Task SignIn(string name) => (Task)Native.Call(type, "SignInMicrosoft", workspace, name)!;
        static void CheckNoLegacyLoginControls() => Native.Check(typeof(ModMain).GetField("FrmLoginMs") is null,
            "Removed login UI fields remain on the application.");
    }

    private static void CheckUuidActions() {
        const string full = "123456781234ABCD9876543212345678";
        string? copied = null;
        int edits = 0;
        var row = GlassAccountWorkspace.UuidActions(full, false, value => copied = value, () => edits++);
        var buttons = row.Children.OfType<Button>().ToArray();
        Native.Check(buttons.Length == 2 && buttons[0].Content is TextBlock text && !text.Text.Contains(full),
            "The UUID footer lost its compact display or pencil.");
        buttons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Native.Check(copied == full && edits == 0, "Copy must not abbreviate the UUID or edit the account.");
        buttons[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Native.Check(edits == 1 && GlassAccountWorkspace.UuidActions(full, true, _ => { }, null).Children.Count == 1,
            "The UUID editor leaked to a read-only account.");
    }

    private static void CheckUuidEditor(FixtureEnvironment environment, string directory) {
        using var scope = new VisualAssetChecks.Scope(environment, "uuid-preview");
        Directory.CreateDirectory(directory);
        var original = MeloongCore.ConfigProviders.Default;
        MeloongCore.ConfigProviders.Default = new MeloongCore.JsonConfigProvider(Path.Combine(scope.Root, "uuid.json"));
        try {
            using var view = new GlassLauncherView();
            view.SetState(new GlassLauncherViewState { IsHome = true, AccountName = "Player", ReduceMotion = true });
            using var workspace = new GlassAccountWorkspace(view);
            var panel = new Grid { Resources = view.Resources };
            panel.SetResourceReference(Panel.BackgroundProperty, "GlassMainBrush");
            // The fixture hosts the modal directly, so supply the same inherited
            // surface fallback the real main window supplies to its modal layer.
            GlassMaterial.SetIsEnabled(panel, true);
            GlassMaterial.SetFallbackColor(panel, GlassTheme.For(true).Main);
            var window = new Window { Content = panel, Width = 650, Height = 470, WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize, ShowActivated = false, ShowInTaskbar = false, Top = -30000, Left = -30000 };
            const string player = "Alex";
            const string custom = "e88f81D3-6103-4FF7-A442-844F74A42ECC";
            string old = PCLCS.OfflinePlayerUuid.Get(player);
            var cards = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            panel.Children.Add(cards);
            FrameworkElement Add(string name, bool current) {
                var card = (FrameworkElement)Native.Call(typeof(GlassAccountWorkspace), "AccountCard", workspace,
                    name, name, "离线账号", current, null, (Action)(() => throw new Exception("Switched account.")),
                    (Action)(() => throw new Exception("Deleted account.")), false, null, true, null, PCLCS.OfflinePlayerUuid.Get(name))!;
                card.Width = 260;
                card.Margin = new Thickness(9, 38, 9, 38);
                cards.Children.Add(card);
                return card;
            }
            void Capture(string name) {
                window.UpdateLayout(); VisualAssetChecks.Observe(600); VisualAssetChecks.Drain();
                var image = new RenderTargetBitmap((int)panel.ActualWidth, (int)panel.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                image.Render(panel);
                VisualAssetChecks.Save(image, Path.Combine(directory, name + ".png"));
            }
            try {
                var current = Add("Player", true);
                var other = Add(player, false);
                window.Show();
                Capture("offline-uuid-cards");
                static Button Copy(FrameworkElement card) => GlassFeedbackChecks.Visuals(card).OfType<Button>()
                    .Single(b => AutomationProperties.GetAutomationId(b) == "Account.CopyUuid");
                foreach (var card in new[] { current, other }) Native.Check(GlassFeedbackChecks.Visuals(card).OfType<Button>()
                    .Any(b => AutomationProperties.GetAutomationId(b) == "Account.EditUuid"), "Missing UUID edit command.");
                var editor = new GlassAccountWorkspace.OfflineUuidEditor(player);
                var request = new ModMain.MyMsgBoxConverter { Title = "Alex 的离线 UUID", Button1 = "保存", Button2 = "取消",
                    UseNativeContent = true, ContentFactory = () => editor };
                using var dialog = new GlassMessageDialog(request, () => { }, _ => { });
                panel.Children.Add(dialog);
                cards.Opacity = .12;
                var input = editor.Children.OfType<TextBox>().Single();
                Native.Check(input.Text == old && !editor.CanConfirm, "Wrong initial UUID.");
                input.Text = "invalid";
                Native.Check(!editor.CanConfirm, "Malformed UUID enabled save.");
                input.Text = custom;
                Native.Check(editor.CanConfirm && PCLCS.OfflinePlayerUuid.Get(player) == old, "Draft changed persisted identity.");
                Capture("offline-uuid-editor");
                editor.Save();
                panel.Children.Remove(dialog);
                var updates = (Dictionary<FrameworkElement, (string Key, Action<bool, ImageSource?> Update)>)Native.Get(workspace, "_inUse")!;
                updates[other].Update(false, null);
                window.UpdateLayout();
                string normalized = Guid.Parse(custom).ToString("N");
                Native.Check(PCLCS.OfflinePlayerUuid.Get(player) == normalized &&
                    Copy(other).ToolTip.ToString()!.Contains(normalized) && !Copy(current).ToolTip.ToString()!.Contains(normalized),
                    "Editing a different saved name used the active identity or left stale UUID text.");
                var reset = new GlassAccountWorkspace.OfflineUuidEditor(player);
                reset.Children.OfType<DockPanel>().Single().Children.OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Native.Check(reset.CanConfirm && PCLCS.OfflinePlayerUuid.Get(player) == normalized, "Restore applied before Save.");
                reset.Save();
                Native.Check(PCLCS.OfflinePlayerUuid.Get(player) == old && PCLCS.OfflinePlayerUuid.GetCustom(player) == null,
                    "Restore failed to remove the override.");
                Console.WriteLine("PASS offline UUID card refresh, validation, copy, save and restore defaults.");
            }
            finally { window.Content = null; window.Close(); VisualAssetChecks.Drain(); }
        }
        finally { MeloongCore.ConfigProviders.Default = original; }
    }

    private static void CheckAvatars(FixtureEnvironment environment, string name, string uuid) {
        var oldAvatar = new DrawingImage(new GeometryDrawing(Brushes.Red, null, new RectangleGeometry(new Rect(0, 0, 32, 32))));
        oldAvatar.Freeze();
        using var view = new GlassLauncherView();
        view.SetState(new GlassLauncherViewState { AccountName = "FixtureA", AccountAvatar = oldAvatar });
        var identity = (Button)Native.Property(typeof(GlassLauncherView), "HomeIdentityElement").GetValue(view)!;
        Native.Check(((DockPanel)identity.Content).Children[0] is Grid { Background: null },
            "The home header paints a rectangle behind the account avatar.");
        var homeHead = (Grid)((DockPanel)identity.Content).Children[0];
        var homeAvatar = homeHead.Children.OfType<Image>().Single();
        var homeFallback = homeHead.Children.OfType<Border>().Single();
        Native.Check(ReferenceEquals(homeAvatar.Source, oldAvatar) && homeFallback.Visibility == Visibility.Collapsed,
            "The home header still displays the placeholder under an available account avatar.");
        Type workspaceType = Native.Type("PCL.GlassAccountWorkspace");
        var constructor = workspaceType.GetConstructor(Native.Flags, null, [typeof(GlassLauncherView)], null)!;
        using var workspace = (IDisposable)constructor.Invoke([view]);
        Native.Call(workspaceType, "Open", workspace);
        var cards = (List<FrameworkElement>)Native.Get(workspace, "_cards")!;
        var card = cards.Single(item => AutomationProperties.GetName(item) == name);
        Native.Check(card is PCLLF.Wpf.Glass.GlassSurface { Effect: null, MaterialEffect: System.Windows.Media.Effects.DropShadowEffect { IsFrozen: true } },
            "An account shadow still covers the live avatar and controls.");
        Native.Check(!ContainsAvatar(card, oldAvatar), "The new Microsoft account card adopted the preceding account's rail avatar while its own skin was loading.");
        Native.Check(ContainsQuestionMark(card), "A current card awaiting its avatar did not show the question mark.");
        var request = new LegacySkinRequest(name, uuid);
        var preceding = new LegacySkinRequest("FixtureA", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        string skinPath = Path.Combine(environment.Root, "account-preview-skin.png");
        BitmapSource pixels = BitmapSource.Create(64, 64, 96, 96, PixelFormats.Bgra32, null,
            Enumerable.Repeat(new byte[] { 24, 190, 44, 255 }, 64 * 64).SelectMany(pixel => pixel).ToArray(), 64 * 4);
        using (var output = File.Create(skinPath)) {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(pixels));
            encoder.Save(output);
        }
        const string renderer = "PCL.LauncherSkinAvatars";
        void Publish(LegacySkinRequest identity, bool fetched, bool current = true) =>
            Native.Static(renderer, "Render", "Ms", identity, skinPath, fetched, (Func<bool>)(() => current));
        try {
            Publish(preceding, fetched: true);
            Publish(request, fetched: true, current: false);
            Native.Call(workspaceType, "Refresh", workspace);
            Native.Check(ContainsQuestionMark(card) && Native.Static("PCL.LauncherSkinSessions", "TextureFile", "Ms", request) is null,
                "A delayed skin for the preceding account reached the current card or became importable.");
            Publish(request, fetched: true);
            var confirmed = (BitmapSource)Native.Static("PCL.LauncherSkinSessions", "Avatar", "Ms", request)!;
            Native.Call(workspaceType, "Refresh", workspace);
            Native.Check(cards.Contains(card) && ContainsAvatar(card, confirmed) &&
                Equals(Native.Static("PCL.LauncherSkinSessions", "TextureFile", "Ms", request), skinPath),
                "The existing current card did not update with its avatar and a usable texture.");
            Publish(request, fetched: false);
            Native.Call(workspaceType, "Refresh", workspace);
            Native.Check(ContainsAvatar(card, confirmed) && Native.Static("PCL.LauncherSkinSessions", "TextureFile", "Ms", request) is null,
                "The fallback replaced the last confirmed avatar or exposed a fallback texture for import.");

            string stored = (string)Native.Static("PCL.GlassSkinHead", "HeadPath", "Ms", request)!;
            VisualAssetChecks.Pump(() => File.Exists(stored), "last confirmed account head is persisted");
            var cache = Native.Field(Native.Type("PCL.GlassSkinHead"), "LastGoodHeads").GetValue(null)!;
            Native.Call(cache.GetType(), "Clear", cache);
            var displayed = Native.Field(Native.Type(renderer), "heads").GetValue(null)!;
            Native.Call(displayed.GetType(), "Clear", displayed);
            var restored = Native.Static("PCL.LauncherSkinSessions", "Avatar", "Ms", request) as BitmapSource;
            Native.Check(restored is not null && !ReferenceEquals(restored, confirmed) && Pixel(restored).SequenceEqual(Pixel(confirmed)),
                "The last confirmed avatar did not survive a fresh in-memory cache.");
            view.SetState(new GlassLauncherViewState());
            Native.Check(Part<Image>(view, "AccountAvatarImage").Source is null && Part<TextBlock>(view, "AccountFallbackGlyph").Text == "?",
                "The signed-out rail displayed a Minecraft avatar.");
            Native.Check(homeAvatar.Source is null && homeFallback.Visibility == Visibility.Visible &&
                homeFallback.CornerRadius.TopLeft > 0 && homeFallback.Child is TextBlock { Text: "?" },
                "The signed-out home header did not display its rounded placeholder.");
            SavedSiteWaitsForChoice(view, workspace, workspaceType, confirmed);
            var types = (Panel)Native.Get(workspace, "_types")!;
            Native.Check(types.Children.OfType<Button>().Count() == 3 &&
                types.Children.OfType<Button>().Any(button => AutomationProperties.GetName(button) == "外置登录"),
                "The global account workspace did not offer all three login methods.");
            Native.Call(workspaceType, "OpenSiteForm", workspace, new object?[] { null });
            var form = (Panel)Native.Get(workspace, "_stageCurrent")!;
            var remember = form.Children.OfType<CheckBox>().Single();
            Native.Check(Equals(remember.Content, "记住密码") && remember.IsChecked == false &&
                ReferenceEquals(remember.Style, view.FindResource("GlassCheckBox")),
                "The external-login checkbox lost the workspace style or its opt-in default.");
            SiteFormTransitions(view, workspaceType, workspace);
        } finally {
            var displayed = Native.Field(Native.Type(renderer), "heads").GetValue(null)!;
            Native.Call(displayed.GetType(), "Clear", displayed);
        }
        QueuedSkinResults();

        static byte[] Pixel(BitmapSource source) {
            var bytes = new byte[4];
            var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            converted.CopyPixels(new Int32Rect(70, 70, 1, 1), bytes, 4, 0);
            return bytes;
        }
    }

    private static void CheckIdleWorkspace(GlassAccountWorkspace page) {
        var names = Native.Get(page, "_savedNames");
        var cards = (List<FrameworkElement>)Native.Get(page, "_cards")!;
        var original = cards.ToArray();
        var updates = (Dictionary<FrameworkElement, (string Key, Action<bool, ImageSource?> Update)>)Native.Get(page, "_inUse")!;
        var card = cards.Single(item => AutomationProperties.GetName(item) == "FixtureB");
        var entry = updates[card];
        int visits = 0;
        updates[card] = (entry.Key, (current, image) => { visits++; entry.Update(current, image); });
        try {
            // Include a backing-store recheck with equal content but freshly decrypted strings.
            Native.Set(page, "_nextNamesCheck", 0L);
            for (int tick = 0; tick < 16; tick++) page.Refresh();
            Native.Check(visits == 0 && cards.SequenceEqual(original) && ReferenceEquals(names, Native.Get(page, "_savedNames")),
                "An idle account refresh re-enumerated saved names, replaced cards or updated an unchanged avatar.");
        } finally { updates[card] = entry; }
    }

    private static void SiteFormTransitions(GlassLauncherView view, Type workspaceType, object workspace) {
        var window = new System.Windows.Window { Content = view, Width = 1080, Height = 680,
            Left = -30000, Top = -30000, ShowActivated = false, ShowInTaskbar = false };
        string savedSites = Settings.Get<string>("LfSkinSites");
        try {
            Native.Cache("LfSkinSites", "");
            view.SetAccountWorkspace((FrameworkElement)Native.Property(workspaceType, "Side").GetValue(workspace)!,
                (FrameworkElement)Native.Property(workspaceType, "Scene").GetValue(workspace)!);
            window.Show(); window.UpdateLayout(); VisualAssetChecks.Drain();
            view.SetAccountWorkspaceOpen(true, immediate: true);
            window.UpdateLayout(); VisualAssetChecks.Drain();
            var stage = (Panel)Native.Get(workspace, "_stage")!;

            // Close while the outgoing server list is still a visual child. Hiding the workspace snaps the spring.
            Native.Call(workspaceType, "OpenServers", workspace, true);
            var emptyServers = (Grid)Native.Get(workspace, "_stageCurrent")!;
            var empty = emptyServers.Children.OfType<StackPanel>()
                .SingleOrDefault(panel => Grid.GetRow(panel) == 1 && panel.Children.OfType<GlassStatusGlyph>().Any());
            Native.Check(empty is not null && empty.Children.OfType<TextBlock>().Single().Text == "还没有添加验证服务器",
                "The empty external server list did not show the shared status glyph and caption.");
            window.UpdateLayout();
            var glyph = empty!.Children.OfType<GlassStatusGlyph>().Single();
            var outline = ((Canvas)glyph.Child).Children.OfType<System.Windows.Shapes.Path>().First();
            Native.Check(glyph.IsVisible && glyph.ActualWidth == 52 &&
                ReferenceEquals(outline.Stroke, view.FindResource("GlassSecondaryTextBrush")),
                "The shared status glyph was clipped or did not use the account workspace palette.");
            var addServer = emptyServers.Children.OfType<StackPanel>().SelectMany(panel => panel.Children.OfType<Button>())
                .Single(button => AutomationProperties.GetName(button) == "添加验证服务器");
            addServer.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (PCLLF.Wpf.Motion.MotionPreferences.AllowsAnimation)
                Native.Check(stage.Children.Count > 1, "No outgoing form was mounted when the account workspace was closed.");
            view.SetAccountWorkspaceOpen(false, immediate: true);
            VisualAssetChecks.Drain();
            Native.Check(stage.Children.Count == 1 && ReferenceEquals(stage.Children[0], Native.Get(workspace, "_stageCurrent")),
                "Closing during a side panel swap did not settle to the current panel.");

            view.SetAccountWorkspaceOpen(true, immediate: true);
            window.UpdateLayout(); VisualAssetChecks.Drain();
            var form = (Panel)Native.Get(workspace, "_stageCurrent")!;
            var back = ((Grid)form.Children[0]).Children.OfType<Button>().Single();
            Native.Check(AutomationProperties.GetName(back) == "返回外置登录服务器列表", "The add-server form lacks an accessible server-list back action.");
            back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var servers = (Panel)Native.Get(workspace, "_stageCurrent")!;
            Native.Check(Native.Get(workspace, "_sideMode")?.ToString() == "Servers" &&
                ((Grid)servers.Children[0]).Children.OfType<Button>().Count() == 0,
                "The form back button did not return to the external server list.");

            Native.Cache("LfSkinSites", savedSites);
            Native.Call(workspaceType, "OpenServers", workspace, true);
            var saved = (Grid)Native.Get(workspace, "_stageCurrent")!;
            var list = (StackPanel)saved.Children.OfType<ScrollViewer>().Single().Content;
            Native.Check(list.Children.Count == 1 && !saved.Children.OfType<StackPanel>()
                .SelectMany(panel => panel.Children.OfType<GlassStatusGlyph>()).Any(),
                "A populated external server list must show its saved server without the empty icon.");
        } finally {
            Native.Cache("LfSkinSites", savedSites);
            view.SetAccountWorkspace(null!, null!);
            window.Content = null; window.Close(); VisualAssetChecks.Drain();
        }
    }

    private static void SavedSiteWaitsForChoice(GlassLauncherView view, IDisposable workspace, Type workspaceType, BitmapSource head) {
        const string server = "https://saved-skin-site.invalid/api";
        var roles = new JArray();
        var files = new List<string>();
        foreach (string id in new[] { "profile-one", "profile-two" }) {
            var request = new LegacySkinRequest("Player", id, server, UsesSkinSite: true);
            Native.Static("PCL.GlassSkinHead", "Remember", "Auth", request, head);
            files.Add((string)Native.Static("PCL.GlassSkinHead", "HeadPath", "Auth", request)!);
            roles.Add(new JObject { ["Id"] = id, ["Name"] = "Player" });
        }
        var site = new JObject { ["Name"] = "Fixture Site", ["Server"] = server,
            ["Accounts"] = new JArray(new JObject { ["Username"] = "Fixture", ["SelectedId"] = "profile-one", ["Profiles"] = roles,
                ["Password"] = "fixture-password", ["AccessToken"] = "fixture-access", ["ClientToken"] = "fixture-client" }) };
        Native.Cache("LfSkinSiteActive", 0);
        Native.Cache("LfSkinSites", new JArray(site).ToString(Newtonsoft.Json.Formatting.None));
        var sites = (System.Collections.IList)Native.Static("PCL.GlassSkinSites", "Load")!;
        Native.Call(workspaceType, "UseSite", workspace, sites[0]);
        var cards = (List<FrameworkElement>)Native.Get(workspace, "_cards")!;
        Native.Check(Native.Get(workspace, "_choosing") is not null && ContainsQuestionMark((FrameworkElement)Native.Get(workspace, "_stageCurrent")!) &&
            cards.Count == 2 && Settings.Get<int>("LfSkinSiteActive") == 0 && Settings.Get<ModLaunch.McLoginType>("LoginType") == ModLaunch.McLoginType.Ms,
            "Opening a saved site assigned a stored role or hid a role with the same display name.");
        var choosing = ((SkinSite Site, SkinSiteAccount? Account))Native.Get(workspace, "_choosing")!;
        Native.Check(choosing.Site.Accounts.Single() is { Password: "", AccessToken: "", ClientToken: "" },
            "The pending role picker retained saved credentials.");
        var heads = Native.Get(workspace, "_choosingHeads");
        var initial = cards.ToArray();
        for (int tick = 0; tick < 16; tick++) ((GlassAccountWorkspace)workspace).Refresh();
        Native.Check(ReferenceEquals(heads, Native.Get(workspace, "_choosingHeads")) && initial.SequenceEqual(cards),
            "An idle role picker replaced the cards or restarted their avatar requests.");
        VisualAssetChecks.Pump(() => files.All(File.Exists), "distinct role avatars are stored before teardown");
        foreach (FrameworkElement card in cards) {
            var content = (Grid)card.Tag;
            var body = (StackPanel)content.Children[0];
            var slot = (Border)body.Children[0];
            Native.Check(slot.Child is Image { Source: not null } && slot.BorderThickness == new Thickness(0),
                "The loaded role avatar retained the question-mark placeholder outline.");
        }

        // Side hosts the account page first and the skin library page after it.
        var side = (Grid)((Grid)Native.Property(workspaceType, "Side").GetValue(workspace)!).Children[0];
        var header = side.Children.OfType<StackPanel>().Single();
        var roleBack = RoleBackButton();
        Native.Check(header.Children[0] is TextBlock { Text: "游戏账号" } &&
            roleBack.HorizontalAlignment == HorizontalAlignment.Left && roleBack.VerticalAlignment == VerticalAlignment.Top,
            "The role chooser did not place its return button below the provider tabs.");

        var pendingProperty = Native.Property(Native.Type("PCL.GlassSkinSites"), "RoleSelectionPending");
        var pending = (bool)pendingProperty.GetValue(null)!;
        var appearance = ((string Name, ImageSource? Avatar, string Method, string? PictureKey, string? Uuid))Native.Static("PCL.GlassShellRuntime", "ReadAccountAppearance", pending)!;
        Native.Check(pending && appearance.Name == "等待选择角色" && appearance.Avatar is null && appearance.PictureKey is null && appearance.Uuid is null,
            "A role selection in progress displayed the previously active account in the rail.");
        view.SetState(new GlassLauncherViewState { AccountName = appearance.Name, AccountAvatar = appearance.Avatar });
        Native.Check(Part<TextBlock>(view, "AccountFallbackGlyph").Visibility == Visibility.Visible && Part<Image>(view, "AccountAvatarImage").Source is null,
            "The pending role did not show the question-mark avatar in the rail.");

        view.SetAccountWorkspace(side,
            (FrameworkElement)Native.Property(workspaceType, "Scene").GetValue(workspace)!);
        view.SetAccountWorkspaceOpen(true, immediate: true);
        view.SetAccountWorkspaceOpen(false, immediate: true);
        var launchCommands = Native.Get(LauncherApplicationServices.LaunchOwner, "commands")!;
        var originalStart = Native.Get(launchCommands, "Start");
        int dispatches = 0;
        Native.Set(launchCommands, "Start", new Func<ModLaunch.McLaunchOptions?, bool>(_ => { dispatches++; return false; }));
        try {
            AssertLaunchBlocked();
            roleBack.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Native.Check(Native.Get(workspace, "_sideMode")?.ToString() == "Servers" && Native.Get(workspace, "_choosing") is null,
                "The role chooser back button did not return to external login selection.");
            var servers = (Grid)Native.Get(workspace, "_stageCurrent")!;
            var serverHeading = (Grid)servers.Children[0];
            Native.Check(!serverHeading.Children.OfType<Button>().Any(), "The external login list still showed a heading back button.");
            pending = (bool)pendingProperty.GetValue(null)!;
            Native.Check(!pending && Settings.Get<ModLaunch.McLoginType>("LoginType") == ModLaunch.McLoginType.Ms,
                "Returning to the skin-site list left role selection pending or changed the previous login method.");
            var restored = ((string Name, ImageSource? Avatar, string Method, string? PictureKey, string? Uuid))Native.Static("PCL.GlassShellRuntime", "ReadAccountAppearance", pending)!;
            Native.Check(restored.Name == "FixtureBUpdated" && restored.Avatar is not null && restored.PictureKey == "ms:FixtureBUpdated",
                "Returning to the site list did not restore the previous account avatar and card.");
            ModLaunch.McLaunchStart();
            Native.Check(dispatches == 1, "Returning to the site list kept blocking launch with the previously selected account.");
            dispatches = 0;

            // Selecting the previously active site still requires an explicit role choice.
            Native.Cache("LfSkinSiteActive", 1);
            string savedSelection = new JObject { ["Server"] = server, ["Username"] = "Fixture", ["ProfileId"] = "profile-one" }
                .ToString(Newtonsoft.Json.Formatting.None);
            Native.Cache("LfSkinSiteSelection", savedSelection);
            Native.Call(workspaceType, "UseSite", workspace, sites[0]);
            Native.Check(Native.Get(workspace, "_choosing") is not null, "Reselecting the active site skipped the role chooser.");
            AssertLaunchBlocked();
            RoleBackButton().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Native.Check((bool)pendingProperty.GetValue(null)! == false && Native.Get(workspace, "_sideMode")?.ToString() == "Servers" &&
                Settings.Get<string>("LfSkinSiteSelection") == savedSelection && Settings.Get<int>("LfSkinSiteActive") == 1,
                "Canceling role selection changed the earlier active role.");
        } finally {
            Native.Cache("LfSkinSiteActive", 0);
            Native.Set(launchCommands, "Start", originalStart);
            view.SetAccountWorkspace(null!, null!);
        }

        void AssertLaunchBlocked() {
            Native.Check(!ModLaunch.McLaunchStart() && !ModLaunch.McLaunchStart(new ModLaunch.McLaunchOptions { QuickPlayWorld = "fixture-world" }) && dispatches == 0,
                "A pending skin-site selection reached the game launch pipeline with the previous account.");
        }

        Button RoleBackButton() => ((Grid)Native.Get(workspace, "_stageCurrent")!).Children.OfType<Button>()
            .Single(button => AutomationProperties.GetName(button) == "返回外置登录");
    }

    private static void QueuedSkinResults() {
        var original = new LegacySkinRequest("Player", "same-id", "https://first.invalid/api");
        var next = original with { Server = "https://second.invalid/api" };
        LegacySkinRequest input = original;
        var queue = new List<Action>();
        var shown = new List<(LegacySkinRequest Request, string Path)>();
        object task = new();
        var handler = new LegacyLaunchSkins<object>(new LegacyLaunchSkinHost<object> {
            Input = _ => input, Canceled = (_, _) => false,
            PublishAvatar = (_, request, file, _, canPublish) => {
                queue.Add(() => { if (canPublish()) shown.Add((request, file)); });
                return true;
            },
            ImagePath = () => "", SkinAddress = (_, request) => request.Server,
            DownloadSkin = address => address, Output = (_, _) => { }
        });
        handler.Official(task, "Auth");
        input = next;
        handler.Official(task, "Auth");
        foreach (Action callback in queue.AsEnumerable().Reverse()) callback();
        Native.Check(shown.SequenceEqual(new[] { (next, next.Server) }), "An old queued response for the same role ID at another site entered the active view.");
    }

    private static bool ContainsQuestionMark(DependencyObject root) {
        if (root is TextBlock { Text: "?", Visibility: Visibility.Visible }) return true;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (ContainsQuestionMark(VisualTreeHelper.GetChild(root, i))) return true;
        return false;
    }

    private static bool ContainsAvatar(DependencyObject root, ImageSource avatar) {
        if (root is Image image && ReferenceEquals(image.Source, avatar)) return true;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (ContainsAvatar(VisualTreeHelper.GetChild(root, i), avatar)) return true;
        return false;
    }

}

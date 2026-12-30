// SPDX-License-Identifier: MPL-2.0
using PCLCS;
using PCLCS.Applications;
using System.Net;

internal static class AccountRequestTests {
    internal static IEnumerable<(string Name, Action Run)> Cases() {
        yield return ("Microsoft six-step HTTP flow commits after profile validation and ignores late success", Protocol);
        yield return ("Microsoft reauthorization follows stable IDs after renames and rejects another profile", Reauthorize);
        yield return ("account refresh generation cannot overwrite a switch, logout or cancellation", Commit);
        yield return ("device coordinator delivers only expiring display data and accepts HTTP tokens exactly once", Device);
        yield return ("device grant refusal, expiration and a late success do not publish credentials", Refusal);
        yield return ("launch login validates cached identity, expiration and generation before publishing", Engine);
        yield return ("Microsoft transport and launcher payloads never surface credentials in diagnostic text", SecretHandling);
        yield return ("Microsoft session hands a real HTTP login to a second observer without a replay", Handoff);
        yield return ("Microsoft cancellation is bound to the observed generation through worker shutdown", HandoffCancellation);
        yield return ("Microsoft challenge, decisions and redacted failures are claimed once after handoff", HandoffPrompts);
        yield return ("login prompts and failures route once over shell commits and rollbacks", ShellRouting);
        yield return ("Microsoft ownership survives failed storage and rejects stale inputs before HTTP", Storage);
        yield return ("offline authorization produces a real LF identity without a configuration provider", Offline);
    }
    private static void Check(bool value) {
        if (!value) throw new InvalidOperationException("Account request invariant violated.");
    }
    private static void Reject(Action action) {
        try { action(); } catch (OperationCanceledException) { return; }
        throw new InvalidOperationException("A superseded request committed.");
    }
    private sealed class LoginHttp(bool device, Action beforeProfile, string? reauthorize = null) : HttpMessageHandler {
        internal readonly List<MicrosoftLoginStage> Calls = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) {
            Check(token.CanBeCanceled);
            var stage = Enum.GetValues<MicrosoftLoginStage>().Single(s => MicrosoftLoginNetwork.Endpoint(s) == request.RequestUri);
            Calls.Add(stage);
            if (stage == MicrosoftLoginStage.Refresh && reauthorize != null)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest) {
                    Content = new StringContent(new JObject { ["error"] = reauthorize, ["error_description"] = "private" }.ToString())
                });
            if (stage == MicrosoftLoginStage.Profile) beforeProfile();
            if (stage is MicrosoftLoginStage.Profile or MicrosoftLoginStage.Entitlements)
                Check(request.Headers.Authorization?.Parameter == "private-game");
            string response = stage switch {
                MicrosoftLoginStage.Refresh when !device => """{"access_token":"private-access","refresh_token":"private-refresh"}""",
                MicrosoftLoginStage.DeviceCode when device => Input().ToString(),
                MicrosoftLoginStage.DeviceToken when device => """{"access_token":"private-access","refresh_token":"private-refresh"}""",
                MicrosoftLoginStage.Xbox => """{"Token":"private-xbox"}""",
                MicrosoftLoginStage.Xsts => """{"Token":"private-xsts","DisplayClaims":{"xui":[{"uhs":"private-uhs"}]}}""",
                MicrosoftLoginStage.GameToken => """{"access_token":"private-game","expires_in":7200}""",
                MicrosoftLoginStage.Entitlements => """{"items":[{"name":"game_minecraft"}]}""",
                MicrosoftLoginStage.Profile => """{"id":"1234567890abcdef1234567890abcdef","name":"updated"}""",
                _ => throw new InvalidOperationException()
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response) });
        }
    }

    private static void Protocol() {
        foreach (string test in new[] { "device", "refresh", "late" }) {
            var accounts = new AccountRequests();
            using var current = accounts.Begin(new(AccountProvider.Microsoft, "old"));
            int commits = 0;
            var http = new LoginHttp(test == "device", () => {
                Check(commits == 0);
                if (test == "late") accounts.Invalidate();
            });
            using var client = new HttpClient(http);
            var log = new List<string>();
            int shown = 0;
            var protocol = new MicrosoftAccountProtocol("test", request => MicrosoftLoginNetwork.Send(client, request),
                _ => shown++, null, log.Add);
            void Run() {
                var grant = protocol.Authenticate(test == "device" ? null : "private-prior", "old", false, current.Token);
                Check(grant.Name == "updated" && grant.SessionValues().Count == 6 && !JsonConvert.SerializeObject(grant).Contains("private"));
                current.Commit(() => commits++);
            }
            if (test == "late") Reject(Run); else Run();
            Check(commits == (test == "late" ? 0 : 1) && shown == (test == "device" ? 1 : 0));
            Check(http.Calls.Count == (test == "device" ? 7 : 6) && http.Calls.Last() == MicrosoftLoginStage.Profile);
            Check(log.All(row => !row.Contains("private")));
        }
    }

    private static void Reauthorize() {
        const string actual = "12345678-90ab-cdef-1234-567890abcdef";
        foreach (var (reason, name, id, cancel, accept) in new[] {
            ("invalid_grant", "before-rename", actual, false, true),
            ("interaction_required", "updated", "00000000-1234-5678-9999-aaaaaaaacccc", false, false),
            ("invalid_grant", "updated", "", false, true),
            ("interaction_required", "other", "", false, false),
            ("invalid_grant", "updated", actual, true, false)
        }) {
            var accounts = new AccountRequests();
            using var request = accounts.Begin(new(AccountProvider.Microsoft, name));
            var http = new LoginHttp(true, () => { }, reason);
            using var client = new HttpClient(http);
            int displayed = 0, writes = 0;
            var protocol = new MicrosoftAccountProtocol("test", r => MicrosoftLoginNetwork.Send(client, r),
                challenge => { displayed++; if (cancel) challenge.Cancel(); }, null, null, request);
            void Run() {
                var result = protocol.Authenticate("private-expired", name, true, request.Token, expectedUuid: id);
                request.Commit(() => { Check(result.Name == "updated"); writes++; });
            }
            if (accept) Run(); else Reject(Run);
            Check(writes == (accept ? 1 : 0) && displayed == 1 && http.Calls.Count == (cancel ? 2 : 8));
            Check(http.Calls[0] == MicrosoftLoginStage.Refresh && http.Calls[1] == MicrosoftLoginStage.DeviceCode);
        }
    }

    private static void Commit() {
        var session = new LauncherSession();
        int writes = 0;
        using var old = session.Accounts.Begin(new(AccountProvider.Microsoft, "old"));
        using var next = session.Accounts.Begin(new(AccountProvider.Microsoft, "next"));
        Check(old.Token.IsCancellationRequested && old.Generation < next.Generation);
        Reject(() => old.Commit(() => writes++));
        next.Commit(() => writes++);
        Reject(() => next.Commit(() => writes++));
        using var stop = new CancellationTokenSource();
        using var canceled = session.Accounts.Begin(new(AccountProvider.Microsoft, "next"), stop.Token);
        stop.Cancel();
        Reject(() => canceled.Commit(() => writes++));
        using var pending = session.Accounts.Begin(new(AccountProvider.Offline, "offline"));
        session.Accounts.Invalidate();
        Reject(() => pending.Commit(() => writes++));
        Check(writes == 1);
    }
    private static JObject Input() => JObject.Parse("""
        {"verification_uri":"https://www.microsoft.com/link","device_code":"private-device","user_code":"private-user","interval":1,"expires_in":60}
        """);
    private static void Device() {
        int displays = 0, requests = 0, closed = 0;
        var result = MicrosoftLoginNetwork.AuthorizeDevice(Input(), "fixture", request => {
            Check(displays == 1 && request.Cancellation.CanBeCanceled);
            requests++;
            return """{"access_token":"private-access","refresh_token":"private-refresh"}""";
        }, prompt => {
            Check(prompt.ExpiresAt > DateTimeOffset.UtcNow && prompt.UserCode == "private-user");
            string serialized = JsonConvert.SerializeObject(prompt) + System.Text.Json.JsonSerializer.Serialize(prompt) + prompt;
            Check(!serialized.Contains("private"));
            prompt.WhenClosed(success => { if (success) closed++; });
            displays++;
        }, default, (_, _) => {});
        Check(requests == 1 && displays == 1 && closed == 1 && result.Kind == LegacyLaunchDeviceResultKind.Tokens);
        Check(!JsonConvert.SerializeObject(result).Contains("private"));
    }
    private static void Refusal() {
        foreach (var reason in new[] { "authorization_declined", "expired_token" }) {
            int closed = 0;
            try {
                MicrosoftLoginNetwork.AuthorizeDevice(Input(), "fixture", _ =>
                    throw new HttpRequestCodeException("private", HttpStatusCode.BadRequest, new JObject { ["error"] = reason }.ToString()),
                    item => item.WhenClosed(success => { if (!success) closed++; }), default, (_, _) => {});
                throw new InvalidOperationException("Refusal succeeded.");
            } catch (Exception e) when (e.Message.StartsWith('$')) { Check(!e.Message.Contains("private")); }
            Check(closed == 1);
        }
        MicrosoftDeviceChallenge? shown = null;
        Reject(() => MicrosoftLoginNetwork.AuthorizeDevice(Input(), "fixture", _ => {
            shown!.Cancel(); shown.Cancel();
            return """{"access_token":"private-access","refresh_token":"private-refresh"}""";
        }, item => shown = item, default, (_, _) => {}));
    }
    // The login part of the production launch engine requires no instance, loader or UI.
    // These unused generic parameters supply only its original type constraints.
    private sealed class Instance(string path, LegacyMinecraftInstanceHost<Instance> host)
        : LegacyMcInstance<Instance, DayOfWeek, DayOfWeek>(path, host);
    private sealed class Options : ILegacyLaunchOptions<Instance> {
        public string ServerIp { get; set; } = "";
        public string SaveBatch { get; set; } = "";
        public Instance Instance { get; set; } = null!;
        public List<string> ExtraGameArgs { get; } = [];
        public string QuickPlayWorld { get; set; } = "";
        public PersonalOptionsSessionData PersonalOptions { get; set; } = null!;
        public QuickPlaySessionData QuickPlay { get; set; } = null!;
        public string EnvironmentPoint { get; set; } = "";
    }
    private sealed class InputData(long generation) : ILegacyLaunchMicrosoftData {
        public int TypeCode => (int)AccountProvider.Microsoft;
        public long? AccountGeneration => generation;
        public string UserName => "prior";
        public string Uuid { get; init; } = "1234567890abcdef1234567890abcdef";
        public AccountRequest? LoginAttempt { get; set; }
        public string AccessToken => "";
        public string OAuthRefreshToken => "private-prior";
        public string ProfileJson => "";
        public bool RequireOriginalProfileOnReauth => true;
    }
    private static void Engine() {
        foreach (string scenario in new[] { "cached", "expired", "mismatch", "late", "stale", "failed-store",
            "aborted", "external-replacement", "different-id", "reserved", "wrong-reservation" }) {
            var accounts = new LauncherSession().Accounts;
            var input = new InputData(accounts.Generation) {
                Uuid = scenario == "different-id" ? "11111111111111111111111111111111" : "1234567890abcdef1234567890abcdef"
            };
            if (scenario is "reserved" or "wrong-reservation")
                input.LoginAttempt = accounts.Begin(new(AccountProvider.Microsoft, scenario == "reserved" ? input.Uuid : "other"));
            int writes = 0, published = 0, hints = 0;
            Dictionary<string, object?> cache = null!;
            var http = new LoginHttp(false, () => {
                Check(writes == 0 && published == 0 && accounts.ReadSnapshot()!.Task.Progress == .85);
                if (scenario == "late") accounts.Invalidate();
                if (scenario == "external-replacement") cache["CacheMsV2OAuthRefresh"] = "private-replaced";
            });
            using var client = new HttpClient(http);
            var now = DateTimeOffset.UtcNow;
            cache = new Dictionary<string, object?> {
                ["CacheMsV2Name"] = input.UserName, ["CacheMsV2Uuid"] = input.Uuid,
                ["CacheMsV2OAuthRefresh"] = scenario == "mismatch" ? "private-other" : input.OAuthRefreshToken,
                ["CacheMsV2Access"] = "private-cached", ["CacheMsV2ProfileJson"] = "{}",
                ["CacheMsV2Expires"] = now.ToUnixTimeSeconds() + (scenario == "cached" || scenario == "mismatch" ? 600 : 0)
            };
            Check(MicrosoftAccountProtocol.CanReuse(input, cache, now) == (scenario == "cached"));
            var engine = new LegacyLaunchEngine<Instance, DayOfWeek, DayOfWeek, Options,
                ILegacyLaunchLoginData, ILegacyLaunchServerData, InputData, ILegacyLaunchOfflineData, object>(new() {
                AccountRequests = () => accounts, AccountSnapshot = _ => cache, Debug = () => false,
                FilterAccessToken = (text, _) => text, FilterUserName = (text, _) => text,
                Request = r => MicrosoftLoginNetwork.Send(client, r), OAuthClientId = () => "fixture",
                SaveMicrosoftSession = (values, name, canceled) => {
                    Check(Monitor.IsEntered(accounts.SyncRoot) && !canceled() && name == input.UserName &&
                        http.Calls.Count == 6 && (string?)values["CacheMsV2Name"] == "updated");
                    if (scenario == "failed-store") throw new IOException("synthetic store error");
                    writes++;
                },
                WriteSetting = (key, value) => { Check(key == "HintBuy" && value is true); hints++; }
            });
            void Run() => engine.McLoginMsStart(new() {
                ReadInput = () => input, ReadForceRestarting = () => false, ReadCanceled = () => scenario == "aborted",
                WriteProgress = _ => { }, WriteOutput = result => {
                    Check(result.Name == (scenario == "cached" ? "prior" : "updated"));
                    published++;
                }
            });
            if (scenario == "stale") accounts.Invalidate();
            if (scenario is "late" or "stale" or "aborted" or "external-replacement" or "different-id" or "wrong-reservation") Reject(Run);
            else if (scenario == "failed-store") {
                try { Run(); throw new InvalidOperationException("Storage error was hidden."); }
                catch (IOException) { Check(accounts.ReadSnapshot()!.Task.State == ApplicationTaskState.Failed); }
            } else Run();
            if (input.LoginAttempt != null) {
                Check(accounts.IsBusy);
                input.LoginAttempt.Dispose();
            }
            if (scenario == "aborted") Check(accounts.Generation == input.AccountGeneration);
            bool success = scenario is "cached" or "expired" or "mismatch" or "reserved";
            Check(!accounts.IsBusy && http.Calls.Count == (scenario is "cached" or "stale" or "aborted" or "wrong-reservation" ? 0 : 6) &&
                writes == (success && scenario != "cached" ? 1 : 0) && published == (success ? 1 : 0) && hints == published);
        }
    }

    private static void SecretHandling() {
        int calls = 0;
        LegacyLaunchRequest? captured = null;
        var log = new List<string>();
        var protocol = new MicrosoftAccountProtocol("fixture", request => {
            calls++;
            captured = request;
            throw new InvalidOperationException("$private transport body");
        }, null, null, log.Add);
        try {
            protocol.Authenticate("private-refresh", "ignored", false, default);
            throw new InvalidOperationException("Transport failure was lost.");
        } catch (MicrosoftLoginMessage failure) {
            Check(!failure.ToString().Contains("private"));
            Check(calls == 1 && log.All(line => !line.Contains("private")));
        }
        Check(captured?.Content is string body && body.Contains("private"));
        Check(!JsonConvert.SerializeObject(captured).Contains("private"));
        Check(!System.Text.Json.JsonSerializer.Serialize(captured,
            new System.Text.Json.JsonSerializerOptions { IncludeFields = true }).Contains("private"));
    }

    private static void Handoff() {
        var accounts = new LauncherSession().Accounts;
        using var reached = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var http = new LoginHttp(false, () => { reached.Set(); Check(release.Wait(5000)); });
        using var client = new HttpClient(http);
        var changes = new List<long>();
        void Original() => changes.Add(accounts.ReadSnapshot()!.Version);
        accounts.Updated += Original;
        var input = new AccountReference(AccountProvider.Microsoft, "private-player");
        var request = accounts.TryBegin(input, accounts.Generation)!;
        int writes = 0;
        var running = Task.Run(() => {
            using (request) {
                Check(SynchronizationContext.Current == null);
                var protocol = new MicrosoftAccountProtocol("test", r => MicrosoftLoginNetwork.Send(client, r), null, null, null);
                var grant = protocol.Authenticate("private-old", "prior", false, request.Token, request.ReportProgress);
                request.Commit(() => { Check(grant.Name == "updated"); writes++; });
            }
        });
        var replacement = new List<AccountLoginSnapshot>();
        try {
            Check(reached.Wait(5000) && accounts.IsBusy && writes == 0 && http.Calls.Count == 6);
            var before = accounts.ReadSnapshot()!;
            Check(before.Task.Progress == .85 && before.Task.CanCancel && !before.Task.IsSettled);
            Check(accounts.TryBegin(input) is null);
            Check(!JsonConvert.SerializeObject(before).Contains("private") &&
                !System.Text.Json.JsonSerializer.Serialize(before).Contains("private"));
            accounts.Updated -= Original;
            void Observe() => replacement.Add(accounts.ReadSnapshot()!);
            accounts.Updated += Observe;
            Observe();
            release.Set();
            running.GetAwaiter().GetResult();
            accounts.Updated -= Observe;
            var last = accounts.ReadSnapshot()!;
            Check(!accounts.IsBusy && writes == 1 && http.Calls.Count == 6 &&
                before.Generation == last.Generation && before.Task.Id == last.Task.Id &&
                last.Task.State == ApplicationTaskState.Succeeded && last.Task.IsSettled &&
                last.Task.Progress == 1 && replacement.First().Version == changes.Last() &&
                replacement.Last().Version == last.Version && replacement.Select(v => v.Version).SequenceEqual(
                    replacement.Select(v => v.Version).Distinct().OrderBy(v => v)));
        } finally { release.Set(); running.GetAwaiter().GetResult(); }
    }

    private static void HandoffCancellation() {
        var accounts = new LauncherSession().Accounts;
        var identity = new AccountReference(AccountProvider.Microsoft, "prior");
        using (var request = accounts.Begin(identity)) {
            var old = accounts.ReadSnapshot()!;
            int canceled = 0;
            using var registered = request.Token.Register(() => {
                Check(!Monitor.IsEntered(accounts.SyncRoot));
                canceled++;
            });
            var http = new LoginHttp(false, () => {
                Check(accounts.RequestCancellation(old.Generation));
                Check(!accounts.RequestCancellation(old.Generation));
                Check(accounts.IsBusy && accounts.ReadSnapshot()!.Task is {
                    State: ApplicationTaskState.CancellationRequested, IsSettled: false, CanCancel: false
                });
            });
            using var client = new HttpClient(http);
            var protocol = new MicrosoftAccountProtocol("test", r => MicrosoftLoginNetwork.Send(client, r), null, null, null);
            Reject(() => protocol.Authenticate("private-old", "prior", false, request.Token, request.ReportProgress));
            Reject(() => request.Commit(() => throw new InvalidOperationException()));
            Check(canceled == 1 && request.Token.IsCancellationRequested && accounts.TryBegin(identity) == null);
        }
        var ended = accounts.ReadSnapshot()!;
        Check(!accounts.IsBusy && ended.Task.IsSettled && accounts.TakeFailure(ended.Generation) == null);
        using var newer = accounts.Begin(identity);
        Check(!accounts.RequestCancellation(ended.Generation) && !newer.Token.IsCancellationRequested);
    }

    private static void HandoffPrompts() {
        var accounts = new LauncherSession().Accounts;
        var identity = new AccountReference(AccountProvider.Microsoft, "private");
        using var decisionReady = new ManualResetEventSlim();
        void Pending() { if (accounts.HasPendingDecision) decisionReady.Set(); }
        accounts.PromptAvailable += Pending;
        using (var request = accounts.Begin(identity)) {
            using var expiredStop = new CancellationTokenSource();
            var expired = new MicrosoftDeviceChallenge("private", new Uri("https://www.microsoft.com/link"),
                DateTimeOffset.UtcNow.AddSeconds(-1), expiredStop);
            Check(request.TryPresent(expired) && accounts.TakePrompt(request.Generation) == null);
            expired.Finish(false);
            Check(!accounts.HasPendingDecision);
            var result = MicrosoftLoginNetwork.AuthorizeDevice(Input(), "fixture", _ =>
                """{"access_token":"private-access","refresh_token":"private-refresh"}""", challenge => {
                Check(request.TryPresent(challenge) && accounts.HasPendingDecision);
                var prompt = accounts.TakePrompt(request.Generation)!;
                Check(ReferenceEquals(prompt.Challenge, challenge) && accounts.TakePrompt(request.Generation) == null);
                Check(!JsonConvert.SerializeObject(accounts.ReadSnapshot()).Contains("private"));
            }, request.Token, (_, _) => { });
            Check(result.Kind == LegacyLaunchDeviceResultKind.Tokens && !accounts.HasPendingDecision);
            decisionReady.Reset();
            var waiting = Task.Run(() => request.Decide(MicrosoftAccountIssue.PasswordRequired, request.Token));
            Check(decisionReady.Wait(5000) && !waiting.IsCompleted);
            var decision = accounts.TakePrompt(request.Generation)!;
            Check(decision.Issue == MicrosoftAccountIssue.PasswordRequired && accounts.TakePrompt(request.Generation) == null);
            decision.Answer(false);
            decision.Answer(true);
            Check(waiting.GetAwaiter().GetResult() == false && !accounts.HasPendingDecision);
            var failure = new MicrosoftLoginFailure(MicrosoftLoginStage.Xsts, LoginFailureKind.Refused, 3);
            request.Fail(new Exception("private", failure));
        }
        accounts.PromptAvailable -= Pending;
        var failed = accounts.ReadSnapshot()!;
        Check(failed.Task.State == ApplicationTaskState.Failed && failed.Task.IsSettled);
        Check(!JsonConvert.SerializeObject(failed).Contains("private"));
        var notice = accounts.TakeFailure(failed.Generation);
        Check(notice?.Network is { Stage: MicrosoftLoginStage.Xsts, Attempts: 3 } &&
            accounts.TakeFailure(failed.Generation) == null);
    }

    private static void ShellRouting() {
        var session = new LauncherSession();
        var accounts = session.Accounts;
        var account = new AccountReference(AccountProvider.Microsoft, "private");
        var observer = new List<ShellKind>();
        session.ActiveShellChanged += observer.Add;
        using var pending = new ManualResetEventSlim();
        accounts.PromptAvailable += pending.Set;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        // Promotion, a failed replacement and returning in the other direction
        // all deliver the pending work to exactly one committed window.
        for (int index = 0; index < 20; index++) {
            var source = session.ActiveShell;
            var target = source == ShellKind.Modern ? ShellKind.Classic : ShellKind.Modern;
            bool commit = index % 3 != 1;
            var owner = commit ? target : source;
            var retired = commit ? source : target;
            using var request = accounts.Begin(account, stop.Token);
            long id = request.Generation;
            pending.Reset();
            Task<bool?> decision;
            using (var handoff = session.TrySwitch(target)!) {
                decision = Task.Run(() => request.Decide(MicrosoftAccountIssue.PasswordRequired, request.Token));
                Check(pending.Wait(5000) && session.IsSwitching && !decision.IsCompleted);
                Check(session.TakeAccountPrompt(source, id) == null && session.TakeAccountPrompt(target, id) == null);
                if (commit) handoff.Commit();
                Check(session.TakeAccountPrompt(owner, id) == null);
            }
            Check(observer.Last() == owner && !session.IsSwitching && session.TakeAccountPrompt(retired, id) == null);
            var prompt = session.TakeAccountPrompt(owner, id)!;
            Check(prompt.Issue == MicrosoftAccountIssue.PasswordRequired && session.TakeAccountPrompt(owner, id) == null);
            prompt.Answer(false);
            Check(decision.GetAwaiter().GetResult() == false);
            using (var rollback = session.TrySwitch(retired)!) {
                request.Fail(new MicrosoftLoginFailure(MicrosoftLoginStage.Xsts, LoginFailureKind.Timeout, 3));
                request.Dispose();
                Check(session.TakeAccountFailure(owner, id) == null && session.TakeAccountFailure(retired, id) == null);
            }
            Check(session.TakeAccountFailure(retired, id) == null &&
                session.TakeAccountFailure(owner, id)?.Network is { Stage: MicrosoftLoginStage.Xsts, Attempts: 3 } &&
                session.TakeAccountFailure(owner, id) == null && accounts.ReadSnapshot()!.Task.IsSettled);
        }
        Check(observer.Count == 40);
    }

    private static void Storage() {
        var accounts = new LauncherSession().Accounts;
        var input = new AccountReference(AccountProvider.Microsoft, "private");
        long captured = accounts.Generation;
        accounts.Change(() => {});
        Check(accounts.TryBegin(input, captured) == null);
        using (var request = accounts.Begin(input)) {
            try { request.Commit(() => throw new IOException("private")); }
            catch (IOException) { }
            Reject(() => request.Commit(() => throw new InvalidOperationException()));
        }
        var failed = accounts.ReadSnapshot()!;
        var errorNotice = accounts.TakeFailure(failed.Generation);
        Check(failed.Task.State == ApplicationTaskState.Failed && errorNotice != null &&
            !JsonConvert.SerializeObject(errorNotice).Contains("private"));
        using (var scoped = accounts.TryBegin(input, selectionBound: true)!) {
            accounts.InstanceSelectionChanged();
            Check(scoped.Token.IsCancellationRequested && accounts.IsBusy);
            Reject(() => scoped.Commit(() => throw new InvalidOperationException()));
        }
        using var current = accounts.Begin(input);
        accounts.InstanceSelectionChanged();
        try { accounts.Change(() => throw new IOException()); } catch (IOException) { }
        Check(!current.Token.IsCancellationRequested);
        current.Commit(() => Check(Monitor.IsEntered(accounts.SyncRoot)));
    }

    private static void Offline() {
        var accounts = new AccountRequests();
        var player = accounts.AuthorizeOffline("  TestPlayer ", new(20, 0, 3));
        Check(player.Uuid == OfflinePlayerUuid.GetDefault("TestPlayer") && player.Name == "TestPlayer");
        Check(!accounts.IsBusy && accounts.ReadSnapshot()?.Task is { IsSettled: true, Progress: 1, State: ApplicationTaskState.Succeeded });
        try {
            accounts.AuthorizeOffline("abc\"def", null);
            throw new Exception("Invalid offline name was accepted.");
        } catch (ArgumentException) {
            Check(accounts.ReadSnapshot()?.Task is { IsSettled: true, State: ApplicationTaskState.Failed });
        }
        using var stop = new CancellationTokenSource();
        accounts.Updated += () => {
            if (accounts.ReadSnapshot()?.Task.State == ApplicationTaskState.Running) stop.Cancel();
        };
        Reject(() => accounts.AuthorizeOffline("Canceled", null, stop.Token));
        Check(accounts.ReadSnapshot()?.Task is { IsSettled: true, State: ApplicationTaskState.CancellationRequested });
    }
}

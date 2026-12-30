// SPDX-License-Identifier: MPL-2.0
extern alias classic;
using System.Buffers.Binary;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using PCL;
using PCLLF.Agent.Core.Bridges;
using PCLLF.Agent.Core.Conversation;
using PCLLF.Agent.Core.Runtime;
using PCLLF.Agent.Core.Web;

namespace PCLLF.Native.Facade.Tests;

internal static class AgentPrivacyChecks
{
    internal static void CheckSettings(FixtureEnvironment environment)
    {
        var slot = Native.State(typeof(ModMinecraft), "_McInstanceSelected");
        var prior = slot.GetValue(null);
        try {
            var bridge = new LauncherAgentSettingsBridge();
            var tools = new PCLLF.Agent.Core.Tools.LauncherSettingsTools(bridge, new PCLLF.Agent.Core.Security.SessionScopedApprovalGate());
            slot.SetValue(null, null);
            var response = tools.SearchSettingsAsync("内存").GetAwaiter().GetResult();
            Native.Check(response.Contains("VersionRamType") && response.Contains("LaunchRamType") && response.Contains("\"needsInstance\":true"),
                "Mixed-scope search lost results.");
            var missing = tools.GetSettingsAsync(["LaunchRamType", "VersionRamType"]).GetAwaiter().GetResult();
            Native.Check(missing.Contains("\"ok\":false") && missing.Contains("LaunchRamType"), "Missing instance hid the global value.");
            var selected = BackupResourceChecks.Instance(Path.Combine(environment.Data, "versions", "test"));
            slot.SetValue(null, selected);
            BackupResourceChecks.Cache(selected, "VersionRamType", 1);
            var current = bridge.GetSettingAsync("VersionRamType").GetAwaiter().GetResult();
            Native.Check(Equals(current, 1), "Instance query did not use selected instance.");
            var result = tools.GetSettingsAsync(["VersionRamType"]).GetAwaiter().GetResult();
            Native.Check(result.Contains("\"VersionRamType\":1"), "Implicit instance was not resolved by settings_get.");
            var unknown = tools.GetSettingsAsync(["VersionRamType"], "missing-instance").GetAwaiter().GetResult();
            Native.Check(unknown.Contains("\"ok\":false"), "Unknown instance silently fell back to selected instance.");
            foreach (var item in PCLLF.Agent.Core.Settings.LauncherSettingsCatalog.Default.All) {
                Native.Check(Settings.Entries.TryGetValue(item.Key, out var setting) &&
                    (setting.Source == Settings.Sources.Instance) == (item.Scope == PCLLF.Agent.Core.Settings.LauncherSettingScope.Instance),
                    "Setting scope/name mismatch: " + item.Key);
            }
        } finally { slot.SetValue(null, prior); }
        environment.AssertNoForbiddenIo();
    }

    internal static void Run(FixtureEnvironment environment)
    {
        var saved = new LauncherAgentConfig {
            BaseUrl = "https://example.invalid/A/v1", ApiKey = "fake-key",
            WebSearchBackend = WebSearchBackendKind.Brave, WebSearchBaseUrl = "https://search.invalid/v1"
        };
        Native.Check(!saved.EnableSystemShellTools && !saved.EnableWebSearchTools && !saved.EnableHostedWebSearch,
            "System and web tools must require explicit activation.");
        Native.Check(saved.MatchesModel(saved.ProviderKind, saved.BaseUrl + "/") &&
            !saved.MatchesModel(saved.ProviderKind, "https://example.invalid/a/v1") &&
            !saved.MatchesModel(saved.ProviderKind, "https://other.invalid/A/v1") &&
            !saved.MatchesModel(saved.ProviderKind, "http://127.0.0.1:11434/v1") &&
            !saved.MatchesModel(AgentModelProviderKind.Anthropic, saved.BaseUrl), "Unexpected model credential reuse.");
        Native.Check(saved.MatchesSearch(saved.WebSearchBackend, saved.WebSearchBaseUrl) &&
            !saved.MatchesSearch(WebSearchBackendKind.Tavily, saved.WebSearchBaseUrl) &&
            !saved.MatchesSearch(saved.WebSearchBackend, "https://elsewhere.invalid/v1"), "Unexpected search credential reuse.");

        Native.Check(saved.SameRuntime(saved with { CachedModels = ["fixture"] }) &&
            !saved.SameRuntime(saved with { WebSearchApiKey = "changed" }) &&
            !saved.SameRuntime(saved with { EnableSystemShellTools = true }), "Tool permissions and keys must invalidate sessions.");
        var cache = Native.Field(typeof(AgentConfigurationStore), "_cached");
        var prior = cache.GetValue(LauncherAgentConfigStore.Storage);
        try {
            cache.SetValue(LauncherAgentConfigStore.Storage, saved);
            using var page = new GlassAgentSettingsPage(() => { });
            var modelKey = (System.Windows.Controls.PasswordBox)Native.Get(page, "_apiKeyBox")!;
            var searchKey = (System.Windows.Controls.PasswordBox)Native.Get(page, "_searchApiKeyBox")!;
            modelKey.Password = searchKey.Password = "fixture-only";
            ((System.Windows.Controls.TextBox)Native.Get(page, "_baseUrlBox")!).Text = "https://other.invalid/";
            Native.Check(modelKey.Password.Length == 0 && searchKey.Password.Length > 0, "Model endpoint retained a draft key.");
            ((System.Windows.Controls.TextBox)Native.Get(page, "_searchBaseUrlBox")!).Text = "https://search2.invalid/";
            Native.Check(searchKey.Password.Length == 0, "Search endpoint retained a draft key.");
        } finally { cache.SetValue(LauncherAgentConfigStore.Storage, prior); }
        string? priorProxy = Environment.GetEnvironmentVariable("HTTPS_PROXY");
        try {
            Environment.SetEnvironmentVariable("HTTPS_PROXY", "https://user:fixture-password@example.invalid");
            using var platform = new LauncherAgentPlatformBridge();
            var info = platform.GetSystemInfoAsync().GetAwaiter().GetResult();
            Native.Check(info.ProxySummary == "已配置代理", "System information exposed proxy details.");
        } finally { Environment.SetEnvironmentVariable("HTTPS_PROXY", priorProxy); }

        string path = Path.Combine(environment.Root, "fixture-chat.json");
        File.WriteAllText(path, """[{"Id":"first","Title":"private fixture","Messages":[{"Text":"hello from history"}]}]""");
        var migrated = LauncherAgentChatHistoryStore.ReadHistory(path, LauncherApplicationServices.Session.Platform.Credentials!, migrate: true);
        var encrypted = File.ReadAllText(path);
        Native.Check(migrated?.Single().Title == "private fixture" && !encrypted.Contains("private fixture") &&
            !encrypted.Contains("hello from history") && encrypted.StartsWith("PCLLF-CHAT-DPAPI-1:", StringComparison.Ordinal),
            "History migration failed to protect existing data.");
        var restored = LauncherAgentChatHistoryStore.ReadHistory(path, LauncherApplicationServices.Session.Platform.Credentials!, migrate: true);
        Native.Check(restored?.Single().Messages.Single().Text == "hello from history" &&
            File.ReadAllText(path) == encrypted, "Encrypted chat history did not round-trip.");
        File.WriteAllText(path, encrypted[..^8]);
        Native.Check(LauncherAgentChatHistoryStore.ReadHistory(path, LauncherApplicationServices.Session.Platform.Credentials!, migrate: true) is null &&
            File.ReadAllText(path) == encrypted[..^8], "Damaged history must not be replaced by an empty list.");
        CheckOrderedHistory(Path.Combine(environment.Root, "queued-history"));

        // #112: Model & Search API keys must be stored with Windows CurrentUser DPAPI, auto-migrate legacy keys,
        // preserve other settings if unreadable, and never re-read old values after explicit clearing.
        static void AssertCurrentUserDpapiProtected(string json, string propertyName, string expectedPlaintext, string expectedPurpose)
        {
            using var doc = JsonDocument.Parse(json);
            string? raw = doc.RootElement.GetProperty(propertyName).GetString();
            Native.Check(!string.IsNullOrEmpty(raw) && raw.StartsWith(AgentConfigurationStore.SecretDpapiPrefix, StringComparison.Ordinal),
                $"{propertyName} did not carry the CurrentUser DPAPI prefix.");
            byte[] protectedBytes = Convert.FromBase64String(raw![AgentConfigurationStore.SecretDpapiPrefix.Length..]);
            byte[] plainUtf8 = Encoding.UTF8.GetBytes(expectedPlaintext);
            Native.Check(protectedBytes.AsSpan().IndexOf(plainUtf8) < 0,
                $"{propertyName} raw DPAPI payload must not contain plaintext UTF-8 bytes.");
            byte[] entropy = Encoding.UTF8.GetBytes(expectedPurpose);
            byte[] recovered = ProtectedData.Unprotect(protectedBytes, entropy, DataProtectionScope.CurrentUser);
            Native.Check(Encoding.UTF8.GetString(recovered) == expectedPlaintext,
                $"{propertyName} did not decrypt with Windows CurrentUser DPAPI and expected entropy.");
            bool nullEntropyRejected = false;
            try { ProtectedData.Unprotect(protectedBytes, null, DataProtectionScope.CurrentUser); }
            catch (CryptographicException) { nullEntropyRejected = true; }
            Native.Check(nullEntropyRejected, $"{propertyName} unexpectedly decrypted without purpose entropy.");
            bool wrongEntropyRejected = false;
            try { ProtectedData.Unprotect(protectedBytes, Encoding.UTF8.GetBytes("wrong-purpose"), DataProtectionScope.CurrentUser); }
            catch (CryptographicException) { wrongEntropyRejected = true; }
            Native.Check(wrongEntropyRejected, $"{propertyName} unexpectedly decrypted with wrong purpose entropy.");
        }

        string cfgPath = Path.Combine(environment.Root, "agent-config-dpapi.json");
        var dpapiCfg = saved with { ModelId = "deepseek-chat", ApiKey = "placeholder-model-key", WebSearchApiKey = "placeholder-search-key" };
        LauncherAgentConfigStore.Storage.SaveToFile(cfgPath, dpapiCfg);
        string cfgJson = File.ReadAllText(cfgPath);
        Native.Check(!cfgJson.Contains("placeholder-model-key") && !cfgJson.Contains("placeholder-search-key") &&
            cfgJson.Contains(AgentConfigurationStore.SecretDpapiPrefix, StringComparison.Ordinal),
            "Agent API keys were not stored with CurrentUser DPAPI protection.");
        AssertCurrentUserDpapiProtected(cfgJson, "EncryptedApiKey", "placeholder-model-key", "PCL-Living-Fork-Agent-ModelKey-v1");
        AssertCurrentUserDpapiProtected(cfgJson, "EncryptedWebSearchApiKey", "placeholder-search-key", "PCL-Living-Fork-Agent-SearchKey-v1");
        var loadedDpapi = LauncherAgentConfigStore.Storage.LoadFromFile(cfgPath, migrate: true);
        Native.Check(loadedDpapi.ApiKey == "placeholder-model-key" && loadedDpapi.WebSearchApiKey == "placeholder-search-key" &&
            !loadedDpapi.ModelKeyNeedsReentry && !loadedDpapi.SearchKeyNeedsReentry,
            "DPAPI Agent API keys did not round-trip.");

        // Legacy device-key ciphertext migrates cleanly on load without resetting other settings.
        string legacyKey = "PCL-Agent-" + ModBase.Identify;
        string legacyModelCipher = PCLCS.LegacySettingsCrypto.Encrypt("legacy-model-secret", legacyKey);
        string legacySearchCipher = PCLCS.LegacySettingsCrypto.Encrypt("legacy-search-secret", legacyKey);
        string legacyJson = $$"""
            {
              "Enabled": true,
              "BaseUrl": "https://example.invalid/legacy/v1",
              "ModelId": "legacy-model-id",
              "EncryptedApiKey": "{{legacyModelCipher}}",
              "EncryptedWebSearchApiKey": "{{legacySearchCipher}}"
            }
            """;
        File.WriteAllText(cfgPath, legacyJson);
        var migratedCfg = LauncherAgentConfigStore.Storage.LoadFromFile(cfgPath, migrate: true);
        string afterMigrateJson = File.ReadAllText(cfgPath);
        Native.Check(migratedCfg.Enabled && migratedCfg.ModelId == "legacy-model-id" &&
            migratedCfg.ApiKey == "legacy-model-secret" && migratedCfg.WebSearchApiKey == "legacy-search-secret" &&
            afterMigrateJson.Contains(AgentConfigurationStore.SecretDpapiPrefix, StringComparison.Ordinal) &&
            !afterMigrateJson.Contains(legacyModelCipher, StringComparison.Ordinal) &&
            !afterMigrateJson.Contains(legacySearchCipher, StringComparison.Ordinal),
            "Legacy Agent API keys did not auto-migrate to CurrentUser DPAPI.");
        AssertCurrentUserDpapiProtected(afterMigrateJson, "EncryptedApiKey", "legacy-model-secret", "PCL-Living-Fork-Agent-ModelKey-v1");
        AssertCurrentUserDpapiProtected(afterMigrateJson, "EncryptedWebSearchApiKey", "legacy-search-secret", "PCL-Living-Fork-Agent-SearchKey-v1");

        // Unreadable DPAPI key flags re-entry without wiping other settings or losing sibling unreadable raw values on unrelated saves.
        string badDpapiJson = """
            {
              "Enabled": true,
              "BaseUrl": "https://example.invalid/keep/v1",
              "ModelId": "keep-this-model",
              "EncryptedApiKey": "PCLLF-AGENT-DPAPI-1:AAAA",
              "EncryptedWebSearchApiKey": "PCLLF-AGENT-DPAPI-1:BBBB"
            }
            """;
        File.WriteAllText(cfgPath, badDpapiJson);
        var unreadableCfg = LauncherAgentConfigStore.Storage.LoadFromFile(cfgPath, migrate: true);
        Native.Check(unreadableCfg.Enabled && unreadableCfg.ModelId == "keep-this-model" &&
            unreadableCfg.BaseUrl == "https://example.invalid/keep/v1" &&
            unreadableCfg.ApiKey == "" && unreadableCfg.WebSearchApiKey == "" &&
            unreadableCfg.ModelKeyNeedsReentry && unreadableCfg.SearchKeyNeedsReentry,
            "Unreadable DPAPI keys reset other settings or failed to flag re-entry.");

        // Unrelated save preserves both unreadable keys; replacing one preserves the sibling unreadable key.
        LauncherAgentConfigStore.Storage.SaveToFile(cfgPath, unreadableCfg with { ModelId = "edited-model", ApiKey = "fresh-model-key", ModelKeyNeedsReentry = false, UnreadableApiKeyRaw = null });
        var afterPartialFix = LauncherAgentConfigStore.Storage.LoadFromFile(cfgPath, migrate: true);
        Native.Check(afterPartialFix.ModelId == "edited-model" && afterPartialFix.ApiKey == "fresh-model-key" &&
            !afterPartialFix.ModelKeyNeedsReentry && afterPartialFix.SearchKeyNeedsReentry &&
            File.ReadAllText(cfgPath).Contains("PCLLF-AGENT-DPAPI-1:BBBB", StringComparison.Ordinal),
            "Saving one key wiped the sibling unreadable key.");

        // Explicit clearing writes empty keys (clearing unreadable state too) and never reads back old values.
        LauncherAgentConfigStore.Storage.SaveToFile(cfgPath, afterPartialFix with
        {
            ApiKey = "",
            ModelKeyNeedsReentry = false,
            UnreadableApiKeyRaw = null,
            WebSearchApiKey = "",
            SearchKeyNeedsReentry = false,
            UnreadableWebSearchApiKeyRaw = null
        });
        var clearedCfg = LauncherAgentConfigStore.Storage.LoadFromFile(cfgPath, migrate: true);
        Native.Check(clearedCfg.ApiKey == "" && clearedCfg.WebSearchApiKey == "" &&
            !clearedCfg.ModelKeyNeedsReentry && !clearedCfg.SearchKeyNeedsReentry,
            "Cleared Agent API keys were not persisted as empty.");

        // #114: LivingAgent skin-site sign-in must prompt cross-origin confirmation when resolved host or port changes.
        foreach ((string targetEndpoint, bool expectPrompt, bool approve) in new[]
        {
            ("https://auth.example.invalid/api/yggdrasil", false, true),
            ("https://other.example.invalid/api/yggdrasil", true, false),
            ("https://auth.example.invalid:8443/api/yggdrasil", true, false),
            ("https://other.example.invalid/api/yggdrasil", true, true)
        })
        {
            int promptCount = 0, postCount = 0, persistCount = 0;
            Uri? observedOriginal = null, observedDestination = null, observedPostUri = null;
            using var handler = new DelegatingMockHandler(req =>
            {
                if (req.Method == System.Net.Http.HttpMethod.Post)
                {
                    postCount++;
                    observedPostUri = req.RequestUri;
                    return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                    {
                        Content = new System.Net.Http.StringContent("""{"accessToken":"tok","clientToken":"cli","availableProfiles":[{"id":"1","name":"Steve"}]}""")
                    };
                }
                var resp = new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new System.Net.Http.StringContent("""{"meta":{"serverName":"MockSite"}}""")
                };
                if (req.RequestUri?.AbsoluteUri == "https://auth.example.invalid/api/yggdrasil" && targetEndpoint != "https://auth.example.invalid/api/yggdrasil")
                    resp.Headers.Add("X-Authlib-Injector-API-Location", targetEndpoint);
                return resp;
            });
            using var client = new System.Net.Http.HttpClient(handler);
            var bridge = new LauncherAgentAccountBridge(
                promptSkinSiteCredentials: (_, _) => ("tester", "fixture-pass"),
                approveSkinSiteCrossOrigin: (orig, dest) => { promptCount++; observedOriginal = orig; observedDestination = dest; return approve; },
                skinSiteHttpClient: client,
                persistSkinSiteAccount: (_, _, _, _, _) => persistCount++);
            var res = bridge.ManageSkinSiteAsync("signin", "MockSite", "https://auth.example.invalid/api/yggdrasil").GetAwaiter().GetResult();
            Native.Check(promptCount == (expectPrompt ? 1 : 0), "Cross-origin skin-site confirmation mismatch for " + targetEndpoint);
            if (expectPrompt)
            {
                Native.Check(observedOriginal?.AbsoluteUri == "https://auth.example.invalid/api/yggdrasil" &&
                    observedDestination?.AbsoluteUri == targetEndpoint,
                    "Cross-origin confirmation callback received unexpected URIs for " + targetEndpoint);
            }
            Native.Check(res.Success == approve && postCount == (approve ? 1 : 0) && persistCount == (approve ? 1 : 0),
                "Declined cross-origin skin-site sign-in must neither POST credentials nor persist account.");
            if (approve)
            {
                Native.Check(observedPostUri?.AbsoluteUri == targetEndpoint + "/authserver/authenticate",
                    "Credential POST targeted unexpected URI: " + observedPostUri?.AbsoluteUri);
            }
        }

        // #114: Confirmation callback exception must fail closed without posting credentials.
        {
            int postCount = 0, persistCount = 0;
            using var handler = new DelegatingMockHandler(req =>
            {
                if (req.Method == System.Net.Http.HttpMethod.Post) postCount++;
                var resp = new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new System.Net.Http.StringContent("""{"meta":{"serverName":"MockSite"}}""")
                };
                if (req.RequestUri?.AbsoluteUri == "https://auth.example.invalid/api/yggdrasil")
                    resp.Headers.Add("X-Authlib-Injector-API-Location", "https://other.example.invalid/api/yggdrasil");
                return resp;
            });
            using var client = new System.Net.Http.HttpClient(handler);
            var bridge = new LauncherAgentAccountBridge(
                promptSkinSiteCredentials: (_, _) => ("tester", "fixture-pass"),
                approveSkinSiteCrossOrigin: (_, _) => throw new InvalidOperationException("No modal host"),
                skinSiteHttpClient: client,
                persistSkinSiteAccount: (_, _, _, _, _) => persistCount++);
            var res = bridge.ManageSkinSiteAsync("signin", "MockSite", "https://auth.example.invalid/api/yggdrasil").GetAwaiter().GetResult();
            Native.Check(!res.Success && postCount == 0 && persistCount == 0,
                "Cross-origin confirmation failure must fail closed without sending credentials.");
        }

        // #114: Default UI cross-origin confirmation path (no injected callback) must fail closed without a modal host.
        {
            Native.Check(!AgentUi.HasModalHost, "agent-privacy fixture should run without an active modal host.");
            int postCount = 0, persistCount = 0;
            using var handler = new DelegatingMockHandler(req =>
            {
                if (req.Method == System.Net.Http.HttpMethod.Post) postCount++;
                var resp = new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new System.Net.Http.StringContent("""{"meta":{"serverName":"MockSite"}}""")
                };
                if (req.RequestUri?.AbsoluteUri == "https://auth.example.invalid/api/yggdrasil")
                    resp.Headers.Add("X-Authlib-Injector-API-Location", "https://other.example.invalid/api/yggdrasil");
                return resp;
            });
            using var client = new System.Net.Http.HttpClient(handler);
            var bridge = new LauncherAgentAccountBridge(
                promptSkinSiteCredentials: (_, _) => ("tester", "fixture-pass"),
                skinSiteHttpClient: client,
                persistSkinSiteAccount: (_, _, _, _, _) => persistCount++);
            var defaultTask = bridge.ManageSkinSiteAsync("signin", "MockSite", "https://auth.example.invalid/api/yggdrasil");
            VisualAssetChecks.Pump(() => defaultTask.IsCompleted, "default cross-origin confirmation");
            var res = defaultTask.GetAwaiter().GetResult();
            Native.Check(!res.Success && postCount == 0 && persistCount == 0,
                "Default cross-origin confirmation path must fail closed without modal host.");
        }

        CheckSkinSiteCancellation(environment);

        // Workspace bridge: junction/symlink physical path matching & EnvironmentHistory coverage enforcement.
        CheckWorkspaceBridgeSafeguards(environment);

        environment.AssertNoForbiddenIo();
    }

    internal static void CheckSkinSiteCancellation(FixtureEnvironment environment)
    {
        const string endpoint = "https://auth.example.invalid/api/yggdrasil";
        foreach (bool useClassic in new[] { false, true })
        foreach (string stage in new[] { "prompt", "resolve", "approval", "authenticate", "response" })
        {
            using var cancel = new CancellationTokenSource();
            int getCount = 0, postCount = 0, persistCount = 0;
            using var handler = new DelegatingMockHandler(request =>
            {
                if (request.Method == HttpMethod.Get)
                {
                    getCount++;
                    if (stage == "resolve") cancel.Cancel();
                    var meta = new HttpResponseMessage { Content = new StringContent("""{"meta":{"serverName":"MockSite"}}""") };
                    if (stage == "approval" && request.RequestUri?.AbsoluteUri == endpoint)
                        meta.Headers.Add("X-Authlib-Injector-API-Location", "https://other.example.invalid/api/yggdrasil");
                    return meta;
                }
                postCount++;
                if (stage == "authenticate") cancel.Cancel();
                HttpResponseMessage reply = stage == "response" ? new CancelOnDisposeResponse(cancel) : new HttpResponseMessage();
                reply.Content = new StringContent("""{"accessToken":"tok","clientToken":"cli","availableProfiles":[{"id":"1","name":"Steve"}]}""");
                return reply;
            });
            using var client = new HttpClient(handler);
            (string?, string?) Prompt(string name, string address)
            {
                if (stage == "prompt") cancel.Cancel();
                return ("tester", "fixture-pass");
            }
            bool Approve(Uri from, Uri to) { cancel.Cancel(); return true; }
            ILauncherAccountBridge bridge = useClassic
                ? new classic::PCL.LauncherAgentAccountBridge(Prompt, Approve, client, (_, _, _, _, _) => persistCount++)
                : new LauncherAgentAccountBridge(Prompt, Approve, client, (_, _, _, _, _) => persistCount++);
            string context = (useClassic ? "Classic " : "Modern ") + stage;
            var task = bridge.ManageSkinSiteAsync("signin", "MockSite", endpoint, cancel.Token);
            VisualAssetChecks.Pump(() => task.IsCompleted, "Cancel skin-site sign-in at " + context);
            Native.Check(task.IsCanceled && persistCount == 0 &&
                getCount == (stage == "prompt" ? 0 : stage == "approval" ? 2 : 1) &&
                postCount == (stage is "authenticate" or "response" ? 1 : 0),
                "Canceled skin-site sign-in continued after " + context);
            if (stage is "resolve" or "authenticate")
                Native.Check(handler.RequestToken.IsCancellationRequested, "Cancellation did not reach HTTP at " + context);
        }
        environment.AssertNoForbiddenIo();
    }

    private static void CheckOrderedHistory(string root)
    {
        static T Finish<T>(Task<T> task) => task.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
        var history = new LauncherAgentChatHistoryStore(root, LauncherApplicationServices.Session.Platform.Credentials!);
        var reopened = new LauncherAgentChatHistoryStore(Path.Combine(root, "."), LauncherApplicationServices.Session.Platform.Credentials!);
        string path = Path.Combine(root, "chat-history.json");
        var message = new AgentChatMessageRecord {
            Text = "private message", ToolSummaries = ["first tool"],
            Actions = [new() { Progress = "first step", State = AgentActionState.Running }],
            Attachments = [new() { Name = "first.txt", ThumbnailBase64 = "fixture" }]
        };
        var thread = new AgentChatThreadRecord { Id = "Example", Title = "draft", Messages = [message] };
        var first = history.SaveThreadAsync(thread);
        var opening = reopened.LoadAllAsync();
        message.Text = "completed";
        message.ToolSummaries.Clear();
        message.Actions[0].State = AgentActionState.Completed;
        message.Attachments[0].Name = "changed.txt";
        thread.Messages.Add(new() { Role = "assistant", Text = "reply" });
        var last = history.SaveThreadAsync(thread);
        var earlier = Finish(opening).Single();
        var original = earlier.Messages.Single();
        Native.Check(Finish(first) && Finish(last) && original.Text == "private message" &&
            original.ToolSummaries.Single() == "first tool" && original.Actions.Single().State == AgentActionState.Running &&
            original.Attachments.Single().Name == "first.txt", "Queued chat data changed with the live view.");

        earlier.Title = "private title";
        earlier.TitleAutoNamed = true;
        var naming = reopened.SaveTitleAsync(earlier);
        earlier.Title = "later edit";
        var latest = history.LoadAll().Single();
        Native.Check(Finish(naming) && latest.Title == "private title" && latest.TitleAutoNamed &&
            latest.UpdatedAt == thread.UpdatedAt && latest.Messages.Count == 2 &&
            latest.Messages[0].Text == "completed" && latest.Messages[1].Text == "reply",
            "Late title overwrote newer messages or moved the conversation.");
        string encrypted = File.ReadAllText(path);
        Native.Check(encrypted.StartsWith("PCLLF-CHAT-DPAPI-1:", StringComparison.Ordinal) &&
            !encrypted.Contains("private title") && !encrypted.Contains("completed"), "Queued save exposed chat data.");

        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read)) {
            Native.Check(!Finish(history.DeleteThreadAsync(thread.Id)) && File.ReadAllText(path) == encrypted,
                "Failed chat replacement discarded the current archive.");
            try {
                reopened.ClearAllAsync().WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
                throw new InvalidOperationException("Clear silently succeeded on a locked archive.");
            } catch (IOException) { }
        }
        Native.Check(Finish(history.SaveThreadAsync(latest)), "A failed clear invalidated the live chat or stopped the queue.");
        var deletion = reopened.DeleteThreadAsync("EXAMPLE");
        var stale = history.SaveThreadAsync(thread);
        Native.Check(Finish(deletion) && !Finish(stale) && !Finish(history.SaveTitleAsync(earlier)) &&
            reopened.LoadAll().Count == 0, "Deleted conversation reappeared after a late reply or title.");

        var active = new AgentChatThreadRecord { Id = thread.Id, Title = "different conversation" };
        var saving = history.SaveThreadAsync(active);
        var clearing = reopened.ClearAllAsync();
        var afterClear = history.SaveThreadAsync(active);
        history.FlushAsync().WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
        Native.Check(Finish(saving) && clearing.IsCompletedSuccessfully && !Finish(afterClear) &&
            !Finish(history.SaveTitleAsync(active)) && !File.Exists(path), "Late write recreated cleared history.");
        var fresh = new AgentChatThreadRecord { Id = thread.Id, Title = "after clear" };
        history.SaveThread(fresh);
        Native.Check(!Finish(reopened.SaveTitleAsync(earlier)) && reopened.LoadAll().Single().Title == "after clear",
            "An old view renamed a new conversation with the same ID.");

        var reply = new AgentChatMessageRecord { Role = "assistant" };
        fresh.Messages.Add(reply);
        var closing = history.SaveThreadAsync(fresh, interruptedStatus: "stopped");
        SimulateExit(closing);
        Native.Check(reply.Text == "" &&
            reopened.LoadAll().Single().Messages.Single().Text == "stopped",
            "Exit lost the last queued save or recovery text leaked into the live thread.");

        string beforeTools = File.ReadAllText(path);
        reply.Text = "private streaming draft";
        reply.Actions.Add(new() { Tool = "fs_read", Started = 10, State = AgentActionState.Running });
        history.StageInterruptedTurn(fresh, 20, "stopped");
        reply.Actions[0].State = AgentActionState.Completed;
        reply.Actions[0].DurationMs = 65;
        reply.Actions.Add(new() { State = AgentActionState.Denied, DurationMs = 7 });
        reply.Actions.Add(new() { State = AgentActionState.Approval, Started = 90 });
        history.StageInterruptedTurn(fresh, 120, "stopped");
        reply.Actions[0].Target = "later mutation";
        history.FlushAsync().WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
        Native.Check(File.ReadAllText(path) == beforeTools, "Tool updates rewrote the archive before exit.");
        SimulateExit(closing);
        var recovered = reopened.LoadAll().Single().Messages.Single();
        Native.Check(recovered.Text == "stopped" && recovered.ElapsedMs >= 120 &&
            recovered.Actions.Count == 3 && recovered.Actions[0] is { State: AgentActionState.Completed, DurationMs: 65, Target: "" } &&
            recovered.Actions[1] is { State: AgentActionState.Denied, DurationMs: 7 } &&
            recovered.Actions[2].State == AgentActionState.Interrupted && recovered.Actions[2].DurationMs == recovered.ElapsedMs - 90 &&
            reply.Actions[2].State == AgentActionState.Approval, "Interrupted tool progress was stale or exposed an unfinished draft.");
        history.StageInterruptedTurn(fresh, 150, "stopped");
        reply.Text = "final answer";
        reply.Actions.Clear();
        SimulateExit(history.SaveThreadAsync(fresh));
        Native.Check(reopened.LoadAll().Single().Messages.Single() is { Text: "final answer", Actions.Count: 0 },
            "An older checkpoint replaced the completed turn.");

        string damaged = encrypted[..^8];
        File.WriteAllText(path, damaged);
        Native.Check(!Finish(history.SaveThreadAsync(fresh)) && !Finish(reopened.DeleteThreadAsync(fresh.Id)) &&
            File.ReadAllText(path) == damaged, "Queued mutation replaced an unreadable archive.");
        foreach (string malformed in new[] {
            """[{"Messages":null}]""", """[{"Messages":[null]}]""",
            """[{"Messages":[{"ToolSummaries":null}]}]""", """[{"Messages":[{"ToolSummaries":[null]}]}]""",
            """[{"Messages":[{"Actions":null}]}]""", """[{"Messages":[{"Actions":[null]}]}]""",
            """[{"Messages":[{"Attachments":null}]}]""", """[{"Messages":[{"Attachments":[null]}]}]"""
        }) {
            File.WriteAllText(path, malformed);
            Native.Check(LauncherAgentChatHistoryStore.ReadHistory(path, LauncherApplicationServices.Session.Platform.Credentials!, migrate: true) == null &&
                !Finish(history.SaveThreadAsync(fresh)) && File.ReadAllText(path) == malformed,
                "Malformed collections were migrated or replaced.");
            File.WriteAllText(path, encrypted);
            var invalid = JsonSerializer.Deserialize<List<AgentChatThreadRecord>>(malformed,
                new JsonSerializerOptions { RespectNullableAnnotations = false })!.Single();
            Native.Check(!Finish(history.SaveThreadAsync(invalid)) && File.ReadAllText(path) == encrypted,
                "An invalid live snapshot crashed the sender or replaced readable history.");
        }
        history.ClearAll();
    }

    private static void SimulateExit(Task<bool> saving)
    {
        bool flushed = false, wouldExit = false;
        PCLCS.Startup.LegacyMainTermination.EndProgramForce(0, new PCLCS.Startup.LegacyMainTerminationHost {
            MarkEnding = () => { }, DisableAnimations = () => { }, SaveAll = () => { }, DescribeCode = _ => "fixture",
            FlushLog = () => flushed = saving.IsCompletedSuccessfully && saving.Result,
            Kill = () => wouldExit = true
        });
        Native.Check(flushed && wouldExit, "The last submitted save was not drained before log flush.");
    }

    // Cancel after the valid reply has been fully read, before the bridge can publish the account.
    private sealed class CancelOnDisposeResponse(CancellationTokenSource cancel) : HttpResponseMessage
    {
        protected override void Dispose(bool disposing)
        {
            if (disposing) cancel.Cancel();
            base.Dispose(disposing);
        }
    }

    private static void CheckWorkspaceBridgeSafeguards(FixtureEnvironment environment)
    {
        var selectedSlot = Native.State(typeof(ModMinecraft), "_McInstanceSelected");
        var priorSelected = selectedSlot.GetValue(null);
        var historyRootProp = Native.Property(Native.Type("PCL.EnvironmentHistory"), "TestRoot");
        var priorHistoryRoot = historyRootProp.GetValue(null);
        string wsRoot = Path.Combine(environment.Data, "agent-ws-safeguards");
        string realBase = Path.Combine(wsRoot, "real");
        string linkBase = Path.Combine(wsRoot, "link");
        Directory.CreateDirectory(realBase);
        bool junctionCreated = false;
        try
        {
            historyRootProp.SetValue(null, Path.Combine(wsRoot, "history"));
            CreateDirectoryJunction(linkBase, realBase);
            junctionCreated = true;

            string linkedInstFolder = Path.Combine(linkBase, "versions", "LinkedPack");
            ModMinecraft.McInstance linkedInst = EnvironmentHistoryChecks.Instance(linkedInstFolder, "1.20.1");
            selectedSlot.SetValue(null, linkedInst);

            string physConfig = Path.Combine(realBase, "versions", "LinkedPack", "config", "sodium.toml");
            Directory.CreateDirectory(Path.GetDirectoryName(physConfig)!);
            File.WriteAllText(physConfig, "fps=120");

            Native.Check(ReferenceEquals(LauncherAgentWorkspaceBridge.FindOwningInstance(physConfig), linkedInst),
                "Physical target path for junction-rooted instance must resolve owning instance.");
            var wsBridge = new LauncherAgentWorkspaceBridge();
            bool acquired = wsBridge.TryAcquireInstanceWriteLock(physConfig, "junction lock check", out IDisposable? lease, out string? lockedName);
            Native.Check(acquired && lease is not null && lockedName is null,
                "TryAcquireInstanceWriteLock must acquire a real lease for junction-resolved physical path.");
            try
            {
                Native.Check(wsBridge.IsPathInLockedInstance(physConfig, out string? heldName) && heldName == linkedInst.Name,
                    "IsPathInLockedInstance must detect active lock through physical path.");
                bool duplicate = wsBridge.TryAcquireInstanceWriteLock(Path.Combine(linkedInstFolder, "config", "sodium.toml"), "duplicate", out IDisposable? secondLease, out string? secondLocked);
                Native.Check(!duplicate && secondLease is null && secondLocked == linkedInst.Name,
                    "Second concurrent lock acquisition through logical path must be rejected.");
            }
            finally
            {
                lease?.Dispose();
            }

            // Restore-point coverage: files outside EnvironmentHistory scope must return Failed, covered files return Created.
            string covFolder = Path.Combine(wsRoot, "cov", "versions", "CovPack");
            ModMinecraft.McInstance covInst = EnvironmentHistoryChecks.Instance(covFolder, "1.20.1");
            EnvironmentHistoryChecks.Put(Path.Combine(covFolder, "CovPack.jar"), "client");
            EnvironmentHistoryChecks.Put(Path.Combine(covFolder, "config", "sodium.toml"), "fps=120");
            EnvironmentHistoryChecks.Put(Path.Combine(covFolder, "saves", "World1", "level.dat"), "world-data");
            EnvironmentHistoryChecks.Put(Path.Combine(covFolder, "logs", "latest.log"), "log-data");
            EnvironmentHistoryChecks.Put(Path.Combine(covFolder, "config", "xaero", "waypoints.txt"), "wp-data");
            selectedSlot.SetValue(null, covInst);

            foreach (string uncovered in new[]
            {
                Path.Combine(covFolder, "saves", "World1", "level.dat"),
                Path.Combine(covFolder, "logs", "latest.log"),
                Path.Combine(covFolder, "config", "xaero", "waypoints.txt")
            })
            {
                LauncherRestorePointOutcome uncoveredRes = wsBridge.EnsureRestorePointDetailedAsync(uncovered, "uncovered check").GetAwaiter().GetResult();
                Native.Check(uncoveredRes.Status == LauncherRestorePointStatus.Failed && uncoveredRes.InstanceName == covInst.Name,
                    $"Target outside EnvironmentHistory coverage must fail closed rather than report Created/NotApplicable: {uncovered}");
            }

            LauncherRestorePointOutcome coveredRes = wsBridge.EnsureRestorePointDetailedAsync(
                Path.Combine(covFolder, "config", "sodium.toml"), "covered existing check").GetAwaiter().GetResult();
            Native.Check(coveredRes.Status == LauncherRestorePointStatus.Created && coveredRes.RestorePoint is not null &&
                !string.IsNullOrWhiteSpace(coveredRes.RestorePoint.Id),
                "Covered existing config file must create a verified EnvironmentHistory restore point.");

            LauncherRestorePointOutcome coveredNewRes = wsBridge.EnsureRestorePointDetailedAsync(
                Path.Combine(covFolder, "config", "brand-new.toml"), "covered create check").GetAwaiter().GetResult();
            Native.Check(coveredNewRes.Status == LauncherRestorePointStatus.Failed && coveredNewRes.RestorePoint is null,
                "An absent file has no restorable entry and must require separate consent.");
        }
        finally
        {
            selectedSlot.SetValue(null, priorSelected);
            historyRootProp.SetValue(null, priorHistoryRoot);
            if (junctionCreated && Directory.Exists(linkBase))
            {
                try { Directory.Delete(linkBase, recursive: false); } catch { }
            }
        }
    }

    private static void CreateDirectoryJunction(string link, string target)
    {
        Directory.CreateDirectory(link);
        string full = Path.GetFullPath(target);
        string substitute = full.StartsWith("\\\\", StringComparison.Ordinal) ? "\\??\\UNC\\" + full[2..] : "\\??\\" + full;
        byte[] name = Encoding.Unicode.GetBytes(substitute);
        byte[] print = Encoding.Unicode.GetBytes(full);
        byte[] data = new byte[16 + name.Length + 2 + print.Length + 2];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 0xA0000003);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), checked((ushort)(data.Length - 8)));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(10), checked((ushort)name.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(12), checked((ushort)(name.Length + 2)));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(14), checked((ushort)print.Length));
        name.CopyTo(data, 16);
        print.CopyTo(data, 16 + name.Length + 2);
        using SafeFileHandle handle = CreateFileW(link, 0x40000000, 0, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        Native.Check(!handle.IsInvalid && DeviceIoControl(handle, 0x000900A4, data, data.Length, IntPtr.Zero, 0, out _, IntPtr.Zero),
            "Failed to create NTFS directory junction fixture.");
        Native.Check((File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0,
            "Directory junction fixture is not a reparse point.");
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input, int inputBytes, IntPtr output, int outputBytes, out int returned, IntPtr overlapped);

    private sealed class DelegatingMockHandler(Func<System.Net.Http.HttpRequestMessage, System.Net.Http.HttpResponseMessage> responder)
        : System.Net.Http.HttpMessageHandler
    {
        internal CancellationToken RequestToken { get; private set; }
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
            System.Net.Http.HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestToken = cancellationToken;
            return Task.FromResult(responder(request));
        }
    }
}

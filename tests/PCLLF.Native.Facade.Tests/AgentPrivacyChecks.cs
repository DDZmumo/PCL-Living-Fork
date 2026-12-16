// SPDX-License-Identifier: MPL-2.0
using PCL;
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
        var cache = Native.Field(typeof(LauncherAgentConfigStore), "_cached");
        var prior = cache.GetValue(null);
        try {
            cache.SetValue(null, saved);
            var page = new GlassAgentSettingsPage(() => { });
            var modelKey = (System.Windows.Controls.PasswordBox)Native.Get(page, "_apiKeyBox")!;
            var searchKey = (System.Windows.Controls.PasswordBox)Native.Get(page, "_searchApiKeyBox")!;
            modelKey.Password = searchKey.Password = "fixture-only";
            ((System.Windows.Controls.TextBox)Native.Get(page, "_baseUrlBox")!).Text = "https://other.invalid/";
            Native.Check(modelKey.Password.Length == 0 && searchKey.Password.Length > 0, "Model endpoint retained a draft key.");
            ((System.Windows.Controls.TextBox)Native.Get(page, "_searchBaseUrlBox")!).Text = "https://search2.invalid/";
            Native.Check(searchKey.Password.Length == 0, "Search endpoint retained a draft key.");
        } finally { cache.SetValue(null, prior); }
        string? priorProxy = Environment.GetEnvironmentVariable("HTTPS_PROXY");
        try {
            Environment.SetEnvironmentVariable("HTTPS_PROXY", "https://user:fixture-password@example.invalid");
            using var platform = new LauncherAgentPlatformBridge();
            var info = platform.GetSystemInfoAsync().GetAwaiter().GetResult();
            Native.Check(info.ProxySummary == "已配置代理", "System information exposed proxy details.");
        } finally { Environment.SetEnvironmentVariable("HTTPS_PROXY", priorProxy); }

        string path = Path.Combine(environment.Root, "fixture-chat.json");
        File.WriteAllText(path, """[{"Id":"first","Title":"private fixture","Messages":[{"Text":"hello from history"}]}]""");
        var migrated = LauncherAgentChatHistoryStore.ReadHistory(path, migrate: true);
        var encrypted = File.ReadAllText(path);
        Native.Check(migrated?.Single().Title == "private fixture" && !encrypted.Contains("private fixture") &&
            !encrypted.Contains("hello from history") && encrypted.StartsWith("PCLLF-CHAT-DPAPI-1:", StringComparison.Ordinal),
            "History migration failed to protect existing data.");
        var restored = LauncherAgentChatHistoryStore.ReadHistory(path, migrate: true);
        Native.Check(restored?.Single().Messages.Single().Text == "hello from history" &&
            File.ReadAllText(path) == encrypted, "Encrypted chat history did not round-trip.");
        File.WriteAllText(path, encrypted[..^8]);
        Native.Check(LauncherAgentChatHistoryStore.ReadHistory(path, migrate: true) is null &&
            File.ReadAllText(path) == encrypted[..^8], "Damaged history must not be replaced by an empty list.");

        // #112: Model & Search API keys must be stored with Windows CurrentUser DPAPI, auto-migrate legacy keys,
        // preserve other settings if unreadable, and never re-read old values after explicit clearing.
        string cfgPath = Path.Combine(environment.Root, "agent-config-dpapi.json");
        var dpapiCfg = saved with { ModelId = "deepseek-chat", ApiKey = "placeholder-model-key", WebSearchApiKey = "placeholder-search-key" };
        LauncherAgentConfigStore.SaveToFile(cfgPath, dpapiCfg);
        string cfgJson = File.ReadAllText(cfgPath);
        Native.Check(!cfgJson.Contains("placeholder-model-key") && !cfgJson.Contains("placeholder-search-key") &&
            cfgJson.Contains(LauncherAgentConfigStore.SecretDpapiPrefix, StringComparison.Ordinal),
            "Agent API keys were not stored with CurrentUser DPAPI protection.");
        var loadedDpapi = LauncherAgentConfigStore.LoadFromFile(cfgPath, migrate: true);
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
        var migratedCfg = LauncherAgentConfigStore.LoadFromFile(cfgPath, migrate: true);
        string afterMigrateJson = File.ReadAllText(cfgPath);
        Native.Check(migratedCfg.Enabled && migratedCfg.ModelId == "legacy-model-id" &&
            migratedCfg.ApiKey == "legacy-model-secret" && migratedCfg.WebSearchApiKey == "legacy-search-secret" &&
            afterMigrateJson.Contains(LauncherAgentConfigStore.SecretDpapiPrefix, StringComparison.Ordinal) &&
            !afterMigrateJson.Contains(legacyModelCipher, StringComparison.Ordinal),
            "Legacy Agent API keys did not auto-migrate to CurrentUser DPAPI.");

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
        var unreadableCfg = LauncherAgentConfigStore.LoadFromFile(cfgPath, migrate: true);
        Native.Check(unreadableCfg.Enabled && unreadableCfg.ModelId == "keep-this-model" &&
            unreadableCfg.BaseUrl == "https://example.invalid/keep/v1" &&
            unreadableCfg.ApiKey == "" && unreadableCfg.WebSearchApiKey == "" &&
            unreadableCfg.ModelKeyNeedsReentry && unreadableCfg.SearchKeyNeedsReentry,
            "Unreadable DPAPI keys reset other settings or failed to flag re-entry.");

        // Unrelated save preserves both unreadable keys; replacing one preserves the sibling unreadable key.
        LauncherAgentConfigStore.SaveToFile(cfgPath, unreadableCfg with { ModelId = "edited-model", ApiKey = "fresh-model-key", ModelKeyNeedsReentry = false, UnreadableApiKeyRaw = null });
        var afterPartialFix = LauncherAgentConfigStore.LoadFromFile(cfgPath, migrate: true);
        Native.Check(afterPartialFix.ModelId == "edited-model" && afterPartialFix.ApiKey == "fresh-model-key" &&
            !afterPartialFix.ModelKeyNeedsReentry && afterPartialFix.SearchKeyNeedsReentry &&
            File.ReadAllText(cfgPath).Contains("PCLLF-AGENT-DPAPI-1:BBBB", StringComparison.Ordinal),
            "Saving one key wiped the sibling unreadable key.");

        // Explicit clearing writes empty keys (clearing unreadable state too) and never reads back old values.
        LauncherAgentConfigStore.SaveToFile(cfgPath, afterPartialFix with
        {
            ApiKey = "",
            ModelKeyNeedsReentry = false,
            UnreadableApiKeyRaw = null,
            WebSearchApiKey = "",
            SearchKeyNeedsReentry = false,
            UnreadableWebSearchApiKeyRaw = null
        });
        var clearedCfg = LauncherAgentConfigStore.LoadFromFile(cfgPath, migrate: true);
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
            using var handler = new DelegatingMockHandler(req =>
            {
                if (req.Method == System.Net.Http.HttpMethod.Post)
                {
                    postCount++;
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
                approveSkinSiteCrossOrigin: (_, _) => { promptCount++; return approve; },
                skinSiteHttpClient: client,
                persistSkinSiteAccount: (_, _, _, _, _) => persistCount++);
            var res = bridge.ManageSkinSiteAsync("signin", "MockSite", "https://auth.example.invalid/api/yggdrasil").GetAwaiter().GetResult();
            Native.Check(promptCount == (expectPrompt ? 1 : 0), "Cross-origin skin-site confirmation mismatch for " + targetEndpoint);
            Native.Check(res.Success == approve && postCount == (approve ? 1 : 0) && persistCount == (approve ? 1 : 0),
                "Declined cross-origin skin-site sign-in must neither POST credentials nor persist account.");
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

        environment.AssertNoForbiddenIo();
    }

    private sealed class DelegatingMockHandler(Func<System.Net.Http.HttpRequestMessage, System.Net.Http.HttpResponseMessage> responder)
        : System.Net.Http.HttpMessageHandler
    {
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
            System.Net.Http.HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}

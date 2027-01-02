// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using JsonSerializer = System.Text.Json.JsonSerializer;
using Microsoft.Extensions.AI;
using MeloongCore;
using PCLCS;
using PCLCS.Platform;
using PCLLF.Agent.Core.Runtime;
using PCLLF.Agent.Core.Security;
using PCLLF.Agent.Core.Web;

namespace PCLLF.Agent.Core.Conversation;

public sealed record LauncherAgentConfig
{
    public bool Enabled { get; init; }
    public AgentModelProviderKind ProviderKind { get; init; } = AgentModelProviderKind.OpenAICompatible;
    public string BaseUrl { get; init; } = "https://api.deepseek.com/v1";
    public string ModelId { get; init; } = "deepseek-chat";
    [System.Text.Json.Serialization.JsonIgnore]
    public string ApiKey { get; init; } = string.Empty;
    public bool ModelKeyNeedsReentry { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string? UnreadableApiKeyRaw { get; init; }
    public AgentReasoningEffortLevel ReasoningEffort { get; init; } = AgentReasoningEffortLevel.Auto;
    public AgentApprovalMode ApprovalMode { get; init; } = AgentApprovalMode.Ask;
    public IReadOnlyList<string> CachedModels { get; init; } = Array.Empty<string>();
    public string CachedModelsEndpoint { get; init; } = string.Empty;
    public bool EnableSystemShellTools { get; init; }
    public bool EnableWebSearchTools { get; init; }
    public bool EnableHostedWebSearch { get; init; }
    public bool EnableAgentSkills { get; init; } = true;
    public bool EnableMcpServers { get; init; }
    public bool ShowAssistantPersonaVisuals { get; init; } = true;
    public WebSearchBackendKind WebSearchBackend { get; init; } = WebSearchBackendKind.DuckDuckGoHtmlFallback;
    public string WebSearchBaseUrl { get; init; } = string.Empty;
    [System.Text.Json.Serialization.JsonIgnore]
    public string WebSearchApiKey { get; init; } = string.Empty;
    public bool SearchKeyNeedsReentry { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string? UnreadableWebSearchApiKeyRaw { get; init; }
    public int MaxContextWindowTokens { get; init; } = PclAgentOptions.DefaultContextWindowTokens;
    public int MaxOutputTokens { get; init; } = 8_192;
    public string CustomInstructions { get; init; } = string.Empty;

    public override string ToString() => $"{ProviderKind} ({(Enabled ? "enabled" : "disabled")})";

    // The path may identify a different tenant on the same gateway. Compare it case-sensitively.
    public bool MatchesModel(AgentModelProviderKind kind, string url) =>
        kind == ProviderKind && BaseUrl.Trim().TrimEnd('/') == url.Trim().TrimEnd('/');

    public bool MatchesSearch(WebSearchBackendKind kind, string url) =>
        kind == WebSearchBackend && WebSearchBaseUrl.Trim().TrimEnd('/') == url.Trim().TrimEnd('/');

    public bool SameRuntime(LauncherAgentConfig other) =>
        this == (other with
        {
            CachedModels = CachedModels,
            CachedModelsEndpoint = CachedModelsEndpoint,
            ShowAssistantPersonaVisuals = ShowAssistantPersonaVisuals,
            ApprovalMode = ApprovalMode,
            ModelKeyNeedsReentry = ModelKeyNeedsReentry,
            UnreadableApiKeyRaw = UnreadableApiKeyRaw,
            SearchKeyNeedsReentry = SearchKeyNeedsReentry,
            UnreadableWebSearchApiKeyRaw = UnreadableWebSearchApiKeyRaw
        });

    public bool IsLocalNoKeyEndpoint =>
        ProviderKind == AgentModelProviderKind.OpenAICompatible &&
        AgentModelCatalogService.IsLoopbackEndpoint(BaseUrl);

    public bool HasModelCredentials =>
        !string.IsNullOrWhiteSpace(ModelId) &&
        (!string.IsNullOrWhiteSpace(ApiKey) || IsLocalNoKeyEndpoint);

    public bool CanFetchModels =>
        !string.IsNullOrWhiteSpace(ApiKey) || IsLocalNoKeyEndpoint;

    public IReadOnlyList<string> GetCachedModelsForCurrentEndpoint()
    {
        if (CachedModels.Count == 0) return Array.Empty<string>();
        string currentEndpoint = AgentModelCatalogService.BuildModelsEndpointUrl(ProviderKind, BaseUrl);
        return string.Equals(CachedModelsEndpoint, currentEndpoint, StringComparison.Ordinal)
            ? CachedModels
            : Array.Empty<string>();
    }

    public AgentProviderConfig ToProviderConfig() => new()
    {
        Kind = ProviderKind,
        BaseUrl = string.IsNullOrWhiteSpace(BaseUrl) ? null : BaseUrl.Trim(),
        ModelId = ModelId.Trim(),
        ApiKey = ApiKey.Trim(),
        MaxContextWindowTokens = MaxContextWindowTokens,
        MaxOutputTokens = MaxOutputTokens
    };

    internal PclAgentOptions ToAgentOptions(
        string skillsDirectory,
        IReadOnlyList<AITool>? extraTools = null,
        IReadOnlyList<string>? connectedMcpServers = null,
        IReadOnlyList<IDisposable>? ownedDisposables = null) => new()
    {
        EnableSystemShellTools = EnableSystemShellTools,
        EnableWebSearchTools = EnableWebSearchTools,
        EnableHostedWebSearch = EnableHostedWebSearch,
        EnableAgentSkills = EnableAgentSkills,
        IncludeBuiltInSkills = EnableAgentSkills,
        SkillDirectories = EnableAgentSkills ? [skillsDirectory] : Array.Empty<string>(),
        ExtraTools = extraTools ?? Array.Empty<AITool>(),
        ConnectedMcpServers = connectedMcpServers ?? Array.Empty<string>(),
        OwnedDisposables = ownedDisposables ?? Array.Empty<IDisposable>(),
        MaxContextWindowTokens = MaxContextWindowTokens,
        MaxOutputTokens = MaxOutputTokens,
        ReasoningEffort = ReasoningEffort,
        CustomInstructions = string.IsNullOrWhiteSpace(CustomInstructions) ? null : CustomInstructions.Trim(),
        WebSearch = new WebSearchOptions
        {
            Backend = WebSearchBackend,
            BaseUrl = string.IsNullOrWhiteSpace(WebSearchBaseUrl) ? null : WebSearchBaseUrl.Trim(),
            ApiKey = string.IsNullOrWhiteSpace(WebSearchApiKey) ? null : WebSearchApiKey.Trim()
        }
    };
}

/// <summary>
/// Persists PCLLF Agent configuration per Windows user under AppData\PCL Living Fork\Agent.
/// API keys are protected with Windows DPAPI (CurrentUser) and never logged or written in plaintext.
/// Legacy device-encrypted keys are automatically migrated on load.
/// </summary>
public sealed class AgentConfigurationStore
{
    private readonly IUserCredentialProtection _credentials;
    private readonly Func<string> _legacyIdentity;
    public string DataDirectory { get; }

    public AgentConfigurationStore(string directory, IUserCredentialProtection credentials, Func<string> legacyIdentity)
    {
        DataDirectory = Path.GetFullPath(directory);
        _credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
        _legacyIdentity = legacyIdentity ?? throw new ArgumentNullException(nameof(legacyIdentity));
    }

    public const string SecretDpapiPrefix = "PCLLF-AGENT-DPAPI-1:";
    private static readonly byte[] ModelKeyPurpose = Encoding.UTF8.GetBytes("PCL-Living-Fork-Agent-ModelKey-v1");
    private static readonly byte[] SearchKeyPurpose = Encoding.UTF8.GetBytes("PCL-Living-Fork-Agent-SearchKey-v1");
    private sealed class PersistedDto
    {
        public bool Enabled { get; set; }
        public AgentModelProviderKind ProviderKind { get; set; } = AgentModelProviderKind.OpenAICompatible;
        public string BaseUrl { get; set; } = "https://api.deepseek.com/v1";
        public string ModelId { get; set; } = "deepseek-chat";
        public string EncryptedApiKey { get; set; } = string.Empty;
        public AgentReasoningEffortLevel ReasoningEffort { get; set; } = AgentReasoningEffortLevel.Auto;
        public AgentApprovalMode ApprovalMode { get; set; } = AgentApprovalMode.Ask;
        public List<string> CachedModels { get; set; } = new();
        public string CachedModelsEndpoint { get; set; } = string.Empty;
        public bool EnableSystemShellTools { get; set; }
        public bool EnableWebSearchTools { get; set; }
        public bool EnableHostedWebSearch { get; set; }
        public bool? EnableAgentSkills { get; set; }
        public bool EnableMcpServers { get; set; }
        public bool? ShowAssistantPersonaVisuals { get; set; }
        public WebSearchBackendKind WebSearchBackend { get; set; } = WebSearchBackendKind.DuckDuckGoHtmlFallback;
        public string WebSearchBaseUrl { get; set; } = string.Empty;
        public string EncryptedWebSearchApiKey { get; set; } = string.Empty;
        public int MaxContextWindowTokens { get; set; } = PclAgentOptions.DefaultContextWindowTokens;
        public bool? UseDefaultContextWindow { get; set; }
        public int MaxOutputTokens { get; set; } = 8_192;
        public string CustomInstructions { get; set; } = string.Empty;
    }

    private readonly object Gate = new();
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private LauncherAgentConfig? _cached;

    public event Action? Changed;

    public string SkillsDirectory => Path.Combine(DataDirectory, "skills");

    public string McpConfigFilePath => Path.Combine(DataDirectory, "mcp.json");

    private string ConfigFilePath => Path.Combine(DataDirectory, "agent-config.json");

    private string EncryptionKey => "PCL-Agent-" + _legacyIdentity();

    public LauncherAgentConfig Current
    {
        get
        {
            lock (Gate)
            {
                return _cached ??= LoadCore();
            }
        }
    }

    public void Save(LauncherAgentConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        LauncherAgentConfig normalized = Normalize(config);

        lock (Gate)
        {
            WriteAtomic(
                ConfigFilePath,
                normalized,
                preserveRawApiKey: normalized.ModelKeyNeedsReentry ? normalized.UnreadableApiKeyRaw : null,
                preserveRawSearchKey: normalized.SearchKeyNeedsReentry ? normalized.UnreadableWebSearchApiKeyRaw : null);
            _cached = normalized;
        }

        Changed?.Invoke();
    }

    public void SaveToFile(string path, LauncherAgentConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        LauncherAgentConfig normalized = Normalize(config);
        WriteAtomic(
            path,
            normalized,
            preserveRawApiKey: normalized.ModelKeyNeedsReentry ? normalized.UnreadableApiKeyRaw : null,
            preserveRawSearchKey: normalized.SearchKeyNeedsReentry ? normalized.UnreadableWebSearchApiKeyRaw : null);
    }

    public LauncherAgentConfig LoadFromFile(string path, bool migrate = true)
    {
        try
        {
            if (!File.Exists(path))
            {
                return new LauncherAgentConfig();
            }

            string json = File.ReadAllText(path, Encoding.UTF8);
            PersistedDto? dto = JsonSerializer.Deserialize<PersistedDto>(json);
            if (dto is null)
            {
                return new LauncherAgentConfig();
            }

            (string apiKey, bool apiLegacyMigrated, bool apiFailed) = UnprotectSecret(dto.EncryptedApiKey, ModelKeyPurpose);
            (string searchKey, bool searchLegacyMigrated, bool searchFailed) = UnprotectSecret(dto.EncryptedWebSearchApiKey, SearchKeyPurpose);

            var loaded = new LauncherAgentConfig
            {
                Enabled = dto.Enabled,
                ProviderKind = dto.ProviderKind,
                BaseUrl = dto.BaseUrl ?? string.Empty,
                ModelId = dto.ModelId ?? string.Empty,
                ApiKey = apiKey,
                ModelKeyNeedsReentry = apiFailed,
                UnreadableApiKeyRaw = apiFailed ? dto.EncryptedApiKey : null,
                ReasoningEffort = Enum.IsDefined(dto.ReasoningEffort) ? dto.ReasoningEffort : AgentReasoningEffortLevel.Auto,
                ApprovalMode = Enum.IsDefined(dto.ApprovalMode) ? dto.ApprovalMode : AgentApprovalMode.Ask,
                CachedModels = dto.CachedModels?.Where(m => !string.IsNullOrWhiteSpace(m)).Select(m => m.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                    ?? new List<string>(),
                CachedModelsEndpoint = dto.CachedModelsEndpoint ?? string.Empty,
                EnableSystemShellTools = dto.EnableSystemShellTools,
                EnableWebSearchTools = dto.EnableWebSearchTools,
                EnableHostedWebSearch = dto.EnableHostedWebSearch,
                EnableAgentSkills = dto.EnableAgentSkills ?? true,
                EnableMcpServers = dto.EnableMcpServers,
                ShowAssistantPersonaVisuals = dto.ShowAssistantPersonaVisuals ?? true,
                WebSearchBackend = dto.WebSearchBackend,
                WebSearchBaseUrl = dto.WebSearchBaseUrl ?? string.Empty,
                WebSearchApiKey = searchKey,
                SearchKeyNeedsReentry = searchFailed,
                UnreadableWebSearchApiKeyRaw = searchFailed ? dto.EncryptedWebSearchApiKey : null,
                MaxContextWindowTokens = ResolveContextWindow(dto.MaxContextWindowTokens, dto.UseDefaultContextWindow),
                MaxOutputTokens = Math.Clamp(dto.MaxOutputTokens <= 0 ? 8_192 : dto.MaxOutputTokens, 512, 131_072),
                CustomInstructions = dto.CustomInstructions ?? string.Empty
            };

            if (migrate && (apiLegacyMigrated || searchLegacyMigrated))
            {
                try
                {
                    // Preserve any unreadable sibling key blob as-is while upgrading readable legacy keys to CurrentUser DPAPI.
                    WriteAtomic(
                        path,
                        Normalize(loaded),
                        preserveRawApiKey: apiFailed ? dto.EncryptedApiKey : null,
                        preserveRawSearchKey: searchFailed ? dto.EncryptedWebSearchApiKey : null);
                }
                catch (Exception ex)
                {
                    Logger.Warn(ex, "迁移 Agent API Key 到当前用户 DPAPI 失败");
                }
            }

            return loaded;
        }
        catch (Exception ex)
        {
            Logger.Warn(ex, "读取 Agent 配置失败，将使用默认配置");
            return new LauncherAgentConfig();
        }
    }

    public void ResetToDefaults() => Save(new LauncherAgentConfig());

    // Older builds persisted 128k even when the user never edited the window.
    public static int ResolveContextWindow(int tokens, bool? useDefault) =>
        tokens <= 0 || (useDefault ?? (tokens == 128_000))
            ? PclAgentOptions.DefaultContextWindowTokens : Math.Clamp(tokens, 8_192, 2_000_000);

    private LauncherAgentConfig LoadCore() => LoadFromFile(ConfigFilePath, migrate: true);

    private static LauncherAgentConfig Normalize(LauncherAgentConfig config)
    {
        List<string> cleanModels = (config.CachedModels ?? Array.Empty<string>())
            .Where(m => !string.IsNullOrWhiteSpace(m))
            .Select(m => m.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(500)
            .ToList();

        bool keepModelUnreadable = string.IsNullOrEmpty(config.ApiKey) && config.ModelKeyNeedsReentry && !string.IsNullOrEmpty(config.UnreadableApiKeyRaw);
        bool keepSearchUnreadable = string.IsNullOrEmpty(config.WebSearchApiKey) && config.SearchKeyNeedsReentry && !string.IsNullOrEmpty(config.UnreadableWebSearchApiKeyRaw);

        return config with
        {
            ApprovalMode = Enum.IsDefined(config.ApprovalMode) ? config.ApprovalMode : AgentApprovalMode.Ask,
            CachedModels = cleanModels,
            CachedModelsEndpoint = config.CachedModelsEndpoint ?? string.Empty,
            ModelKeyNeedsReentry = keepModelUnreadable,
            UnreadableApiKeyRaw = keepModelUnreadable ? config.UnreadableApiKeyRaw : null,
            SearchKeyNeedsReentry = keepSearchUnreadable,
            UnreadableWebSearchApiKeyRaw = keepSearchUnreadable ? config.UnreadableWebSearchApiKeyRaw : null
        };
    }

    private void WriteAtomic(
        string path,
        LauncherAgentConfig normalized,
        string? preserveRawApiKey = null,
        string? preserveRawSearchKey = null)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var dto = new PersistedDto
        {
            Enabled = normalized.Enabled,
            ProviderKind = normalized.ProviderKind,
            BaseUrl = normalized.BaseUrl ?? string.Empty,
            ModelId = normalized.ModelId ?? string.Empty,
            EncryptedApiKey = preserveRawApiKey ?? ProtectSecret(normalized.ApiKey, ModelKeyPurpose),
            ReasoningEffort = normalized.ReasoningEffort,
            ApprovalMode = normalized.ApprovalMode,
            CachedModels = normalized.CachedModels.ToList(),
            CachedModelsEndpoint = normalized.CachedModelsEndpoint,
            EnableSystemShellTools = normalized.EnableSystemShellTools,
            EnableWebSearchTools = normalized.EnableWebSearchTools,
            EnableHostedWebSearch = normalized.EnableHostedWebSearch,
            EnableAgentSkills = normalized.EnableAgentSkills,
            EnableMcpServers = normalized.EnableMcpServers,
            ShowAssistantPersonaVisuals = normalized.ShowAssistantPersonaVisuals,
            WebSearchBackend = normalized.WebSearchBackend,
            WebSearchBaseUrl = normalized.WebSearchBaseUrl ?? string.Empty,
            EncryptedWebSearchApiKey = preserveRawSearchKey ?? ProtectSecret(normalized.WebSearchApiKey, SearchKeyPurpose),
            MaxContextWindowTokens = Math.Clamp(normalized.MaxContextWindowTokens, 8_192, 2_000_000),
            UseDefaultContextWindow = normalized.MaxContextWindowTokens == PclAgentOptions.DefaultContextWindowTokens,
            MaxOutputTokens = Math.Clamp(normalized.MaxOutputTokens, 512, 131_072),
            CustomInstructions = normalized.CustomInstructions ?? string.Empty
        };

        string json = JsonSerializer.Serialize(dto, JsonOptions);
        string tempFile = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tempFile, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tempFile, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(tempFile); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private string ProtectSecret(string? plain, byte[] purpose)
    {
        if (string.IsNullOrEmpty(plain)) return string.Empty;
        byte[] bytes = Encoding.UTF8.GetBytes(plain);
        byte[] encrypted;
        try { encrypted = _credentials.Protect(bytes, purpose); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
        return SecretDpapiPrefix + Convert.ToBase64String(encrypted);
    }

    private (string Plain, bool MigratedFromLegacy, bool Unreadable) UnprotectSecret(string? cipher, byte[] purpose)
    {
        if (string.IsNullOrEmpty(cipher)) return (string.Empty, false, false);

        if (cipher.StartsWith(SecretDpapiPrefix, StringComparison.Ordinal))
        {
            try
            {
                byte[] protectedBytes = Convert.FromBase64String(cipher[SecretDpapiPrefix.Length..]);
                byte[] plainBytes = _credentials.Unprotect(protectedBytes, purpose);
                try { return (Encoding.UTF8.GetString(plainBytes), false, false); }
                finally { CryptographicOperations.ZeroMemory(plainBytes); }
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, "当前 Windows 用户无法解密已保存的 Agent API Key，请重新填写");
                return (string.Empty, false, true);
            }
        }

        try
        {
            string legacyPlain = LegacySettingsCrypto.Decrypt(cipher, EncryptionKey);
            if (!string.IsNullOrEmpty(legacyPlain))
                return (legacyPlain, true, false);
            return (string.Empty, false, true);
        }
        catch (Exception ex)
        {
            Logger.Warn(ex, "读取旧版 Agent API Key 失败，请重新填写");
            return (string.Empty, false, true);
        }
    }
}

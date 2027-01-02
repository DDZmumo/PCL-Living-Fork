// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace PCLLF.Agent.Core.Runtime;

/// <summary>
/// User-selectable reasoning effort level mapped to Microsoft.Extensions.AI ReasoningOptions.
/// </summary>
public enum AgentReasoningEffortLevel
{
    Auto = 0,
    Low = 1,
    Medium = 2,
    High = 3,
    ExtraHigh = 4,
    Max = 5
}

public static class AgentReasoningEffortExtensions
{
    public static ReasoningOptions? ToReasoningOptions(this AgentReasoningEffortLevel level) => level switch
    {
        AgentReasoningEffortLevel.Auto => null,
        AgentReasoningEffortLevel.Low => new ReasoningOptions
        {
            Effort = ReasoningEffort.Low,
            Output = ReasoningOutput.Summary
        },
        AgentReasoningEffortLevel.Medium => new ReasoningOptions
        {
            Effort = ReasoningEffort.Medium,
            Output = ReasoningOutput.Summary
        },
        AgentReasoningEffortLevel.High => new ReasoningOptions
        {
            Effort = ReasoningEffort.High,
            Output = ReasoningOutput.Summary
        },
        AgentReasoningEffortLevel.ExtraHigh => new ReasoningOptions
        {
            Effort = ReasoningEffort.ExtraHigh,
            Output = ReasoningOutput.Summary
        },
        AgentReasoningEffortLevel.Max => new ReasoningOptions
        {
            Effort = ReasoningEffort.ExtraHigh,
            Output = ReasoningOutput.Full
        },
        _ => null
    };

    public static string ToDisplayLabel(this AgentReasoningEffortLevel level) => level switch
    {
        AgentReasoningEffortLevel.Auto => "自动（模型默认）",
        AgentReasoningEffortLevel.Low => "Low（低）",
        AgentReasoningEffortLevel.Medium => "Medium（中）",
        AgentReasoningEffortLevel.High => "High（高）",
        AgentReasoningEffortLevel.ExtraHigh => "XHigh（极高）",
        AgentReasoningEffortLevel.Max => "Max（最高）",
        _ => "自动（模型默认）"
    };

    public static string ToCompactBadge(this AgentReasoningEffortLevel level) => level switch
    {
        AgentReasoningEffortLevel.Auto => "自动",
        AgentReasoningEffortLevel.Low => "Low",
        AgentReasoningEffortLevel.Medium => "Medium",
        AgentReasoningEffortLevel.High => "High",
        AgentReasoningEffortLevel.ExtraHigh => "XHigh",
        AgentReasoningEffortLevel.Max => "Max",
        _ => "自动"
    };
}

public sealed record AgentModelDescriptor(
    string Id,
    string? DisplayName = null,
    string? OwnedBy = null);

public sealed record AgentModelDiscoveryResult(
    IReadOnlyList<AgentModelDescriptor> Models,
    string EndpointUrl);

/// <summary>
/// Discovers available models from OpenAI-compatible endpoints (OpenAI, DeepSeek, OpenRouter, Ollama, proxies)
/// and Anthropic Messages API (/v1/models).
/// </summary>
public static class AgentModelCatalogService
{
    private const string AnthropicApiVersion = "2023-06-01";
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(12);

    private static readonly string[] NonChatKeywords =
    [
        "embedding", "embed", "whisper", "tts", "dall-e", "moderation",
        "rerank", "bge-", "text-search", "text-similarity", "davinci-002", "babbage-002",
        "transcribe", "audio-preview", "realtime", "sora", "veo", "imagen"
    ];

    public static bool IsLoopbackEndpoint(string? baseUrl)
    {
        if (string.IsNullOrWhiteSpace(baseUrl)) return false;
        if (!Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out Uri? uri)) return false;
        return uri.IsLoopback ||
               string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(uri.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(uri.Host, "::1", StringComparison.OrdinalIgnoreCase);
    }

    public static string BuildModelsEndpointUrl(AgentModelProviderKind kind, string? baseUrl)
    {
        string raw = string.IsNullOrWhiteSpace(baseUrl)
            ? (kind == AgentModelProviderKind.Anthropic ? "https://api.anthropic.com" : "https://api.openai.com/v1")
            : baseUrl.Trim();

        raw = raw.TrimEnd('/');

        if (kind == AgentModelProviderKind.Anthropic)
        {
            if (raw.EndsWith("/v1/messages", StringComparison.OrdinalIgnoreCase))
            {
                raw = raw[..^"/messages".Length];
            }

            if (raw.EndsWith("/models", StringComparison.OrdinalIgnoreCase))
            {
                return raw;
            }

            return raw.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)
                ? raw + "/models"
                : raw + "/v1/models";
        }

        if (raw.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
        {
            raw = raw[..^"/chat/completions".Length];
        }
        else if (raw.EndsWith("/responses", StringComparison.OrdinalIgnoreCase))
        {
            raw = raw[..^"/responses".Length];
        }

        if (raw.EndsWith("/models", StringComparison.OrdinalIgnoreCase))
        {
            return raw;
        }

        return raw + "/models";
    }

    public static async Task<AgentModelDiscoveryResult> FetchModelsAsync(
        AgentModelProviderKind kind,
        string? baseUrl,
        string? apiKey,
        HttpClient? httpClient = null,
        CancellationToken cancellationToken = default)
    {
        string endpointUrl = BuildModelsEndpointUrl(kind, baseUrl);
        if (!Uri.TryCreate(endpointUrl, UriKind.Absolute, out Uri? endpointUri) ||
            (endpointUri.Scheme != Uri.UriSchemeHttp && endpointUri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("接口地址格式无效，请填写 http:// 或 https:// 开头的 Base URL。", nameof(baseUrl));
        }

        bool ownsClient = httpClient is null;
        HttpClient client = httpClient ?? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(RequestTimeout);

        try
        {
            try
            {
                IReadOnlyList<AgentModelDescriptor> models = await SendAndParseAsync(
                    client,
                    kind,
                    endpointUri,
                    apiKey,
                    timeoutCts.Token).ConfigureAwait(false);
                return new AgentModelDiscoveryResult(models, endpointUri.ToString());
            }
            catch (Exception primaryEx) when (
                kind == AgentModelProviderKind.OpenAICompatible &&
                IsLoopbackEndpoint(baseUrl) &&
                endpointUri.AbsolutePath.EndsWith("/v1/models", StringComparison.OrdinalIgnoreCase))
            {
                // Fallback for Ollama instances when /v1/models is unavailable or older version is used.
                var ollamaTagsUri = new Uri(endpointUri.GetLeftPart(UriPartial.Authority) + "/api/tags");
                try
                {
                    IReadOnlyList<AgentModelDescriptor> ollamaModels = await SendAndParseAsync(
                        client,
                        kind,
                        ollamaTagsUri,
                        apiKey,
                        timeoutCts.Token).ConfigureAwait(false);
                    return new AgentModelDiscoveryResult(ollamaModels, ollamaTagsUri.ToString());
                }
                catch
                {
                    throw primaryEx;
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"请求模型列表超时（{RequestTimeout.TotalSeconds:0} 秒）：{endpointUri.Host}");
        }
        finally
        {
            if (ownsClient)
            {
                client.Dispose();
            }
        }
    }

    public static IReadOnlyList<AgentModelDescriptor> ParseModelsJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Array.Empty<AgentModelDescriptor>();
        }

        using var doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        var found = new List<AgentModelDescriptor>();

        if (root.ValueKind == JsonValueKind.Object)
        {
            if (root.TryGetProperty("data", out JsonElement dataEl) && dataEl.ValueKind == JsonValueKind.Array)
            {
                ExtractArray(dataEl, found);
            }
            else if (root.TryGetProperty("models", out JsonElement modelsEl) && modelsEl.ValueKind == JsonValueKind.Array)
            {
                ExtractArray(modelsEl, found);
            }
        }
        else if (root.ValueKind == JsonValueKind.Array)
        {
            ExtractArray(root, found);
        }

        var deduped = new Dictionary<string, AgentModelDescriptor>(StringComparer.OrdinalIgnoreCase);
        foreach (AgentModelDescriptor item in found)
        {
            if (!string.IsNullOrWhiteSpace(item.Id) && !deduped.ContainsKey(item.Id))
            {
                deduped[item.Id] = item;
            }
        }

        return deduped.Values
            .OrderBy(m => IsLikelyNonChatModel(m.Id) ? 1 : 0)
            .ThenBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static async Task<IReadOnlyList<AgentModelDescriptor>> SendAndParseAsync(
        HttpClient client,
        AgentModelProviderKind kind,
        Uri uri,
        string? apiKey,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        string trimmedKey = apiKey?.Trim() ?? string.Empty;
        if (kind == AgentModelProviderKind.Anthropic)
        {
            request.Headers.TryAddWithoutValidation("anthropic-version", AnthropicApiVersion);
            if (!string.IsNullOrEmpty(trimmedKey))
            {
                request.Headers.TryAddWithoutValidation("x-api-key", trimmedKey);
            }
        }
        else if (!string.IsNullOrEmpty(trimmedKey))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", trimmedKey);
        }

        using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            string reason = response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => "认证失败（401），请检查 API Key 是否正确。",
                HttpStatusCode.Forbidden => "拒绝访问（403），当前密钥可能无权拉取模型列表。",
                HttpStatusCode.NotFound => $"接口未提供模型列表端点（404）：{uri.AbsolutePath}",
                _ => $"请求模型列表失败（HTTP {(int)response.StatusCode}）。"
            };
            throw new HttpRequestException(reason, null, response.StatusCode);
        }

        return ParseModelsJson(body);
    }

    private static void ExtractArray(JsonElement arrayEl, List<AgentModelDescriptor> output)
    {
        foreach (JsonElement item in arrayEl.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                string? s = item.GetString()?.Trim();
                if (!string.IsNullOrEmpty(s))
                {
                    output.Add(new AgentModelDescriptor(s));
                }

                continue;
            }

            if (item.ValueKind != JsonValueKind.Object) continue;

            string? id = TryGetString(item, "id") ?? TryGetString(item, "name") ?? TryGetString(item, "model");
            if (string.IsNullOrWhiteSpace(id)) continue;

            string? displayName = TryGetString(item, "display_name") ?? TryGetString(item, "displayName");
            string? ownedBy = TryGetString(item, "owned_by") ?? TryGetString(item, "ownedBy");
            output.Add(new AgentModelDescriptor(id.Trim(), displayName, ownedBy));
        }
    }

    private static string? TryGetString(JsonElement obj, string propName)
    {
        if (obj.TryGetProperty(propName, out JsonElement val) && val.ValueKind == JsonValueKind.String)
        {
            string? s = val.GetString()?.Trim();
            return string.IsNullOrEmpty(s) ? null : s;
        }

        return null;
    }

    private static bool IsLikelyNonChatModel(string modelId)
    {
        foreach (string kw in NonChatKeywords)
        {
            if (modelId.Contains(kw, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}

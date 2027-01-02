// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.ClientModel;
using Anthropic;
using Microsoft.Extensions.AI;
using OpenAI;

namespace PCLLF.Agent.Core.Runtime;

public enum AgentModelProviderKind
{
    /// <summary>OpenAI, DeepSeek, Ollama, OpenRouter, or any OpenAI-compatible Chat Completions endpoint.</summary>
    OpenAICompatible = 0,

    /// <summary>Anthropic Messages API (official or compatible endpoint).</summary>
    Anthropic = 1
}

public sealed class AgentProviderConfig
{
    public AgentModelProviderKind Kind { get; init; } = AgentModelProviderKind.OpenAICompatible;
    public required string ModelId { get; init; }
    public required string ApiKey { get; init; }
    public string? BaseUrl { get; init; }
    public int? MaxContextWindowTokens { get; init; } = PclAgentOptions.DefaultContextWindowTokens;
    public int? MaxOutputTokens { get; init; } = 8_192;
}

/// <summary>
/// Builds a unified Microsoft.Extensions.AI IChatClient for OpenAI-compatible (DeepSeek/OpenAI/Ollama) or Anthropic endpoints.
/// </summary>
public static class AgentProviderFactory
{
    public static IChatClient CreateChatClient(AgentProviderConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (string.IsNullOrWhiteSpace(config.ModelId))
        {
            throw new ArgumentException("ModelId is required.", nameof(config));
        }

        string resolvedApiKey = config.ApiKey?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(resolvedApiKey))
        {
            if (config.Kind == AgentModelProviderKind.OpenAICompatible &&
                AgentModelCatalogService.IsLoopbackEndpoint(config.BaseUrl))
            {
                resolvedApiKey = "local-no-key";
            }
            else
            {
                throw new ArgumentException("ApiKey is required.", nameof(config));
            }
        }

        AgentProviderConfig normalized = new()
        {
            Kind = config.Kind,
            ModelId = config.ModelId.Trim(),
            ApiKey = resolvedApiKey,
            BaseUrl = string.IsNullOrWhiteSpace(config.BaseUrl) ? null : config.BaseUrl.Trim(),
            MaxContextWindowTokens = config.MaxContextWindowTokens,
            MaxOutputTokens = config.MaxOutputTokens
        };

        return normalized.Kind switch
        {
            AgentModelProviderKind.Anthropic => CreateAnthropicClient(normalized),
            _ => CreateOpenAICompatibleClient(normalized)
        };
    }

    private static IChatClient CreateOpenAICompatibleClient(AgentProviderConfig config)
    {
        var options = new OpenAIClientOptions();
        if (!string.IsNullOrWhiteSpace(config.BaseUrl))
        {
            options.Endpoint = new Uri(config.BaseUrl, UriKind.Absolute);
        }

        var openAi = new OpenAIClient(new ApiKeyCredential(config.ApiKey), options);
        return openAi.GetChatClient(config.ModelId).AsIChatClient();
    }

    private static IChatClient CreateAnthropicClient(AgentProviderConfig config)
    {
        AnthropicClient client = string.IsNullOrWhiteSpace(config.BaseUrl)
            ? new AnthropicClient { ApiKey = config.ApiKey }
            : new AnthropicClient { ApiKey = config.ApiKey, BaseUrl = config.BaseUrl };

        return client.AsIChatClient(config.ModelId, config.MaxOutputTokens);
    }
}

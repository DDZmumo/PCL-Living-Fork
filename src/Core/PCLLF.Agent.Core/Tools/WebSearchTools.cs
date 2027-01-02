// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.ComponentModel;
using System.Text.Json;
using Microsoft.Extensions.AI;
using PCLLF.Agent.Core.Web;
using PCLLF.Agent.Core.Security;

namespace PCLLF.Agent.Core.Tools;

/// <summary>
/// Web search and readable page fetch tools for troubleshooting Minecraft errors, mod compatibility, and documentation.
/// </summary>
public sealed class WebSearchTools
{
    private readonly IWebSearchProvider _searchProvider;
    private readonly WebPageFetcher _fetcher;

    private readonly IAgentApprovalGate _gate;
    public WebSearchTools(IWebSearchProvider searchProvider, WebPageFetcher fetcher, IAgentApprovalGate gate)
    {
        _gate = gate;
        _searchProvider = searchProvider ?? throw new ArgumentNullException(nameof(searchProvider));
        _fetcher = fetcher ?? throw new ArgumentNullException(nameof(fetcher));
    }

    public IReadOnlyList<AITool> CreateTools() =>
    [
        AIFunctionFactory.Create(SearchWebAsync, "web_search", "Search the public internet (Tavily/Bocha/Brave/SearXNG/DuckDuckGo) for Minecraft crash solutions, GitHub issues, mod compatibility, or documentation."),
        AIFunctionFactory.Create(FetchWebPageAsync, "web_fetch", "Fetch a public http/https webpage, strip HTML noise into readable text, and return bounded content (SSRF-protected).")
    ];

    public async Task<string> SearchWebAsync(
        [Description("Search query, e.g. 'Sodium Iris crash 1.21.1 MixinApplyError'.")] string query,
        [Description("Maximum results to return (1-12, default 6).")] int maxResults = 6,
        CancellationToken cancellationToken = default)
    {
        var decision = await _gate.RequestApprovalAsync(new AgentApprovalRequest("web_search", AgentApprovalTier.Network,
            "搜索互联网", query), cancellationToken).ConfigureAwait(false);
        if (!decision.IsApproved) return AgentJson.Serialize(new { ok = false, denied = true });
        try
        {
            IReadOnlyList<WebSearchHit> hits = await _searchProvider.SearchAsync(
                query,
                Math.Clamp(maxResults, 1, 12),
                cancellationToken).ConfigureAwait(false);

            return AgentJson.Serialize(new
            {
                ok = true,
                provider = _searchProvider.Name,
                query,
                count = hits.Count,
                results = hits
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return AgentJson.Serialize(new
            {
                ok = false,
                provider = _searchProvider.Name,
                error = ex.Message
            });
        }
    }

    public async Task<string> FetchWebPageAsync(
        [Description("Absolute http/https URL to read.")] string url,
        [Description("Maximum characters of extracted text to return (512-32000, default 12000).")] int maxChars = 12_000,
        CancellationToken cancellationToken = default)
    {
        var decision = await _gate.RequestApprovalAsync(new AgentApprovalRequest("web_fetch", AgentApprovalTier.Network,
            "读取网页", url), cancellationToken).ConfigureAwait(false);
        if (!decision.IsApproved) return AgentJson.Serialize(new { ok = false, denied = true });
        WebFetchResult res = await _fetcher.FetchAsync(url, Math.Clamp(maxChars, 512, 32_000), cancellationToken).ConfigureAwait(false);
        if (!res.Success)
        {
            return AgentJson.Serialize(new { ok = false, url = res.Url, statusCode = res.StatusCode, error = res.Error });
        }

        // Explicitly tag fetched external content as untrusted data to mitigate indirect prompt injection.
        string wrapped = $"[UNTRUSTED_WEB_CONTENT url=\"{res.Url}\"]\n{res.Content}\n[/UNTRUSTED_WEB_CONTENT]";
        return AgentJson.Serialize(new
        {
            ok = true,
            url = res.Url,
            statusCode = res.StatusCode,
            title = res.Title,
            truncated = res.Truncated,
            content = wrapped
        });
    }
}

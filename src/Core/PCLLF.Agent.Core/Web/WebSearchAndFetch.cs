// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PCLLF.Agent.Core.Web;

public sealed record WebSearchHit(
    string Title,
    string Url,
    string Snippet,
    string Source);

public sealed record WebFetchResult(
    bool Success,
    string Url,
    int? StatusCode,
    string? Title,
    string Content,
    bool Truncated,
    string? Error = null);

public enum WebSearchBackendKind
{
    DuckDuckGoHtmlFallback = 0,
    Tavily = 1,
    Bocha = 2,
    Brave = 3,
    SearXng = 4
}

public sealed class WebSearchOptions
{
    public WebSearchBackendKind Backend { get; init; } = WebSearchBackendKind.DuckDuckGoHtmlFallback;
    public string? ApiKey { get; init; }
    public string? BaseUrl { get; init; }
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(15);
}

public interface IWebSearchProvider
{
    string Name { get; }
    Task<IReadOnlyList<WebSearchHit>> SearchAsync(
        string query,
        int maxResults = 6,
        CancellationToken cancellationToken = default);
}

public sealed class ConfigurableWebSearchProvider : IWebSearchProvider
{
    private readonly HttpClient _http;
    private readonly WebSearchOptions _options;

    public ConfigurableWebSearchProvider(HttpClient httpClient, WebSearchOptions? options = null)
    {
        _http = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _options = options ?? new WebSearchOptions();
    }

    public string Name => _options.Backend.ToString();

    public Task<IReadOnlyList<WebSearchHit>> SearchAsync(
        string query,
        int maxResults = 6,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return Task.FromResult<IReadOnlyList<WebSearchHit>>(Array.Empty<WebSearchHit>());
        }

        int count = Math.Clamp(maxResults, 1, 15);
        return _options.Backend switch
        {
            WebSearchBackendKind.Tavily => SearchTavilyAsync(query, count, cancellationToken),
            WebSearchBackendKind.Bocha => SearchBochaAsync(query, count, cancellationToken),
            WebSearchBackendKind.Brave => SearchBraveAsync(query, count, cancellationToken),
            WebSearchBackendKind.SearXng => SearchSearXngAsync(query, count, cancellationToken),
            _ => SearchDuckDuckGoHtmlAsync(query, count, cancellationToken)
        };
    }

    private async Task<IReadOnlyList<WebSearchHit>> SearchTavilyAsync(string query, int count, CancellationToken ct)
    {
        RequireApiKey("Tavily");
        string url = string.IsNullOrWhiteSpace(_options.BaseUrl) ? "https://api.tavily.com/search" : _options.BaseUrl!;
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { api_key = _options.ApiKey, query, max_results = count, search_depth = "basic" }),
                Encoding.UTF8,
                "application/json")
        };

        using HttpResponseMessage resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        using JsonDocument doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));

        var hits = new List<WebSearchHit>();
        if (doc.RootElement.TryGetProperty("results", out JsonElement results) && results.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in results.EnumerateArray().Take(count))
            {
                hits.Add(new WebSearchHit(
                    item.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "",
                    item.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "",
                    item.TryGetProperty("content", out var c) ? c.GetString() ?? "" : "",
                    "Tavily"));
            }
        }

        return hits;
    }

    private async Task<IReadOnlyList<WebSearchHit>> SearchBochaAsync(string query, int count, CancellationToken ct)
    {
        RequireApiKey("Bocha");
        string url = string.IsNullOrWhiteSpace(_options.BaseUrl) ? "https://api.bochaai.com/v1/web-search" : _options.BaseUrl!;
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { query, count, summary = true }),
                Encoding.UTF8,
                "application/json")
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);

        using HttpResponseMessage resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        using JsonDocument doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));

        var hits = new List<WebSearchHit>();
        if (doc.RootElement.TryGetProperty("data", out var data)
            && data.TryGetProperty("webPages", out var pages)
            && pages.TryGetProperty("value", out var arr)
            && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in arr.EnumerateArray().Take(count))
            {
                string snippet = item.TryGetProperty("summary", out var s) && !string.IsNullOrWhiteSpace(s.GetString())
                    ? s.GetString()!
                    : (item.TryGetProperty("snippet", out var sn) ? sn.GetString() ?? "" : "");
                hits.Add(new WebSearchHit(
                    item.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                    item.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "",
                    snippet,
                    "Bocha"));
            }
        }

        return hits;
    }

    private async Task<IReadOnlyList<WebSearchHit>> SearchBraveAsync(string query, int count, CancellationToken ct)
    {
        RequireApiKey("Brave");
        string root = string.IsNullOrWhiteSpace(_options.BaseUrl) ? "https://api.search.brave.com/res/v1/web/search" : _options.BaseUrl!;
        string url = $"{root}?q={Uri.EscapeDataString(query)}&count={count}";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Add("X-Subscription-Token", _options.ApiKey!);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using HttpResponseMessage resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        using JsonDocument doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));

        var hits = new List<WebSearchHit>();
        if (doc.RootElement.TryGetProperty("web", out var web)
            && web.TryGetProperty("results", out var arr)
            && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in arr.EnumerateArray().Take(count))
            {
                hits.Add(new WebSearchHit(
                    item.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "",
                    item.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "",
                    item.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "",
                    "Brave"));
            }
        }

        return hits;
    }

    private async Task<IReadOnlyList<WebSearchHit>> SearchSearXngAsync(string query, int count, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_options.BaseUrl))
        {
            throw new InvalidOperationException("SearXNG requires BaseUrl (e.g. https://search.example.com).");
        }

        string url = $"{_options.BaseUrl!.TrimEnd('/')}/search?q={Uri.EscapeDataString(query)}&format=json";
        using HttpResponseMessage resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        using JsonDocument doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));

        var hits = new List<WebSearchHit>();
        if (doc.RootElement.TryGetProperty("results", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in arr.EnumerateArray().Take(count))
            {
                hits.Add(new WebSearchHit(
                    item.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "",
                    item.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "",
                    item.TryGetProperty("content", out var c) ? c.GetString() ?? "" : "",
                    "SearXNG"));
            }
        }

        return hits;
    }

    private async Task<IReadOnlyList<WebSearchHit>> SearchDuckDuckGoHtmlAsync(string query, int count, CancellationToken ct)
    {
        string url = $"https://html.duckduckgo.com/html/?q={Uri.EscapeDataString(query)}";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) PCLLF-Agent/1.0");
        using HttpResponseMessage resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        string html = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        return ParseDuckDuckGoHtml(html, count);
    }

    public static IReadOnlyList<WebSearchHit> ParseDuckDuckGoHtml(string html, int maxResults)
    {
        var hits = new List<WebSearchHit>();
        var linkRegex = new Regex(
            @"<a[^>]*class=""[^""]*result__a[^""]*""[^>]*href=""(?<href>[^""]+)""[^>]*>(?<title>.*?)</a>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        var snippetRegex = new Regex(
            @"<a[^>]*class=""[^""]*result__snippet[^""]*""[^>]*>(?<snip>.*?)</a>|<div[^>]*class=""[^""]*result__snippet[^""]*""[^>]*>(?<snip>.*?)</div>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);

        MatchCollection linkMatches = linkRegex.Matches(html);
        MatchCollection snipMatches = snippetRegex.Matches(html);

        for (int i = 0; i < linkMatches.Count && hits.Count < maxResults; i++)
        {
            string rawHref = WebUtility.HtmlDecode(linkMatches[i].Groups["href"].Value);
            string resolvedUrl = UnwrapDuckDuckGoRedirect(rawHref);
            string title = HtmlContentCleaner.StripTags(linkMatches[i].Groups["title"].Value);
            string snippet = i < snipMatches.Count
                ? HtmlContentCleaner.StripTags(snipMatches[i].Groups["snip"].Value)
                : string.Empty;

            if (!string.IsNullOrWhiteSpace(resolvedUrl))
            {
                hits.Add(new WebSearchHit(title, resolvedUrl, snippet, "DuckDuckGo"));
            }
        }

        return hits;
    }

    private static string UnwrapDuckDuckGoRedirect(string href)
    {
        if (href.StartsWith("//", StringComparison.Ordinal))
        {
            href = "https:" + href;
        }

        if (Uri.TryCreate(href, UriKind.Absolute, out Uri? uri) && uri.Query.Contains("uddg=", StringComparison.OrdinalIgnoreCase))
        {
            foreach (string part in uri.Query.TrimStart('?').Split('&'))
            {
                if (part.StartsWith("uddg=", StringComparison.OrdinalIgnoreCase))
                {
                    return Uri.UnescapeDataString(part[5..]);
                }
            }
        }

        return href;
    }

    private void RequireApiKey(string provider)
    {
        if (string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            throw new InvalidOperationException($"{provider} web search requires an API key.");
        }
    }
}

/// <summary>
/// Fetches public web pages with SSRF guard (blocks loopback, link-local metadata, and private LAN IPs)
/// and converts HTML to clean truncated text suitable for LLM context windows.
/// </summary>
public sealed class WebPageFetcher
{
    private const int DefaultMaxChars = 16_000;
    private readonly HttpClient _http;
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _dnsResolver;

    public WebPageFetcher(
        HttpClient httpClient,
        Func<string, CancellationToken, Task<IPAddress[]>>? dnsResolver = null)
    {
        _http = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _dnsResolver = dnsResolver ?? ((host, ct) => Dns.GetHostAddressesAsync(host, ct));
    }

    public async Task<WebFetchResult> FetchAsync(
        string url,
        int maxChars = DefaultMaxChars,
        CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return new WebFetchResult(false, url, null, null, string.Empty, false, "Only absolute http/https URLs are supported.");
        }

        string? ssrfReason = await ValidateHostSafeAsync(uri.Host, cancellationToken).ConfigureAwait(false);
        if (ssrfReason is not null)
        {
            return new WebFetchResult(false, url, null, null, string.Empty, false, ssrfReason);
        }

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            req.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) PCLLF-Agent/1.0");
            using HttpResponseMessage resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);

            string mediaType = resp.Content.Headers.ContentType?.MediaType ?? "text/plain";
            string raw = await ReadBoundedAsync(resp.Content, 1024 * 1024, cancellationToken).ConfigureAwait(false);

            string? title = null;
            string cleaned;
            if (mediaType.Contains("html", StringComparison.OrdinalIgnoreCase))
            {
                (title, cleaned) = HtmlContentCleaner.ExtractReadableText(raw);
            }
            else
            {
                cleaned = raw;
            }

            int cap = Math.Clamp(maxChars, 512, 48_000);
            bool truncated = cleaned.Length > cap;
            if (truncated)
            {
                cleaned = cleaned[..cap] + "\n... [truncated]";
            }

            return new WebFetchResult(
                resp.IsSuccessStatusCode,
                uri.AbsoluteUri,
                (int)resp.StatusCode,
                title,
                cleaned,
                truncated,
                resp.IsSuccessStatusCode ? null : $"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new WebFetchResult(false, uri.AbsoluteUri, null, null, string.Empty, false, ex.Message);
        }
    }

    public async Task<string?> ValidateHostSafeAsync(string host, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return "Empty host.";
        }

        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase))
        {
            return $"Blocked local/internal host '{host}' by SSRF guard.";
        }

        if (IPAddress.TryParse(host, out IPAddress? literalIp))
        {
            return IsBlockedIpAddress(literalIp)
                ? $"Blocked private/loopback IP '{literalIp}' by SSRF guard."
                : null;
        }

        IPAddress[] addresses;
        try
        {
            addresses = await _dnsResolver(host, cancellationToken).ConfigureAwait(false);
        }
        catch (SocketException ex)
        {
            return $"DNS lookup failed for '{host}': {ex.Message}";
        }

        foreach (IPAddress ip in addresses)
        {
            if (IsBlockedIpAddress(ip))
            {
                return $"Host '{host}' resolved to blocked private/loopback IP '{ip}'.";
            }
        }

        return null;
    }

    public static bool IsBlockedIpAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
        {
            return true;
        }

        byte[] bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            // 10.0.0.0/8, 127.0.0.0/8, 169.254.0.0/16 (cloud metadata / link-local), 172.16.0.0/12, 192.168.0.0/16, 100.64.0.0/10
            return bytes[0] == 10
                || bytes[0] == 127
                || bytes[0] == 0
                || (bytes[0] == 169 && bytes[1] == 254)
                || (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
                || (bytes[0] == 192 && bytes[1] == 168)
                || (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127);
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return address.IsIPv6LinkLocal
                || address.IsIPv6SiteLocal
                || address.IsIPv6Multicast
                || (bytes[0] & 0xFE) == 0xFC; // fc00::/7 Unique Local
        }

        return false;
    }

    private static async Task<string> ReadBoundedAsync(HttpContent content, int maxBytes, CancellationToken ct)
    {
        await using Stream stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var ms = new MemoryStream();
        byte[] buffer = new byte[8192];
        int total = 0;
        while (total < maxBytes)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, maxBytes - total)), ct).ConfigureAwait(false);
            if (read == 0) break;
            ms.Write(buffer, 0, read);
            total += read;
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }
}

public static class HtmlContentCleaner
{
    private static readonly Regex TitleRegex = new(@"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
    private static readonly Regex NoiseBlockRegex = new(@"<(script|style|noscript|svg|nav|footer|aside)[^>]*>.*?</\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
    private static readonly Regex BlockBreakRegex = new(@"</?(p|div|br|li|tr|h[1-6]|pre|blockquote|section|article|hr)[^>]*>", RegexOptions.IgnoreCase);
    private static readonly Regex TagRegex = new(@"<[^>]+>", RegexOptions.Singleline);
    private static readonly Regex MultiBlankRegex = new(@"\n{3,}");
    private static readonly Regex MultiSpaceRegex = new(@"[ \t]{2,}");

    public static (string? Title, string Text) ExtractReadableText(string html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return (null, string.Empty);
        }

        Match titleMatch = TitleRegex.Match(html);
        string? title = titleMatch.Success ? StripTags(titleMatch.Groups[1].Value) : null;

        string stripped = NoiseBlockRegex.Replace(html, " ");
        stripped = BlockBreakRegex.Replace(stripped, "\n");
        stripped = TagRegex.Replace(stripped, " ");
        stripped = WebUtility.HtmlDecode(stripped);
        stripped = stripped.Replace("\r\n", "\n").Replace('\r', '\n');
        stripped = MultiSpaceRegex.Replace(stripped, " ");

        var lines = stripped.Split('\n').Select(l => l.Trim());
        string joined = string.Join('\n', lines);
        joined = MultiBlankRegex.Replace(joined, "\n\n").Trim();

        return (string.IsNullOrWhiteSpace(title) ? null : title, joined);
    }

    public static string StripTags(string htmlFragment)
    {
        if (string.IsNullOrWhiteSpace(htmlFragment)) return string.Empty;
        string noTags = TagRegex.Replace(htmlFragment, " ");
        return MultiSpaceRegex.Replace(WebUtility.HtmlDecode(noTags), " ").Trim();
    }
}

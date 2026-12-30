// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Text;
using PCLCS.Applications;
using PCLCS.Network;

internal static class LauncherContentTests
{
    private const string Address = "https://example.invalid/Custom.XAML?topic=home";
    private const string Markup = "<TextBlock Text=\"新闻\" />";

    internal static IEnumerable<(string Name, Action Run)> Cases()
    {
        yield return ("homepage version checks preserve query strings, cache hits and fallback without a desktop", Versions);
        yield return ("homepage rejects unsafe URLs, local traversal and oversized or undecodable text", LocalFilesAndOrigins);
        yield return ("homepage enforces declared and streaming limits, cancellation and image bounds", Limits);
        yield return ("cached image bytes are bounded, reusable while stale and released on cancellation", CachedImages);
        yield return ("redirects strip credentials on every hop, never reattach them and block downgrades", Redirects);
        yield return ("redirect status controls POST body retention and the redirect count is bounded", RedirectMethods);
    }

    private static void Versions()
    {
        var session = new LauncherSession();
        Require(ReferenceEquals(session.Content, session.Content) && !ReferenceEquals(session.Content, new LauncherSession().Content) &&
            session.Content.GetType().Assembly == typeof(LauncherSession).Assembly, "content owner escaped the session");

        var urls = new List<string>();
        using var client = Client((request, _) => {
            string url = request.RequestUri!.AbsoluteUri;
            urls.Add(url);
            Require(request.Headers.UserAgent.ToString() == "PCL-Living-Fork", "content user agent changed");
            return Text(url == Address ? Markup : "v2");
        });
        var content = new LauncherContentDownload(client);
        var page = content.FetchHomepageAsync(Address, "v1").GetAwaiter().GetResult();
        Require(page == new HomepageContent("v2", Markup) &&
            urls.SequenceEqual(["https://example.invalid/Custom.XAML.ini?topic=home", Address]), "version path or page body changed");
        urls.Clear();
        Require(content.FetchHomepageAsync(Address, "v2").GetAwaiter().GetResult() is null && urls.Count == 1, "cache hit redownloaded the page");
        urls.Clear();
        Require(content.FetchHomepageAsync(Address, null).GetAwaiter().GetResult() == page && urls.Count == 2, "forced load skipped the page");

        const string directory = "https://example.invalid/news/?topic=home";
        foreach (var version in new[] { "", new string('v', 1001), new string('v', LauncherContentDownload.VersionBytes + 1), null }) {
            int failures = 0;
            using var failed = Client((request, index) => {
                if (index == 1) {
                    Require(request.RequestUri!.AbsoluteUri == "https://example.invalid/news/version?topic=home", "directory version address");
                    return version is null ? new(HttpStatusCode.NotFound) : Text(version);
                }
                Require(index == 2 && request.RequestUri!.AbsoluteUri == directory, "fallback did not read the selected page");
                return Text(Markup);
            });
            var result = new LauncherContentDownload(failed).FetchHomepageAsync(directory, version,
                versionFailure: _ => failures++).GetAwaiter().GetResult();
            Require(result == new HomepageContent("", Markup) && failures == (version == "" ? 0 : 1), "invalid version blocked a valid page");
        }
        using var invalidPage = Client((_, index) => index == 1 ? Text("v1") : Text(new string('x', LauncherContentDownload.MarkupBytes + 1)));
        Reject<InvalidDataException>(() => new LauncherContentDownload(invalidPage).FetchHomepageAsync(Address, null).GetAwaiter().GetResult());
    }

    private static void LocalFilesAndOrigins()
    {
        using var client = Client((_, _) => throw new InvalidOperationException("an invalid address reached the transport"));
        var content = new LauncherContentDownload(client);
        foreach (string address in new[] { "", "/page", "http://example.invalid/", "file:///local", "https://user@example.invalid/page" }) {
            Reject<InvalidDataException>(() => content.FetchAsync(address, 16).GetAwaiter().GetResult());
            Reject<InvalidDataException>(() => content.FetchHomepageAsync(address, null).GetAwaiter().GetResult());
        }
        Require(LauncherContentDownload.RemoteHelpAddress("https://example.invalid/topic.JSON?v=1") != null &&
            LauncherContentDownload.RemoteHelpAddress("https://example.invalid/topic.xaml?name=.json") == null &&
            LauncherContentDownload.RemoteHelpAddress("https://user@example.invalid/topic.json") == null, "help origin policy");
        Require(LauncherContentDownload.LocalHelpName(@"指引\安装.json") == Path.Combine("指引", "安装.json"), "relative help path");
        foreach (string name in new[] { "../a.json", @"x\..\a.json", @"C:\a.json", @"\\server\a.json", "x//y.json", "a:b.json", "a.txt" })
            Require(LauncherContentDownload.LocalHelpName(name) == null, "rooted or invalid help path: " + name);

        var folder = Directory.CreateTempSubdirectory("pcl-content-");
        try {
            string path = Path.Combine(folder.FullName, "home.xaml");
            File.WriteAllText(path, Markup, Encoding.Unicode);
            int size = checked((int)new FileInfo(path).Length);
            Require(LauncherContentDownload.ReadFile(path, size) == Markup, "UTF-16 BOM was not recognized");
            Reject<InvalidDataException>(() => LauncherContentDownload.ReadFile(path, size - 1));
            File.WriteAllBytes(path, [0xc3, 0x28]);
            Reject<DecoderFallbackException>(() => LauncherContentDownload.ReadFile(path, size));
            Require(Directory.GetFiles(folder.FullName).Length == 1 && File.ReadAllBytes(path).SequenceEqual(new byte[] { 0xc3, 0x28 }),
                "content reads changed the source or wrote a cache");
        } finally { folder.Delete(true); }
        LauncherContentDownload.ValidateMarkupSize(new string('x', LauncherContentDownload.MarkupBytes));
        Reject<InvalidDataException>(() => LauncherContentDownload.ValidateMarkupSize(new string('界', LauncherContentDownload.MarkupBytes / 3 + 1)));
    }

    private static void Limits()
    {
        const int limit = LauncherContentDownload.HelpMetadataBytes;
        using var exact = Client((_, _) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[limit]) });
        Require(new LauncherContentDownload(exact).FetchAsync(Address, limit).GetAwaiter().GetResult().Length == limit, "exact limit failed");
        foreach (bool declared in new[] { true, false }) {
            using var stream = new CountingStream(new byte[limit * 2]);
            using var tooLarge = Client((_, _) => {
                var payload = new StreamContent(stream);
                if (declared) payload.Headers.ContentLength = limit * 2;
                return new(HttpStatusCode.OK) { Content = payload };
            });
            Reject<InvalidDataException>(() => new LauncherContentDownload(tooLarge).FetchAsync(Address, limit).GetAwaiter().GetResult());
            Require(stream.BytesRead == (declared ? 0 : limit + 1), "response consumed beyond the rejection point");
        }
        using var canceled = new CancellationTokenSource();
        int calls = 0;
        using var cancel = Client((_, _) => {
            calls++;
            canceled.Cancel();
            return Text("v1");
        });
        for (int pass = 0; pass < 2; ++pass)
            Reject<OperationCanceledException>(() => new LauncherContentDownload(cancel).FetchHomepageAsync(Address, null, canceled.Token).GetAwaiter().GetResult());
        Require(calls == 1, "cancellation triggered a fallback or a new request");
        using var timeout = Client((_, _) => throw new OperationCanceledException());
        Reject<TimeoutException>(() => new LauncherContentDownload(timeout).FetchAsync(Address, limit).GetAwaiter().GetResult());

        LauncherContentDownload.ValidateImageSize(4000, 4000);
        LauncherContentDownload.ValidateImageSize(8192, 1);
        foreach (var (width, height) in new[] { (4001, 4000), (8193, 1), (1, 8193), (0, 1), (1, -1), (int.MaxValue, int.MaxValue) })
            Reject<InvalidDataException>(() => LauncherContentDownload.ValidateImageSize(width, height));
    }

    private static void CachedImages()
    {
        var folder = Directory.CreateTempSubdirectory("pcl-images-");
        try {
            const string url = "https://example.invalid/a.webp";
            string path = LauncherContentDownload.ImageCachePath(folder.FullName, url);
            Require(path == Path.Combine(folder.FullName, "MyImage", url.GetStableHashCode() + ".png"), "legacy cache address");
            Require(LauncherContentDownload.ReadCachedImage(path) is null, "missing cache was a hit");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            byte[] webp = Convert.FromBase64String("UklGRh4AAABXRUJQVlA4TBEAAAAvAAAAAAdQkTIUp/+BiOh/AAA=");
            File.WriteAllBytes(path, webp);
            Require(LauncherContentDownload.ReadCachedImage(path) is { Fresh: true } fresh &&
                fresh.Bytes.SequenceEqual(webp), "fresh image changed");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-8));
            Require(LauncherContentDownload.ReadCachedImage(path) is { Fresh: false } stale &&
                stale.Bytes.SequenceEqual(webp), "stale image disappeared while awaiting refresh");
            Reject<OperationCanceledException>(() => LauncherContentDownload.ReadCachedImage(path, new CancellationToken(true)));
            using (var file = File.Open(path, FileMode.Open, FileAccess.Write, FileShare.None))
                file.SetLength(LauncherContentDownload.ImageBytes + 1L);
            Require(LauncherContentDownload.ReadCachedImage(path) is null, "oversized image was returned");
            File.WriteAllBytes(path, []);
            Require(LauncherContentDownload.ReadCachedImage(path) is null, "empty image was returned");
        } finally { folder.Delete(true); }
    }

    private static void Redirects()
    {
        const string api = "https://api.curseforge.com/";
        Require(SafeRedirectHandler.IsCurseForgeRequest(new Uri("https://API.CURSEFORGE.COM.:443/file")), "trusted API origin rejected");
        foreach (var value in new[] { "https://api.curseforge.com.example.invalid/", "https://api.curseforge.com:444/",
            "http://api.curseforge.com/", "https://user@api.curseforge.com/" })
            Require(!SafeRedirectHandler.IsCurseForgeRequest(new Uri(value)), "untrusted origin matched API: " + value);

        int calls = 0;
        using var client = Client((request, index) => {
            calls++;
            Require(request.Headers.Contains("Authorization") == (index == 1), "authorization survived a redirect");
            foreach (string key in new[] { "Cookie", "Proxy-Authorization", "x-api-key", "Host" })
                Require(request.Headers.Contains(key) == (index <= 2), "wrong credential state on hop " + index + " for " + key);
            return index switch {
                1 => Redirect("/v1/next"),
                2 => Redirect("https://cdn.example.invalid/archive"),
                3 => Redirect(api + "return"),
                _ => Text("ok")
            };
        });
        using var start = new HttpRequestMessage(HttpMethod.Get, api);
        start.Headers.Add("Authorization", "Bearer fixture");
        start.Headers.Add("Cookie", "test=fixture");
        start.Headers.Add("Proxy-Authorization", "Basic Zml4dHVyZQ==");
        start.Headers.Add("x-api-key", "fixture");
        start.Headers.Host = "api.curseforge.com";
        using var response = client.SendAsync(start).GetAwaiter().GetResult();
        Require(calls == 4 && response.IsSuccessStatusCode && start.Headers.Contains("Authorization"), "redirect chain changed original request");

        foreach (string address in new[] { "http://example.invalid/", "file:///local", "https://user@example.invalid/" }) {
            int sent = 0;
            using var unsafeRedirect = Client((_, _) => { sent++; return Redirect(address); });
            Reject<HttpRequestException>(() => new LauncherContentDownload(unsafeRedirect).FetchAsync(Address, 100).GetAwaiter().GetResult());
            Require(sent == 1, "unsafe redirect followed");
        }
    }

    private static void RedirectMethods()
    {
        foreach (int status in new[] { 301, 302, 303, 307, 308 }) {
            using var client = Client((request, index) => {
                if (index == 1) return Redirect("/next", status);
                if (status is 307 or 308)
                    Require(request.Method == HttpMethod.Post && request.Content!.ReadAsStringAsync().GetAwaiter().GetResult() == "payload",
                        "redirect must preserve the POST body");
                else Require(request.Method == HttpMethod.Get && request.Content is null, "redirect must drop the POST body");
                return Text("ok");
            });
            using var response = client.PostAsync(Address, new StringContent("payload")).GetAwaiter().GetResult();
            Require(response.IsSuccessStatusCode, "redirect failed");
        }
        int calls = 0;
        using var loop = Client((_, _) => { calls++; return Redirect("/again"); });
        Reject<HttpRequestException>(() => loop.GetAsync(Address).GetAwaiter().GetResult());
        Require(calls == 11, "redirect budget changed");
    }

    private static HttpResponseMessage Text(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text) };
    private static HttpResponseMessage Redirect(string value, int status = 302) =>
        new((HttpStatusCode)status) { Headers = { Location = new Uri(value, UriKind.RelativeOrAbsolute) } };

    private static HttpClient Client(Func<HttpRequestMessage, int, HttpResponseMessage> respond) =>
        new(new SafeRedirectHandler(new ScriptedHandler(respond)));

    private sealed class ScriptedHandler(Func<HttpRequestMessage, int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        private int calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            return Task.FromResult(respond(request, ++calls));
        }
    }

    private sealed class CountingStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
        internal int BytesRead { get; private set; }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int count = await base.ReadAsync(buffer, cancellationToken);
            BytesRead += count;
            return count;
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }
}

// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.Diagnostics;
using System.Net;
using System.Net.Http;

namespace PCLCS;

/// <summary>A response, even a 401/405, confirms reachability only. No user or proxy identity is retained.</summary>
public sealed record MicrosoftLoginProbe(string Host, int? Status, LoginFailureKind? Failure, bool? ViaProxy, long ElapsedMs) {
    public string Service => LauncherText.Get(Host switch {
        "login.microsoftonline.com" => "Microsoft 网页授权",
        "login.live.com" => "Microsoft 会话刷新",
        "user.auth.xboxlive.com" => "Xbox 登录",
        "xsts.auth.xboxlive.com" => "Xbox 安全验证（XSTS）",
        "api.minecraftservices.com" => "Minecraft 服务",
        _ => Host
    });
    public string Route => LauncherText.Get(ViaProxy switch { true => "使用代理", false => "直连", _ => "代理状态未知" });
    public string Result => Failure is { } reason ? MicrosoftLoginFailure.Describe(reason) : LauncherText.Get("已收到响应");
    public string Details => Route + (Status is { } code ? $" · HTTP {code}" : "") + $" · {ElapsedMs} ms";
}

public static partial class MicrosoftLoginNetwork {
    public static Task<IReadOnlyList<MicrosoftLoginProbe>> DiagnoseAsync(MicrosoftLoginStage failed, CancellationToken token) =>
        Task.Run(async () => {
            // Deliberately separate from authenticated requests, cookies and the local response cache.
            var proxy = HttpClient.DefaultProxy;
            using var client = new HttpClient(new HttpClientHandler {
                UseCookies = false, AllowAutoRedirect = false, Proxy = proxy
            }) { Timeout = Timeout.InfiniteTimeSpan };
            return await DiagnoseAsync(client, proxy, failed, token).ConfigureAwait(false);
        }, token);

    internal static async Task<IReadOnlyList<MicrosoftLoginProbe>> DiagnoseAsync(HttpClient client, IWebProxy proxy,
        MicrosoftLoginStage failed, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        var services = Enum.GetValues<MicrosoftLoginStage>().Prepend(failed).Select(Endpoint)
            .Select(uri => new Uri(uri.GetLeftPart(UriPartial.Authority))).Distinct().ToArray();
        return await Task.WhenAll(services.Select(Probe)).ConfigureAwait(false);

        async Task<MicrosoftLoginProbe> Probe(Uri address) {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var timer = Stopwatch.StartNew();
            bool? via = null;
            try {
                try { via = !proxy.IsBypassed(address); }
                catch (Exception e) when (e is WebException or InvalidOperationException or NotSupportedException) { }
                using var request = new HttpRequestMessage(HttpMethod.Head, address);
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                    .ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                int status = (int)response.StatusCode;
                LoginFailureKind? problem = status switch {
                    407 => LoginFailureKind.Proxy, 408 or 504 => LoginFailureKind.Timeout,
                    429 => LoginFailureKind.Limited, >= 500 and not 501 => LoginFailureKind.Service, _ => null
                };
                return new(address.Host, status, problem, via, timer.ElapsedMilliseconds);
            } catch (Exception error) when (!token.IsCancellationRequested) {
                var kind = Classify(error, out var code);
                return new(address.Host, code, kind, via, timer.ElapsedMilliseconds);
            }
        }
    }
}

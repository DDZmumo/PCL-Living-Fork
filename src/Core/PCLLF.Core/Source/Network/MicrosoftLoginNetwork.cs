// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Authentication;
using MeloongCore;

namespace PCLCS;

public enum MicrosoftLoginStage { DeviceCode, DeviceToken, Refresh, Xbox, Xsts, GameToken, Entitlements, Profile }
public enum LoginFailureKind { Refused, Dns, Timeout, Unreachable, Interrupted, Proxy, Tls, Limited, Service, Account, InvalidResponse, Unknown }

/// <summary>Only structured, non-credential data crosses the login loader and UI boundary.</summary>
public sealed class MicrosoftLoginFailure : Exception {
    public MicrosoftLoginStage Stage { get; }
    public string Host => MicrosoftLoginNetwork.Endpoint(Stage).Host;
    public LoginFailureKind Kind { get; }
    public string Reason => Describe(Kind);
    public int Attempts { get; }
    public int? Status { get; }
    public string Advice { get; }
    public string EndpointSummary => $"{Host}:443" + (Status is int code ? $" · HTTP {code}" : "") +
        " · " + LauncherText.Format("已尝试 {0} 次", Attempts);
    public string Details => $"{EndpointSummary} · {Stage} · {Kind}";
    public static string? Summary(Exception? error) => Find(error) is { } failure
        ? failure.Message + " " + failure.Advice : null;

    internal MicrosoftLoginFailure(MicrosoftLoginStage stage, LoginFailureKind kind, int attempts, int? status = null,
        TimeSpan? retryAfter = null) : base(LauncherText.Format("{0}失败，{1}", MicrosoftLoginNetwork.StageName(stage), Describe(kind))) {
        Stage = stage;
        Kind = kind;
        Attempts = attempts;
        Status = status;
        Advice = kind switch {
            LoginFailureKind.Refused => LauncherText.Get("请检查系统代理或加速器是否正常运行，确认防火墙允许启动器联网。也可以换用手机热点再试。"),
            LoginFailureKind.Dns => LauncherText.Get("请检查网络和 DNS 设置，或切换网络后重试。"),
            LoginFailureKind.Timeout or LoginFailureKind.Interrupted or LoginFailureKind.Unreachable =>
                LauncherText.Get("请检查网络连接和代理设置，或换用手机热点再试。"),
            LoginFailureKind.Proxy => LauncherText.Get("请检查系统代理的地址、端口和登录状态，然后重试。"),
            LoginFailureKind.Tls => LauncherText.Get("请校准系统日期和时间，检查代理或安全软件是否拦截了 HTTPS 连接。"),
            LoginFailureKind.Limited or LoginFailureKind.Service when retryAfter is { TotalSeconds: > 0 } =>
                LauncherText.Format("请至少等待 {0} 秒后再试。", Math.Ceiling(retryAfter.Value.TotalSeconds)),
            LoginFailureKind.Limited => LauncherText.Get("请稍等几分钟再试，避免连续点击登录。"),
            LoginFailureKind.Service => LauncherText.Get("请稍后再试。如果其他服务也无法连接，可以运行网络诊断。"),
            LoginFailureKind.Account => LauncherText.Get("请重新登录，并检查 Microsoft 账号和 Xbox 资料是否可用。"),
            LoginFailureKind.InvalidResponse => LauncherText.Get("请检查网络是否需要网页登录，或检查代理后再试。"),
            _ => LauncherText.Get("请稍后重试。如果问题持续出现，可以复制诊断信息反馈。")
        };
    }

    internal static string Describe(LoginFailureKind kind) => LauncherText.Get(kind switch {
        LoginFailureKind.Refused => "连接被拒绝。",
        LoginFailureKind.Dns => "无法解析服务地址。",
        LoginFailureKind.Timeout => "连接超时。",
        LoginFailureKind.Unreachable => "网络不可达。",
        LoginFailureKind.Interrupted => "连接中断。",
        LoginFailureKind.Proxy => "无法通过代理连接。",
        LoginFailureKind.Tls => "无法建立安全连接。",
        LoginFailureKind.Limited => "登录请求过于频繁。",
        LoginFailureKind.Service => "服务暂时不可用。",
        LoginFailureKind.Account => "服务拒绝了登录授权。",
        LoginFailureKind.InvalidResponse => "服务返回了无法识别的内容。",
        _ => "未能完成登录。"
    });

    public static MicrosoftLoginFailure? Find(Exception? error) {
        for (var current = error; current != null; current = current.InnerException)
            if (current is MicrosoftLoginFailure failure) return failure;
        return null;
    }
}

public static partial class MicrosoftLoginNetwork {
    internal sealed class ResponseError(HttpStatusCode code, string? body, TimeSpan? delay)
        : HttpRequestCodeException($"HTTP {(int)code}", code, body) {
        internal TimeSpan? RetryAfter { get; } = delay;
    }

    // One wire request per attempt. Do not feed credential-bearing bodies to
    // the download cache, redirect handler, parallel race or generic retry loop.
    public static string Send(HttpClient client, LegacyLaunchRequest request) {
        if (request.Kind != LegacyLaunchRequestKind.MicrosoftLogin ||
            !Enum.GetValues<MicrosoftLoginStage>().Any(stage => Endpoint(stage).AbsoluteUri == request.Url))
            throw new InvalidOperationException("Invalid Microsoft login endpoint.");
        request.Cancellation.ThrowIfCancellationRequested();
        using var message = new HttpRequestMessage(request.Method ?? HttpMethod.Get, request.Url);
        if (request.Content is string content)
            message.Content = new StringContent(content, request.Encoding ?? System.Text.Encoding.UTF8,
                request.ContentType ?? "application/json");
        if (request.Headers is { } headers)
            for (int i = 0; i < headers.GetLength(0); i++)
                message.Headers.TryAddWithoutValidation(headers[i, 0], headers[i, 1]);
        using var response = client.SendAsync(message, request.Cancellation).GetAwaiter().GetResult();
        var body = response.Content.ReadAsStringAsync(request.Cancellation).GetAwaiter().GetResult();
        if (!response.IsSuccessStatusCode) {
            var header = response.Headers.RetryAfter;
            var wait = header?.Delta ?? (header?.Date - (response.Headers.Date ?? DateTimeOffset.UtcNow));
            throw new ResponseError(response.StatusCode, body, wait);
        }
        return body;
    }

    internal static Uri Endpoint(MicrosoftLoginStage stage) => new(stage switch {
        MicrosoftLoginStage.DeviceCode => "https://login.microsoftonline.com/consumers/oauth2/v2.0/devicecode",
        MicrosoftLoginStage.DeviceToken => "https://login.microsoftonline.com/consumers/oauth2/v2.0/token",
        MicrosoftLoginStage.Refresh => "https://login.live.com/oauth20_token.srf",
        MicrosoftLoginStage.Xbox => "https://user.auth.xboxlive.com/user/authenticate",
        MicrosoftLoginStage.Xsts => "https://xsts.auth.xboxlive.com/xsts/authorize",
        MicrosoftLoginStage.GameToken => "https://api.minecraftservices.com/authentication/login_with_xbox",
        MicrosoftLoginStage.Entitlements => "https://api.minecraftservices.com/entitlements/mcstore",
        MicrosoftLoginStage.Profile => "https://api.minecraftservices.com/minecraft/profile",
        _ => throw new ArgumentOutOfRangeException(nameof(stage))
    });

    public static string StageName(MicrosoftLoginStage stage) => LauncherText.Get(stage switch {
        MicrosoftLoginStage.DeviceCode => "获取 Microsoft 登录代码",
        MicrosoftLoginStage.DeviceToken => "等待 Microsoft 授权",
        MicrosoftLoginStage.Refresh => "刷新 Microsoft 登录",
        MicrosoftLoginStage.Xbox => "登录 Xbox",
        MicrosoftLoginStage.Xsts => "Xbox 安全验证（XSTS）",
        MicrosoftLoginStage.GameToken => "登录 Minecraft",
        MicrosoftLoginStage.Entitlements => "验证 Minecraft 游戏所有权",
        MicrosoftLoginStage.Profile => "读取 Minecraft 玩家档案",
        _ => "正版登录"
    });

    // Each attempt runs synchronously on the login worker. No other phase is replayed.
    internal static T Execute<T>(MicrosoftLoginStage stage, Func<CancellationToken,T> send, CancellationToken cancellation,
        Action<TimeSpan, CancellationToken>? pause = null) {
        var start = Stopwatch.StartNew();
        var budget = TimeSpan.FromSeconds(24);
        for (int attempt = 1; ; attempt++) {
            cancellation.ThrowIfCancellationRequested();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            var remaining = budget - start.Elapsed;
            if (remaining <= TimeSpan.Zero) throw new MicrosoftLoginFailure(stage, LoginFailureKind.Timeout, attempt - 1);
            deadline.CancelAfter(remaining < TimeSpan.FromSeconds(10) ? remaining : TimeSpan.FromSeconds(10));
            try {
                T value = send(deadline.Token);
                cancellation.ThrowIfCancellationRequested();
                return value;
            } catch (Exception error) when (error is not (MicrosoftLoginFailure or ThreadInterruptedException)) {
                cancellation.ThrowIfCancellationRequested();
                if (error is OperationCanceledException cancelled &&
                    (!deadline.IsCancellationRequested || !cancelled.CancellationToken.CanBeCanceled)) throw;
                if (error is MicrosoftLoginMessage) throw;
                var kind = Classify(error, out int? status);
                if (kind == LoginFailureKind.Unknown) throw;
                var delay = TimeSpan.FromMilliseconds((attempt == 1 ? 500 : 1200) + Random.Shared.Next(150));
                var serverDelay = (error as ResponseError)?.RetryAfter;
                if (serverDelay > delay) delay = serverDelay.Value;
                bool retry = Transient(kind) || kind == LoginFailureKind.Limited && serverDelay is { TotalSeconds: > 0 };
                if (attempt >= 3 || !retry || delay.TotalSeconds > 5 || start.Elapsed + delay >= budget)
                    throw new MicrosoftLoginFailure(stage, kind, attempt, status, serverDelay);
                if (pause != null) pause(delay, cancellation);
                else Task.Delay(delay, cancellation).GetAwaiter().GetResult();
            }
        }
    }

    private static bool Transient(LoginFailureKind kind) => kind is LoginFailureKind.Refused or LoginFailureKind.Dns
        or LoginFailureKind.Timeout or LoginFailureKind.Unreachable or LoginFailureKind.Interrupted or LoginFailureKind.Service;

    internal static LoginFailureKind Classify(Exception error, out int? status) {
        status = null;
        var fallback = LoginFailureKind.Unknown;
        for (Exception? e = error; e != null; e = e.InnerException) {
            if (e is HttpRequestException http) {
                // Shared's HttpRequestCodeException hides HttpRequestException.StatusCode.
                HttpStatusCode? response = http is HttpRequestCodeException code ? code.StatusCode : http.StatusCode;
                // A CONNECT failure can carry the proxy's HTTP status (including
                // 403 or 502). The sign-in service has not received the request.
                if (http.HttpRequestError == HttpRequestError.ProxyTunnelError) {
                    status = (int?)response;
                    return LoginFailureKind.Proxy;
                }
                if (response is { } received) {
                    status = (int)received;
                    return status switch {
                        407 => LoginFailureKind.Proxy,
                        408 or 504 => LoginFailureKind.Timeout,
                        429 => LoginFailureKind.Limited,
                        500 or 502 or 503 => LoginFailureKind.Service,
                        400 or 401 or 403 => LoginFailureKind.Account,
                        _ => LoginFailureKind.InvalidResponse
                    };
                }
                switch (http.HttpRequestError) {
                    case HttpRequestError.NameResolutionError: return LoginFailureKind.Dns;
                    case HttpRequestError.SecureConnectionError: return LoginFailureKind.Tls;
                    case HttpRequestError.ConnectionError:
                    case HttpRequestError.ResponseEnded: fallback = LoginFailureKind.Interrupted; break;
                    default: fallback = LoginFailureKind.InvalidResponse; break;
                }
            }
            if (e is SocketException socket) return socket.SocketErrorCode switch {
                SocketError.ConnectionRefused => LoginFailureKind.Refused,
                SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain or SocketError.NoRecovery => LoginFailureKind.Dns,
                SocketError.TimedOut => LoginFailureKind.Timeout,
                SocketError.HostUnreachable or SocketError.NetworkDown or SocketError.NetworkUnreachable => LoginFailureKind.Unreachable,
                SocketError.AccessDenied => LoginFailureKind.Refused,
                _ => LoginFailureKind.Interrupted
            };
            if (e is AuthenticationException) return LoginFailureKind.Tls;
            if (e is TimeoutException or OperationCanceledException) return LoginFailureKind.Timeout;
            if (e is WebException web) fallback = web.Status switch {
                WebExceptionStatus.ProxyNameResolutionFailure => LoginFailureKind.Proxy,
                WebExceptionStatus.NameResolutionFailure => LoginFailureKind.Dns,
                WebExceptionStatus.Timeout => LoginFailureKind.Timeout,
                WebExceptionStatus.TrustFailure or WebExceptionStatus.SecureChannelFailure => LoginFailureKind.Tls,
                _ => LoginFailureKind.Interrupted
            };
            if (e is Newtonsoft.Json.JsonException or FormatException or InvalidDataException)
                fallback = LoginFailureKind.InvalidResponse;
        }
        return fallback;
    }
}

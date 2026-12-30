// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.Net;
using System.Net.Http;
using MeloongCore;
using Newtonsoft.Json.Linq;

namespace PCLCS;

public static partial class MicrosoftLoginNetwork {
    private static int Seconds(JToken? value, int fallback = 0) => value == null ? fallback :
        value is JValue { Type: JTokenType.Integer or JTokenType.String } &&
        int.TryParse(value.ToString(), out int seconds) && seconds is > 0 and <= 86400 ? seconds : 0;

    internal static void ValidateDeviceChallenge(JObject prepared) {
        if (prepared["user_code"] is not JValue { Value: string user } || string.IsNullOrWhiteSpace(user) ||
            prepared["device_code"] is not JValue { Value: string device } || string.IsNullOrWhiteSpace(device) ||
            Seconds(prepared["expires_in"]) == 0 || Seconds(prepared["interval"], 5) == 0 ||
            prepared["verification_uri"] is not JValue { Value: string url } ||
            !Uri.TryCreate(url, UriKind.Absolute, out var address) || address.Scheme != Uri.UriSchemeHttps ||
            address.UserInfo.Length != 0 || !address.IsDefaultPort ||
            !(address.IdnHost == "microsoft.com" || address.IdnHost.EndsWith(".microsoft.com", StringComparison.OrdinalIgnoreCase) ||
              address.IdnHost is "aka.ms" or "login.live.com" or "login.microsoftonline.com"))
            throw new MicrosoftLoginFailure(MicrosoftLoginStage.DeviceCode, LoginFailureKind.InvalidResponse, 1);
    }

    // RFC 8628 section 3.5. Normal authorization_pending responses are not
    // transport failures. slow_down increases this and all subsequent waits.
    public static LegacyLaunchDeviceResult PollDevice(JObject prepared, string clientId,
        Func<LegacyLaunchRequest, string> send, CancellationToken cancellation) =>
        PollDevice(prepared, clientId, send, cancellation, (delay, token) => Task.Delay(delay, token).GetAwaiter().GetResult());

    internal static LegacyLaunchDeviceResult PollDevice(JObject prepared, string clientId,
        Func<LegacyLaunchRequest, string> send, CancellationToken cancellation, Action<TimeSpan, CancellationToken> pause) {
        const MicrosoftLoginStage stage = MicrosoftLoginStage.DeviceToken;
        cancellation.ThrowIfCancellationRequested();
        int lifetime = Seconds(prepared["expires_in"]), seconds = Seconds(prepared["interval"], 5);
        if (prepared["device_code"] is not JValue { Value: string code } || string.IsNullOrWhiteSpace(code) ||
            lifetime == 0 || seconds == 0)
            throw new MicrosoftLoginFailure(stage, LoginFailureKind.InvalidResponse, 0);

        using var expiry = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        expiry.CancelAfter(TimeSpan.FromSeconds(lifetime));
        var interval = TimeSpan.FromSeconds(seconds);
        int failures = 0;
        var form = "grant_type=urn:ietf:params:oauth:grant-type:device_code&client_id=" + Uri.EscapeDataString(clientId) +
            "&device_code=" + Uri.EscapeDataString(code) + "&scope=XboxLive.signin%20offline_access";
        try {
            while (true) {
                pause(interval, expiry.Token);
                expiry.Token.ThrowIfCancellationRequested();
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(expiry.Token);
                attempt.CancelAfter(TimeSpan.FromSeconds(10));
                try {
                    string response = send(new LegacyLaunchRequest {
                        Kind = LegacyLaunchRequestKind.MicrosoftLogin, Url = Endpoint(stage).AbsoluteUri,
                        Cancellation = attempt.Token, Method = HttpMethod.Post, Content = form,
                        ContentType = "application/x-www-form-urlencoded", RequireJson = true
                    });
                    expiry.Token.ThrowIfCancellationRequested();
                    var json = JObject.Parse(response);
                    if (json["access_token"] is not JValue { Value: string access } || string.IsNullOrWhiteSpace(access) ||
                        json["refresh_token"] is not JValue { Value: string refresh } || string.IsNullOrWhiteSpace(refresh))
                        throw new InvalidDataException("Missing device grant.");
                    return new LegacyLaunchDeviceResult {
                        Kind = LegacyLaunchDeviceResultKind.Tokens, AccessToken = access, RefreshToken = refresh
                    };
                } catch (Exception error) when (error is not (ThreadInterruptedException or MicrosoftLoginFailure)) {
                    expiry.Token.ThrowIfCancellationRequested();
                    if (error is OperationCanceledException && !attempt.IsCancellationRequested) throw;
                    if (error is HttpRequestCodeException { StatusCode: HttpStatusCode.BadRequest } request) {
                        var body = request.Response ?? "";
                        string? reason = null;
                        try { reason = (JObject.Parse(body)["error"] as JValue)?.Value as string; }
                        catch (Newtonsoft.Json.JsonException) { }
                        if (string.IsNullOrWhiteSpace(reason))
                            throw new MicrosoftLoginFailure(stage, LoginFailureKind.InvalidResponse, failures + 1, 400);
                        if (reason is "authorization_pending" or "slow_down") {
                            if (reason == "slow_down") interval += TimeSpan.FromSeconds(5);
                            failures = 0;
                            continue;
                        }
                        if (reason is "authorization_declined" or "access_denied") throw new MicrosoftLoginMessage("$你已拒绝 Microsoft 登录授权。");
                        if (reason == "expired_token") throw Expired();
                        if (body.Contains("Account security interrupt"))
                            throw new MicrosoftLoginMessage("$该账号由于安全问题无法登陆，请前往微软账户页获取更多信息。");
                        if (body.Contains("service abuse")) throw new MicrosoftLoginMessage("$非常抱歉，该账号已被微软封禁，无法登录。");
                        if (body.Contains("AADSTS70000")) return new LegacyLaunchDeviceResult { Kind = LegacyLaunchDeviceResultKind.Restart };
                    }
                    var kind = Classify(error, out var status);
                    var serverDelay = (error as ResponseError)?.RetryAfter;
                    if (++failures >= 3 || !Transient(kind) || serverDelay is { TotalSeconds: > 5 })
                        throw new MicrosoftLoginFailure(stage, kind, failures, status, serverDelay);
                    interval = TimeSpan.FromSeconds(Math.Min(86400, interval.TotalSeconds * 2));
                    if (serverDelay > interval) interval = serverDelay.Value;
                }
            }
        } catch (OperationCanceledException) when (!cancellation.IsCancellationRequested && expiry.IsCancellationRequested) {
            throw Expired();
        }
        static Exception Expired() => new MicrosoftLoginMessage("$登录验证码已过期，请重新登录。");
    }
}

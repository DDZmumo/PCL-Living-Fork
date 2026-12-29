// SPDX-License-Identifier: MPL-2.0
using System.Net.Sockets;
using System.Net;
using System.Net.Http.Headers;
using Newtonsoft.Json.Linq;
using PCLCS;

internal static class MicrosoftLoginNetworkTests {
    internal static IEnumerable<(string Name, Action Run)> Cases() {
        yield return ("Xbox login backs off on refusal and returns a safe, actionable XSTS message", XstsRefusal);
        yield return ("Microsoft login honors Retry-After without replaying auth denials or logging the response", ServerDelay);
        yield return ("Microsoft device authorization uses the service interval, slow_down and timeout backoff", DeviceFlow);
        yield return ("Microsoft login diagnostic probes only allowlisted hosts without credentials, redirects or bodies", Probes);
        yield return ("Microsoft login distinguishes transient, permanent and cancelled operations", RetryBoundaries);
        yield return ("Microsoft login rejects an incomplete or unsafe device challenge before any browser prompt", DeviceChallenge);
        yield return ("Microsoft login handles malformed device token errors without forwarding server content", DeviceError);
    }

    private static void Check(bool result, string reason) {
        if (!result) throw new InvalidOperationException(reason);
    }

    private static void DeviceChallenge() {
        var valid = new JObject { ["user_code"] = "private-code", ["device_code"] = "private-device",
            ["verification_uri"] = "https://www.microsoft.com/link", ["expires_in"] = 900 };
        MicrosoftLoginNetwork.ValidateDeviceChallenge(valid);
        foreach (var (key, value) in new (string, JToken)[] {
            ("user_code", " "), ("device_code", ""), ("verification_uri", "file:///C:/temp/"),
            ("verification_uri", "https://notmicrosoft.com/"),
            ("verification_uri", "https://user:private@www.microsoft.com/"), ("interval", -1),
            ("expires_in", 0), ("expires_in", new JObject())
        }) {
            var malformed = (JObject)valid.DeepClone();
            malformed[key] = value;
            try {
                MicrosoftLoginNetwork.ValidateDeviceChallenge(malformed);
                throw new InvalidOperationException("Malformed device authorization was accepted.");
            } catch (MicrosoftLoginFailure error) {
                Check(error.Kind == LoginFailureKind.InvalidResponse && !error.ToString().Contains("private"),
                    "The challenge was printed or attributed to an unrelated step.");
            }
        }
    }

    private static void RetryBoundaries() {
        foreach (var (error, kind, expected) in new (Exception, LoginFailureKind, int)[] {
            (new SocketException((int)SocketError.HostNotFound), LoginFailureKind.Dns, 3),
            (new TimeoutException(), LoginFailureKind.Timeout, 3),
            (new HttpRequestException(HttpRequestError.ProxyTunnelError, "private"), LoginFailureKind.Proxy, 1),
            (new HttpRequestException(HttpRequestError.ProxyTunnelError, "private", null, HttpStatusCode.Forbidden), LoginFailureKind.Proxy, 1),
            (new HttpRequestException(HttpRequestError.ProxyTunnelError, "private", null, HttpStatusCode.BadGateway), LoginFailureKind.Proxy, 1),
            (new HttpRequestException("private", new System.Security.Authentication.AuthenticationException("private")), LoginFailureKind.Tls, 1),
            (new HttpRequestException("private", null, HttpStatusCode.TooManyRequests), LoginFailureKind.Limited, 1),
            (new HttpRequestException("private", null, HttpStatusCode.ServiceUnavailable), LoginFailureKind.Service, 3),
            (new Newtonsoft.Json.JsonReaderException("private"), LoginFailureKind.InvalidResponse, 1)
        }) {
            int count = 0;
            try {
                MicrosoftLoginNetwork.Execute<string>(MicrosoftLoginStage.Xbox, _ => { count++; throw error; }, default, (_, _) => { });
                throw new InvalidOperationException("A failed transport returned successfully.");
            } catch (MicrosoftLoginFailure failure) {
                var wrapped = new Exception("loader", failure);
                Check(count == expected && failure.Kind == kind && MicrosoftLoginFailure.Find(wrapped) == failure &&
                    MicrosoftLoginFailure.Summary(wrapped)!.Contains(failure.Advice) && !failure.Details.Contains("private"),
                    "Login error was reclassified, replayed, or exposed a secret.");
                if (error is HttpRequestException http)
                    Check((int?)http.StatusCode == failure.Status, "The HTTP status was lost.");
            }
        }
        int calls = 0;
        using var cancel = new CancellationTokenSource();
        try {
            MicrosoftLoginNetwork.Execute<string>(MicrosoftLoginStage.Refresh,
                _ => { calls++; throw new TimeoutException(); }, cancel.Token, (_, _) => cancel.Cancel());
            throw new InvalidOperationException("Cancellation during backoff was ignored.");
        } catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        Check(calls == 1, "A login request was replayed after cancellation.");
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        using var client = new HttpClient(new Handler(_ => throw new InvalidOperationException("Network request after close.")));
        try {
            MicrosoftLoginNetwork.DiagnoseAsync(client, new WebProxy(), MicrosoftLoginStage.Profile, canceled.Token).GetAwaiter().GetResult();
            throw new InvalidOperationException("A canceled diagnostic succeeded.");
        } catch (OperationCanceledException) when (canceled.IsCancellationRequested) { }
    }

    private static void DeviceError() {
        var challenge = new JObject { ["expires_in"] = 900, ["interval"] = 5, ["device_code"] = "fixture" };
        foreach (string body in new[] { """{"error":{"code":"private"}}""", "<html>private</html>", "{}", """{"error":true}""" }) {
            int requests = 0;
            try {
                MicrosoftLoginNetwork.PollDevice(challenge, "client", _ => {
                    requests++;
                    throw new MeloongCore.HttpRequestCodeException("private", HttpStatusCode.BadRequest, body);
                }, default, (_, _) => { });
                throw new InvalidOperationException("Malformed error was treated as success.");
            } catch (MicrosoftLoginFailure failure) {
                Check(requests == 1 && failure.Stage == MicrosoftLoginStage.DeviceToken &&
                    failure.Kind == LoginFailureKind.InvalidResponse && failure.Status == 400 &&
                    !failure.ToString().Contains("private"), "The malformed error was retried or exposed.");
            }
        }
    }

    private static void Probes() {
        var seen = new System.Collections.Concurrent.ConcurrentBag<string>();
        using var client = new HttpClient(new Handler(request => {
            var uri = request.RequestUri!;
            Check(request.Method == HttpMethod.Head && uri.Scheme == "https" && uri.PathAndQuery == "/" &&
                request.Headers.Authorization == null && !request.Headers.Contains("Cookie") && request.Content == null,
                "Network diagnostics must not send account data.");
            seen.Add(uri.Host);
            return uri.Host switch {
                "xsts.auth.xboxlive.com" => throw new HttpRequestException("secret text", new SocketException((int)SocketError.ConnectionRefused)),
                "login.live.com" => new HttpResponseMessage(HttpStatusCode.ProxyAuthenticationRequired),
                "api.minecraftservices.com" => new HttpResponseMessage(HttpStatusCode.MethodNotAllowed),
                _ => new HttpResponseMessage(HttpStatusCode.Unauthorized)
            };
        }));
        var results = MicrosoftLoginNetwork.DiagnoseAsync(client, new WebProxy("http://alice:private@127.0.0.1:4567"),
            MicrosoftLoginStage.Xsts, default).GetAwaiter().GetResult();
        Check(seen.Distinct().Count() == 5 && seen.Count == 5 && results.Count == 5, "Incorrect service coverage.");
        Check(results[0].Host == "xsts.auth.xboxlive.com" && results[0].Failure == LoginFailureKind.Refused,
            "The endpoint that failed must be first.");
        Check(results.Single(r => r.Status == 407).Failure == LoginFailureKind.Proxy &&
            results.Single(r => r.Status == 405).Failure == null && results.Count(r => r.Failure == null) == 3,
            "HTTP reachability was conflated with login success.");
        Check(results.All(r => r.ViaProxy == true && !r.ToString().Contains("secret") && !r.ToString().Contains("private")),
            "Proxy addresses, credentials and exception messages must not appear in diagnostics.");
    }

    private static void DeviceFlow() {
        var times = new List<double>();
        int calls = 0;
        var prepared = new JObject { ["expires_in"] = 900, ["interval"] = 3, ["device_code"] = "only-a-fixture" };
        var result = MicrosoftLoginNetwork.PollDevice(prepared, "app-id", request => {
            Check(request.Cancellation.CanBeCanceled && request.Url == "https://login.microsoftonline.com/consumers/oauth2/v2.0/token" &&
                request.Kind == LegacyLaunchRequestKind.MicrosoftLogin, "Device login bypassed controlled transport.");
            return ++calls switch {
                1 => throw new MeloongCore.HttpRequestCodeException("pending", HttpStatusCode.BadRequest, """{"error":"authorization_pending"}"""),
                2 => throw new MeloongCore.HttpRequestCodeException("slow", HttpStatusCode.BadRequest, """{"error":"slow_down"}"""),
                3 => throw new TimeoutException(),
                _ => """{"access_token":"fixture","refresh_token":"fixture-refresh"}"""
            };
        }, default, (pause, _) => times.Add(pause.TotalSeconds));
        Check(result.Kind == LegacyLaunchDeviceResultKind.Tokens && calls == 4 &&
            times is [3, 3, 8, >= 16], "Pending authorization, throttling and timeouts must not share one fixed delay.");
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(reply(request));
        }
    }

    private static void ServerDelay() {
        foreach (var (status, seconds, expected) in new[] { (429, 2, 2), (503, 300, 1), (401, 1, 1), (403, 1, 1), (407, 1, 1) }) {
            int calls = 0;
            var pauses = new List<TimeSpan>();
            using var client = new HttpClient(new Handler(_ => {
                var response = new HttpResponseMessage(++calls == 1 ? (HttpStatusCode)status : HttpStatusCode.OK) {
                    Content = new StringContent(calls == 1 ? "private-server-data" : "{}")
                };
                response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
                return response;
            }));
            try {
                var result = MicrosoftLoginNetwork.Execute(MicrosoftLoginStage.Profile, token =>
                    MicrosoftLoginNetwork.Send(client, new LegacyLaunchRequest {
                        Kind = LegacyLaunchRequestKind.MicrosoftLogin, Url = "https://api.minecraftservices.com/minecraft/profile",
                        Cancellation = token
                    }), default, (delay, _) => pauses.Add(delay));
                Check(status == 429 && result == "{}" && pauses.Single().TotalSeconds >= 2, "Server minimum wait was ignored.");
            } catch (MicrosoftLoginFailure error) {
                Check(status != 429 && error.Status == status && pauses.Count == 0 && !error.ToString().Contains("private-server-data"),
                    "Unsafe authentication error or incorrect retry handling.");
            }
            Check(calls == expected, "Unexpected number of HTTP requests.");
        }
    }

    private static void XstsRefusal() {
        var pauses = new List<TimeSpan>();
        int calls = 0;
        try {
            MicrosoftLoginNetwork.Execute<string>(MicrosoftLoginStage.Xsts, _ => {
                calls++;
                throw new HttpRequestException("Bearer private-token", new SocketException((int)SocketError.ConnectionRefused));
            }, default, (delay, _) => pauses.Add(delay));
            throw new InvalidOperationException("A rejected XSTS request succeeded.");
        } catch (MicrosoftLoginFailure error) {
            Check(calls == 3 && error.Attempts == calls && pauses.Count == 2 &&
                pauses[0] >= TimeSpan.FromMilliseconds(300) && pauses[1] > pauses[0],
                "The retry count or backoff was not bounded.");
            Check(error.Host == "xsts.auth.xboxlive.com" && error.Message.Contains("拒绝") &&
                error.Message.Contains("XSTS") && error.Advice.Contains("代理"), "The failed stage or recovery advice was lost.");
            Check(!error.ToString().Contains("private-token") &&
                !error.Details.Contains("private-token") && !error.Message.Contains(" at "),
                "Sensitive exception details reached the display error.");
        }
    }
}

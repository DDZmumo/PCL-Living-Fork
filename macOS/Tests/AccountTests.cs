// SPDX-License-Identifier: MPL-2.0
using System.Net;
using Newtonsoft.Json.Linq;
using PCLLF.Mac;

// Compiled only by AccountTests.csproj. Every request terminates in this handler.
internal static class AccountTests {
    private const string Client = "aaaaaaaa-1111-2222-3333-bbbbbbbbbbbb";
    private const string Id = "ab123456789012345678901234567890";
    private const string Microsoft = "https://login.microsoftonline.com/consumers/oauth2/v2.0/";
    private const string Minecraft = "https://api.minecraftservices.com/";
    private sealed record Reply(string Url, string Body, int Status = 200, bool Foreign = false);
    private static readonly Reply Device = new(Microsoft + "devicecode",
        """{"device_code":"test+/=","user_code":"AB-CD","verification_uri":"https://www.microsoft.com/link","expires_in":900,"interval":4}""");
    private static readonly Reply Grant = new(Microsoft + "token", """{"access_token":"ms-example","refresh_token":"first+/="}""");
    private static readonly Reply Xbox = new("https://user.auth.xboxlive.com/user/authenticate", """{"Token":"xbox-example"}""");
    private static readonly Reply Xsts = new("https://xsts.auth.xboxlive.com/xsts/authorize",
        """{"Token":"xsts-example","DisplayClaims":{"xui":[{"uhs":"100","xid":"333"}]}}""");
    private static readonly Reply Login = new(Minecraft + "authentication/login_with_xbox", """{"access_token":"game-example"}""");
    private static readonly Reply License = new(Minecraft + "entitlements/mcstore", """{"items":[{"name":"game_minecraft"}]}""");
    private static readonly Reply Profile = new(Minecraft + "minecraft/profile", """{"id":"ab123456789012345678901234567890","name":"Alex"}""");
    private static readonly Reply Attributes = new(Minecraft + "player/attributes",
        """{"privileges":{"multiplayerServer":{"enabled":true},"onlineChat":{"enabled":false}},"banStatus":{"bannedScopes":{}}}""");
    private static readonly Reply[] Game = [Xbox, Xsts, Login, License, Profile, Attributes];

    private sealed class Script(params Reply[] responses) : HttpMessageHandler {
        private readonly Queue<Reply> queue = new(responses);
        internal readonly List<string> Bodies = [];
        internal readonly List<double> Delays = [];
        internal Task Wait(TimeSpan delay, CancellationToken token) {
            Delays.Add(delay.TotalSeconds);
            return Task.CompletedTask;
        }
        internal AccountClient Build() => new(new HttpClient(this), Wait);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) {
            token.ThrowIfCancellationRequested();
            var reply = queue.Dequeue();
            Check(request.RequestUri?.AbsoluteUri == reply.Url, "Unexpected request");
            bool get = reply.Url is Minecraft + "entitlements/mcstore" or Minecraft + "minecraft/profile" or Minecraft + "player/attributes";
            Check(request.Method == (get ? HttpMethod.Get : HttpMethod.Post), "HTTP method");
            Check(request.Headers.Authorization?.ToString() == (get ? "Bearer game-example" : null), "Token isolation");
            Bodies.Add(request.Content == null ? "" : await request.Content.ReadAsStringAsync(token));
            return new HttpResponseMessage((HttpStatusCode)reply.Status) {
                RequestMessage = reply.Foreign ? new HttpRequestMessage(HttpMethod.Get, "https://example.invalid") : request,
                Content = new StringContent(reply.Body)
            };
        }
    }

    private static void Check(bool condition, string code) {
        if (!condition) throw new Exception("Account regression: " + code);
    }

    private static JObject Input(string step) => new() { ["clientID"] = Client, ["step"] = step };
    private static JObject Refresh() => new() {
        ["clientID"] = Client, ["step"] = "refresh", ["expectedID"] = Id, ["refreshToken"] = "first+/="
    };
    private static async Task<JObject> Call(AccountClient client, JObject request, CancellationToken token = default) =>
        JObject.FromObject(await client.Run(request, token));

    private static async Task Reject(string message, JObject request, params Reply[] replies) {
        try { await Call(new Script(replies).Build(), request); }
        catch (Exception e) {
            Check(e.Message.Contains(message) && !e.Message.Contains("example"), "unsafe or unexpected failure " + message);
            return;
        }
        throw new Exception("Accepted invalid account response");
    }

    private static async Task Main() {
        var script = new Script([Device, Grant with { Body = """{"error":"authorization_pending"}""", Status = 400 },
            Grant with { Body = """{"error":"slow_down"}""", Status = 400 }, Grant, ..Game]);
        var client = script.Build();
        var prompt = await Call(client, Input("device"));
        Check(prompt.Value<string>("userCode") == "AB-CD" && prompt.Value<string>("verificationURL") == "https://www.microsoft.com/link", "device");
        var poll = Input("poll");
        foreach (string key in new[] { "deviceCode", "interval", "expiresAt" }) poll[key] = prompt[key];
        var result = await Call(client, poll);
        var session = result["session"]!;
        Check(session["account"]!.Value<string>("id") == Id && session.Value<bool>("multiplayer") && !session.Value<bool>("chat")
            && session.Value<string>("xuid") == "333" && session.Value<string>("accessToken") == "game-example"
            && result.Value<string>("refreshToken") == "first+/=", "session");
        Check(script.Delays.SequenceEqual([4d, 4d, 9d]), "slow down");
        Check(script.Bodies[0].Contains("scope=XboxLive.signin+offline_access") &&
            script.Bodies[1].Contains("device_code=test%2B%2F%3D") && script.Bodies[4].Contains("d=ms-example")
            && script.Bodies[6].Contains("XBL3.0 x=100;xsts-example"), "grant flow");

        var renewal = Grant with { Body = """{"access_token":"ms-example","refresh_token":"replacement"}""" };
        var banned = Attributes with { Body =
            """{"privileges":{"multiplayerServer":{"enabled":true},"onlineChat":{"enabled":true}},"banStatus":{"bannedScopes":{"MULTIPLAYER":{}}}}""" };
        var rotation = new Script(renewal, Xbox, Xsts, Login, License, Profile, banned);
        var updated = await Call(rotation.Build(), Refresh());
        Check(!updated["session"]!.Value<bool>("multiplayer") && !updated["session"]!.Value<bool>("chat"), "multiplayer ban");
        Check(rotation.Bodies[0].Contains("refresh_token=first%2B%2F%3D") && updated.Value<string>("refreshToken") == "replacement", "rotation");

        await Reject("无效响应", Input("device"), Device with { Foreign = true });
        await Reject("无效响应", Input("device"), Device with { Status = 307 });
        await Reject("无效响应", Input("device"), Device with { Body = Device.Body.Replace("www.microsoft.com", "example.invalid") });
        await Reject("无效响应", Input("device"), Device with { Body = "example INVALID" });
        await Reject("授权已被拒绝", poll, Grant with { Body = """{"error":"authorization_declined","error_description":"example"}""", Status = 400 });
        await Reject("家庭组织者", Refresh(), Grant, Xbox, Xsts with { Body = """{"XErr":2148916238}""", Status = 401 });
        await Reject("使用权", Refresh(), Grant, Xbox, Xsts, Login, License with { Body = License.Body.Replace("game_minecraft", "game_minecraft_bedrock") });
        await Reject("未找到 Java", Refresh(), Grant, Xbox, Xsts, Login, License, Profile with { Status = 404 });
        await Reject("不一致", Refresh(), Grant, Xbox, Xsts, Login, License, Profile with { Body = Profile.Body.Replace("ab12", "ff12") });
        await Reject("无效响应", Refresh(), Grant, Xbox, Xsts, Login, License, Profile, Attributes with { Body = "{}" });
        var expired = (JObject)poll.DeepClone();
        expired["expiresAt"] = DateTimeOffset.UtcNow.AddSeconds(2).ToUnixTimeSeconds();
        await Reject("已过期", expired);

        using var stop = new CancellationTokenSource();
        var stopped = new Script();
        var cancelled = new AccountClient(new HttpClient(stopped), (_, _) => { stop.Cancel(); return Task.CompletedTask; });
        try {
            await Call(cancelled, poll, stop.Token);
            throw new Exception("Account cancellation failed.");
        } catch (OperationCanceledException) when (stop.IsCancellationRequested) {}
        Check(stopped.Bodies.Count == 0, "cancelled polling");
        await Host.CheckExternalAccounts();
        await Host.CheckAppearances();
        Console.WriteLine("C# account protocol tests passed");
    }
}

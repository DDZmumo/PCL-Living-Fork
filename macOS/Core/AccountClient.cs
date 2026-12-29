// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PCLLF.Mac;

// The device step returns only what the native prompt and the poll step need.
// All Microsoft, Xbox and Minecraft requests use fixed URLs, including retries.
internal sealed class AccountClient(HttpClient http, Func<TimeSpan, CancellationToken, Task>? delay = null) {
    private const string Microsoft = "https://login.microsoftonline.com/consumers/oauth2/v2.0/";
    private const string Device = Microsoft + "devicecode", Token = Microsoft + "token";
    private const string Scope = "XboxLive.signin offline_access";
    private const string Xbox = "https://user.auth.xboxlive.com/user/authenticate";
    private const string Xsts = "https://xsts.auth.xboxlive.com/xsts/authorize";
    private const string Minecraft = "https://api.minecraftservices.com/";
    private const string Login = Minecraft + "authentication/login_with_xbox";
    private const string Profile = Minecraft + "minecraft/profile";
    private const string Licenses = Minecraft + "entitlements/mcstore";
    private const string Attributes = Minecraft + "player/attributes";
    private const string Expired = "设备代码已过期，请重新登录。";
    private const string SignInAgain = "微软授权已失效，请重新登录。";
    private const string InvalidClient = "请检查微软应用的客户端 ID、公共客户端设置及 Minecraft 服务授权。";
    private const string InvalidResponse = "登录服务返回了无效响应，请稍后重试。";

    private sealed class Failure(string message) : Exception(message) { }
    private sealed class Pending(bool slow) : Exception {
        public bool Slow => slow;
    }

    internal async Task<object> Run(JObject input, CancellationToken token) {
        try {
            token.ThrowIfCancellationRequested();
            string client = input.Value<string>("clientID") ?? "";
            if (!Guid.TryParseExact(client, "D", out var guid) || guid == Guid.Empty) throw new Failure(InvalidClient);
            switch (input.Value<string>("step")) {
                case "device":
                    return await Begin(client, token);
                case "poll": {
                    JObject grant = await Poll(input, client, token);
                    return await Validate(grant, client, null, null, token);
                }
                case "refresh": {
                    string expected = Text(input, "expectedID");
                    if (!Guid.TryParseExact(expected, "N", out var id) || id == Guid.Empty) throw new Failure(SignInAgain);
                    string previous = Text(input, "refreshToken");
                    var grant = await Send(Token, token, new FormUrlEncodedContent(new Dictionary<string, string> {
                        ["client_id"] = client, ["scope"] = Scope, ["grant_type"] = "refresh_token", ["refresh_token"] = previous
                    }));
                    return await Validate(grant, client, expected, previous, token);
                }
                default: throw new Failure("不支持的账号操作。");
            }
        } catch (Failure) { throw; }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
        catch (OperationCanceledException) { throw new Failure("连接登录服务超时，请稍后重试。"); }
        catch (HttpRequestException) { throw new Failure("无法连接登录服务，请检查网络连接。"); }
        // JSON parser, header and transport exceptions can contain raw credentials.
        catch (Exception) { throw new Failure(InvalidResponse); }
    }

    private static string Text(JToken obj, string key) =>
        obj[key] is JValue { Value: string value } && !string.IsNullOrWhiteSpace(value)
            ? value : throw new Failure(InvalidResponse);

    private async Task<object> Begin(string client, CancellationToken token) {
        var grant = await Send(Device, token, new FormUrlEncodedContent(new Dictionary<string, string> {
            ["client_id"] = client, ["scope"] = Scope
        }));
        string userCode = Text(grant, "user_code"), verificationURL = Text(grant, "verification_uri");
        int interval = grant.Value<int?>("interval") ?? 5, seconds = grant.Value<int>("expires_in");
        if (verificationURL.ToLowerInvariant() is not ("https://www.microsoft.com/link" or "https://microsoft.com/link" or
            "https://www.microsoft.com/devicelogin" or "https://microsoft.com/devicelogin" or
            "https://login.microsoftonline.com/common/oauth2/deviceauth") ||
            userCode.Length > 32 || userCode.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-') ||
            interval is <= 0 or > 86400 || seconds is <= 0 or > 86400) throw new Failure(InvalidResponse);
        long expiresAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + seconds;
        return new { userCode, verificationURL, expiresAt, interval, deviceCode = Text(grant, "device_code") };
    }

    private async Task<JObject> Poll(JObject input, string client, CancellationToken token) {
        string code = Text(input, "deviceCode");
        int interval = input.Value<int>("interval");
        var end = DateTimeOffset.FromUnixTimeSeconds(input.Value<long>("expiresAt"));
        var lifetime = end - DateTimeOffset.UtcNow;
        if (lifetime.TotalSeconds > 86400 || interval is <= 0 or > 86400) throw new Failure(InvalidResponse);
        var clock = Stopwatch.StartNew();
        while (true) {
            token.ThrowIfCancellationRequested();
            var remaining = lifetime - clock.Elapsed;
            if (remaining <= TimeSpan.Zero) throw new Failure(Expired);
            var wait = TimeSpan.FromSeconds(interval);
            await (delay ?? Task.Delay)(wait < remaining ? wait : remaining, token);
            token.ThrowIfCancellationRequested();
            if (wait >= remaining || clock.Elapsed >= lifetime || DateTimeOffset.UtcNow >= end) throw new Failure(Expired);
            try {
                return await Send(Token, token, new FormUrlEncodedContent(new Dictionary<string, string> {
                    ["client_id"] = client, ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
                    ["device_code"] = code
                }));
            } catch (Pending pending) {
                if (pending.Slow) interval += 5;
            } catch (OperationCanceledException) when (!token.IsCancellationRequested) {
                interval *= 2;
            }
        }
    }

    private async Task<object> Validate(JObject grant, string client, string? expected, string? previous, CancellationToken token) {
        string access = Text(grant, "access_token");
        string refreshToken = grant["refresh_token"] == null && previous != null ? previous : Text(grant, "refresh_token");
        var ticket = access.StartsWith("d=", StringComparison.Ordinal) ? access : "d=" + access;
        var user = await Send(Xbox, token, Json(new {
            Properties = new { AuthMethod = "RPS", SiteName = "user.auth.xboxlive.com", RpsTicket = ticket },
            RelyingParty = "http://auth.xboxlive.com", TokenType = "JWT"
        }));
        var xsts = await Send(Xsts, token, Json(new {
            Properties = new { SandboxId = "RETAIL", UserTokens = new[] { Text(user, "Token") } },
            RelyingParty = "rp://api.minecraftservices.com/", TokenType = "JWT"
        }));
        if (xsts["DisplayClaims"]?["xui"]?.First is not JObject identity) throw new Failure(InvalidResponse);
        var login = await Send(Login, token, Json(new {
            identityToken = $"XBL3.0 x={Text(identity, "uhs")};{Text(xsts, "Token")}"
        }));
        string accessToken = Text(login, "access_token");
        if (accessToken.Any(c => c < 33 || c > 126)) throw new Failure(InvalidResponse);
        var licenses = await Send(Licenses, token, bearer: accessToken);
        if (licenses["items"] is not JArray items) throw new Failure(InvalidResponse);
        if (!items.OfType<JObject>().Any(item => item.Value<string>("name") is "game_minecraft" or "product_minecraft"))
            throw new Failure("未找到 Minecraft Java 版使用权，请检查购买记录或 Game Pass 订阅。");
        var profile = await Send(Profile, token, bearer: accessToken);
        string id = Text(profile, "id").ToLowerInvariant(), name = Text(profile, "name");
        if (!Guid.TryParseExact(id, "N", out var uuid) || uuid == Guid.Empty || expected != null && expected != id ||
            name.Length > 16 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_'))
            throw new Failure("Minecraft 角色信息无效或与所选账号不一致，请重新登录。");
        var attributes = await Send(Attributes, token, bearer: accessToken);
        if (attributes["privileges"] is not JObject privileges) throw new Failure(InvalidResponse);
        var bans = attributes["banStatus"]?["bannedScopes"];
        bool Enabled(string key) => privileges[key]?["enabled"] is JValue { Value: true };
        bool multiplayer = Enabled("multiplayerServer") && bans?["MULTIPLAYER"] == null;
        bool chat = Enabled("onlineChat") && bans?["MULTIPLAYER"] == null && bans?["CHAT"] == null;
        string xuid = identity.Value<string>("xid") ?? LaunchXuid(accessToken) ?? "0";
        if (xuid.Length is 0 or > 20 || !xuid.All(char.IsAsciiDigit)) xuid = "0";
        token.ThrowIfCancellationRequested();
        return new {
            session = new { account = new { id, name, isDemo = false }, accessToken, xuid, clientID = client, multiplayer, chat },
            refreshToken
        };
    }

    // The Xbox relying party can omit xid. Use the optional Minecraft claim
    // solely for the --xuid launch argument, never to decide access rights.
    private static string? LaunchXuid(string accessToken) {
        if (accessToken.Split('.') is not [_, var payload, _]) return null;
        try {
            string encoded = payload.Replace('-', '+').Replace('_', '/');
            var bytes = Convert.FromBase64String(encoded.PadRight((encoded.Length + 3) / 4 * 4, '='));
            var body = JObject.Parse(Encoding.UTF8.GetString(bytes));
            return body.Value<string>("xuid") ?? body.Value<string>("xid");
        } catch (Exception e) when (e is FormatException or JsonException or InvalidCastException) { return null; }
    }

    private static StringContent Json(object body) =>
        new(JsonConvert.SerializeObject(body), Encoding.UTF8, "application/json");

    private async Task<JObject> Send(string endpoint, CancellationToken token, HttpContent? body = null, string? bearer = null) {
        using var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, endpoint) { Content = body };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true };
        if (bearer != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        int status = (int)response.StatusCode;
        if (response.RequestMessage?.RequestUri != new Uri(endpoint) || status is >= 300 and < 400)
            throw new Failure(InvalidResponse);
        await response.Content.LoadIntoBufferAsync(1_048_576, timeout.Token);
        string text = await response.Content.ReadAsStringAsync(timeout.Token);
        token.ThrowIfCancellationRequested();
        JObject? json = null;
        try {
            json = JObject.Parse(text, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
        } catch (JsonException) when (!response.IsSuccessStatusCode) { }
        if (!response.IsSuccessStatusCode) throw FailureFor(endpoint, status, json);
        return json ?? throw new Failure(InvalidResponse);
    }

    private static Exception FailureFor(string endpoint, int status, JObject? detail) {
        if (status == 429) return new Failure("登录尝试过于频繁，请稍后重试。");
        if (endpoint is Token or Device) {
            switch (detail?.Value<string>("error")) {
                case "authorization_pending" when endpoint == Token: return new Pending(false);
                case "slow_down" when endpoint == Token: return new Pending(true);
                case "authorization_declined" or "access_denied": return new Failure("微软授权已被拒绝。");
                case "bad_verification_code" or "expired_token": return new Failure(Expired);
                case "invalid_client" or "unauthorized_client" or "invalid_scope": return new Failure(InvalidClient);
                case "invalid_grant" or "interaction_required": return new Failure(SignInAgain);
            }
        }
        if (endpoint is Xbox or Xsts) {
            switch (detail?.Value<long?>("XErr")) {
                case 2148916233: return new Failure("请先在 Xbox 网站创建玩家档案，再重新登录。");
                case 2148916238: return new Failure("请让家庭组织者在 Xbox 家庭设置中检查此账号的权限。");
                case 2148916227 or 2148916235 or 2148916236 or 2148916237:
                    return new Failure("Xbox 服务暂时无法验证此账号，请检查账号状态和所在地区。");
            }
        }
        if (endpoint == Profile && status == 404) return new Failure("未找到 Java 版角色，请先在 Minecraft 官方启动器中创建角色。");
        if (endpoint == Login && status == 403 &&
            detail?.Value<string>("errorMessage")?.Contains("Invalid app registration", StringComparison.OrdinalIgnoreCase) == true)
            return new Failure(InvalidClient);
        if (status == 401) return new Failure(SignInAgain);
        return new Failure($"登录服务请求失败（HTTP {status}），请稍后重试。");
    }
}

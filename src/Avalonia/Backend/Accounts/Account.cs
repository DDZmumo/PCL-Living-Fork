// SPDX-License-Identifier: MPL-2.0
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PCLLF.Desktop.Backend;

public sealed class DevicePrompt(string code, string url)
{
    [System.Text.Json.Serialization.JsonIgnore, Newtonsoft.Json.JsonIgnore]
    public string Code { get; } = code;
    public string Url { get; } = url;
}

// Deliberately not a record: tokens must not appear in ToString or persisted settings.
public sealed partial class MicrosoftSession
{
    public string Name { get; }
    public string Id { get; }
    public bool Slim { get; private set; }
    public DateTimeOffset Expires { get; }
    internal string ClientId { get; }
    internal string Token { get; }
    internal string Xuid { get; }
    private byte[]? skin;
    public Stream? OpenSkin() => skin == null ? null : new MemoryStream(skin, writable: false);

    MicrosoftSession(string name, string id, string client, string token, string xuid, int seconds)
    {
        Name = name;
        Id = id;
        ClientId = client;
        Token = token;
        Xuid = xuid;
        Expires = DateTimeOffset.UtcNow.AddSeconds(seconds - 60);
    }

    public static bool Configured => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PCL_MS_CLIENT_ID"));

    internal static bool TrustedVerificationUri(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var address) && address.Scheme == "https" && address.IsDefaultPort &&
        address.UserInfo.Length == 0 && (address.IdnHost is "microsoft.com" or "aka.ms" or "login.live.com" or "login.microsoftonline.com" ||
            address.IdnHost.EndsWith(".microsoft.com", StringComparison.OrdinalIgnoreCase));

    public static async Task<MicrosoftSession> SignIn(IProgress<DevicePrompt?> prompt, CancellationToken token,
        MicrosoftCredential? credential = null)
    {
        string id = Environment.GetEnvironmentVariable("PCL_MS_CLIENT_ID")?.Trim() ?? "";
        if (id.Length == 0) throw new InvalidOperationException("缺少 PCL_MS_CLIENT_ID，请使用已获 Minecraft 游戏服务授权的应用 ID。");
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 1024 * 1024 };
        return await SignIn(client, id, prompt, token, credential);
    }

    internal static async Task<MicrosoftSession> SignIn(HttpClient client, string id, IProgress<DevicePrompt?> prompt,
        CancellationToken token, MicrosoftCredential? credential = null)
    {
        const string auth = "https://login.microsoftonline.com/consumers/oauth2/v2.0/";
        const string mc = "https://api.minecraftservices.com/";
        async Task<JsonElement> Send(string url, HttpContent? content = null, string? bearer = null, bool polling = false)
        {
            using var request = new HttpRequestMessage(content == null ? HttpMethod.Get : HttpMethod.Post, url) { Content = content };
            if (bearer != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            var host = new Uri(url).Host;
            var stage = host == "xsts.auth.xboxlive.com" ? "Xbox 安全验证（XSTS）" : "Microsoft 登录";
            try
            {
                using var response = await client.SendAsync(request, token);
                if (!response.IsSuccessStatusCode && (!polling || (int)response.StatusCode != 400))
                    throw new IOException($"{stage}失败 · {host} · HTTP {(int)response.StatusCode}");
                return await response.Content.ReadFromJsonAsync<JsonElement>(token);
            }
            catch (HttpRequestException)
            {
                throw new IOException($"{stage}失败 · 无法连接到 {host}，请检查代理和网络，或运行登录网络诊断。");
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new IOException($"{stage}超时 · {host}"); }
            catch (JsonException) { throw new IOException($"{stage}失败 · {host} 返回了无效的响应。"); }
        }

        string scope = credential == null ? "XboxLive.signin" : "XboxLive.signin offline_access";
        async Task<JsonElement> DeviceGrant()
        {
            var device = await Send(auth + "devicecode", new FormUrlEncodedContent(new Dictionary<string,string> {
                ["client_id"] = id, ["scope"] = scope
            }));
            var verification = device.GetProperty("verification_uri").GetString();
            var code = device.GetProperty("user_code").GetString();
            int expiry = device.GetProperty("expires_in").GetInt32();
            var seconds = device.TryGetProperty("interval", out var interval) ? interval.GetInt32() : 5;
            if (!TrustedVerificationUri(verification) || string.IsNullOrWhiteSpace(code) || expiry is <= 0 or > 86400 ||
                seconds is <= 0 or > 86400 || !device.TryGetProperty("device_code", out var grant) ||
                grant.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(grant.GetString()))
                throw new IOException("Microsoft 登录代码或验证地址无效。");
            token.ThrowIfCancellationRequested();
            prompt.Report(new(code, verification!));
            try
            {
                var end = DateTimeOffset.UtcNow.AddSeconds(expiry);
                while (true)
                {
                    await Task.Delay(TimeSpan.FromSeconds(Math.Min(seconds, Math.Max(0, (end - DateTimeOffset.UtcNow).TotalSeconds))), token);
                    if (DateTimeOffset.UtcNow >= end) throw new TimeoutException("登录码已过期，请重新登录。");
                    var result = await Send(auth + "token", new FormUrlEncodedContent(new Dictionary<string,string> {
                        ["client_id"] = id, ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
                        ["device_code"] = grant.GetString()!
                    }), polling:true);
                    if (result.TryGetProperty("access_token", out _)) return result;
                    var error = result.GetProperty("error").GetString();
                    if (error == "slow_down") seconds += 5;
                    else if (error != "authorization_pending") throw new IOException("未完成微软账号授权，请重试。");
                }
            }
            finally { prompt.Report(null); }
        }

        string? refresh = credential == null ? null : await credential.ReadAsync(id, token);
        JsonElement grant;
        if (refresh == null) grant = await DeviceGrant();
        else
        {
            grant = await Send(auth + "token", new FormUrlEncodedContent(new Dictionary<string, string> {
                ["client_id"] = id, ["scope"] = scope, ["grant_type"] = "refresh_token", ["refresh_token"] = refresh
            }), polling: true);
            if (grant.TryGetProperty("error", out var error))
            {
                if (error.GetString() == "invalid_grant") await credential!.RevokedAsync(token);
                throw new IOException("无法刷新 Microsoft 授权，请稍后重试。");
            }
        }
        if (!grant.TryGetProperty("access_token", out var oauth) || oauth.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(oauth.GetString())) throw new IOException("未获得 Microsoft 授权。");
        var access = oauth.GetString();
        if (credential != null && grant.TryGetProperty("refresh_token", out var rotation) &&
            rotation.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(rotation.GetString()))
            refresh = rotation.GetString();

        token.ThrowIfCancellationRequested();
        JsonContent Body(object value) => JsonContent.Create(value, options: new JsonSerializerOptions());
        var xbox = await Send("https://user.auth.xboxlive.com/user/authenticate", Body(new {
            Properties = new { AuthMethod = "RPS", SiteName = "user.auth.xboxlive.com", RpsTicket = "d=" + access },
            RelyingParty = "http://auth.xboxlive.com", TokenType = "JWT"
        }));
        var xsts = await Send("https://xsts.auth.xboxlive.com/xsts/authorize", Body(new {
            Properties = new { SandboxId = "RETAIL", UserTokens = new[] { xbox.GetProperty("Token").GetString() } },
            RelyingParty = "rp://api.minecraftservices.com/", TokenType = "JWT"
        }));
        var claims = xsts.GetProperty("DisplayClaims").GetProperty("xui")[0];
        var user = claims.GetProperty("uhs").GetString();
        var xuid = claims.TryGetProperty("xid", out var xid) ? xid.GetString() ?? "0" : "0";
        var login = await Send(mc + "authentication/login_with_xbox", Body(new {
            identityToken = "XBL3.0 x=" + user + ";" + xsts.GetProperty("Token").GetString()
        }));
        var gameToken = login.GetProperty("access_token").GetString()!;
        var rights = await Send(mc + "entitlements/mcstore", bearer: gameToken);
        if (!rights.GetProperty("items").EnumerateArray().Any(i => i.GetProperty("name").GetString() is "product_minecraft" or "game_minecraft"))
            throw new IOException("此账号没有可用的 Minecraft Java 版权益。");
        var profile = await Send(mc + "minecraft/profile", bearer: gameToken);
        string name = profile.GetProperty("name").GetString()!, uuid = profile.GetProperty("id").GetString()!;
        if (!Regex.IsMatch(name, @"\A[A-Za-z0-9_]{1,16}\z") || !Guid.TryParseExact(uuid, "N", out _))
            throw new IOException("无法读取正版玩家档案。");
        var session = new MicrosoftSession(name, uuid, id, gameToken, xuid, login.GetProperty("expires_in").GetInt32());
        session.Capes = ReadCapes(profile);
        if (profile.TryGetProperty("skins", out var skins) && skins.ValueKind == JsonValueKind.Array)
        {
            foreach (var texture in skins.EnumerateArray())
            {
                if (!texture.TryGetProperty("state", out var state) || state.GetString() != "ACTIVE" ||
                    !texture.TryGetProperty("url", out var url) || !Uri.TryCreate(url.GetString(), UriKind.Absolute, out var uri) ||
                    uri.Host != "textures.minecraft.net" || !Regex.IsMatch(uri.AbsolutePath, @"\A/texture/[a-f0-9]{32,64}\z")) continue;
                // A texture failure must never discard an authenticated session. Never
                // send the game token to the texture service or store it on disk.
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(4));
                    await using var input = await client.GetStreamAsync("https://textures.minecraft.net" + uri.AbsolutePath, timeout.Token);
                    var bytes = new byte[256 * 1024 + 1];
                    int size = await input.ReadAtLeastAsync(bytes, bytes.Length, false, timeout.Token);
                    if (size is >= 24 and <= 262144 && bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) &&
                        System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16)) == 64 &&
                        System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(20)) is 32 or 64)
                    {
                        session.skin = bytes[..size];
                        session.Slim = texture.TryGetProperty("variant", out var variant) && variant.ValueKind == JsonValueKind.String &&
                            string.Equals(variant.GetString(), "SLIM", StringComparison.OrdinalIgnoreCase);
                    }
                }
                catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException) { token.ThrowIfCancellationRequested(); }
                break;
            }
        }
        token.ThrowIfCancellationRequested();
        credential?.Accept(session, refresh);
        return session;
    }
}

public record LaunchOptions(int Memory = 2048, bool Fullscreen = false, MicrosoftSession? Account = null,
    string? World = null, string? Server = null, string Information = "release", string WindowTitle = "",
    int Priority = 1, int Width = 0, int Height = 0, string? OfflineUuid = null,
    bool CheckMods = false, bool AutoFill = false, PCLCS.LaunchAccess Access = PCLCS.LaunchAccess.Demo,
    ExternalSession? External = null)
{
    public AdvancedLaunchOptions Advanced { get; init; } = new();
    public string? JavaRange { get; init; }
    public bool InstanceFolderJava { get; init; }
    public bool FastPrepare { get; init; }
    public bool MaximizeWindow { get; init; }
    public bool CompleteGameFiles { get; init; }
    public int DownloadWorkers { get; init; } = 4;
    public AutomaticBackupPolicy Backups { get; init; } = new();
    internal bool AllowJavaReselection { get; init; }
    internal bool CloseOnReady { get; init; }
    internal bool DefaultChinese { get; init; }
    internal DesktopPersonalSettings? Personal { get; init; }
    internal Func<PCLCS.Applications.DependencyReport, CancellationToken, Task<PCLCS.Applications.DependencyAction>>? ReviewMods { get; init; }
    internal Func<Instance, PCLCS.MmcCommandReview, CancellationToken, Task<bool>>? ReviewManaged { get; init; }
}

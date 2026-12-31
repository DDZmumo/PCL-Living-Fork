// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using PCLCS;

namespace PCLLF.Desktop.Backend;

public sealed record ExternalRole(string Id, string Name);

// Never serialize the credential-bearing objects or copy them to WorkspaceData.
// The authenticated account is deliberately not launchable until the server
// has confirmed the exact character selected by the player.
public sealed class ExternalSession
{
    public string Server { get; }
    public string Name { get; }
    public string Id { get; }
    public DateTimeOffset Expires { get; }
    internal string Token { get; }
    internal string ClientId { get; }
    internal string MetadataBase64 { get; }
    internal const string InjectorName = LegacyAuthenticationAgentSources.SkinSiteAgentFile;

    internal ExternalSession(string server, string name, string id, string token, string clientId, string metadataBase64)
    {
        Server = ExternalAccount.Endpoint(server);
        Name = name;
        Id = id;
        Token = token;
        ClientId = clientId;
        MetadataBase64 = metadataBase64;
        // The protocol has no expiry field. Always validate again before launch.
        Expires = DateTimeOffset.UtcNow.AddHours(8);
    }

    internal static byte[] VerifiedInjector()
    {
        using var resource = typeof(AuthlibEndpoint).Assembly.GetManifestResourceStream(@"Launch\authlib-injector.jar")
            ?? throw new IOException("缺少内置外置登录组件。");
        using var buffer = new MemoryStream();
        resource.CopyTo(buffer);
        var bytes = buffer.ToArray();
        if (Convert.ToHexString(SHA256.HashData(bytes)) != "9C7F4343E6C82034958FFB48C14A2CB0C85928BE7283103CE17DA00C6D5A7B10")
            throw new IOException("外置登录组件校验失败。");
        return bytes;
    }

    internal Task ValidateAsync(CancellationToken token) =>
        ExternalAccount.Validate(Server, Token, ClientId, token);
}

public sealed class ExternalAccount
{
    private static readonly HttpClient Transport = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 256 * 1024 };
    private readonly string metadata;
    private readonly string client;
    private string access;
    private string? selected;
    public string Server { get; }
    public IReadOnlyList<ExternalRole> Roles { get; }
    public bool Owns(ExternalSession? session) => session != null && session.Server == Server &&
        session.ClientId == client && session.Token == access && session.Id == selected;

    private ExternalAccount(string server, string meta, string client, string access, string? selected, ExternalRole[] roles)
    {
        Server = server;
        metadata = meta;
        this.client = client;
        this.access = access;
        this.selected = selected;
        Roles = Array.AsReadOnly(roles);
    }

    // Only the exact HTTPS API root confirmed in the UI is contacted. In
    // particular never follow a redirect or an API-Location from a saved URL.
    public static string Endpoint(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) throw new IOException("请填写 Yggdrasil 地址。");
        string value = input.Trim();
        if (AuthlibEndpoint.TryParseDragLink(value, out var dropped)) value = dropped.AbsoluteUri;
        if (value.Length > 2048 || value.Any(c => char.IsControl(c) || c is '\\' or '"') ||
            !AuthlibEndpoint.TryParse(value, out var address) || address.Scheme != "https" || address.IsLoopback)
            throw new IOException("请填写可信任的 HTTPS Yggdrasil API 地址，不能包含密码、查询参数或片段。");
        var normalized = new UriBuilder(address) { Host = address.IdnHost }.Uri.AbsoluteUri.TrimEnd('/');
        if (normalized.Length > 2048) throw new IOException("验证服务器地址过长。");
        return normalized;
    }

    private static async Task<byte[]> Request(string server, string action, object? payload, CancellationToken token, HttpClient? http)
    {
        token.ThrowIfCancellationRequested();
        string url = action == "" ? server : AuthlibEndpoint.ForServer(server) + "/" + action;
        using var message = new HttpRequestMessage(payload == null ? HttpMethod.Get : HttpMethod.Post, url);
        if (payload != null) message.Content = JsonContent.Create(payload);
        try
        {
            using var response = await (http ?? Transport).SendAsync(message, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if ((int)response.StatusCode is >= 300 and < 400)
                throw new IOException("验证服务器要求跳转，请核实并填写最终的 HTTPS API 地址。");
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
                throw new IOException(action == "authenticate" ? "账号或密码错误。" : "外置会话已失效，请重新登录。");
            if (!response.IsSuccessStatusCode || action == "validate" && response.StatusCode != HttpStatusCode.NoContent)
                throw new IOException($"验证服务器拒绝请求（HTTP {(int)response.StatusCode}）。");
            return await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new IOException("验证服务器连接超时。"); }
        catch (HttpRequestException) { throw new IOException("无法连接到验证服务器，请核对 HTTPS 地址和网络。"); }
    }

    private static JsonElement Parse(byte[] payload)
    {
        try
        {
            using var json = JsonDocument.Parse(payload);
            if (json.RootElement.ValueKind == JsonValueKind.Object) return json.RootElement.Clone();
        }
        catch (JsonException) { }
        throw new IOException("验证服务器没有返回有效的 Yggdrasil 数据。");
    }

    private static string Field(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var field) &&
        field.ValueKind == JsonValueKind.String ? field.GetString()! : "";

    private static string CheckGrant(JsonElement grant, string client)
    {
        var access = Field(grant, "accessToken");
        if (access.Length is 0 or > 8192 || access[0] == '-' || access.Any(c => c < '!' || c > '~') ||
            Field(grant, "clientToken") != client)
            throw new IOException("验证服务器未返回完整的登录会话。");
        return access;
    }

    private static ExternalRole Role(JsonElement profile)
    {
        var name = Field(profile, "name");
        if (!Guid.TryParseExact(Field(profile, "id"), "N", out var id) || id == Guid.Empty ||
            name.Length is 0 or > 16 || name.Any(c => !char.IsLetterOrDigit(c) && c != '_'))
            throw new IOException("验证服务器返回的角色信息无效。");
        return new(id.ToString("N"), name);
    }

    public static Task<ExternalAccount> SignInAsync(string server, string username, string password, CancellationToken token) =>
        Authenticate(server, username, password, token, null);

    internal static async Task<ExternalAccount> Authenticate(string server, string username, string password,
        CancellationToken token, HttpClient? http)
    {
        server = Endpoint(server);
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
            throw new IOException("请填写外置账号和密码。");
        var metadata = await Request(server, "", null, token, http).ConfigureAwait(false);
        if (metadata.Length > 16 * 1024 || !Parse(metadata).TryGetProperty("meta", out var info) ||
            info.ValueKind != JsonValueKind.Object)
            throw new IOException("请填写 Yggdrasil 验证服务器的完整 API 地址。");
        string client = Guid.NewGuid().ToString("N");
        var grant = Parse(await Request(server, "authenticate", new {
            agent = new { name = "Minecraft", version = 1 }, username, password, clientToken = client, requestUser = true
        }, token, http).ConfigureAwait(false));
        var access = CheckGrant(grant, client);
        if (!grant.TryGetProperty("availableProfiles", out var available) || available.ValueKind != JsonValueKind.Array ||
            available.GetArrayLength() is 0 or > 256) throw new IOException("未找到可用的角色，请先在验证服务器上创建角色。");
        var roles = available.EnumerateArray().Select(Role).ToArray();
        if (roles.DistinctBy(r => r.Id).Count() != roles.Length) throw new IOException("服务器返回了重复的角色。");
        string? selected = null;
        if (grant.TryGetProperty("selectedProfile", out var profile) && profile.ValueKind != JsonValueKind.Null)
        {
            var active = Role(profile);
            if (!roles.Contains(active)) throw new IOException("已选择的角色与账号列表不匹配。");
            selected = active.Id;
        }
        token.ThrowIfCancellationRequested();
        return new(server, Convert.ToBase64String(metadata), client, access, selected, roles);
    }

    internal static Task Validate(string server, string access, string client, CancellationToken token, HttpClient? http = null) =>
        Request(server, "validate", new { accessToken = access, clientToken = client }, token, http);

    public Task<ExternalSession> SelectAsync(ExternalRole role, CancellationToken token) => Select(role, token, null);

    internal async Task<ExternalSession> Select(ExternalRole role, CancellationToken token, HttpClient? http)
    {
        if (!Roles.Contains(role)) throw new IOException("此角色不属于当前外置账号。");
        if (selected != role.Id)
        {
            var grant = Parse(await Request(Server, "refresh", new {
                accessToken = access, clientToken = client, requestUser = true,
                selectedProfile = new { id = role.Id, name = role.Name }
            }, token, http).ConfigureAwait(false));
            if (!grant.TryGetProperty("selectedProfile", out var bound) || Role(bound) != role)
                throw new IOException("验证服务器没有绑定所选角色。");
            var replacement = CheckGrant(grant, client);
            token.ThrowIfCancellationRequested();
            access = replacement;
            selected = role.Id;
        }
        else await Validate(Server, access, client, token, http).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return new(Server, role.Name, role.Id, access, client, metadata);
    }
}

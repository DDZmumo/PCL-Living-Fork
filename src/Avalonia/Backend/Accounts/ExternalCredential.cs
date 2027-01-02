// SPDX-License-Identifier: MPL-2.0
using System.Text.Json;
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Backend;

public sealed partial class WorkspaceData
{
    // Only site addresses. One selected character per site and preview profile.
    public List<string> RememberedSites { get; set; } = [];
}

public sealed partial class ExternalAccount
{
    public sealed class RejectedSession : IOException
    {
        public RejectedSession() : base("外置会话已失效或被撤销，请重新登录。") { }
    }

    public Task SaveAsync(ExternalSession session, DesktopCredentials vault, CancellationToken token)
    {
        if (!Owns(session)) throw new IOException("请先在当前验证服务器上选择角色。");
        return vault.SaveAsync(CredentialKind.External, Server, JsonSerializer.Serialize(new
        {
            schema = 1, server = Server, role = session.Id, client, access
        }), token);
    }

    public static Task ForgetAsync(string server, DesktopCredentials vault, CancellationToken token) =>
        vault.RemoveAsync(CredentialKind.External, Endpoint(server), token);

    public Task InvalidateAsync(CancellationToken token) => Invalidate(token, null);

    internal Task Invalidate(CancellationToken token, HttpClient? http) =>
        Request(Server, "invalidate", new { accessToken = access, clientToken = client }, token, http);

    public static Task<(ExternalAccount Account, ExternalSession Session)> RestoreAsync(string server, DesktopCredentials vault,
        CancellationToken token) => Restore(server, vault, token, null);

    internal static async Task<(ExternalAccount Account, ExternalSession Session)> Restore(string server, DesktopCredentials vault,
        CancellationToken token, HttpClient? http)
    {
        server = Endpoint(server);
        var value = await vault.ReadAsync(CredentialKind.External, server, token).ConfigureAwait(false) ??
            throw new IOException("未找到此验证服务器的授权，请重新登录。");
        var saved = Parse(System.Text.Encoding.UTF8.GetBytes(value));
        string access = Field(saved, "access"), client = Field(saved, "client"), id = Field(saved, "role");
        if (!saved.TryGetProperty("schema", out var schema) || schema.ValueKind != JsonValueKind.Number ||
            !schema.TryGetInt32(out int revision) || revision != 1 || Field(saved, "server") != server ||
            !Guid.TryParseExact(client, "N", out var clientId) || clientId == Guid.Empty ||
            !Guid.TryParseExact(id, "N", out var roleId) || roleId == Guid.Empty || !ValidToken(access))
            throw new IOException("系统凭据与当前验证服务器不匹配，请重新登录。");
        var metadata = await Metadata(server, token, http).ConfigureAwait(false);
        JsonElement grant;
        try
        {
            // A refresh of an already bound token must not request a new role.
            grant = Parse(await Request(server, "refresh", new
            {
                accessToken = access, clientToken = client, requestUser = true
            }, token, http).ConfigureAwait(false));
        }
        catch (RejectedSession)
        {
            await ForgetAsync(server, vault, token).ConfigureAwait(false);
            throw;
        }
        var replacement = CheckGrant(grant, client);
        if (!grant.TryGetProperty("selectedProfile", out var profile) || Role(profile) is not { } bound || bound.Id != id)
            throw new IOException("验证服务器返回的角色与原授权不一致。");
        ExternalRole[] roles = [bound];
        if (grant.TryGetProperty("availableProfiles", out var available) && available.ValueKind != JsonValueKind.Null)
        {
            if (available.ValueKind != JsonValueKind.Array || available.GetArrayLength() is < 1 or > 256)
                throw new IOException("验证服务器未返回有效的角色列表。");
            roles = available.EnumerateArray().Select(Role).ToArray();
            if (!roles.Contains(bound) || roles.DistinctBy(r => r.Id).Count() != roles.Length)
                throw new IOException("验证服务器返回的角色列表不一致。");
        }
        token.ThrowIfCancellationRequested();
        // The caller commits the rotated token only after the picker still
        // owns this result and has successfully saved the selected identity.
        return (new(server, metadata, client, replacement, id, roles),
            new(server, bound.Name, bound.Id, replacement, client, metadata));
    }
}

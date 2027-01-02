// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Backend;

// Only a display name, the Minecraft profile id and a client fingerprint are
// written to the workspace. The fingerprint is not a grant to read the vault.
public sealed record SavedMicrosoftAccount(string Name, string Id, string Client)
{
    internal static string ClientKey(string clientId) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(clientId)));
    internal static SavedMicrosoftAccount For(MicrosoftSession account) =>
        new(account.Name, account.Id, ClientKey(account.ClientId));

    internal bool Valid() => Name != null && Regex.IsMatch(Name, @"\A[A-Za-z0-9_]{1,16}\z") &&
        Guid.TryParseExact(Id, "N", out _) && Client is { Length: 64 } && Client.All(char.IsAsciiHexDigit);
    internal string Key() => Client + "." + Id.ToLowerInvariant();
    public bool Uses(string application) => application.Length > 0 && Client == ClientKey(application);
    public bool Matches(MicrosoftSession session) =>
        string.Equals(session.Id, Id, StringComparison.OrdinalIgnoreCase) && Client == ClientKey(session.ClientId);

    public Task RemoveAsync(DesktopCredentials store, CancellationToken token) =>
        store.RemoveAsync(CredentialKind.Microsoft, Key(), token);
}

// One short-lived operation. The game session, task history, settings and
// diagnostic objects never hold the OAuth refresh grant.
public sealed class MicrosoftCredential(DesktopCredentials store, SavedMicrosoftAccount? saved = null)
{
    public bool Revoked { get; private set; }
    private string? pending;
    [JsonIgnore, Newtonsoft.Json.JsonIgnore] public SavedMicrosoftAccount? Account { get; private set; }

    internal async Task<string?> ReadAsync(string client, CancellationToken token)
    {
        if (saved == null) return null;
        if (!saved.Valid() || saved.Client != SavedMicrosoftAccount.ClientKey(client))
            throw new IOException("授权应用已更改，请重新登录。");
        return await store.ReadAsync(CredentialKind.Microsoft, saved.Key(), token)
            ?? throw new IOException("找不到已保存的授权，请使用浏览器重新登录。");
    }

    internal async Task RevokedAsync(CancellationToken token)
    {
        if (saved != null)
        {
            await saved.RemoveAsync(store, token);
            Revoked = true;
        }
        throw new IOException("Microsoft 授权已失效或被撤销，请使用浏览器重新登录。");
    }

    internal void Accept(MicrosoftSession session, string? refresh)
    {
        if (saved != null && !saved.Matches(session)) throw new IOException("账号身份不匹配，请重新登录。");
        Account = SavedMicrosoftAccount.For(session);
        pending = refresh;
    }

    // Only commit after the original account picker has accepted this result.
    public Task SaveAsync(CancellationToken token)
    {
        var refresh = Interlocked.Exchange(ref pending, null);
        if (Account == null || string.IsNullOrWhiteSpace(refresh))
            throw new IOException("未获长期授权。");
        return store.SaveAsync(CredentialKind.Microsoft, Account.Key(), refresh, token);
    }
}

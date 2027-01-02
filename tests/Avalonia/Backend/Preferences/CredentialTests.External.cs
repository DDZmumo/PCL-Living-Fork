// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed partial class CredentialTests
{
    private const string Site = "https://skin.example/Yggdrasil";
    private const string AppId = "3dbbb75a-962e-45af-9a92-3efcec9279c1";

    [Fact]
    public void PublicClientSettingCannotStoreASecretOrCrossClientBoundary()
    {
        var data = new WorkspaceData { MicrosoftClientId = "client_secret=not-an-id" };
        Assert.Empty(data.MicrosoftClientId);
        Assert.DoesNotContain("not-an-id", JsonSerializer.Serialize(data));
        Assert.Throws<IOException>(() => MicrosoftApplication.Normalize("https://other.invalid/"));
        Assert.Empty(MicrosoftApplication.Resolve("", "anything else"));
        Assert.Equal(AppId, MicrosoftApplication.Resolve("", AppId));
        data.MicrosoftClientId = " " + AppId.ToUpperInvariant();
        Assert.Equal(AppId, MicrosoftApplication.Resolve(data.MicrosoftClientId, "other"));
        Assert.False(Saved.Uses(AppId));
        Assert.DoesNotContain(AppId, JsonSerializer.Serialize(PortableSettings.Capture(data)));
    }

    private sealed class SkinServer(string mode = "") : HttpMessageHandler
    {
        public int Hits;
        public bool Invalidated;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Hits++;
            var address = request.RequestUri!.AbsoluteUri;
            Assert.StartsWith(Site, address);
            Assert.Null(request.Headers.Authorization);
            if (address == Site)
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { meta = new { serverName = "Fixture" } }) };
            var fields = await request.Content!.ReadFromJsonAsync<JsonElement>(token);
            Assert.False(fields.TryGetProperty("password", out _));
            Assert.False(fields.TryGetProperty("selectedProfile", out _));
            if (address.EndsWith("/invalidate"))
            {
                Assert.Equal("next-grant", fields.GetProperty("accessToken").GetString());
                Invalidated = true;
                return new(HttpStatusCode.NoContent);
            }
            Assert.Equal(Site + "/authserver/refresh", address);
            Assert.Equal("original-grant", fields.GetProperty("accessToken").GetString());
            if (mode == "offline") throw new HttpRequestException("original-grant");
            if (mode == "denied") return new(HttpStatusCode.Forbidden) { Content = new StringContent("original-grant") };
            if (mode == "redirect") return new(HttpStatusCode.Found) { Headers = { Location = new Uri("https://other.invalid") } };
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new
            {
                clientToken = mode == "client" ? "mismatch" : Id, accessToken = "next-grant",
                selectedProfile = new { id = mode == "role" ? Guid.NewGuid().ToString("N") : Id, name = "Offline" }
            }) };
        }
    }

    private static Task Store(Vault vault) => vault.SaveAsync(CredentialKind.External, Site, JsonSerializer.Serialize(
        new { schema = 1, server = Site, role = Id, client = Id, access = "original-grant" }), default);

    [Fact]
    public async Task ExternalRotationIsExplicitAndScopedLogoutPreventsRestoration()
    {
        var vault = new Vault([]);
        await Store(vault);
        var service = new SkinServer();
        using var http = new HttpClient(service);
        await Assert.ThrowsAsync<IOException>(() => ExternalAccount.Restore(Site.ToLowerInvariant(), vault, default, http));
        Assert.Equal(0, service.Hits);
        var (account, session) = await ExternalAccount.Restore(Site, vault, default, http);
        Assert.True(account.Owns(session));
        Assert.Equal(Id, session.Id);
        Assert.Contains("original-grant", await vault.ReadAsync(CredentialKind.External, Site, default));
        Assert.DoesNotContain("grant", JsonSerializer.Serialize(session));
        Assert.DoesNotContain("grant", JsonSerializer.Serialize(account));
        Assert.DoesNotContain("grant", JsonSerializer.Serialize(new WorkspaceData { LoginSites = [Site], RememberedSites = [Site] }));
        await account.SaveAsync(session, vault, default);
        Assert.Contains("next-grant", await vault.ReadAsync(CredentialKind.External, Site, default));
        await ExternalAccount.ForgetAsync(Site, vault, default);
        await account.Invalidate(default, http);
        Assert.True(service.Invalidated);
        await Assert.ThrowsAsync<IOException>(() => ExternalAccount.Restore(Site, vault, default, http));
        Assert.Equal(3, service.Hits);
    }

    [Theory]
    [InlineData("offline", false)]
    [InlineData("redirect", false)]
    [InlineData("denied", true)]
    [InlineData("role", false)]
    [InlineData("client", false)]
    public async Task ExternalOnlyDropsTheRevokedGrant(string mode, bool removed)
    {
        var vault = new Vault([]);
        await Store(vault);
        var service = new SkinServer(mode);
        using var http = new HttpClient(service);
        var error = await Assert.ThrowsAnyAsync<IOException>(() => ExternalAccount.Restore(Site, vault, default, http));
        Assert.DoesNotContain("original-grant", error.ToString());
        Assert.DoesNotContain("next-grant", error.ToString());
        Assert.Equal(removed, await vault.ReadAsync(CredentialKind.External, Site, default) == null);
        Assert.Equal(2, service.Hits);
    }
}

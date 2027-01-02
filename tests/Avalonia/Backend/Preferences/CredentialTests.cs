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
    private const string Id = "bad77fecc3314ff999cff1741ef75326", Client = "fixture-client";
    private static readonly SavedMicrosoftAccount Saved = new("Sample", Id, SavedMicrosoftAccount.ClientKey(Client));

    private sealed class Vault(Dictionary<string, string> values, string profile = "test") : DesktopCredentials(profile)
    {
        public override string Name => "fixture";
        public bool Locked;
        protected override string? Access(Operation operation, string key, string? secret, CancellationToken token)
        {
            if (Locked) throw new UnauthorizedAccessException("synthetic private system message");
            if (operation == Operation.Read) return values.GetValueOrDefault(key);
            if (operation == Operation.Remove) values.Remove(key);
            else values[key] = secret!;
            return null;
        }
    }

    private sealed class Responses(string? error = null, string uuid = Id) : HttpMessageHandler, IProgress<DevicePrompt?>
    {
        public int Requests;
        public void Report(DevicePrompt? prompt) => Assert.Fail("A refresh must not issue a device code.");
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests++;
            var host = request.RequestUri!.Host;
            var body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(token);
            Assert.DoesNotContain("synthetic-original", request.RequestUri.AbsoluteUri);
            if (host == "login.microsoftonline.com")
            {
                Assert.EndsWith("/token", request.RequestUri.AbsolutePath);
                Assert.Contains("grant_type=refresh_token", body);
                Assert.Contains("offline_access", body);
                Assert.Contains("refresh_token=synthetic-original", body);
                return error != null
                    ? new(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { error, error_description = "synthetic private error" }) }
                    : new(HttpStatusCode.OK) { Content = JsonContent.Create(new { access_token = "synthetic-oauth", refresh_token = "synthetic-next" }) };
            }
            Assert.DoesNotContain("synthetic-original", body);
            Assert.DoesNotContain("synthetic-next", body);
            object data = host switch
            {
                "user.auth.xboxlive.com" => new { Token = "synthetic-xbox" },
                "xsts.auth.xboxlive.com" => new { Token = "synthetic-xsts", DisplayClaims = new { xui = new[] { new { uhs = "u" } } } },
                "api.minecraftservices.com" => request.RequestUri.AbsolutePath switch
                {
                    "/authentication/login_with_xbox" => new { access_token = "synthetic-game", expires_in = 9000 },
                    "/entitlements/mcstore" => new { items = new[] { new { name = "game_minecraft" } } },
                    "/minecraft/profile" => new { name = "Sample", id = uuid },
                    _ => throw new InvalidOperationException()
                },
                _ => throw new InvalidOperationException()
            };
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(data, options: new JsonSerializerOptions()) };
        }
    }

    [Fact]
    public async Task RefreshIsRotatedOnlyWhenAcceptedAndNeverSerialized()
    {
        var vault = new Vault([]);
        await vault.SaveAsync(CredentialKind.Microsoft, Saved.Key(), "synthetic-original", default);
        var operation = new MicrosoftCredential(vault, Saved);
        using var handler = new Responses();
        using var http = new HttpClient(handler);
        var account = await MicrosoftSession.SignIn(http, Client, handler, default, operation);
        Assert.Equal(Saved, operation.Account);
        Assert.Equal("synthetic-original", await vault.ReadAsync(CredentialKind.Microsoft, Saved.Key(), default));
        var workspace = new WorkspaceData { SavedMicrosoft = [Saved] };
        var items = new { account, operation, workspace };
        Assert.DoesNotContain("synthetic-", JsonSerializer.Serialize(items));
        Assert.DoesNotContain("synthetic-", Newtonsoft.Json.JsonConvert.SerializeObject(items));
        await operation.SaveAsync(default);
        Assert.Equal("synthetic-next", await vault.ReadAsync(CredentialKind.Microsoft, Saved.Key(), default));
        await Saved.RemoveAsync(vault, default);
        Assert.Null(await vault.ReadAsync(CredentialKind.Microsoft, Saved.Key(), default));
    }

    [Theory]
    [InlineData("invalid_grant", true)]
    [InlineData("temporarily_unavailable", false)]
    [InlineData(null, false)]
    public async Task RevocationRemovesOnlyInvalidGrantAndRejectsSubstitution(string? error, bool removed)
    {
        var vault = new Vault([]);
        await vault.SaveAsync(CredentialKind.Microsoft, Saved.Key(), "synthetic-original", default);
        using var handler = new Responses(error, Guid.NewGuid().ToString("N"));
        using var http = new HttpClient(handler);
        var operation = new MicrosoftCredential(vault, Saved);
        var failure = await Assert.ThrowsAsync<IOException>(() => MicrosoftSession.SignIn(http, Client, handler, default, operation));
        Assert.DoesNotContain("synthetic", failure.ToString());
        Assert.Null(operation.Account);
        Assert.Equal(removed ? null : "synthetic-original", await vault.ReadAsync(CredentialKind.Microsoft, Saved.Key(), default));
    }

    [Fact]
    public async Task CredentialScopeAndUnavailableStoreAreEnforcedBeforeNetwork()
    {
        Dictionary<string, string> values = [];
        var vault = new Vault(values);
        await vault.SaveAsync(CredentialKind.Microsoft, Saved.Key(), "synthetic-original", default);
        Assert.Null(await vault.ReadAsync(CredentialKind.Agent, Saved.Key(), default));
        Assert.Null(await new Vault(values, "other").ReadAsync(CredentialKind.Microsoft, Saved.Key(), default));
        using var handler = new Responses();
        using var http = new HttpClient(handler);
        var operation = new MicrosoftCredential(vault, Saved);
        await Assert.ThrowsAsync<IOException>(() => MicrosoftSession.SignIn(http, "other", handler, default, operation));
        vault.Locked = true;
        var failure = await Assert.ThrowsAsync<IOException>(() => MicrosoftSession.SignIn(http, Client, handler, default, operation));
        Assert.DoesNotContain("synthetic", failure.ToString());
        Assert.Equal(0, handler.Requests);
        Assert.Single(values);
    }
}

// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class DesktopAccountTests
{
    private const string Site = "https://site.invalid/Yggdrasil";
    private const string User = "synthetic-user", Password = "sample-password", Access = "sample-access";
    private static readonly ExternalRole Role = new("bad77fecc3314ff999cff1741ef75326", "Player");

    private sealed class Device(CancellationTokenSource stop) : HttpMessageHandler, IProgress<DevicePrompt?>
    {
        public List<DevicePrompt?> Events { get; } = [];
        public void Report(DevicePrompt? prompt)
        {
            Events.Add(prompt);
            if (prompt != null) stop.Cancel();
        }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.EndsWith("/devicecode", request.RequestUri!.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new {
                user_code = "synthetic", device_code = "test-only", expires_in = 900, verification_uri = "https://microsoft.com/link"
            }) });
        }
    }

    [Fact]
    public async Task CancellingDeviceCodeClearsThePromptBeforePolling()
    {
        using var stop = new CancellationTokenSource();
        using var device = new Device(stop);
        using var client = new HttpClient(device);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => MicrosoftSession.SignIn(client, "fixture", device, stop.Token));
        Assert.Collection(device.Events, prompt => Assert.Equal("synthetic", prompt?.Code), prompt => Assert.Null(prompt));
    }

    [Fact]
    public void MissingCapeDoesNotBlankSkinPreview()
    {
        var directory = Directory.CreateTempSubdirectory("pcllf-appearance-");
        try
        {
            var store = new PCLCS.Applications.SkinLibraryStore(directory.FullName, _ => { });
            var png = new byte[33];
            Convert.FromHexString("89504E470D0A1A0A0000000D494844520000004000000020").CopyTo(png, 0);
            var skin = store.ImportTexture("Fixture", png);
            var wardrobe = new PlayerWardrobe(new WorkspaceData(), store);
            var preview = wardrobe.Preview(skin.Id, "missing.png");
            Assert.NotNull(preview.Skin);
            Assert.Null(preview.Cape);
        }
        finally { directory.Delete(true); }
    }

    private sealed class Server : HttpMessageHandler
    {
        public bool Redirect, WrongRole;
        public List<string> Calls { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var url = request.RequestUri!.AbsoluteUri;
            Assert.StartsWith(Site, url);
            Assert.Null(request.Headers.Authorization);
            Calls.Add(url);
            if (url == Site)
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Null(request.Content);
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { meta = new { serverName = "Test" } }) };
            }
            Assert.Equal(HttpMethod.Post, request.Method);
            var data = await request.Content!.ReadFromJsonAsync<JsonElement>(token);
            var client = data.GetProperty("clientToken").GetString();
            if (url == Site + "/authserver/authenticate")
            {
                Assert.Equal(User, data.GetProperty("username").GetString());
                Assert.Equal(Password, data.GetProperty("password").GetString());
                if (Redirect) return new(HttpStatusCode.TemporaryRedirect) {
                    Headers = { Location = new Uri("https://other.invalid/") }, Content = new StringContent(Password)
                };
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new {
                    accessToken = "temporary", clientToken = client, availableProfiles = new[] { Role }
                }) };
            }
            Assert.False(data.TryGetProperty("password", out _));
            if (url == Site + "/authserver/validate")
            {
                Assert.Equal(Access, data.GetProperty("accessToken").GetString());
                return new(HttpStatusCode.NoContent);
            }
            Assert.Equal(Site + "/authserver/refresh", url);
            Assert.Equal(Role.Id, data.GetProperty("selectedProfile").GetProperty("id").GetString());
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new {
                accessToken = Access, clientToken = client, selectedProfile = WrongRole ? Role with { Name = "Other" } : Role
            }) };
        }
    }

    [Fact]
    public async Task RoleIsBoundBeforeLaunchAndSecretsStayOutOfSettings()
    {
        var server = new Server();
        using var http = new HttpClient(server);
        var pending = await ExternalAccount.Authenticate(Site + "/", User, Password, default, http);
        Assert.Equal(Role, Assert.Single(pending.Roles));
        await Assert.ThrowsAsync<IOException>(() => pending.Select(Role with { Name = "Other" }, default, http));
        var character = await pending.Select(Role, default, http);
        Assert.Equal(Role.Id, character.Id);
        Assert.Equal(Access, character.Token);
        await pending.Select(Role, default, http);
        Assert.Equal(4, server.Calls.Count);
        Assert.EndsWith("/validate", server.Calls.Last());
        var settings = new GameSettings { LoginMethod = LoginMethod.External, LoginServer = Site + "/" };
        Assert.True(settings.AllowsLogin(null, character));
        Assert.False(settings.AllowsLogin(null, null));
        settings.LoginServer = Site.ToLowerInvariant();
        Assert.False(settings.AllowsLogin(null, character));
        settings.LoginMethod = LoginMethod.Microsoft;
        Assert.False(settings.AllowsLogin(null, character));
        settings.LoginMethod = LoginMethod.Offline;
        Assert.False(settings.AllowsLogin(null, character));
        Assert.True(settings.AllowsLogin(null, null));
        var prompt = new DevicePrompt("secret-code", "https://microsoft.com/link");
        var dump = JsonSerializer.Serialize(new { pending, character, prompt }) +
            Newtonsoft.Json.JsonConvert.SerializeObject(new { pending, character, prompt }) + pending + character + prompt;
        foreach (var value in new[] { User, Password, Access, character.ClientId, prompt.Code })
            Assert.DoesNotContain(value, dump);
    }

    [Fact]
    public async Task RedirectsCancellationAndWrongRoleFailClosed()
    {
        var server = new Server { Redirect = true };
        using var http = new HttpClient(server);
        var error = await Assert.ThrowsAsync<IOException>(() => ExternalAccount.Authenticate(Site, User, Password, default, http));
        Assert.DoesNotContain(Password, error.ToString());
        Assert.Equal(2, server.Calls.Count);
        server.Redirect = false;
        server.WrongRole = true;
        var pending = await ExternalAccount.Authenticate(Site, User, Password, default, http);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.Select(Role, new CancellationToken(true), http));
        Assert.Equal(4, server.Calls.Count);
        await Assert.ThrowsAsync<IOException>(() => pending.Select(Role, default, http));
    }

    [Theory]
    [InlineData("http://site.invalid/api")]
    [InlineData("https://site.invalid/api?password=private")]
    [InlineData("https://user:pass@site.invalid/")]
    [InlineData("https://127.0.0.1/api")]
    [InlineData("https://site.invalid/#private")]
    public void ExternalServerRequiresCleanHttps(string endpoint) =>
        Assert.Throws<IOException>(() => ExternalAccount.Endpoint(endpoint));

    [Theory]
    [InlineData("https://www.microsoft.com/link", true)]
    [InlineData("https://microsoft.com.invalid/link", false)]
    [InlineData("http://microsoft.com/link", false)]
    [InlineData("https://test@microsoft.com/link", false)]
    [InlineData("https://microsoft.com:8443/link", false)]
    public void DeviceLoginOpensOnlyMicrosoftUrls(string url, bool allowed) =>
        Assert.Equal(allowed, MicrosoftSession.TrustedVerificationUri(url));
}

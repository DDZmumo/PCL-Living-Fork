// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Text.Json;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using SkiaSharp;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class DesktopSkinTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("pcllf-skin-");
    private readonly GameLogBuffer log = new();
    internal const string Id = "1234567890abcdef1234567890abcdef";

    public void Dispose() => directory.Delete(true);

    internal static DesktopSkin Fixture(string directory, string? host)
    {
        var library = new SkinLibraryStore(directory, _ => { });
        foreach (var kind in new[] { SkinTextureKind.Skin, SkinTextureKind.Cape })
        {
            bool skin = kind == SkinTextureKind.Skin;
            using var bitmap = new SKBitmap(64, skin ? 64 : 32);
            bitmap.Erase(skin ? SKColors.SteelBlue : SKColors.IndianRed);
            using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            var item = library.ImportTexture("Fixture", png.ToArray(), kind, skin ? SkinModel.Slim : SkinModel.Classic);
            library.SetOfflineTexture("Fixture", kind, item.Id);
        }
        return new() { Executable = host, Library = library };
    }

    [Fact]
    public async Task LocalAppearanceRequiresOfflinePlayerAndKeepsDemoAccess()
    {
        var skins = Fixture(directory.FullName, null);
        var options = new LaunchOptions(OfflineUuid: Id, Access: LaunchAccess.Demo);
        var appearance = Assert.IsType<LocalSkinLaunch>(skins.Capture(" Fixture ", options, 21, log));
        Assert.Equal(Guid.Parse(Id), appearance.ProfileId);
        Assert.Equal(SkinModel.Slim, appearance.Textures.Skin!.Model);
        Assert.NotNull(appearance.Textures.Cape);
        Assert.Equal(Guid.Parse(OfflinePlayerUuid.GetDefault("Fixture")),
            skins.Capture("Fixture", new(), 8, log)!.ProfileId);
        Assert.Null(skins.Capture("Other", options, 21, log));
        Assert.Null(skins.Capture("Fixture", options with { Access = LaunchAccess.Cancel }, 21, log));
        Assert.Null(skins.Capture("Fixture", options with
        {
            External = new ExternalSession("https://example.invalid/", "Fixture", Id, "local", "client", "e30=")
        }, 21, log));
        Assert.Null(skins.Capture("Fixture", options, 7, log));
        Assert.Contains("Java 8", log.Snapshot());
        Assert.Null(await skins.OpenAsync(appearance, log, default));
        Assert.Contains("本地皮肤服务不可用", log.Snapshot());
        Assert.Equal(LaunchAccess.Demo, options.Access);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => skins.OpenAsync(appearance, log, new(true)));
    }

    internal sealed class WorkerFactAttribute : FactAttribute
    {
        public WorkerFactAttribute()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PCLLF_TEST_SKIN_HOST")))
                Skip = "Requires the installed preview host for the current OS.";
        }
    }

    [WorkerFact]
    public async Task InstalledWorkerServesOneProfileUntilItsProcessExits()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var ct = deadline.Token;
        var skins = Fixture(directory.FullName, Environment.GetEnvironmentVariable("PCLLF_TEST_SKIN_HOST"));
        var appearance = skins.Capture("Fixture", new(OfflineUuid: Id), 21, log)!;
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
            { Timeout = TimeSpan.FromSeconds(3) };
        var command = OperatingSystem.IsWindows()
            ? new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /q")
            : new ProcessStartInfo("/bin/cat");
        command.UseShellExecute = false;
        command.CreateNoWindow = true;
        command.RedirectStandardInput = true;
        using var game = Process.Start(command)!;
        Uri endpoint;
        try
        {
            using (var service = await skins.OpenAsync(appearance, log, ct))
            {
                Assert.True(service != null, log.Snapshot());
                endpoint = service.Endpoint.Address;
                service.Attach(game, ct);
            }
            var url = new Uri(endpoint, "sessionserver/session/minecraft/profile/");
            using var absent = await client.GetAsync(new Uri(url, new string('0', 32)), ct);
            Assert.Equal(System.Net.HttpStatusCode.NoContent, absent.StatusCode);
            using var player = JsonDocument.Parse(await client.GetByteArrayAsync(new Uri(url, Id + "?unsigned=false"), ct));
            var property = player.RootElement.GetProperty("properties")[0];
            Assert.NotEmpty(property.GetProperty("signature").GetString()!);
            using var decoded = JsonDocument.Parse(property.GetProperty("value").GetBytesFromBase64());
            Assert.Equal(Id, decoded.RootElement.GetProperty("profileId").GetString());
            var textures = decoded.RootElement.GetProperty("textures");
            Assert.Equal("slim", textures.GetProperty("SKIN").GetProperty("metadata").GetProperty("model").GetString());
            foreach (var name in new[] { "SKIN", "CAPE" })
            {
                var path = textures.GetProperty(name).GetProperty("url").GetString()!;
                Assert.StartsWith(endpoint.AbsoluteUri, path);
                var bytes = name == "SKIN" ? appearance.Textures.Skin!.Png : appearance.Textures.Cape!;
                Assert.Equal(bytes, await client.GetByteArrayAsync(path, ct));
            }
        }
        finally
        {
            game.StandardInput.Close();
            if (!game.WaitForExit(4000)) game.Kill(true);
        }
        for (int attempt = 0; attempt < 100; attempt++)
        {
            try { _ = await client.GetStringAsync(endpoint, ct); }
            catch (HttpRequestException error) when (error.StatusCode == null) { return; }
            await Task.Delay(80, ct);
        }
        Assert.Fail("The texture worker remained reachable after the game exited.");
    }
}

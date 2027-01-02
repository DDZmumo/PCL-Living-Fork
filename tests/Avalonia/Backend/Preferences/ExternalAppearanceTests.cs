// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Text.Json;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using SkiaSharp;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class ExternalAppearanceTests
{
    private const string Site = "https://skin.example/api/yggdrasil", Name = "Fixture";
    private const string Id = "1234567890abcdef1234567890abcdef";
    private const string Image = "https://skin.example/textures/fixture";
    private const string Profile = Site + "/sessionserver/session/minecraft/profile/" + Id;
    private readonly ExternalSession session = new(Site, Name, Id, "access", "client", "e30=");

    private sealed class Handler(Func<string, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Headers.Authorization);
            Assert.False(request.Headers.Contains("Cookie"));
            Assert.Null(request.Content);
            return respond(request.RequestUri!.AbsoluteUri);
        }
    }

    private static byte[] Portrait(string url = Image, string id = Id, string profileId = Id)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(new { profileId, profileName = Name,
            textures = new { SKIN = new { url, metadata = new { model = "slim" } } } });
        var properties = new[] { new { name = "textures", value = Convert.ToBase64String(data) } };
        return JsonSerializer.SerializeToUtf8Bytes(new { id, name = Name, properties });
    }

    private static byte[] Png(int width = 64)
    {
        using var bitmap = new SKBitmap(width, width);
        bitmap.Erase(SKColors.SteelBlue);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    private static HttpResponseMessage Ok(byte[] bytes) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

    [Fact]
    public async Task SlowerResponseCannotOverwriteNewSkinOrShareMutableData()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int i = 0;
        var png = Png();
        using var client = new HttpClient(new Handler(async url =>
        {
            if (url == Profile) return Ok(Portrait());
            Assert.Equal(Image, url);
            if (Interlocked.Increment(ref i) == 1)
            {
                started.SetResult();
                await release.Task;
                return Ok(Png(128));
            }
            return Ok(png);
        }));
        var first = session.RefreshAppearanceAsync(client, default);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(4));
        try { Assert.True(await session.RefreshAppearanceAsync(client, default)); }
        finally { release.SetResult(); }
        Assert.False(await first);
        var worn = session.CurrentSkin(standardSizeOnly: true);
        Assert.NotNull(worn);
        Assert.Equal(SkinModel.Slim, worn.Model);
        worn.Png[0] = 0;
        Assert.Equal(png, session.CurrentSkin()!.Png);
        using var stream = session.OpenSkin();
        Assert.False(stream!.CanWrite);
        Assert.Equal(137, stream.ReadByte());
    }

    [Theory]
    [InlineData("http://skin.example/textures/fixture")]
    [InlineData("https://other.example/textures/fixture")]
    [InlineData("https://skin.example:7443/textures/fixture")]
    [InlineData("https://skin.example/authserver/validate")]
    [InlineData("https://skin.example/textures/fixture?debug=value")]
    [InlineData("https://skin.example/textures/sub%2Ffile")]
    [InlineData("wrong-role")]
    [InlineData("wrong-texture")]
    [InlineData("redirect")]
    public async Task UnrelatedProfileOrAddressIsRejectedBeforeSecondRequest(string variant)
    {
        using var client = new HttpClient(new Handler(url =>
        {
            Assert.Equal(Profile, url);
            return Task.FromResult(variant switch
            {
                "wrong-role" => Ok(Portrait(id: Guid.Empty.ToString("N"))),
                "wrong-texture" => Ok(Portrait(profileId: Guid.Empty.ToString("N"))),
                "redirect" => new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri(Image) } },
                _ => Ok(Portrait(variant))
            });
        }));
        var error = await Assert.ThrowsAsync<IOException>(() => session.RefreshAppearanceAsync(client, default));
        Assert.DoesNotContain(variant, error.Message);
        Assert.Null(session.OpenSkin());
    }

    [Fact]
    public async Task InvalidImageOrCanceledPageRetainsPreviousHdPortrait()
    {
        using var page = new CancellationTokenSource();
        var hd = Png(128);
        int count = 0;
        using var client = new HttpClient(new Handler(url =>
        {
            if (url == Profile) return Task.FromResult(Ok(Portrait()));
            Assert.Equal(Image, url);
            if (++count == 4) page.Cancel();
            return Task.FromResult(Ok(count switch
            {
                1 => hd,
                2 => new byte[SkinLibraryStore.MaximumTextureBytes + 1],
                3 => Png()[..40],
                _ => Png()
            }));
        }));
        Assert.True(await session.RefreshAppearanceAsync(client, default));
        Assert.Null(session.CurrentSkin(standardSizeOnly: true));
        for (int attempt = 0; attempt < 2; ++attempt)
            await Assert.ThrowsAsync<IOException>(() => session.RefreshAppearanceAsync(client, default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.RefreshAppearanceAsync(client, page.Token));
        Assert.Equal(hd, session.CurrentSkin()!.Png);
    }
}

// SPDX-License-Identifier: MPL-2.0
using System.Buffers.Binary;
using System.Net;
using System.Text.Json;
using PCLCS.Applications;
using SkiaSharp;

namespace PCLLF.Desktop.Backend;

public sealed partial class ExternalSession
{
    // Never use the authentication client, cookie jar or bearer headers for a portrait.
    private static readonly HttpClient Pictures = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
    private readonly object appearanceLock = new();
    private SkinLibraryTexture? worn;
    private int appearanceVersion;

    public Stream? OpenSkin()
    {
        lock (appearanceLock) return worn == null ? null : new MemoryStream(worn.Png, writable: false);
    }

    public SkinLibraryTexture? CurrentSkin(bool standardSizeOnly = false)
    {
        lock (appearanceLock)
        {
            if (worn == null || standardSizeOnly && BinaryPrimitives.ReadInt32BigEndian(worn.Png.AsSpan(16)) != 64)
                return null;
            return worn with { Png = (byte[])worn.Png.Clone() };
        }
    }

    public Task<bool> RefreshAppearanceAsync(CancellationToken token) => RefreshAppearanceAsync(Pictures, token);

    internal async Task<bool> RefreshAppearanceAsync(HttpClient client, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Expires <= DateTimeOffset.UtcNow) throw new IOException("外置会话已过期，请重新登录。");
        int version;
        lock (appearanceLock) version = ++appearanceVersion;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        try
        {
            if (!Guid.TryParseExact(Id, "N", out var id) || id == Guid.Empty) throw new IOException("当前角色标识无效。");
            var profile = new Uri($"{Server}/sessionserver/session/minecraft/profile/{id:N}");
            var bytes = await ReadPictureData(client, profile, 256 * 1024, ct).ConfigureAwait(false);
            var (address, model) = TextureAddress(bytes, id);
            lock (appearanceLock) if (appearanceVersion != version) return false;
            var png = await ReadPictureData(client, address, SkinLibraryStore.MaximumTextureBytes, ct).ConfigureAwait(false);
            await Task.Run(() => ValidatePicture(png), ct).ConfigureAwait(false);
            lock (appearanceLock)
            {
                ct.ThrowIfCancellationRequested();
                if (version != appearanceVersion) return false;
                worn = new(png, model);
                return true;
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new IOException("读取外置角色皮肤超时。"); }
        catch (HttpRequestException) { throw new IOException("无法读取外置角色皮肤，请检查站点连接。"); }
        catch (Exception error) when (error is FormatException or JsonException or InvalidOperationException or KeyNotFoundException)
        { throw new IOException("皮肤站返回的外观数据无效。"); }
    }

    private (Uri Address, SkinModel Model) TextureAddress(byte[] profile, Guid id)
    {
        using var data = JsonDocument.Parse(profile, new() { MaxDepth = 12 });
        var player = data.RootElement;
        if (!Guid.TryParse(player.GetProperty("id").GetString(), out var actual) || actual != id ||
            player.GetProperty("name").GetString() != Name) throw new IOException("皮肤站返回的角色与当前选择不符。");
        JsonElement? texture = null;
        foreach (var item in player.GetProperty("properties").EnumerateArray())
        {
            if (item.GetProperty("name").GetString() != "textures") continue;
            if (texture != null) throw new IOException("角色外观记录重复。");
            texture = item.GetProperty("value");
        }
        if (texture == null) throw new IOException("该角色没有可读取的皮肤。");
        using var decode = JsonDocument.Parse(texture.Value.GetBytesFromBase64(), new() { MaxDepth = 12 });
        var result = decode.RootElement;
        if (result.TryGetProperty("profileId", out var owner) && (!Guid.TryParse(owner.GetString(), out var bound) || bound != id) ||
            result.TryGetProperty("profileName", out var name) && name.GetString() != Name)
            throw new IOException("皮肤与当前角色不匹配。");
        if (!result.GetProperty("textures").TryGetProperty("SKIN", out var skin)) throw new IOException("该角色没有可读取的皮肤。");
        var root = new Uri(Server);
        string? url = skin.GetProperty("url").GetString();
        if (url is not { Length: > 0 and <= 2048 } || url.Any(c => char.IsControl(c) || c == '\\') ||
            !Uri.TryCreate(url, UriKind.Absolute, out var address) || address.Scheme != "https" ||
            !string.Equals(address.IdnHost, root.IdnHost, StringComparison.OrdinalIgnoreCase) || address.Port != root.Port ||
            address.UserInfo.Length != 0 || address.Query.Length != 0 || address.Fragment.Length != 0 ||
            !TexturePath(address.AbsolutePath, root.AbsolutePath))
            throw new IOException("仅能从所选站点的 HTTPS 纹理目录读取皮肤。也可以手动导入 PNG。");
        var slim = skin.TryGetProperty("metadata", out var meta) && meta.ValueKind == JsonValueKind.Object &&
            meta.TryGetProperty("model", out var model) && string.Equals(model.GetString(), "slim", StringComparison.OrdinalIgnoreCase);
        return (address, slim ? SkinModel.Slim : SkinModel.Classic);
    }

    private static bool TexturePath(string path, string root)
    {
        var leaf = path[(path.LastIndexOf('/') + 1)..];
        if (leaf.Length is 0 or > 160 || !leaf.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')) return false;
        var directory = path[..^leaf.Length];
        if (directory is "/textures/" or "/texture/") return true;
        root = root.TrimEnd('/');
        return directory == root + "/textures/" || directory == root + "/texture/";
    }

    private static async Task<byte[]> ReadPictureData(HttpClient client, Uri address, int limit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var reply = await client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (reply.StatusCode != HttpStatusCode.OK) throw new IOException("皮肤站未返回外观，已保留原头像。");
        if (reply.Content.Headers.ContentLength > limit) throw new IOException("外置角色皮肤数据过大。");
        await using var input = await reply.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var memory = new MemoryStream();
        var buffer = new byte[16384];
        int read;
        while ((read = await input.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
        {
            if (memory.Length + read > limit) throw new IOException("外置角色皮肤数据过大。");
            memory.Write(buffer, 0, read);
        }
        return memory.ToArray();
    }

    private static void ValidatePicture(byte[] png)
    {
        // Like GlassSkinSites, allow HD heads. The wardrobe validates the
        // original again against its stricter 64-wide format on explicit import.
        if (png.Length < 33 || !png.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
            BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(8)) != 13 || !png.AsSpan(12, 4).SequenceEqual("IHDR"u8))
            throw new IOException("皮肤站没有返回有效的 PNG。");
        int width = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16));
        int height = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20));
        if (width is < 64 or > 2048 || width % 64 != 0 || height != width && height != width / 2)
            throw new IOException("皮肤站返回的图片尺寸不受支持。");
        using var input = new MemoryStream(png, writable: false);
        using var codec = SKCodec.Create(input);
        var format = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var image = new SKBitmap(format);
        if (codec == null || codec.EncodedFormat != SKEncodedImageFormat.Png || codec.Info.Width != width ||
            codec.Info.Height != height || codec.GetPixels(format, image.GetPixels()) != SKCodecResult.Success)
            throw new IOException("皮肤站返回的图片损坏。");
    }
}

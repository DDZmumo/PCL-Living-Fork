// SPDX-License-Identifier: MPL-2.0
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using PCLCS.Applications;

namespace PCLLF.Desktop.Backend;

// Mirrors SkinLibraryService.Microsoft for the session-only host. The shared
// adapter requires a persistent refresh grant, which this host never requests.
public sealed partial class MicrosoftSession
{
    private const string ProfileRoot = "https://api.minecraftservices.com/minecraft/profile";
    private static readonly HttpClient Profiles = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 256 * 1024 };
    public IReadOnlyList<MicrosoftCape> Capes { get; private set; } = [];

    internal static IReadOnlyList<MicrosoftCape> ReadCapes(JsonElement profile)
    {
        if (!profile.TryGetProperty("capes", out var capes) || capes.ValueKind != JsonValueKind.Array) return [];
        var result = new List<MicrosoftCape>();
        foreach (var item in capes.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("id", out var key) ||
                key.ValueKind != JsonValueKind.String || key.GetString() is not { Length: > 0 } id) continue;
            var name = item.TryGetProperty("alias", out var alias) && alias.ValueKind == JsonValueKind.String
                ? alias.GetString() ?? "披风" : "披风";
            bool active = item.TryGetProperty("state", out var state) && state.ValueKind == JsonValueKind.String && state.GetString() == "ACTIVE";
            result.Add(new(id, name, active, null));
        }
        return result.AsReadOnly();
    }

    private async Task<JsonElement?> ChangeAppearance(HttpRequestMessage request, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (Expires <= DateTimeOffset.UtcNow) throw new IOException("正版会话已过期，请重新登录。");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        try
        {
            using var response = await Profiles.SendAsync(request, cancellation).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new IOException($"Minecraft 外观服务请求失败（HTTP {(int)response.StatusCode}）。");
            var body = await response.Content.ReadAsByteArrayAsync(cancellation).ConfigureAwait(false);
            if (body.Length == 0) return null;
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.TryGetProperty("error", out _) || root.TryGetProperty("errorMessage", out _) ||
                root.TryGetProperty("id", out var id) && (id.ValueKind != JsonValueKind.String ||
                !string.Equals(id.GetString(), Id, StringComparison.OrdinalIgnoreCase)))
                throw new IOException("Minecraft 服务返回的档案与当前账号不匹配。");
            return root.Clone();
        }
        catch (JsonException) { throw new IOException("Minecraft 外观服务返回的数据无效，请重新登录后确认结果。"); }
        catch (HttpRequestException) { throw new IOException("无法连接到 Minecraft 外观服务，请检查网络。"); }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested) { throw new IOException("Minecraft 外观服务连接超时。"); }
    }

    public Func<CancellationToken, Task> PrepareSkinUpload(SkinLibraryStore store, string id)
    {
        var snapshot = store.ReadTexture(id);
        return cancellation => UploadSkinAsync(snapshot, cancellation);
    }

    private async Task UploadSkinAsync(SkinLibraryTexture snapshot, CancellationToken cancellation)
    {
        bool slim = snapshot.Model == SkinModel.Slim;
        using var png = new ByteArrayContent(snapshot.Png);
        png.Headers.ContentType = new("image/png");
        using var request = new HttpRequestMessage(HttpMethod.Post, ProfileRoot + "/skins") {
            Content = new MultipartFormDataContent {
                { new StringContent(slim ? "slim" : "classic"), "variant" }, { png, "file", "skin.png" }
            }
        };
        if (await ChangeAppearance(request, cancellation).ConfigureAwait(false) is not { } profile ||
            !profile.TryGetProperty("id", out _) || !profile.TryGetProperty("skins", out var skins) ||
            skins.ValueKind != JsonValueKind.Array || !skins.EnumerateArray().Any(item =>
                item.ValueKind == JsonValueKind.Object && item.TryGetProperty("state", out var state) &&
                state.ValueKind == JsonValueKind.String && state.GetString() == "ACTIVE"))
            throw new IOException("Minecraft 服务没有返回已启用的皮肤。");
        cancellation.ThrowIfCancellationRequested();
        skin = snapshot.Png;
        Slim = slim;
    }

    public async Task SetCapeAsync(string? id, CancellationToken cancellation)
    {
        if (id != null && !Capes.Any(c => c.Id == id)) throw new IOException("当前账号没有这个披风。");
        using var request = new HttpRequestMessage(id == null ? HttpMethod.Delete : HttpMethod.Put, ProfileRoot + "/capes/active");
        if (id != null) request.Content = JsonContent.Create(new { capeId = id });
        await ChangeAppearance(request, cancellation).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        Capes = Array.AsReadOnly(Capes.Select(c => c with { Active = c.Id == id }).ToArray());
    }
}

// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using System.Net.Http.Headers;

namespace PCLCS.Applications;

public sealed record MicrosoftAppearanceSnapshot(long Revision, IReadOnlyList<MicrosoftCape> Capes);

public sealed partial class SkinLibraryService {
    private const string ProfileUrl = "https://api.minecraftservices.com/minecraft/profile";
    private const int MaximumProfileBytes = 256 * 1024;
    private static readonly HttpClient ProfileClient = CreateClient(20, MaximumProfileBytes);
    private static readonly HttpClient TextureClient = CreateClient(15, SkinLibraryStore.MaximumTextureBytes);
    private readonly HttpClient profiles, textures;
    private readonly SemaphoreSlim microsoftOperations = new(1, 1);
    private enum Operation { Refresh, UploadSkin, SetCape }
    private sealed class LoginRequiredException() : InvalidOperationException("请重新登录此 Microsoft 账号后重试。");
    private long revision;
    private (long Generation, Guid Profile, MicrosoftAppearanceSnapshot Value)? latest;

    // Include the login generation, since a user can sign out and return to the same UUID.
    // No access token or view callback is retained in the launcher's display snapshot.
    public MicrosoftAppearanceSnapshot? ReadMicrosoftAppearance(SkinLibraryTarget target) {
        lock (accounts.SyncRoot) {
            return target.Provider == AccountProvider.Microsoft && latest is { } current &&
                current.Generation == accounts.Generation && (target.LoginGeneration ?? current.Generation) == current.Generation &&
                Guid.TryParse(target.ProfileId, out Guid id) && current.Profile == id
                ? current.Value : null;
        }
    }

    private static HttpClient CreateClient(int seconds, int maximum) =>
        new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) {
            Timeout = TimeSpan.FromSeconds(seconds), MaxResponseContentBufferSize = maximum
        };

    public async Task<byte[]> DownloadCapeAsync(Uri address, CancellationToken cancellation = default) {
        if (!address.IsAbsoluteUri || SafeHttps(address.AbsoluteUri) is not { } uri)
            throw new ArgumentException("披风地址无效。", nameof(address));
        // Texture servers must never receive the account's authorization header.
        byte[] png = await textures.GetByteArrayAsync(uri, cancellation).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        SkinLibraryStore.TextureSize(png, SkinTextureKind.Cape);
        return png;
    }

    public static SkinModel? MicrosoftSkinModel(SkinLibraryAccounts source, string profileId) {
        var fields = source.ReadMicrosoft();
        if (!SameProfile(profileId, Cache(fields, "Uuid")) ||
            ReadProfile(Cache(fields, "ProfileJson"), profileId) is not { } profile ||
            ActiveSkin(profile) is not { } active) return null;
        return string.Equals((string?)active["variant"], "SLIM", StringComparison.OrdinalIgnoreCase)
            ? SkinModel.Slim : SkinModel.Classic;
    }

    public Task<IReadOnlyList<MicrosoftCape>> GetMicrosoftCapesAsync(SkinLibraryAccounts source, SkinLibraryTarget target,
        CancellationToken cancellation = default) => ExecuteAsync(source, target, Operation.Refresh, null, cancellation);

    public Task<IReadOnlyList<MicrosoftCape>> ApplyMicrosoftCapeAsync(SkinLibraryAccounts source, SkinLibraryTarget target,
        string? capeId, CancellationToken cancellation = default) => ExecuteAsync(source, target, Operation.SetCape, capeId, cancellation);

    private Task UploadSkinAsync(SkinLibraryAccounts source, SkinLibraryTarget target, string id, CancellationToken cancellation) =>
        ExecuteAsync(source, target, Operation.UploadSkin, id, cancellation);

    private async Task<IReadOnlyList<MicrosoftCape>> ExecuteAsync(SkinLibraryAccounts source, SkinLibraryTarget target,
        Operation operation, string? id, CancellationToken cancellation, long? expectedGeneration = null,
        SkinLibraryTexture? selected = null) {
        cancellation.ThrowIfCancellationRequested();
        if (target.Provider != AccountProvider.Microsoft) throw new InvalidOperationException("此操作仅适用于 Microsoft 正版账号。");
        long generation;
        string token;
        lock (accounts.SyncRoot) {
            generation = accounts.Generation;
            if ((expectedGeneration ?? target.LoginGeneration) is long expected && expected != generation)
                throw new OperationCanceledException();
            if (accounts.IsBusy) throw new InvalidOperationException("请等登录完成后再更改外观。");
            if (!expectedGeneration.HasValue) source.RequireTarget(target);
            var fields = source.ReadMicrosoft();
            if (!MatchesMicrosoft(source, target, fields)) throw new InvalidOperationException("游戏账号或角色已切换，请重新选择。");
            token = Cache(fields, "Access") is { Length: > 0 } value ? value : throw new LoginRequiredException();
        }
        // Pin the chosen file and model before waiting. A newer file could acquire its name.
        var texture = operation == Operation.UploadSkin ? selected ?? Store.ReadTexture(id!) : null;

        await microsoftOperations.WaitAsync(cancellation).ConfigureAwait(false);
        try {
            // Re-read the last successful profile *after* the previous request commits. A queued
            // cape change must preserve a preceding skin upload, even across a frontend handoff.
            string? previous;
            lock (accounts.SyncRoot) {
                var fields = source.ReadMicrosoft();
                previous = Cache(fields, "ProfileJson");
                if (Stale(fields)) throw new OperationCanceledException();
            }

            var profile = operation == Operation.SetCape ? ReadProfile(previous, target.ProfileId) : null;
            if (operation == Operation.SetCape && (profile is null || id is not null && !Capes(profile).Any(cape => cape.Id == id)))
                throw new InvalidOperationException("请先刷新此正版账号的披风列表。");

            using var request = Request(operation, id, texture);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            cancellation.ThrowIfCancellationRequested();
            if (generation != accounts.Generation) throw new OperationCanceledException();
            using var response = await profiles.SendAsync(request, cancellation).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.Unauthorized)
                throw new HttpRequestException($"Minecraft 外观服务请求失败（HTTP {(int)response.StatusCode}）。", null, response.StatusCode);

            var text = await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false);
            // Older service responses may carry the authorization error inside a successful HTTP response.
            if (response.StatusCode == HttpStatusCode.Unauthorized ||
                text.Contains("request requires user authentication", StringComparison.OrdinalIgnoreCase)) {
                lock (accounts.SyncRoot) if (Stale(source.ReadMicrosoft())) throw new OperationCanceledException();
                throw new LoginRequiredException();
            }
            if (profile is null) {
                profile = ReadProfile(text, target.ProfileId)
                    ?? throw new IOException("Minecraft 服务返回了无效或其他账号的档案。");
            } else {
                if (!string.IsNullOrWhiteSpace(text)) {
                    try {
                        var result = JObject.Parse(text);
                        if (result["error"] is not null || result["errorMessage"] is not null ||
                            result["id"] is not null && ReadProfile(text, target.ProfileId) is null)
                            throw new IOException("Minecraft 服务拒绝了披风更改。");
                    } catch (JsonException) { throw new IOException("Minecraft 服务返回了无效的披风结果。"); }
                }
                foreach (var cape in (profile["capes"] as JArray ?? []).OfType<JObject>())
                    cape["state"] = id is not null && (string?)cape["id"] == id ? "ACTIVE" : "INACTIVE";
            }

            var capes = Capes(profile);
            Uri? address = operation == Operation.UploadSkin
                ? SafeHttps((string?)ActiveSkin(profile)?["url"]) ?? throw new IOException("Minecraft 服务没有返回已启用的皮肤。")
                : null;
            var update = new Dictionary<string, object> { ["CacheMsV2ProfileJson"] = profile.ToString(Formatting.None) };
            lock (accounts.SyncRoot) {
                if (Stale(source.ReadMicrosoft())) throw new OperationCanceledException();
                // SaveAccountGroup repeats this predicate at its verified write boundary. Neither
                // a stale login nor a failed save may publish a skin address to the loader cache.
                source.SaveMicrosoft(update, () => Stale(source.ReadMicrosoft()));
                latest = (generation, Guid.Parse(target.ProfileId), new(++revision, capes));
                if (address is not null) source.WriteSkinAddress(target.ProfileId, address);
            }
            return capes;

            bool Stale(IReadOnlyDictionary<string, object> fields) =>
                cancellation.IsCancellationRequested || generation != accounts.Generation ||
                !MatchesMicrosoft(source, target, fields) || Cache(fields, "Access") != token || previous != Cache(fields, "ProfileJson");
        } finally { microsoftOperations.Release(); }
    }

    private static HttpRequestMessage Request(Operation operation, string? id, SkinLibraryTexture? texture) {
        if (operation == Operation.Refresh) return new(HttpMethod.Get, ProfileUrl);
        if (texture is not null) {
            var png = new ByteArrayContent(texture.Png);
            png.Headers.ContentType = new("image/png");
            return new(HttpMethod.Post, ProfileUrl + "/skins") {
                Content = new MultipartFormDataContent {
                    { new StringContent(texture.Model == SkinModel.Slim ? "slim" : "classic"), "variant" },
                    { png, "file", "skin.png" }
                }
            };
        }
        var request = new HttpRequestMessage(id is null ? HttpMethod.Delete : HttpMethod.Put, ProfileUrl + "/capes/active");
        if (id is not null)
            request.Content = new StringContent(new JObject { ["capeId"] = id }.ToString(Formatting.None), Encoding.UTF8, "application/json");
        return request;
    }

    private static string? Cache(IReadOnlyDictionary<string, object> fields, string key) =>
        fields.GetValueOrDefault("CacheMsV2" + key) as string;

    private static bool SameProfile(string? first, string? second) =>
        Guid.TryParse(first, out Guid a) && a != Guid.Empty && Guid.TryParse(second, out Guid b) && a == b;

    private static bool MatchesMicrosoft(SkinLibraryAccounts source, SkinLibraryTarget target, IReadOnlyDictionary<string, object> fields) =>
        source.ReadProvider() == AccountProvider.Microsoft && SameProfile(target.ProfileId, Cache(fields, "Uuid")) &&
        Cache(fields, "Name") == target.Name && !string.IsNullOrWhiteSpace(Cache(fields, "OAuthRefresh"));

    private static JObject? ReadProfile(string? text, string id) {
        if (string.IsNullOrEmpty(text) || Encoding.UTF8.GetByteCount(text) > MaximumProfileBytes) return null;
        try {
            var profile = JObject.Parse(text, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if (profile["id"]?.Type != JTokenType.String || !SameProfile(id, (string?)profile["id"]) ||
                profile["error"] is not null || profile["errorMessage"] is not null) return null;
            foreach (string key in new[] { "skins", "capes" }) {
                if (profile[key] is null) continue;
                if (profile[key] is not JArray entries) return null;
                foreach (var entry in entries) {
                    if (entry is not JObject row) return null;
                    foreach (string field in new[] { "id", "alias", "state", "variant", "url" })
                        if (row[field] is { Type: not (JTokenType.String or JTokenType.Null) }) return null;
                }
            }
            return profile;
        } catch (JsonException) { return null; }
    }

    private static JObject? ActiveSkin(JObject profile) => (profile["skins"] as JArray)?.OfType<JObject>()
        .FirstOrDefault(skin => (string?)skin["state"] == "ACTIVE");

    private static IReadOnlyList<MicrosoftCape> Capes(JObject profile) => Array.AsReadOnly((profile["capes"] as JArray ?? []).OfType<JObject>()
        .Where(cape => (string?)cape["id"] is { Length: > 0 })
        .Select(cape => new MicrosoftCape((string)cape["id"]!, (string?)cape["alias"] ?? "披风",
            (string?)cape["state"] == "ACTIVE", SafeHttps((string?)cape["url"]))).ToArray());
}

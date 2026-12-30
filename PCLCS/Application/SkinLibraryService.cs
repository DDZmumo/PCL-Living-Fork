// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
namespace PCLCS.Applications;

public sealed record SkinLibraryTarget(AccountProvider Provider, string Name, string ProfileId, string Server) {
    // The confirmation dialog can run a nested UI loop before a command even reaches Core.
    internal long? LoginGeneration { get; init; }

    public static SkinLibraryTarget? Profile(AccountProvider provider, string name, string id, string server, long? generation = null) =>
        !string.IsNullOrWhiteSpace(name) && Guid.TryParse(id, out Guid profile) && profile != Guid.Empty
            ? new(provider, name, id, server) { LoginGeneration = generation } : null;
}

public sealed record MicrosoftCape(string Id, string Name, bool Active, Uri? Texture);

/// <summary>Short-lived access to the current account. The library retains no window, account or credential.</summary>
public sealed class SkinLibraryAccounts {
    // ReadActive and ReadOfflinePlayers may consult a live editor. Only called synchronously.
    public required Func<SkinLibraryTarget?> ReadActive { get; init; }
    public required Func<string[]> ReadOfflinePlayers { get; init; }
    public required Func<string, string> OfflineUuid { get; init; }
    // The settings backend shares AccountRequests.SyncRoot. These operations work without a UI thread.
    public required Func<AccountProvider> ReadProvider { get; init; }
    public required Func<IReadOnlyDictionary<string, object>> ReadMicrosoft { get; init; }
    public required Action<IDictionary<string, object>, Func<bool>> SaveMicrosoft { get; init; }
    public required Action<string, Uri> WriteSkinAddress { get; init; }

    public SkinLibraryTarget Offline(string player) => new(AccountProvider.Offline, player, OfflineUuid(player), "");

    public SkinLibraryTarget? Select(SkinLibraryTarget? active, string? offlinePlayer) =>
        offlinePlayer is not null && ReadOfflinePlayers().Contains(offlinePlayer, StringComparer.Ordinal)
            ? Offline(offlinePlayer) : active;

    internal void RequireTarget(SkinLibraryTarget target) {
        ArgumentNullException.ThrowIfNull(target);
        if (target.Provider == AccountProvider.Offline &&
            ReadOfflinePlayers().Contains(target.Name, StringComparer.Ordinal) && target == Offline(target.Name)) return;
        if (ReadActive() != target) throw new InvalidOperationException("游戏账号或角色已切换，请重新选择。");
    }
}

/// <summary>Local assignments and remote appearance changes are owned by the launcher session.</summary>
public sealed partial class SkinLibraryService {
    private readonly AccountRequests accounts;
    public SkinLibraryStore Store { get; }

    public SkinLibraryService(SkinLibraryStore store, AccountRequests accounts) : this(store, accounts, null, null) { }

    internal SkinLibraryService(SkinLibraryStore store, AccountRequests accounts, HttpClient? profiles, HttpClient? textures) {
        Store = store;
        this.accounts = accounts;
        this.profiles = profiles ?? ProfileClient;
        this.textures = textures ?? TextureClient;
    }

    public static string[] OfflinePlayers(string? saved, string active) =>
        (saved ?? "").Split('¨', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Prepend(active).Where(player => !string.IsNullOrWhiteSpace(player))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    public SkinLibraryEntry ImportCurrent(SkinLibraryAccounts source, SkinLibraryTarget target, string name,
        Func<byte[]> readCurrent, SkinModel? model = null) {
        lock (accounts.SyncRoot) {
            source.RequireTarget(target);
            if (target.Provider == AccountProvider.Offline) {
                if (Store.ReadOfflineTextures(target.Name)?.Skin is { } local)
                    return Store.ImportTexture(name, local.Png, model: model ?? local.Model);
                if (source.ReadActive() != target)
                    throw new InvalidOperationException("这个离线角色还没有设置自定义皮肤。");
            }
            if (target.Provider == AccountProvider.Microsoft) model ??= MicrosoftSkinModel(source, target.ProfileId);
            return Store.ImportTexture(name, readCurrent(), model: model ?? SkinModel.Classic);
        }
    }

    public void SetOfflineTexture(SkinLibraryAccounts source, SkinLibraryTarget target, SkinTextureKind kind, string? id,
        CancellationToken cancellation = default) {
        if (target.Provider != AccountProvider.Offline) throw new InvalidOperationException("此操作仅适用于离线角色。");
        lock (accounts.SyncRoot) {
            cancellation.ThrowIfCancellationRequested();
            source.RequireTarget(target);
            Store.SetOfflineTexture(target.Name, kind, id, cancellation);
        }
    }

    /// <returns>The wardrobe URI for a site-managed skin, or null after a successful local or Microsoft change.</returns>
    public async Task<Uri?> ApplySkinAsync(SkinLibraryAccounts source, SkinLibraryTarget target, string id,
        CancellationToken cancellation = default) {
        cancellation.ThrowIfCancellationRequested();
        switch (target.Provider) {
            case AccountProvider.Offline:
                SetOfflineTexture(source, target, SkinTextureKind.Skin, id, cancellation);
                break;
            case AccountProvider.Auth:
                source.RequireTarget(target);
                return WardrobeFor(target) ?? throw new InvalidOperationException("该外置登录站点未配置皮肤衣柜。");
            case AccountProvider.Microsoft:
                await UploadSkinAsync(source, target, id, cancellation).ConfigureAwait(false);
                break;
            default: throw new InvalidOperationException("此账号的外观由登录站点管理。");
        }
        return null;
    }

    public static Uri? WardrobeFor(SkinLibraryTarget target) {
        if (target.Provider != AccountProvider.Auth || SafeHttps(target.Server) is not { } server) return null;
        int index = server.AbsolutePath.IndexOf("/api/yggdrasil", StringComparison.OrdinalIgnoreCase);
        if (index < 0) return null;
        return new UriBuilder(server) { Path = server.AbsolutePath[..index] + "/user/closet", Query = "", Fragment = "" }.Uri;
    }

    // Minecraft profile responses often use the legacy HTTP address on the texture server.
    private static Uri? SafeHttps(string? value) {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var address) || address.UserInfo.Length != 0) return null;
        if (address.Scheme == Uri.UriSchemeHttp && address.Host.Equals("textures.minecraft.net", StringComparison.OrdinalIgnoreCase))
            address = new UriBuilder(address) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri;
        return address.Scheme == Uri.UriSchemeHttps ? address : null;
    }
}

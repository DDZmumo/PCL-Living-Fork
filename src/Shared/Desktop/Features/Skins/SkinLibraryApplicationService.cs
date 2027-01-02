// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using PCLCS.Applications;
using PCLLF.Presentation.Launch;
#if PCLLF_CLASSIC
using SkinSessions = PCL.LaunchPageRuntime;
using SkinLoaders = PCL.PageLaunchLeft;
#else
using SkinSessions = PCL.LauncherSkinSessions;
using SkinLoaders = PCL.LauncherSkinLoaders;
#endif

namespace PCL;

public sealed record SkinLibraryAccount(SkinLibraryTarget? Target, ImageSource? Avatar, bool CanImportCurrent,
    OfflineSkinAppearance OfflineAppearance, Uri? Wardrobe) {
    internal MicrosoftAppearanceSnapshot? Appearance { get; init; }
}
public sealed record SkinLibraryPreview(BitmapSource Texture, BitmapSource? Avatar, SkinModel Model);

/// <summary>WPF preview, loader and account adapters. The host session owns all library writes.</summary>
public sealed class SkinLibraryApplicationService {
    private readonly Lazy<SkinLibraryService> library;
    internal SkinLibraryService Service => library.Value;
    internal SkinLibraryStore Store => Service.Store;

    internal SkinLibraryApplicationService(SkinLibraryStore? store = null) {
        // Defer access until the host has bound both presentation assemblies to its session.
        library = new(() => store is null
            ? LauncherApplicationServices.Session.OpenSkinLibrary(Path.Combine(Paths.AppDataThenName, "SkinLibrary"), static png => Decode(png))
            : new SkinLibraryService(store, LauncherApplicationServices.Session.Accounts));
    }

    private static readonly SkinLibraryAccounts Accounts = new() {
        ReadActive = ReadTarget,
        ReadOfflinePlayers = ReadOfflinePlayers,
        OfflineUuid = PCLCS.OfflinePlayerUuid.Get,
        ReadProvider = () => (AccountProvider)(int)Settings.Get<ModLaunch.McLoginType>("LoginType"),
        ReadMicrosoft = () => Settings.AccountSnapshot("CacheMsV2"),
        SaveMicrosoft = Settings.SaveAccountGroup,
        WriteSkinAddress = (id, url) => ModBase.WriteIni(PCLCS.LauncherSkinCache.MicrosoftIndex(ModBase.PathTemp), id, url.AbsoluteUri)
    };

    internal SkinLibraryService.MicrosoftEdit BeginMicrosoftEdit(Func<long, CancellationToken, Task<long>> renewLogin) {
        VerifyAccess();
        return Service.BeginMicrosoftEdit(Accounts, renewLogin);
    }

    public string DirectoryFor(SkinTextureKind kind) => Store.DirectoryFor(kind);
    public IReadOnlyList<SkinLibraryEntry> List(SkinTextureKind kind = SkinTextureKind.Skin) => Store.List(kind);
    public SkinImportResult Import(IEnumerable<string> files, SkinTextureKind kind = SkinTextureKind.Skin) => Store.Import(files, kind);
    public SkinLibraryEntry SetModel(string id, SkinModel model) => Store.SetModel(id, model);

    public SkinLibraryEntry Rename(string id, string name, SkinTextureKind kind = SkinTextureKind.Skin) {
        VerifyAccess();
        var entry = Store.Rename(id, name, kind);
        if (kind == SkinTextureKind.Skin) RefreshOfflineAvatar();
        return entry;
    }

    public void Remove(string id, SkinTextureKind kind = SkinTextureKind.Skin) {
        VerifyAccess();
        Store.Remove(id, kind);
        if (kind == SkinTextureKind.Skin) RefreshOfflineAvatar();
    }

    internal BitmapSource LoadTexture(string id, SkinTextureKind kind) => Decode(Store.ReadTexture(id, kind).Png);

    public SkinLibraryPreview LoadPreview(string id, SkinTextureKind kind = SkinTextureKind.Skin) => Preview(Store.ReadTexture(id, kind), kind);

    internal static SkinLibraryPreview Preview(SkinLibraryTexture texture, SkinTextureKind kind) {
        var bitmap = Decode(texture.Png);
        BitmapSource? avatar = kind == SkinTextureKind.Skin ? RenderAvatar(bitmap) : null;
        return new(bitmap, avatar, texture.Model);
    }

    private static BitmapSource? RenderAvatar(BitmapSource bitmap) => GlassSkinHead.Render(
        new CroppedBitmap(bitmap, new Int32Rect(8, 8, 8, 8)), new CroppedBitmap(bitmap, new Int32Rect(40, 8, 8, 8)));

    internal async Task<BitmapSource?> ReadOfflineAvatarAsync(string player) {
        var avatar = await Task.Run(() => {
            try {
                return Store.GetOfflineAppearance(player).SkinId is { } id ? LoadPreview(id).Avatar : null;
            } catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) {
                return null;
            }
        });
        if (avatar is not null) return avatar;
        try {
            var path = new Uri(SkinSessions.Skins.OfflineDefaultSkin(player));
            using var stream = System.Windows.Application.GetResourceStream(path)?.Stream;
            return stream is null ? null : RenderAvatar(BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad));
        } catch (Exception error) when (error is IOException or NotSupportedException or ArgumentException or InvalidOperationException) {
            return null;
        }
    }

    public SkinLibraryAccount ReadAccount() => ReadAccount(null);

    internal SkinLibraryAccount ReadAccount(string? offlinePlayer) {
        VerifyAccess();
        var active = ReadDisplayTarget();
        var selected = Accounts.Select(active, offlinePlayer);
        if (selected is null) return new(null, null, false, new(), null);
        OfflineSkinAppearance appearance = selected.Provider == AccountProvider.Offline ? Store.GetOfflineAppearance(selected.Name) : new();
        if (selected != active)
            return new(selected, null, Store.FindOfflineSkinFile(appearance) is not null, appearance, null);
        string kind = LoaderKind(selected.Provider);
        var request = selected.Provider == AccountProvider.Offline ? SkinSessions.Skins.Input(kind)
            : new LegacySkinRequest(selected.Name, selected.ProfileId, selected.Server, UsesSkinSite: selected.Provider == AccountProvider.Auth);
        return new(selected, SkinSessions.Avatar(kind, request), TextureFile(kind, request) is not null,
            appearance, SkinLibraryService.WardrobeFor(selected)) {
            Appearance = selected.Provider == AccountProvider.Microsoft ? Service.ReadMicrosoftAppearance(selected) : null
        };
    }

    internal static string[] ReadOfflinePlayers() {
        VerifyAccess();
        if (Settings.Get<ModLaunch.McLoginType>("LoginType") != ModLaunch.McLoginType.Legacy) return [];
        return SkinLibraryService.OfflinePlayers(Settings.Get<string>("LoginLegacyName"), SkinSessions.Skins.OfflineAccountName());
    }

    public SkinLibraryEntry ImportCurrent(SkinLibraryTarget target, string name, SkinModel? model = null) {
        VerifyAccess();
        return Service.ImportCurrent(Accounts, target, name, () => {
            string kind = LoaderKind(target.Provider);
            string path = TextureFile(kind, SkinSessions.Skins.Input(kind))
                ?? throw new InvalidOperationException("当前角色的原始皮肤还没有加载完成。");
            return ReadSkinFile(path);
        }, model);
    }

    private static string? TextureFile(string kind, LegacySkinRequest request) =>
#if PCLLF_CLASSIC
        SkinSessions.Skin(kind)?.TextureFileFor(request);
#else
        SkinSessions.TextureFile(kind, request);
#endif

    private static string DefaultPreviewSkin => ModBase.PathImage + "Skins/Steve.png";

    internal string WornSkinSource(SkinLibraryTarget? target) {
        VerifyAccess();
        if (target is { Provider: AccountProvider.Offline })
            return Store.FindOfflineSkinFile(target.Name) ?? SkinSessions.Skins.OfflineDefaultSkin(target.Name);
        if (target is not { Provider: AccountProvider.Microsoft or AccountProvider.Auth } || ReadDisplayTarget() != target) return DefaultPreviewSkin;
        var request = new LegacySkinRequest(target.Name, target.ProfileId, target.Server, UsesSkinSite: target.Provider == AccountProvider.Auth);
        return TextureFile(LoaderKind(target.Provider), request) ?? DefaultPreviewSkin;
    }

    internal (uint[] Pixels, SkinModel Model) ReadWornSkin(SkinLibraryTarget? target, string source) {
        VerifyAccess();
        if (target is { Provider: AccountProvider.Offline } && Store.GetOfflineAppearance(target.Name) is { SkinId: { } id } appearance &&
            Store.FindOfflineSkinFile(appearance) == source) {
            var skin = Store.ReadTexture(id);
            return (GlassSkinTexture.Normalise(Decode(skin.Png)), skin.Model);
        }
        uint[] pixels = GlassSkinTexture.Normalise(Decode(ReadSkinFile(source)));
        SkinModel? model = target is { Provider: AccountProvider.Microsoft } && source != DefaultPreviewSkin ? SkinLibraryService.MicrosoftSkinModel(Accounts, target.ProfileId) : null;
        return (pixels, model ?? (GlassSkinTexture.LooksSlim(pixels) ? SkinModel.Slim : SkinModel.Classic));
    }

    private static byte[] ReadSkinFile(string path) {
        path = MyBitmap.NormalizeResourceUri(path);
        using var input = path.StartsWith("pack://", StringComparison.OrdinalIgnoreCase)
            ? System.Windows.Application.GetResourceStream(new Uri(path))?.Stream ?? throw new FileNotFoundException("当前皮肤资源未找到。")
            : File.OpenRead(path);
        if (input.Length > SkinLibraryStore.MaximumTextureBytes) throw new IOException("当前皮肤文件过大。");
        byte[] png = new byte[(int)input.Length];
        input.ReadExactly(png);
        return png;
    }

    public async Task<Uri?> ApplySkinAsync(SkinLibraryTarget target, string id, CancellationToken cancellationToken = default) {
        VerifyAccess();
        var wardrobe = await Service.ApplySkinAsync(Accounts, target, id, cancellationToken);
        if (target.Provider == AccountProvider.Offline && ReadTarget() == target) RefreshOfflineAvatar();
        return wardrobe;
    }

    public void SetOfflineTexture(SkinLibraryTarget target, SkinTextureKind kind, string? id) {
        VerifyAccess();
        Service.SetOfflineTexture(Accounts, target, kind, id);
        if (kind == SkinTextureKind.Skin && ReadTarget() == target) RefreshOfflineAvatar();
    }

    public Task<IReadOnlyList<MicrosoftCape>> GetMicrosoftCapesAsync(SkinLibraryTarget target, CancellationToken cancellationToken = default) {
        VerifyAccess();
        return Service.GetMicrosoftCapesAsync(Accounts, target, cancellationToken);
    }

    public Task<IReadOnlyList<MicrosoftCape>> ApplyMicrosoftCapeAsync(SkinLibraryTarget target, string? capeId, CancellationToken cancellationToken = default) {
        VerifyAccess();
        return Service.ApplyMicrosoftCapeAsync(Accounts, target, capeId, cancellationToken);
    }

    private static SkinLibraryTarget? ReadDisplayTarget() => Settings.Get<ModLaunch.McLoginType>("LoginType") switch {
        ModLaunch.McLoginType.Legacy => ActiveOfflineTarget(),
        ModLaunch.McLoginType.Auth => !GlassSkinSites.RoleSelectionPending && GlassSkinSites.CurrentForDisplay() is { } site
            ? ProfileTarget(AccountProvider.Auth, site.Request) : null,
        _ => ReadTarget()
    };

    private static SkinLibraryTarget? ActiveOfflineTarget() {
        string player = SkinSessions.Skins.OfflineAccountName();
        return player.Length > 0 ? Accounts.Offline(player) : null;
    }

    private static SkinLibraryTarget? ReadTarget() {
        var account = LauncherApplicationServices.Accounts.ReadSnapshot();
        if (account.Provider == AccountProvider.Offline) return ActiveOfflineTarget();
        if (!account.Authenticated || account.Provider == AccountProvider.Auth && GlassSkinSites.RoleSelectionPending) return null;
        return ProfileTarget(account.Provider, SkinSessions.Skins.Input(LoaderKind(account.Provider)));
    }

    private static SkinLibraryTarget? ProfileTarget(AccountProvider provider, LegacySkinRequest request) =>
        SkinLibraryTarget.Profile(provider, request.Name, request.Id, request.Server,
            provider == AccountProvider.Microsoft ? LauncherApplicationServices.Session.Accounts.Generation : null);

    private static void VerifyAccess() => System.Windows.Application.Current?.Dispatcher.VerifyAccess();

    private static string LoaderKind(AccountProvider provider) => provider switch {
        AccountProvider.Offline => "Legacy", AccountProvider.Microsoft => "Ms", AccountProvider.Auth => "Auth", AccountProvider.Nide => "Nide",
        _ => throw new ArgumentOutOfRangeException(nameof(provider))
    };

    internal static string? FindOfflineSkinFile(string name) {
        if (name.Length == 0) return null;
        try { return LauncherApplicationServices.SkinLibrary.Store.FindOfflineSkinFile(name); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    private static void RefreshOfflineAvatar() {
        if (Settings.Get<ModLaunch.McLoginType>("LoginType") == ModLaunch.McLoginType.Legacy)
            SkinLoaders.SkinLegacy.Start(IsForceRestart: true);
    }

    private static BitmapSource Decode(byte[] png) {
        try {
            using var input = new MemoryStream(png, writable: false);
            var frame = new PngBitmapDecoder(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
            frame.Freeze();
            return frame;
        } catch (Exception error) when (error is FileFormatException or NotSupportedException or ArgumentException) {
            throw new IOException("无法读取此 PNG 纹理。", error);
        }
    }
}

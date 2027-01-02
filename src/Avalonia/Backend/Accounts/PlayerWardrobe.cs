// SPDX-License-Identifier: MPL-2.0
using PCLCS.Applications;
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Backend;

// The shared store owns the PNGs and model flags. Keep the desktop profile's cached
// face path in sync, including PNGs imported before the gallery was introduced.
public sealed class PlayerWardrobe(WorkspaceData data, SkinLibraryStore store)
{
    public SkinLibraryStore Store => store;

    public static SkinLibraryStore OpenStore() => new(Path.Combine(DesktopPaths.Data, "skins"), png =>
    {
        using var decoded = SkiaSharp.SKBitmap.Decode(png);
        if (decoded == null) throw new IOException("无法解码这张 PNG。");
    });

    public OfflineSkinTextures Preview(string? skin, string? cape)
    {
        // A deleted or broken cape must not prevent the associated skin from
        // being displayed, and vice versa.
        SkinLibraryTexture? Read(string? id, SkinTextureKind kind)
        {
            if (id == null) return null;
            try { return store.ReadTexture(id, kind); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
        }
        return new(Read(skin, SkinTextureKind.Skin), Read(cape, SkinTextureKind.Cape)?.Png);
    }
    public string? Assigned(Profile player, SkinTextureKind kind)
    {
        var worn = store.GetOfflineAppearance(player.Name);
        if (kind == SkinTextureKind.Cape) return worn.CapeId;
        if (worn.SkinId != null) return worn.SkinId;
        return player.Skin != null && Path.GetDirectoryName(player.Skin) == store.RootDirectory
            ? Path.GetFileName(player.Skin) : null;
    }

    public void Apply(string name, SkinTextureKind kind, string? id)
    {
        int index = data.Profiles.FindIndex(p => p.Name == name);
        if (index < 0) throw new IOException("此离线角色已移除。");
        store.SetOfflineTexture(name, kind, id);
        if (kind == SkinTextureKind.Skin)
            data.Profiles[index] = data.Profiles[index] with { Skin = store.FindOfflineSkinFile(name) };
    }

    public SkinLibraryEntry Rename(SkinLibraryEntry entry, string name)
    {
        var renamed = store.Rename(entry.Id, name, entry.Kind);
        if (entry.Kind == SkinTextureKind.Skin) ChangeFace(entry.Id, renamed.Id);
        return renamed;
    }

    public void Remove(SkinLibraryEntry entry)
    {
        store.Remove(entry.Id, entry.Kind);
        if (entry.Kind == SkinTextureKind.Skin) ChangeFace(entry.Id, null);
    }

    private void ChangeFace(string old, string? replacement)
    {
        string original = Path.Combine(store.RootDirectory, old);
        for (int i = 0; i < data.Profiles.Count; i++)
        {
            var profile = data.Profiles[i];
            if (profile.Skin == original)
                data.Profiles[i] = profile with { Skin = replacement == null ? null : Path.Combine(store.RootDirectory, replacement) };
        }
    }
}

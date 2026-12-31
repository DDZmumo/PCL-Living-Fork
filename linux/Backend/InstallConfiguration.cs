// SPDX-License-Identifier: MPL-2.0
namespace PCLLF.Desktop.Backend;

public sealed record FabricVersion(string Version, bool Stable);

/// <summary>
/// Keep requested components distinct from the files resolved for this Minecraft
/// version. A failed lookup must never turn an explicit Fabric request into vanilla.
/// </summary>
public sealed class InstallConfiguration(Release release, bool requestFabric, string? originalLoader)
{
    public Release Minecraft { get; private set; } = release;
    public bool WantsFabric { get; private set; } = requestFabric || originalLoader != null;
    public string? PreferredLoader { get; private set; } = originalLoader;
    public string? Loader { get; private set; }
    public string? PreferredApiId { get; private set; }
    public CatalogFile? Api { get; private set; }
    public bool Ready => (!WantsFabric || Loader != null) && (PreferredApiId == null || Api != null);

    public void ChangeMinecraft(Release next)
    {
        if (!next.Installable) throw new ArgumentException("请选择可安装的 Minecraft 版本。");
        Minecraft = next;
        Loader = null;
        Api = null;
    }

    public void RequestFabric(string? preferred)
    {
        WantsFabric = true;
        PreferredLoader = preferred;
        Loader = null;
    }

    public bool ResolveFabric(FabricVersion[] versions)
    {
        if (!WantsFabric) return false;
        var found = PreferredLoader == null ? versions.FirstOrDefault(v => v.Stable)
            : versions.FirstOrDefault(v => v.Version == PreferredLoader);
        if (found == null) return false;
        SelectFabric(found.Version);
        return true;
    }

    public void SelectFabric(string? loader)
    {
        WantsFabric = loader != null;
        PreferredLoader = Loader = loader;
        if (loader == null) SelectApi(null);
    }

    public void SelectApi(CatalogFile? api)
    {
        if (api != null && Loader == null) throw new InvalidOperationException("请先选择 Fabric。");
        Api = api;
        PreferredApiId = api?.VersionId;
    }
}

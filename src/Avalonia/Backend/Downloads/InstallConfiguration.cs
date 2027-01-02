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
    public LoaderComponent? RequestedComponent { get; private set; }
    public LoaderComponent? Component { get; private set; }
    public string? PreferredOptiFine { get; private set; }
    public string? OptiFine { get; private set; }
    public OptiFabricRelease? OptiFabric { get; private set; }
    public bool FabricWithOptiFine => Loader != null && OptiFine != null;
    public bool NeedsOrigins => FabricWithOptiFine && Downloads.NeedsOptiFabricOrigins(Minecraft.Id);
    public bool NeedsOptiFabric => FabricWithOptiFine && !NeedsOrigins;
    public bool HasLoader => WantsFabric || RequestedComponent != null;
    public bool Pending => WantsFabric && Loader == null || RequestedComponent != null && Component == null;
    public bool Ready => !Pending && (PreferredApiId == null || Api != null) &&
        (PreferredOptiFine == null || OptiFine != null) && (!NeedsOptiFabric || OptiFabric != null);

    public void SelectComponent(LoaderComponent? item, bool confirm = true)
    {
        if (item != null)
        {
            if (item.Name is not ("NeoForge" or "Forge" or "Quilt" or "LiteLoader"))
                throw new ArgumentException("所选组件不是可安装的加载器。");
            SelectFabric(null);
        }
        if (RequestedComponent != item && PreferredOptiFine != null) OptiFine = null;
        RequestedComponent = item;
        Component = confirm ? item : null;
    }

    public void SelectOptiFine(string? file)
    {
        if (file != null && (Pending || !Downloads.AllowsOptiFine(Minecraft.Id, WantsFabric ? "Fabric" : Component?.Name)))
            throw new InvalidOperationException("已选加载器不支持直接安装 OptiFine。");
        if (file != OptiFine) OptiFabric = null;
        PreferredOptiFine = OptiFine = file;
    }

    public void SelectOptiFabric(OptiFabricRelease? bridge)
    {
        if (bridge != null && (!NeedsOptiFabric || bridge.Game != Minecraft.Id))
            throw new InvalidOperationException("请先选择兼容的 OptiFabric 版本。");
        OptiFabric = bridge;
    }

    public void ChangeMinecraft(Release next)
    {
        if (!next.Installable) throw new ArgumentException("请选择可安装的 Minecraft 版本。");
        Minecraft = next;
        OptiFabric = null;
        Component = null;
        OptiFine = null;
        Loader = null;
        Api = null;
    }

    public void RequestFabric(string? preferred)
    {
        SelectComponent(null);
        OptiFabric = null;
        if (!Downloads.AllowsOptiFine(Minecraft.Id, "Fabric")) OptiFine = null;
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
        if (loader != null)
        {
            SelectComponent(null);
            if (!Downloads.AllowsOptiFine(Minecraft.Id, "Fabric")) OptiFine = null;
        }
        if (Loader != loader) OptiFabric = null;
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

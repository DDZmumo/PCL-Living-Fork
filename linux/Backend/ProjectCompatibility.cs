// SPDX-License-Identifier: MPL-2.0
namespace PCLLF.Desktop.Backend;

// The search hit describes the whole project. Installation needs a single file
// that declares the right Minecraft version AND the loader on that same row.
public static class ProjectCompatibility
{
    public static bool Matches(CatalogFile file, string version, string loader) =>
        (version.Length == 0 || file.GameVersions.Contains(version)) &&
        (loader.Length == 0 || file.Loaders.Contains(loader, StringComparer.OrdinalIgnoreCase));

    public static bool CanInstall(Favorite project, CatalogFile file, Instance? game, string? world = null)
    {
        if (file.ProjectId != project.Id) return false;
        if (project.Type == "modpack") return SupportsPack(file);
        if (game is not { HasDataDirectory: true } || string.IsNullOrEmpty(game.Version) ||
            !file.GameVersions.Contains(game.Version)) return false;
        return project.Type switch
        {
            "mod" => game.Fabric != null && file.Loaders.Contains("Fabric") &&
                file.Name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase),
            "resourcepack" or "shader" => file.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase),
            "datapack" => !string.IsNullOrWhiteSpace(world) && file.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }

    public static bool SupportsPack(CatalogFile file) =>
        file.Name.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase) &&
        file.GameVersions.Length > 0 && file.GameVersions.All(InstanceService.IsModern) &&
        file.Loaders.All(loader => loader is "Fabric" or "minecraft" or "vanilla");

    public static string PackCache(string cache, CatalogFile file)
    {
        if (!SupportsPack(file)) throw new IOException("仅支持安装原版或 Fabric 的 Modrinth 整合包。");
        if (file.Hash is not { Length: 128 } || !file.Hash.All(Uri.IsHexDigit))
            throw new IOException("整合包缺少有效的 SHA-512 校验值。");
        return LibraryFiles.Child(cache, "packs/" + file.Hash.ToLowerInvariant() + ".mrpack");
    }
}

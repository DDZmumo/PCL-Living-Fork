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
        if (file.ProjectKey != project.Id) return false;
        if (project.Type == "modpack") return SupportsPack(file);
        if (game is not { HasDataDirectory: true } || string.IsNullOrEmpty(game.Version) ||
            !file.GameVersions.Contains(game.Version)) return false;
        return project.Type switch
        {
            "mod" => game.MatchesLoader(file.Loaders) &&
                file.Name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase),
            "resourcepack" or "shader" => file.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase),
            "datapack" => !string.IsNullOrWhiteSpace(world) && file.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }

    public static bool SupportsPack(CatalogFile file)
    {
        if (file.Platform == PCLCS.ResourcePlatforms.CurseForge)
            return file.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && CurseForgePackFiles.Id(file.ProjectId) &&
                CurseForgePackFiles.Id(file.VersionId) && file.GameVersions.Any(Modpacks.SupportsGame);
        if (file.Platform != PCLCS.ResourcePlatforms.Modrinth ||
            !file.Name.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase) || file.GameVersions.Length == 0 ||
            !file.GameVersions.All(Modpacks.SupportsGame)) return false;
        var loaders = file.Loaders.Where(loader => loader is not ("minecraft" or "vanilla")).Distinct().ToArray();
        return loaders.Length == 0 || loaders.Length == 1 && Modpacks.Key(loaders[0]) != null &&
            file.GameVersions.Any(game => Downloads.SupportsComponent(game, loaders[0]));
    }

    public static string PackCache(string cache, CatalogFile file)
    {
        if (!SupportsPack(file)) throw new IOException("请选择受支持的 Modrinth 或 CurseForge 整合包。");
        bool curse = file.Platform == PCLCS.ResourcePlatforms.CurseForge;
        if (file.Hash.Length != (curse ? 40 : 128) || !file.Hash.All(Uri.IsHexDigit))
            throw new IOException("整合包缺少有效的平台校验值。");
        return LibraryFiles.Child(cache, "packs/" + file.Hash.ToLowerInvariant() + (curse ? ".zip" : ".mrpack"));
    }
}

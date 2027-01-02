// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using PCLCS;

namespace PCLLF.Desktop.Backend;

public static partial class Catalog
{
    public static bool CurseForgeAvailable => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PCL_CURSEFORGE_API_KEY"));

    public static Task<CatalogFile[]> FilesFor(Favorite project, string version, string loader, CancellationToken token)
    {
        if (!CatalogIdentity.IsCurseForge(project.Id)) return Files(project.Id, version, loader, token);
        return Task.Run(() => new CurseForgeCatalog().Files(CatalogIdentity.Parse(project.Id).ProjectId,
            version, loader, token, project.Type), token);
    }

    public static Task<Results> Search(string kind, string query, string version, int offset, CancellationToken token,
        int order = 0, string loader = "", string category = "", int pageSize = PageSize,
        ResourcePlatforms sources = ResourcePlatforms.Modrinth)
    {
        Task<Results> Modrinth(int start, int count) =>
            SearchModrinth(kind, query, version, start, token, order, loader, category, count);
        if (sources == ResourcePlatforms.Modrinth) return Modrinth(offset, pageSize);
        if (!CurseForgeAvailable)
            throw new IOException("CurseForge 需要 PCL_CURSEFORGE_API_KEY。可以切换到 Modrinth，或配置后重新启动。");
        if (category != "" || loader is "Iris" or "OptiFine" or "Canvas")
            throw new IOException("该筛选条件仅适用于 Modrinth，请更改来源或重置筛选。");
        Task<Results> Curse(int start, int count) => Task.Run(() =>
            new CurseForgeCatalog().Search(kind, query, version, loader, start, count, order, token), token);
        return sources switch
        {
            ResourcePlatforms.CurseForge => Curse(offset, pageSize),
            ResourcePlatforms.Any when kind != "map" => Merge(offset, pageSize, Modrinth, Curse, token),
            _ => throw new IOException("资源来源无效。")
        };
    }

    // Interleave by each provider's native rank. Never join authorizations or
    // versions by name. Once one list runs out, the other fills the rest of the page.
    internal static async Task<Results> Merge(int offset, int count, Func<int, int, Task<Results>> modrinth,
        Func<int, int, Task<Results>> curse, CancellationToken token)
    {
        if (offset is < 0 or > 1000000 || count is < 1 or > 100) throw new ArgumentOutOfRangeException();
        token.ThrowIfCancellationRequested();
        int left = (offset + 1) / 2, right = Math.Min(offset / 2, 9999);
        var a = modrinth(left, count);
        var b = curse(right, count);
        await Task.WhenAll(a, b).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var first = a.Result;
        var second = b.Result;
        int total = checked(first.Total + second.Total);
        if (offset >= total) return new([], total);
        if (right < offset / 2 || second.Total < offset / 2)
            return new((await modrinth(offset - second.Total, count).ConfigureAwait(false)).Hits, total);
        if (first.Total < left)
            return new((await curse(offset - first.Total, count).ConfigureAwait(false)).Hits, total);
        var merged = new List<Favorite>(count);
        int i = 0, j = 0;
        while (merged.Count < count && (i < first.Hits.Length || j < second.Hits.Length))
        {
            bool takeFirst = j == second.Hits.Length || i < first.Hits.Length && (offset + merged.Count) % 2 == 0;
            merged.Add(takeFirst ? first.Hits[i++] : second.Hits[j++]);
        }
        return new(merged.ToArray(), total);
    }

    internal static CatalogFile[] ResolveCurseMods(Instance game, CatalogFile[] selected, IEnumerable<string> enabled,
        bool dependencies, CurseForgeCatalog catalog, CancellationToken token)
    {
        var local = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in enabled)
        {
            token.ThrowIfCancellationRequested();
            using var input = File.OpenRead(path);
            local.Add(Convert.ToHexString(SHA1.HashDataAsync(input, token).AsTask().GetAwaiter().GetResult()));
        }
        var chosen = new Dictionary<string, CatalogFile>();
        var pending = new Queue<CatalogFile>(selected);
        while (pending.TryDequeue(out var file))
        {
            token.ThrowIfCancellationRequested();
            ValidateFile(file, file.ProjectKey, "mod", game);
            if (chosen.TryGetValue(file.ProjectId, out var prior))
            {
                if (prior.VersionId != file.VersionId) throw new IOException("同一 CurseForge 项目选择了多个版本。");
                continue;
            }
            if (chosen.Count >= 50) throw new IOException("模组和前置数量超过 50 个，请分批安装。");
            chosen.Add(file.ProjectId, file);
            if (!dependencies) continue;
            foreach (var id in file.Required)
            {
                token.ThrowIfCancellationRequested();
                if (chosen.ContainsKey(id) || pending.Any(item => item.ProjectId == id)) continue;
                if (chosen.Count + pending.Count >= 50) throw new IOException("模组和前置数量超过 50 个，请分批安装。");
                var versions = catalog.Files(id, game.Version, game.LoaderName, token, "mod");
                var next = versions.FirstOrDefault(v => local.Contains(v.Hash)) ??
                    versions.FirstOrDefault(v => v.Channel.Equals("Release", StringComparison.OrdinalIgnoreCase)) ??
                    versions.FirstOrDefault() ?? throw new IOException($"无法确认兼容的 CurseForge 前置 {id}。");
                pending.Enqueue(next);
            }
        }
        return chosen.Values.Where(item => !local.Contains(item.Hash)).ToArray();
    }
}

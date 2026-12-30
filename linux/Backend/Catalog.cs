// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using static PCLLF.Desktop.Backend.LibraryFiles;

namespace PCLLF.Desktop.Backend;

public sealed record CatalogFile(string VersionId, string Version, string Name, string Url, string Hash, long Size, string[] Required)
{
    public string Title { get; init; } = Version;
    public string Channel { get; init; } = "Release";
    public string[] Loaders { get; init; } = [];
    public DateTimeOffset? Published { get; init; }
    public long Downloads { get; init; }
}
public sealed record Results(Favorite[] Hits, int Total);

public static class Catalog
{
    const string Api = "https://api.modrinth.com/v2/";
    static string Escape(string value) => Uri.EscapeDataString(value);

    private static readonly Dictionary<string, string> Loaders = new(StringComparer.OrdinalIgnoreCase)
    {
        ["fabric"] = "Fabric", ["quilt"] = "Quilt", ["forge"] = "Forge", ["neoforge"] = "NeoForge",
        ["iris"] = "Iris", ["optifine"] = "OptiFine", ["canvas"] = "Canvas", ["babric"] = "Babric", ["liteloader"] = "LiteLoader",
        ["bukkit"] = "Bukkit", ["folia"] = "Folia", ["paper"] = "Paper", ["purpur"] = "Purpur", ["spigot"] = "Spigot",
        ["sponge"] = "Sponge", ["velocity"] = "Velocity", ["bungeecord"] = "BungeeCord", ["waterfall"] = "Waterfall"
    };

    public static readonly IReadOnlyDictionary<string, string> Tags = new Dictionary<string, string>
    {
        ["library"] = "支持库", ["optimization"] = "性能优化", ["utility"] = "实用", ["technology"] = "科技",
        ["adventure"] = "冒险", ["magic"] = "魔法", ["decoration"] = "装饰", ["equipment"] = "装备与工具",
        ["game-mechanics"] = "游戏机制", ["food"] = "食物与烹饪", ["mobs"] = "生物", ["storage"] = "仓储",
        ["worldgen"] = "世界元素", ["transportation"] = "运输", ["social"] = "服务器", ["lightweight"] = "轻量整合",
        ["combat"] = "战斗", ["quests"] = "任务", ["realistic"] = "写实", ["vanilla-like"] = "原版风格",
        ["management"] = "管理", ["cursed"] = "恶搞", ["economy"] = "经济", ["minigame"] = "小游戏",
        ["tweaks"] = "微调", ["themed"] = "主题", ["simplistic"] = "简约", ["fantasy"] = "奇幻",
        ["low"] = "低配置", ["medium"] = "中等配置", ["high"] = "高配置", ["potato"] = "超低配置"
    };

    public static Favorite ReadProject(JToken project, string kind)
    {
        string[] categories = project["categories"]?.Values<string>().OfType<string>().Distinct().ToArray() ?? [];
        var versions = (project["versions"]?.Values<string>().OfType<string>() ?? [])
            .Where(id => Version.TryParse(id, out _)).Select(Version.Parse).Order().ToArray();
        string range = versions.Length switch
        {
            0 => "", _ when versions[0] == versions[^1] => versions[0].ToString(),
            _ => $"{versions[0]} – {versions[^1]}"
        };
        return new((string)project["project_id"]!, kind, (string)project["title"]!, (string?)project["description"] ?? "")
        {
            Downloads = (long?)project["downloads"] ?? 0, Updated = (DateTimeOffset?)project["date_modified"],
            IconUrl = (string?)project["icon_url"], GameVersions = range,
            Loaders = string.Join(" / ", categories.Where(Loaders.ContainsKey).Select(tag => Loaders[tag])),
            Tags = categories.Where(tag => !Loaders.ContainsKey(tag) && tag != "datapack")
                .Select(tag => Tags.GetValueOrDefault(tag, tag)).Take(6).ToArray()
        };
    }

    public const int PageSize = 15;
    public static async Task<Results> Search(string kind, string query, string version, int offset, CancellationToken token,
        int order = 0, string loader = "", string category = "", int pageSize = PageSize)
    {
        var facets = new List<string[]> { new[] { "project_type:" + kind } };
        if (version != "") facets.Add(["versions:" + version]);
        if (loader != "") facets.Add(["categories:" + loader.ToLowerInvariant()]);
        if (category != "") facets.Add(["categories:" + category]);
        string[] sort = ["relevance", "downloads", "follows", "newest", "updated"];
        var endpoint = Api + "search?index=" + sort[Math.Clamp(order, 0, sort.Length - 1)] + "&query=" + Escape(query.Trim()) + "&limit=" + Math.Clamp(pageSize, 1, 100) + "&offset=" + offset +
            "&facets=" + Escape(JsonConvert.SerializeObject(facets));
        var result = await Downloads.Json(endpoint, token);
        return new(result["hits"]!.Select(project => ReadProject(project, kind)).ToArray(), (int)result["total_hits"]!);
    }

    public static CatalogFile Parse(JToken version)
    {
        var files = version["files"]!;
        var file = files.FirstOrDefault(f => (bool?)f["primary"] == true) ?? files.First();
        return new((string)version["id"]!, (string)version["version_number"]!, Leaf((string)file["filename"]!),
            (string)file["url"]!, (string)file["hashes"]!["sha512"]!, (long)file["size"]!,
            (version["dependencies"] ?? new JArray()).Where(d => (string?)d["dependency_type"] == "required" && d["project_id"]?.Type == JTokenType.String)
                .Select(d => (string)d["project_id"]!).Distinct().ToArray())
        {
            Title = (string?)version["name"] ?? (string)version["version_number"]!,
            Channel = (string?)version["version_type"] switch { "alpha" => "Alpha", "beta" => "Beta", _ => "Release" },
            Loaders = version["loaders"]?.Values<string>().OfType<string>().Where(Loaders.ContainsKey)
                .Select(tag => Loaders[tag]).Distinct().ToArray() ?? [],
            Published = (DateTimeOffset?)version["date_published"],
            Downloads = (long?)version["downloads"] ?? 0
        };
    }

    public static Task<CatalogFile[]> Files(string project, string version, bool fabric, CancellationToken token) =>
        Files(project, version, fabric ? "Fabric" : "", token);

    public static string FileQuery(string project, string version, string loader)
    {
        var filters = new List<string>();
        if (version.Length > 0) filters.Add("game_versions=" + Escape(JsonConvert.SerializeObject(new[] { version })));
        if (loader.Length > 0)
        {
            if (!Loaders.ContainsKey(loader)) throw new ArgumentException("未知的加载器。");
            filters.Add("loaders=" + Escape(JsonConvert.SerializeObject(new[] { loader.ToLowerInvariant() })));
        }
        return Api + "project/" + Escape(project) + "/version" + (filters.Count > 0 ? "?" + string.Join("&", filters) : "");
    }

    public static async Task<CatalogFile[]> Files(string project, string version, string loader, CancellationToken token)
    {
        var result = await Downloads.Json(FileQuery(project, version, loader), token);
        return result.Where(r => r["files"]!.Any()).Take(40).Select(Parse).ToArray();
    }

    public static string Folder(string kind) => kind switch
    {
        "mod" => "mods", "resourcepack" => "resourcepacks", "shader" => "shaderpacks",
        "datapack" => "datapacks", "modpack" => "modpacks", _ => throw new InvalidDataException("不支持这种资源。")
    };

    public static async Task Install(Favorite project, CatalogFile file, Instance game, bool includeDependencies,
        IProgress<Transfer> progress, CancellationToken token, string? world = null)
    {
        var kind = project.Type;
        var folder = kind == "datapack" ? "saves/" + Leaf(world ?? "") + "/datapacks" : Folder(kind);
        if (kind == "datapack" && !File.Exists(Child(game.Data, "saves/" + world + "/level.dat")))
            throw new IOException("请选择有效存档。");
        var queue = new Queue<CatalogFile>();
        var seen = new HashSet<string> { project.Id };
        queue.Enqueue(file);
        var tasks = new List<Fetch>();
        while (queue.TryDequeue(out var row))
        {
            if (tasks.Count >= 50) throw new InvalidDataException("依赖数量过多，请手动检查。");
            var ext = kind switch { "mod" => ".jar", "modpack" => ".mrpack", _ => ".zip" };
            if (!row.Name.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) throw new IOException("文件扩展名与资源类型不符。");
            tasks.Add(new(row.Url, Child(game.Data, folder + "/" + Leaf(row.Name)), row.Hash, row.Size));
            if (!includeDependencies || kind != "mod") continue;
            foreach (var id in row.Required.Where(seen.Add))
            {
                var matches = await Files(id, game.Version, true, token);
                queue.Enqueue(matches.FirstOrDefault() ?? throw new IOException($"找不到适配此版本的必需依赖 {id}。"));
            }
        }
        await Downloads.Batch(tasks, 3, progress, token);
    }

    // Resolve only explicitly declared required dependencies of files known to Modrinth.
    public static async Task Fill(Instance game, IProgress<Transfer> progress, CancellationToken token)
    {
        var mods = Items(DataFolder(game, "mods")).Where(path => path.EndsWith(".jar")).ToArray();
        if (mods.Length == 0) return;
        var hashes = new List<string>();
        foreach (var path in mods)
        {
            using var file = File.OpenRead(path);
            hashes.Add(Convert.ToHexString(await System.Security.Cryptography.SHA512.HashDataAsync(file, token)).ToLowerInvariant());
        }
        var known = new Dictionary<string, CatalogFile>();
        using var client = new HttpClient();
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PCL-Living-Fork/1.8.3 (github.com/DDZmumo/PCL-Living-Fork)");
        foreach (var batch in hashes.Chunk(100))
        {
            using var response = await System.Net.Http.Json.HttpClientJsonExtensions.PostAsJsonAsync(client,
                Api + "version_files", new { hashes = batch, algorithm = "sha512" }, token);
            response.EnsureSuccessStatusCode();
            foreach (var row in JObject.Parse(await response.Content.ReadAsStringAsync(token)).Values())
                known[(string)row!["project_id"]!] = Parse(row);
        }
        var required = new Queue<string>(known.Values.SelectMany(v => v.Required));
        var tasks = new List<Fetch>();
        while (required.TryDequeue(out var id))
        {
            if (known.ContainsKey(id)) continue;
            if (tasks.Count >= 50) throw new IOException("依赖数量过多。");
            var file = (await Files(id, game.Version, true, token)).FirstOrDefault() ?? throw new IOException("找不到依赖 " + id);
            known[id] = file;
            if (!file.Name.EndsWith(".jar")) throw new IOException("无效的模组文件。");
            tasks.Add(new(file.Url, Child(game.Data, "mods/" + Leaf(file.Name)), file.Hash, file.Size));
            foreach (var dep in file.Required) required.Enqueue(dep);
        }
        await Downloads.Batch(tasks, 3, progress, token);
    }
}

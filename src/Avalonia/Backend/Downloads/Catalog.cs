// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS;
using System.Security.Cryptography;
using static PCLLF.Desktop.Backend.LibraryFiles;

namespace PCLLF.Desktop.Backend;

public sealed record CatalogFile(string VersionId, string Version, string Name, string Url, string Hash, long Size, string[] Required)
{
    public ResourcePlatforms Platform { get; init; } = ResourcePlatforms.Modrinth;
    [System.Text.Json.Serialization.JsonIgnore]
    public string ProjectKey => CatalogIdentity.Key(Platform, ProjectId);

    public Fetch Download(string path)
    {
        if (Platform == ResourcePlatforms.CurseForge)
        {
            var location = CurseForgePackFiles.Cdn(Url, VersionId, Name);
            if (Hash is not { Length: 40 } || !Hash.All(char.IsAsciiHexDigit) || Size is <= 0 or > (1L << 30))
                throw new InvalidDataException("CurseForge 下载信息无效。");
            return new(location.AbsoluteUri, path, Hash, Size) { CurseForgeFileId = VersionId };
        }
        if (Platform != ResourcePlatforms.Modrinth || Hash is not { Length: 128 } || !Hash.All(char.IsAsciiHexDigit) ||
            Size is <= 0 or > (1L << 30) || global::PCLLF.Desktop.Backend.Downloads.Trusted(Url).Host != "cdn.modrinth.com")
            throw new InvalidDataException("Modrinth 下载信息无效。");
        return new(Url, path, Hash, Size);
    }

    internal async Task<bool> VerifyUpdate(string path, CancellationToken token)
    {
        if (new FileInfo(path).LinkTarget != null) return false;
        using var file = PCLCS.Applications.LauncherWorkspace.OpenRegularFile(path);
        if (file.Length != Size) return false;
        var algorithm = Platform == ResourcePlatforms.CurseForge ? HashAlgorithmName.SHA1 : HashAlgorithmName.SHA512;
        var bytes = await CryptographicOperations.HashDataAsync(algorithm, file, token).ConfigureAwait(false);
        DesktopTransfer.Read(file.Position);
        return file.Position == Size && Hash.Equals(Convert.ToHexString(bytes), StringComparison.OrdinalIgnoreCase);
    }

    public string Title { get; init; } = Version;
    public string Channel { get; init; } = "Release";
    public string[] Loaders { get; init; } = [];
    public string ProjectId { get; init; } = "";
    public string[] GameVersions { get; init; } = [];
    public ModDownloadDependencyReference[] Dependencies { get; init; } =
        Required.Select(id => new ModDownloadDependencyReference(id, null)).ToArray();
    public DateTimeOffset? Published { get; init; }
    public long Downloads { get; init; }
}
public sealed record Results(Favorite[] Hits, int Total);

public static partial class Catalog
{
    public const string FabricApiProjectId = "P7dR8mSH";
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
        var versions = ((project["game_versions"] ?? project["versions"])?.Values<string>().OfType<string>() ?? [])
            .Where(id => Version.TryParse(id, out _)).Select(Version.Parse).Order().ToArray();
        string range = versions.Length switch
        {
            0 => "", _ when versions[0] == versions[^1] => versions[0].ToString(),
            _ => $"{versions[0]} – {versions[^1]}"
        };
        return new((string)(project["project_id"] ?? project["id"])!, kind, (string)project["title"]!, (string?)project["description"] ?? "")
        {
            Downloads = (long?)project["downloads"] ?? 0, Updated = (DateTimeOffset?)(project["date_modified"] ?? project["updated"]),
            IconUrl = (string?)project["icon_url"], GameVersions = range,
            Loaders = string.Join(" / ", (project["loaders"]?.Values<string>().OfType<string>() ?? categories)
                .Where(Loaders.ContainsKey).Select(tag => Loaders[tag])),
            Tags = categories.Where(tag => !Loaders.ContainsKey(tag) && tag != "datapack")
                .Select(tag => Tags.GetValueOrDefault(tag, tag)).Take(6).ToArray()
        };
    }

    public const int PageSize = 15;
    private static async Task<Results> SearchModrinth(string kind, string query, string version, int offset, CancellationToken token,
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

    public static CatalogFile Parse(JToken version) => Parse(version, null);

    private static CatalogFile Parse(JToken version, string? installedHash)
    {
        if (version["files"] is not JArray { Count: > 0 } files) throw new InvalidDataException("资源版本缺少下载文件。");
        var file = installedHash == null ? files.FirstOrDefault(f => (bool?)f["primary"] == true) ?? files.First()
            : files.FirstOrDefault(f => string.Equals((string?)f["hashes"]?["sha512"], installedHash, StringComparison.OrdinalIgnoreCase))
              ?? throw new InvalidDataException("平台返回的模组文件与本地校验值不一致。");
        var dependencies = (version["dependencies"] ?? new JArray()).Where(d => (string?)d["dependency_type"] == "required")
            .Select(d => new ModDownloadDependencyReference((string?)d["project_id"], (string?)d["version_id"])).Distinct().ToArray();
        return new((string)version["id"]!, (string)version["version_number"]!, Leaf((string)file["filename"]!),
            (string)file["url"]!, (string)file["hashes"]!["sha512"]!, (long)file["size"]!,
            dependencies.Select(d => d.ProjectId).OfType<string>().Distinct().ToArray())
        {
            ProjectId = (string?)version["project_id"] ?? "",
            Dependencies = dependencies,
            GameVersions = version["game_versions"]?.Values<string>().OfType<string>().Distinct().ToArray() ?? [],
            Title = (string?)version["name"] ?? (string)version["version_number"]!,
            Channel = (string?)version["version_type"] switch { "alpha" => "Alpha", "beta" => "Beta", _ => "Release" },
            Loaders = version["loaders"]?.Values<string>().OfType<string>()
                .Select(tag => Loaders.GetValueOrDefault(tag, tag)).Distinct().ToArray() ?? [],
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
        if (CatalogIdentity.IsCurseForge(project))
            return await Task.Run(() => new CurseForgeCatalog().Files(CatalogIdentity.Parse(project).ProjectId,
                version, loader, token), token).ConfigureAwait(false);
        var result = await Downloads.Json(FileQuery(project, version, loader), token);
        return ReadFiles(result, project == "fabric-api" ? FabricApiProjectId : project, version, loader);
    }

    internal static CatalogFile[] ReadFiles(JToken result, string project, string version, string loader) =>
        result.Where(row => (string?)row["project_id"] == project && row["files"] is JArray { Count: > 0 })
            .Select(Parse).Where(file => (version.Length == 0 || file.GameVersions.Contains(version))
                && (loader.Length == 0 || file.Loaders.Contains(loader, StringComparer.OrdinalIgnoreCase)))
            .OrderByDescending(file => file.Published).ToArray();

    public static string Folder(string kind) => kind switch
    {
        "mod" => "mods", "resourcepack" => "resourcepacks", "shader" => "shaderpacks",
        "datapack" => "datapacks", "modpack" => "modpacks", _ => throw new InvalidDataException("不支持这种资源。")
    };

    public static async Task Install(Favorite project, CatalogFile file, Instance game, bool includeDependencies,
        IProgress<Transfer> progress, CancellationToken token, string? world = null)
    {
        var plan = await Prepare(project, file, game, includeDependencies, token, world);
        await Install(plan, progress, token);
    }

    public static Task Install(CatalogInstallPlan plan, IProgress<Transfer> progress, CancellationToken token,
        Action? validateTarget = null) => plan.Publish(progress, token, validateTarget, Downloads.Batch);

    public static Task<CatalogInstallPlan> Prepare(Favorite project, CatalogFile file, Instance game,
        bool includeDependencies, CancellationToken token, string? world = null) =>
        Prepare([(project, file)], game, includeDependencies, token, world);

    public static Task<CatalogInstallPlan> Prepare(IReadOnlyList<(Favorite Project, CatalogFile File)> items, Instance game,
        bool includeDependencies, CancellationToken token, string? world = null)
    {
        var selection = items.ToArray();
        return Task.Run(async () =>
        {
            if (selection.Length is 0 or > 50) throw new IOException("请选择 1 至 50 个项目。");
            var kind = selection[0].Project.Type;
            var target = new CatalogTarget(game, kind, world);
            foreach (var (project, file) in selection)
            {
                if (project.Type != kind) throw new IOException("请分别安装不同类型的资源。");
                ValidateFile(file, project.Id, kind, game);
            }
            var catalog = new CurseForgeCatalog();
            var mr = selection.Where(pair => pair.File.Platform == ResourcePlatforms.Modrinth).Select(pair => pair.File).ToArray();
            var cf = selection.Where(pair => pair.File.Platform == ResourcePlatforms.CurseForge)
                .Select(pair => catalog.Exact(pair.Project, pair.File, token)).ToArray();
            if (mr.Length + cf.Length != selection.Length) throw new InvalidDataException("不支持此资源平台。");
            foreach (var file in cf) ValidateFile(file, file.ProjectKey, kind, game);
            if (kind == "mod")
            {
                if (mr.Length != 0)
                {
                    var installed = await Installed(target, token).ConfigureAwait(false);
                    mr = ResolveMods(game, mr, installed, includeDependencies, FetchJson, token);
                }
                if (cf.Length != 0) cf = ResolveCurseMods(game, cf, target.Mods, includeDependencies, catalog, token);
            }
            if (mr.Length + cf.Length > 50) throw new IOException("依赖数量过多，请分批安装。");
            return target.Plan([.. mr, .. cf], token);
        }, token);
    }

    // Core's resolver is synchronous. Both callers run on a worker, outside the UI context.
    private static JToken FetchJson(string uri, CancellationToken token) =>
        Downloads.Json(uri, token).GetAwaiter().GetResult();

    public static async Task Fill(Instance game, IProgress<Transfer> progress, CancellationToken token, Action? validateTarget = null)
    {
        token.ThrowIfCancellationRequested();
        validateTarget?.Invoke();
        var plan = await Task.Run(async () =>
        {
            var target = new CatalogTarget(game, "mod", null);
            var installed = await Installed(target, token).ConfigureAwait(false);
            validateTarget?.Invoke();
            var missing = ResolveMods(game, [], installed, true, FetchJson, token);
            return target.Plan(missing, token);
        }, token);
        await Install(plan, progress, token, validateTarget);
    }

    private static async Task<CatalogFile[]> Installed(CatalogTarget target, CancellationToken token)
    {
        var hashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in target.Mods)
        {
            token.ThrowIfCancellationRequested();
            using var file = File.OpenRead(path);
            hashes.Add(Convert.ToHexStringLower(await SHA512.HashDataAsync(file, token).ConfigureAwait(false)));
        }
        var installed = new List<CatalogFile>();
        foreach (var batch in hashes.Chunk(100))
        {
            var rows = await LocalModUpdates.Post("version_files", new { hashes = batch, algorithm = "sha512" }, token);
            installed.AddRange(ReadInstalled(rows, batch));
        }
        return installed.ToArray();
    }

    internal static IEnumerable<CatalogFile> ReadInstalled(JObject rows, string[] hashes)
    {
        foreach (var (hash, row) in rows)
        {
            if (!hashes.Contains(hash, StringComparer.OrdinalIgnoreCase) || row == null)
                throw new InvalidDataException("平台返回了未请求的模组文件。");
            yield return Parse(row, hash);
        }
    }

    private static void ValidateFile(CatalogFile file, string project, string kind, Instance game)
    {
        if (string.IsNullOrWhiteSpace(project) || file.ProjectKey != project || string.IsNullOrWhiteSpace(file.VersionId))
            throw new IOException("资源版本与所选项目不匹配。");
        if (string.IsNullOrWhiteSpace(game.Version) || !file.GameVersions.Contains(game.Version))
            throw new IOException($"{file.Name} 不兼容 Minecraft {game.Version}。");
        if (kind == "mod" && !game.MatchesLoader(file.Loaders))
            throw new IOException($"{file.Name} 与目标实例的 {game.LoaderName} 加载器不匹配。");
        var extension = kind switch { "mod" => ".jar", "modpack" => ".mrpack", _ => ".zip" };
        if (!Leaf(file.Name).EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            throw new IOException("文件扩展名与资源类型不符。");
    }

    // A single virtual root lets Core reconcile late pins and cycles across the entire selection.
    // Installed and explicitly selected versions remain fixed, even for an unpinned incoming edge.
    internal static CatalogFile[] ResolveMods(Instance game, CatalogFile[] selected, CatalogFile[] installed,
        bool includeDependencies, Func<string, CancellationToken, JToken> read, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var fixedFiles = new Dictionary<string, CatalogFile>(StringComparer.Ordinal);
        var present = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in installed.Concat(selected))
        {
            if (string.IsNullOrWhiteSpace(file.ProjectId) || string.IsNullOrWhiteSpace(file.VersionId))
                throw new IOException("无法确认模组的项目或版本。");
            if (fixedFiles.TryGetValue(file.ProjectId, out var previous) && previous.VersionId != file.VersionId)
                throw Conflict(file, previous);
            fixedFiles.TryAdd(file.ProjectId, file);
        }
        foreach (var file in installed) present.Add(file.ProjectId);
        var roots = selected.Length == 0 ? installed : selected;
        foreach (var file in roots) ValidateFile(file, file.ProjectId, "mod", game);
        var pending = new List<CatalogFile>();
        // During launch every installed mod is itself a root. An already satisfied edge does
        // not need a project request or another walk through the same transitive dependencies.
        var required = roots.SelectMany(file => file.Dependencies).Distinct()
            .Where(reference => selected.Length != 0 || reference.ProjectId == null ||
                !fixedFiles.TryGetValue(reference.ProjectId, out var local) ||
                reference.VersionId != null && local.VersionId != reference.VersionId).ToList();
        if (includeDependencies && required.Count > 0)
        {
            var projects = new Dictionary<string, ResourceProjectModel>();
            var lists = new Dictionary<string, ModVersion[]>();
            var byVersion = fixedFiles.Values.ToDictionary(file => file.VersionId, file => new ModVersion(file));
            var services = new ResourceProjectServices { StoreCache = _ => { } };
            var root = new ResourceProjectModel(new JObject { ["id"] = ":batch", ["project_type"] = "mod",
                ["updated"] = DateTime.UnixEpoch, ["downloads"] = 0 }, services);
            var aggregate = new ResourceVersionModel(new()) {
                ProjectId = root.Id, Id = root.Id, ResourceType = ResourceTypes.Mod, FileName = ".batch.jar",
                DownloadUrls = [], GameVersions = [game.Version], ModLoaders = game.LoaderFlags,
                RequiredDependencyReferences = required
            };
            var resolver = new ModDownloadDependencyResolver<ResourceVersionModelData>
            {
                Project = (_, id, ct) =>
                {
                    CheckId(id);
                    if (projects.TryGetValue(id, out var project)) return project;
                    if (read(Api + "project/" + Escape(id), ct) is not JObject data ||
                        (string?)data["id"] != id || (string?)data["project_type"] != "mod")
                        throw new IOException($"前置项目 {id} 的标识或类型不匹配。");
                    return projects[id] = new(data, services);
                },
                ExactVersion = (_, _, version, ct) =>
                {
                    CheckId(version);
                    if (byVersion.TryGetValue(version, out var known)) return known;
                    var file = Parse(read(Api + "version/" + Escape(version), ct));
                    return byVersion[version] = new(file);
                },
                Versions = (_, project, ct) =>
                {
                    if (fixedFiles.TryGetValue(project, out var file)) return [byVersion[file.VersionId]];
                    if (lists.TryGetValue(project, out var versions)) return versions;
                    var rows = read(FileQuery(project, game.Version, game.LoaderName), ct);
                    return lists[project] = ReadFiles(rows, project, game.Version, game.LoaderName).Select(f => new ModVersion(f)).ToArray();
                },
                Installed = (version, _) => present.Contains(version.ProjectId!) &&
                    fixedFiles[version.ProjectId!].VersionId == version.Id
            };
            var plan = resolver.Resolve(root, aggregate, game.Version, game.LoaderFlags, token);
            token.ThrowIfCancellationRequested();
            if (!plan.CanInstall)
                throw new IOException(string.Join(Environment.NewLine, plan.Problems.Concat(plan.Dependencies
                    .Where(d => d.Failure != null).Select(d => $"{d.ProjectId} · {d.Failure}"))));
            foreach (var dependency in plan.Dependencies)
            {
                var file = ((ModVersion)dependency.Version!).File;
                ValidateFile(file, dependency.ProjectId, "mod", game);
                if (fixedFiles.TryGetValue(file.ProjectId, out var previous))
                {
                    if (file.VersionId != previous.VersionId) throw Conflict(file, previous);
                    continue;
                }
                pending.Add(file);
            }
        }
        pending.AddRange(selected.Where(file => !present.Contains(file.ProjectId)));
        if (pending.Count > 50) throw new IOException("依赖数量过多，请分批安装。");
        return pending.ToArray();

        static IOException Conflict(CatalogFile file, CatalogFile previous) =>
            new($"模组 {file.ProjectId} 的版本冲突，已安装或已选择 {previous.VersionId}，另需 {file.VersionId}，请手动核对。");
        static void CheckId(string id)
        {
            if (id.Length is 0 or > 64 || !id.All(char.IsAsciiLetterOrDigit))
                throw new IOException("前置项目或版本标识无效。");
        }
    }

    private sealed class ModVersion : ResourceVersionData<ResourceReleaseTypes>
    {
        public CatalogFile File { get; }
        public ModVersion(CatalogFile file) : base(new())
        {
            File = file;
            ProjectId = file.ProjectId;
            Id = file.VersionId;
            ResourceType = ResourceTypes.Mod;
            FileName = file.Name;
            DownloadUrls = [file.Url];
            Size = file.Size;
            Hash = file.Hash;
            GameVersions = [.. file.GameVersions];
            ModLoaders = file.Loaders.Aggregate(ModLoaders.None, (flags, loader) => flags | (loader switch
            {
                "Fabric" or "Quilt" => ModLoaders.Fabric,
                "Forge" => ModLoaders.Forge,
                "NeoForge" => ModLoaders.NeoForge,
                "LiteLoader" => ModLoaders.LiteLoader,
                _ => ModLoaders.None
            }));
            ReleaseDate = file.Published?.UtcDateTime ?? DateTime.MinValue;
            ReleaseType = file.Channel switch { "Beta" => ResourceReleaseTypes.Beta, "Alpha" => ResourceReleaseTypes.Alpha, _ => ResourceReleaseTypes.Release };
            RequiredDependencyReferences = [.. file.Dependencies];
        }
    }
}

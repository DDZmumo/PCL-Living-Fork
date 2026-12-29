// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private sealed record ProjectKind(ResourceTypes Type, string Loader, string Directory, string Extension);

    private static ProjectKind ProjectType(string kind) => kind switch {
        "mod" => new(ResourceTypes.Mod, "fabric", "mods", ".jar"),
        "modpack" => new(ResourceTypes.ModPack, "", "", ".mrpack"),
        "datapack" => new(ResourceTypes.DataPack, "datapack", "datapacks", ".zip"),
        "resourcepack" => new(ResourceTypes.ResourcePack, "minecraft", "resourcepacks", ".zip"),
        "shader" => new(ResourceTypes.Shader, "iris", "shaderpacks", ".zip"),
        _ => throw new IOException("不支持此资源类型。")
    };

    private static bool ProjectID(string? id) =>
        id is { Length: > 0 and <= 32 } && id.All(char.IsAsciiLetterOrDigit);

    private static string ProjectGameVersion(JObject input) {
        var version = input.Value<string>("version")?.Trim() ?? "";
        if (version.Length > 64 || version.Length > 0 && !ResourceFavoriteFilter.IsGameVersionLabel(version))
            throw new IOException("游戏版本号无效。");
        return version;
    }

    static async Task<object> SearchProjects(JObject input, CancellationToken token) {
        var kind = input.Value<string>("kind") ?? "";
        var type = ProjectType(kind);
        var query = input.Value<string>("query")?.Trim() ?? "";
        if (query.Length > 200 || query.Any(char.IsControl)) throw new IOException("请缩短搜索关键词并去掉控制字符。");
        var tag = input.Value<string>("tag") ?? "";
        if (tag.Length > 48 || !tag.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            throw new IOException("资源分类无效。");
        var request = new ResourceSearchRequestData<ResourceProjectModel, ResourceSearchResultData<ResourceProjectModel>>(
            type.Type, new(), 40) {
            GameVersion = ProjectGameVersion(input), Sources = ResourcePlatforms.Modrinth,
            ModLoaders = ModLoaders.None,
            Tag = tag.Length == 0 && type.Type == ResourceTypes.Shader ? "iris" : tag
        };
        int offset = input.Value<int>("offset");
        if (offset is < 0 or > 10000) throw new IOException("分页范围无效。");
        request.Storage.ModrinthOffset = offset;
        if (type.Type is ResourceTypes.Mod or ResourceTypes.ModPack) request.ModLoaders = input.Value<string>("loader") switch {
            "Forge" => ModLoaders.Forge, "NeoForge" => ModLoaders.NeoForge, "Fabric" => ModLoaders.Fabric,
            _ => ModLoaders.None
        };
        var url = request.GetModrinthAddress(query, ignoreModLoaderFilter: false);
        var result = await ProjectJson(url, token);
        if (result["hits"] is not JArray hits) throw new InvalidDataException("无法解析 Modrinth 搜索结果。");
        var projects = new List<object>();
        foreach (var hit in hits.OfType<JObject>().Take(request.TargetResultCount)) {
            token.ThrowIfCancellationRequested();
            var id = hit.Value<string>("project_id");
            bool dataPack = type.Type == ResourceTypes.DataPack;
            // Modrinth v2 can label a datapack as "mod" in its primary category.
            bool correctType = hit.Value<string>("project_type") == kind ||
                (dataPack && hit["all_project_types"] is JArray categoriesForProject && categoriesForProject.Values<string>().Contains(kind));
            if (!ProjectID(id) || !correctType ||
                (!dataPack && hit.Value<string>("client_side") == "unsupported") ||
                hit.Value<string>("title") is not { Length: > 0 } title) continue;
            var categories = (hit["categories"] as JArray)?.OfType<JValue>()
                .Where(v => v.Type == JTokenType.String).Select(v => v.ToString()).Distinct().ToArray() ?? [];
            static bool IsLoader(string value) => value is "forge" or "neoforge" or "fabric" or "quilt" or "iris" or "optifine";
            projects.Add(new {
                tags = categories.Where(value => !IsLoader(value)).Take(20),
                loaders = categories.Where(IsLoader),
                gameVersions = (hit["versions"] as JArray)?.OfType<JValue>().Where(v => v.Type == JTokenType.String)
                    .Select(v => v.ToString()).Take(2048),
                updated = hit.Value<string>("date_modified"),
                id, title, kind, icon = hit.Value<string>("icon_url"), author = hit.Value<string>("author") ?? "",
                summary = hit.Value<string>("description") ?? "", downloads = hit.Value<long>("downloads")
            });
        }
        return new { projects, total = result.Value<int>("total_hits"), returned = hits.Count };
    }

    // The selected profile can have changed since the last scan. Never rely on
    // caller-supplied version or loader labels to decide where code is installed.
    private static (string Directory, ProjectKind Type) ProjectInstance(JObject input, ProjectKind type, string version) {
        if (type.Type == ResourceTypes.ModPack) throw new IOException("请从「整合包」页面创建新实例。");
        string directory = InstanceDirectory(input);
        var profile = ReadProfile(Root(input), Name(input.Value<string>("id") ?? ""));
        if (version.Length == 0 || version != profile.Game.VanillaName ||
            input.Value<string>("loader") != profile.LoaderLabel)
            throw new IOException("实例的游戏版本或加载器已变化，请重新扫描。");
        string? main = profile.Json.Value<string>("mainClass");
        string loader = profile.Game.ModLoaders switch {
            ModLoaders.None when main == VanillaMain => "minecraft",
            ModLoaders.Fabric when main == FabricMain => "fabric",
            ModLoaders.Forge when main is ForgeMain or BootstrapMain => "forge",
            ModLoaders.NeoForge when main is NeoMain or BootstrapMain => "neoforge",
            _ => throw new IOException("实例加载器无法识别。")
        };
        if (type.Type == ResourceTypes.Mod) {
            if (loader == "minecraft") throw new IOException("请先选择装有模组加载器的实例。");
            type = type with { Loader = loader };
        }
        if (type.Type == ResourceTypes.Shader && loader == "minecraft")
            throw new IOException("请先选择兼容光影的实例。");
        return (directory,type);
    }

    private static async Task<object> ProjectVersions(JObject input, CancellationToken token) {
        var type = ProjectType(input.Value<string>("kind") ?? "");
        string version = ProjectGameVersion(input), project = input.Value<string>("project") ?? "";
        if (!ProjectID(project)) throw new IOException("无效的 Modrinth 项目编号。");
        var target = ProjectInstance(input,type,version);
        var items = await CompatibleVersions(project,target.Type,version,token);
        return new { versions = items.Select(v => new {
            id = v.Value<string>("id"), number = v.Value<string>("version_number") ?? v.Value<string>("name"),
            channel = v.Value<string>("version_type") ?? "release",
            required = (v["dependencies"] as JArray)?.Count(dep => dep.Value<string>("dependency_type") == "required") ?? 0
        }) };
    }

    private static async Task<JObject[]> CompatibleVersions(string project, ProjectKind type, string version, CancellationToken token) {
        static string Filter(string item) => Uri.EscapeDataString(new JArray(item).ToString(Formatting.None));
        string url = $"https://api.modrinth.com/v2/project/{project}/version?game_versions={Filter(version)}&loaders={Filter(type.Loader)}";
        if (await ProjectJson(url, token) is not JArray versions) throw new InvalidDataException("无法读取项目版本。");
        return versions.OfType<JObject>()
            .Where(v => ProjectID(v.Value<string>("id")) && v.Value<string>("project_id") == project && v.Value<string>("status") == "listed" &&
                v["game_versions"] is JArray games && games.Values<string>().Contains(version) &&
                v["loaders"] is JArray loaders && loaders.Values<string>().Contains(type.Loader) &&
                v["files"] is JArray { Count: > 0 })
            .OrderBy(v => v.Value<string>("version_type") switch { "release" => 0, "beta" => 1, _ => 2 })
            .ThenByDescending(v => v["date_published"]!.ToObject<DateTimeOffset>())
            .ToArray();
    }

    private static async Task<(ResourceVersionModel Release, string Digest)> ProjectRelease(
        string project, ProjectKind type, string version, string? revision, CancellationToken token) {
        var entries = await CompatibleVersions(project,type,version,token);
        var selected = entries.FirstOrDefault(v => revision == null || v.Value<string>("id") == revision)
            ?? throw new IOException($"此项目暂无所选的 {version} 和 {type.Loader} 兼容版本。");

        // Use LF's primary-file selection and dependency rules. Its SHA-1 field
        // is insufficient here, so bind SHA-512 to the very same selected file.
        var release = ResourceVersionRules.FromPlatformJson(selected, type.Type,
            () => new ResourceVersionModel(new ResourceVersionServices { MirrorUrl = url => url }));
        if (!release.DownloadAvailable || release.Size is <= 0 or > 1_073_741_824 ||
            !Name(release.FileName!).EndsWith(type.Extension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("资源文件的名称、类型或大小无效。");
        var file = selected["files"]!.OfType<JObject>().FirstOrDefault(f =>
            f.Value<string>("filename") == release.FileName && f.Value<string>("url") == release.DownloadUrls![0]);
        if (file?["hashes"]?.Value<string>("sha512") is not { Length: 128 } sha512 || !sha512.All(char.IsAsciiHexDigit))
            throw new InvalidDataException("Modrinth 未提供有效的 SHA-512 校验值。");
        return (release, sha512);
    }

    static async Task<object> InstallResource(JObject input, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        var type = ProjectType(input.Value<string>("kind") ?? "");
        string project = input.Value<string>("project") ?? "", version = ProjectGameVersion(input);
        if (!ProjectID(project)) throw new IOException("无效的 Modrinth 项目编号。");
        (string directory, type) = ProjectInstance(input, type, version);
        if (type.Type == ResourceTypes.DataPack) {
            directory = QuickPlayWorldRules.WorldPath(directory, Name(input.Value<string>("world") ?? ""), Boundary);
            Under(directory, "level.dat");
        }
        var binding = DirectoryBinding.Capture(directory);
        Report("查找兼容版本", 0.02);
        var (release, sha512) = await ProjectRelease(project, type, version, input.Value<string>("revision"), token);
        string name = release.FileName!;
        var source = ProjectAddress(release.DownloadUrls![0], "cdn.modrinth.com");
        if (Uri.UnescapeDataString(source.AbsolutePath).Split('/') is not ["", "data", var owner, "versions", var revision, var filename]
            || owner != project || revision.Length == 0 || filename != name)
            throw new InvalidDataException("资源下载地址与项目或文件名不匹配。");

        string Destination() {
            binding.Verify();
            string path = Under(directory, type.Directory, name);
            if (Path.Exists(path) || type.Type == ResourceTypes.Mod && Path.Exists(Under(directory, type.Directory, name + ".disabled")))
                throw new IOException("实例中已有同名资源，未覆盖原文件。");
            return path;
        }
        _ = Destination();
        Directory.CreateDirectory(Under(directory, type.Directory));
        string temporary = Under(directory, type.Directory, ".pcl-" + Guid.NewGuid().ToString("N") + ".part");
        try {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
                await ReadProjectData(source, stream, release.Size, token, sha512);
            token.ThrowIfCancellationRequested();
            Report("校验资源包结构", 0.96);
            if (type.Type == ResourceTypes.Mod) {
                using var archive = ZipFile.OpenRead(temporary);
                bool metadata = type.Loader switch {
                    "fabric" => archive.GetEntry("fabric.mod.json") != null,
                    "forge" => archive.GetEntry("META-INF/mods.toml") != null,
                    "neoforge" => archive.GetEntry("META-INF/neoforge.mods.toml") != null || archive.GetEntry("META-INF/mods.toml") != null,
                    _ => false
                };
                if (!metadata) throw new IOException("下载文件缺少与所选加载器匹配的模组信息。");
            } else {
                InstanceResourcePackageRules.ValidatePackage(temporary, type.Type == ResourceTypes.Shader ? 3 : 2);
                if (type.Type == ResourceTypes.DataPack) {
                    using var zip = ZipFile.OpenRead(temporary);
                    if (!zip.Entries.Any(e => e.FullName.StartsWith("data/", StringComparison.Ordinal) && e.Name.Length > 0))
                        throw new IOException("数据包缺少 data 目录。");
                    foreach (var entry in zip.Entries) CheckWorldEntry(entry);
                }
            }
            _ = ProjectInstance(input, type, version);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, Destination(), overwrite: false);
        } finally {
            boundDirectory?.Verify();
            File.Delete(temporary);
        }

        var warning = release.RequiredDependencyReferences is { Count: > 0 } dependencies
            ? $"该版本声明了 {dependencies.Count} 项必需依赖，请在项目页面核对并另行安装。" : "";
        if (type.Type == ResourceTypes.Shader) warning += "请在实例中安装与加载器兼容的光影模组。";
        return new { id = name, warning };
    }

    private static Uri ProjectAddress(string url, string host) {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.IdnHost != host || !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
            throw new InvalidDataException("仅支持 Modrinth 官方地址。");
        return uri;
    }

    private static async Task<JToken> ProjectJson(string url, CancellationToken token) {
        using var memory = new MemoryStream();
        await ReadProjectData(ProjectAddress(url, "api.modrinth.com"), memory, 16 * 1024 * 1024, token);
        return InstallJson(new UTF8Encoding(false, true).GetString(memory.GetBuffer(), 0, (int)memory.Length));
    }

    private static async Task ReadProjectData(Uri source, Stream output, long limit, CancellationToken token,
        string? sha512 = null) {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
        var timeout = TimeSpan.FromSeconds(45);
        idle.CancelAfter(timeout);
        using var response = await Net.GetAsync(source, HttpCompletionOption.ResponseHeadersRead, idle.Token);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is long length && (length > limit || sha512 != null && length != limit))
            throw new InvalidDataException("Modrinth 返回的文件大小与预期不符。");
        await using var stream = await response.Content.ReadAsStreamAsync(idle.Token);
        using var hash = sha512 == null ? null : IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        byte[] buffer = new byte[65536];
        long received = 0, reported = -1;
        while (true) {
            idle.CancelAfter(timeout);
            int count = await stream.ReadAsync(buffer, idle.Token);
            if (count == 0) break;
            received += count;
            if (received > limit) throw new InvalidDataException("资源下载超过大小限制。");
            hash?.AppendData(buffer, 0, count);
            await output.WriteAsync(buffer.AsMemory(0, count), token);
            if (hash != null && received * 100 / limit > reported) {
                reported = received * 100 / limit;
                Report("下载并校验资源", 0.08 + 0.85 * received / limit);
            }
        }
        if (hash != null && (received != limit ||
            !Convert.ToHexString(hash.GetHashAndReset()).Equals(sha512, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("资源大小或 SHA-512 校验失败，未安装此文件。");
    }
}

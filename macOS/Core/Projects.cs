// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private static string ProjectGameVersion(JObject input) {
        var version = input.Value<string>("version")?.Trim() ?? "";
        if (version.Length > 64 || version.Length > 0 && !ResourceFavoriteFilter.IsGameVersionLabel(version))
            throw new IOException("游戏版本号无效。");
        return version;
    }

    static async Task<object> SearchProjects(JObject input, CancellationToken token) {
        if (input.Value<string>("source") == "all")
            return await Task.Run(()=>SearchAcrossPlatforms(input,token),token);
        if (input.Value<string>("source") == "curseforge") return await CurseSearch(input,token);
        var kind = input.Value<string>("kind") ?? "";
        var type = ProjectType(kind);
        var query = input.Value<string>("query")?.Trim() ?? "";
        if (query.Length > 200 || query.Any(char.IsControl)) throw new IOException("请缩短搜索关键词并去掉控制字符。");
        var tag = input.Value<string>("tag") ?? "";
        if (tag.Length > 48 || !tag.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            throw new IOException("资源分类无效。");
        int limit = input.Value<int?>("limit") ?? 40;
        if (limit is not (15 or 30 or 40 or 60 or 80)) throw new IOException("分页大小无效。");
        var request = new ResourceSearchRequestData<ResourceProjectModel, ResourceSearchResultData<ResourceProjectModel>>(
            type.Type, new(), limit) {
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
        var url = request.GetModrinthAddress(query, ignoreModLoaderFilter: false, limit:limit);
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
                slug=hit.Value<string>("slug"),kinds=ProjectKinds(hit,kind),
                wikiID=ProjectWiki(ResourcePlatforms.Modrinth,hit.Value<string>("slug"),title,kind),
                translatedName=ProjectTranslation(ResourcePlatforms.Modrinth,hit.Value<string>("slug"),title,kind),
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
            ModLoaders.None when main == VanillaMain || profile.StandaloneOptiFine => "minecraft",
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
        if (!IsCurse(project) && !ProjectID(project)) throw new IOException("无效的项目编号。");
        var target = ProjectInstance(input,type,version);
        if (IsCurse(project)) {
            var cf = await CurseCompatible(input,project,version,target.Type.Loader,token,type.Type);
            return new {versions=cf.Select(f=>new {id=f.Id,number=f.Display,
                channel=f.ReleaseTypeCode switch {1=>"release",2=>"beta",_=>"alpha"},
                required=f.RequiredDependencyReferences?.Count ?? 0})};
        }
        var items = await CompatibleVersions(project,target.Type,version,token);
        return new { versions = items.Select(v => new {
            id = v.Value<string>("id"), number = v.Value<string>("version_number") ?? v.Value<string>("name"),
            channel = v.Value<string>("version_type") ?? "release",
            required = (v["dependencies"] as JArray)?.Count(dep => dep.Value<string>("dependency_type") == "required") ?? 0
        }) };
    }

    static async Task<object> InstallResource(JObject input, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        var type = ProjectType(input.Value<string>("kind") ?? "");
        string project = input.Value<string>("project") ?? "", version = ProjectGameVersion(input);
        if (!IsCurse(project) && !ProjectID(project)) throw new IOException("无效的项目编号。");
        (string directory, type) = ProjectInstance(input, type, version);
        if (type.Type == ResourceTypes.DataPack) {
            directory = QuickPlayWorldRules.WorldPath(directory, Name(input.Value<string>("world") ?? ""), Boundary);
            Under(directory, "level.dat");
        }
        var binding = DirectoryBinding.Capture(directory);
        TransferMetrics.BeginBatch(1);
        Report("查找兼容版本", 0.02);
        ResourceVersionModel release;
        Func<Stream,Task> download;
        if (IsCurse(project)) {
            release = await CurseExact(input,project,input.Value<string>("revision") ?? "",token,type.Type);
            if (!CurseMatches(release,version,type.Loader)) throw new IOException("所选文件与实例不兼容。");
            if (input.Value<string>("sha1") is string expected && expected != release.Hash)
                throw new IOException("资源校验值已变更，请重新选择版本。");
            download = stream => CurseDownload(release,stream,token,report:true);
        } else {
            string sha512;
            (release, sha512) = await ProjectRelease(project, type, version, input.Value<string>("revision"), token);
            var source = ProjectAddress(release.DownloadUrls![0], "cdn.modrinth.com");
            if (Uri.UnescapeDataString(source.AbsolutePath).Split('/') is not ["", "data", var owner, "versions", var revision, var filename]
                || owner != project || revision.Length == 0 || filename != release.FileName)
                throw new InvalidDataException("资源下载地址与项目或文件名不匹配。");
            download = stream => ReadProjectData(source, stream, release.Size, token, sha512);
        }
        string name = ResourceLeaf(input,project,release.FileName!);

        string Destination() {
            binding.Verify();
            string path = Under(directory, type.Directory, name);
            if (Path.Exists(path) || Path.Exists(Under(directory,type.Directory,name+".disabled")) ||
                name != release.FileName && (Path.Exists(Under(directory,type.Directory,release.FileName!)) ||
                                             Path.Exists(Under(directory,type.Directory,release.FileName!+".disabled"))))
                throw new IOException("实例中已有同名资源，未覆盖原文件。");
            return path;
        }
        _ = Destination();
        Directory.CreateDirectory(Under(directory, type.Directory));
        string temporary = Under(directory, type.Directory, ".pcl-" + Guid.NewGuid().ToString("N") + ".part");
        try {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
                await download(stream);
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
            TransferMetrics.FileDone();
        } finally {
            boundDirectory?.Verify();
            File.Delete(temporary);
        }

        var warning = release.RequiredDependencyReferences is { Count: > 0 } dependencies
            ? $"该版本声明了 {dependencies.Count} 项必需依赖，请在项目页面核对并另行安装。" : "";
        if (type.Type == ResourceTypes.Shader) warning += "请在实例中安装与加载器兼容的光影模组。";
        return new { id = name, warning };
    }
}

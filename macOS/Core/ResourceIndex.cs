// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    // This is discovery only. The installer independently resolves the selected
    // revision against the on-disk target and never accepts a URL from the UI.
    static async Task<object> ResourceIndex(JObject input, CancellationToken token) {
        string project = input.Value<string>("project") ?? "";
        if (input.Value<string>("action") == "card") return await ReadProjectCard(input,project,token);
        if (input.Value<string>("action") == "stars") return await ResourceStars(input,project,token);
        if (input.Value<string>("action") == "sharedProjects") return await ReadSharedProjects(input,token);
        if (input.Value<string>("action") == "releaseDetails") return await ReleaseDetails(input,project,token);
        if (IsCurse(project)) return await CurseResourceIndex(input,token);
        if (!ProjectID(project)) throw new IOException("无效的项目编号。");
        if (input.Value<string>("action") == "translate") {
            var translator = new ResourceDescriptionTranslation {
                CacheDirectory = Under(Root(input),"DescriptionTranslations")
            };
            var item = translator.Get(ResourcePlatforms.Modrinth,project,input.Value<string>("summary") ?? "",token);
            return new {text = item?.Translated, current = item?.IsCurrent ?? false};
        }
        if (input.Value<string>("action") == "dependencies") {
            if (input["ids"] is not JArray list || list.Count > 64 || list.Values<string>().Any(s => !ProjectID(s)))
                throw new IOException("依赖项目编号无效。");
            var ids = list.Values<string>().ToHashSet(StringComparer.Ordinal);
            var encoded = Uri.EscapeDataString(list.ToString(Formatting.None));
            if (await ProjectJson($"https://api.modrinth.com/v2/projects?ids={encoded}",token) is not JArray projects)
                throw new IOException("无法读取依赖信息。");
            return new {names = projects.OfType<JObject>().Where(p => p.Value<string>("id") is string id && ids.Contains(id))
                .ToDictionary(p=>p.Value<string>("id")!,p=>p.Value<string>("title") ?? "",StringComparer.Ordinal)};
        }
        var kind = ProjectType(input.Value<string>("kind") ?? "");
        if (kind.Type == ResourceTypes.ModPack) throw new IOException("请从整合包页查看。");
        if (await ProjectJson($"https://api.modrinth.com/v2/project/{project}/version",token) is not JArray releases)
            throw new IOException("版本列表格式无效。");
        var versions = new List<object>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var kinds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var v in releases.OfType<JObject>()) {
            token.ThrowIfCancellationRequested();
            var id = v.Value<string>("id");
            if (!ProjectID(id) || v.Value<string>("project_id") != project || v.Value<string>("status") != "listed" ||
                v["files"] is not JArray {Count:>0} files || v["loaders"] is not JArray loaders ||
                v["game_versions"] is not JArray {Count:>0} games || !seen.Add(id!)) continue;
            var file = files.OfType<JObject>().FirstOrDefault(x=>x.Value<bool>("primary")) ?? files.First;
            if (kind.Type is ResourceTypes.Mod or ResourceTypes.DataPack && file?.Value<string>("filename") is string declared) {
                if (declared.EndsWith(".jar",StringComparison.OrdinalIgnoreCase) &&
                    loaders.Values<string>().Any(l=>l is "fabric" or "forge" or "neoforge" or "quilt")) kinds.Add("mod");
                if (declared.EndsWith(".zip",StringComparison.OrdinalIgnoreCase) &&
                    loaders.Values<string>().Contains("datapack")) kinds.Add("datapack");
            }
            if (file?.Value<string>("filename") is not string name || !name.EndsWith(kind.Extension,StringComparison.OrdinalIgnoreCase) ||
                file["hashes"]?.Value<string>("sha512") is not {Length:128} hash || !hash.All(char.IsAsciiHexDigit) ||
                file.Value<long>("size") is <= 0 or > 1073741824) continue;
            var required = (v["dependencies"] as JArray)?.OfType<JObject>()
                .Where(d=>d.Value<string>("dependency_type")=="required").Select(d=>new {
                    project = ProjectID(d.Value<string>("project_id")) ? d.Value<string>("project_id") : null,
                    revision = ProjectID(d.Value<string>("version_id")) ? d.Value<string>("version_id") : null,
                    file = d.Value<string>("file_name")
                }).ToArray();
            versions.Add(new {
                id, number = v.Value<string>("version_number") ?? name, file = name, sha512 = hash,
                games = games.Values<string>().OfType<string>().Distinct(), loaders = loaders.Values<string>().OfType<string>().Distinct(),
                channel = v.Value<string>("version_type") ?? "release",
                date = v.Value<string>("date_published") ?? "", size = file.Value<long>("size"),
                required = required ?? []
            });
        }
        return new {versions,kinds};
    }

    // Independent of the selected Minecraft instance. Pin the primary file to
    // the index shown to the user, then resolve its URL again at the origin.
    static async Task<object> SaveResource(JObject input,CancellationToken token) {
        if (IsCurse(input.Value<string>("project") ?? "")) return await CurseSaveResource(input,token);
        string root = Root(input);
        var directory = DirectoryBinding.Capture(root);
        var kind = ProjectType(input.Value<string>("kind") ?? "");
        string project = input.Value<string>("project") ?? "", revision = input.Value<string>("revision") ?? "";
        string name = Name(input.Value<string>("name") ?? "");
        if (!ProjectID(project) || !ProjectID(revision) || !name.EndsWith(kind.Extension,StringComparison.OrdinalIgnoreCase))
            throw new IOException("项目、版本或目标文件类型无效。");
        if (Path.Exists(Under(root,name))) throw new IOException("文件已存在，请选择其他名称。");
        TransferMetrics.BeginBatch(1);
        Report("核对项目和版本",0.02);
        if (await ProjectJson($"https://api.modrinth.com/v2/version/{revision}",token) is not JObject release ||
            release.Value<string>("project_id") != project || release.Value<string>("id") != revision ||
            release.Value<string>("status") != "listed" || release["files"] is not JArray {Count:>0} files)
            throw new IOException("所选项目版本已失效，请刷新后重试。");
        var primary = files.OfType<JObject>().FirstOrDefault(f => f.Value<bool>("primary")) ?? files.First;
        if (primary?.Value<string>("filename") is not string original ||
            !original.EndsWith(kind.Extension,StringComparison.OrdinalIgnoreCase) ||
            original != input.Value<string>("file") || primary.Value<long>("size") is <= 0 or > 1_073_741_824 ||
            primary.Value<long>("size") != input.Value<long>("size") ||
            primary["hashes"]?.Value<string>("sha512") is not {Length:128} hash || !hash.All(char.IsAsciiHexDigit) ||
            !string.Equals(hash,input.Value<string>("sha512"),StringComparison.OrdinalIgnoreCase))
            throw new IOException("资源文件已变化，请刷新版本列表。");
        var source = ProjectAddress(primary.Value<string>("url") ?? "","cdn.modrinth.com");
        if (Uri.UnescapeDataString(source.AbsolutePath).Split('/') is not ["","data",var owner,"versions",var tag,var leaf] ||
            owner != project || leaf != original || leaf.Contains('\\') ||
            (tag != revision && tag != release.Value<string>("version_number")))
            throw new IOException("下载地址与项目版本不匹配。");
        directory.Verify();
        token.ThrowIfCancellationRequested();
        string pending = Under(root,".pcl-resource-"+Guid.NewGuid().ToString("N")+".part");
        await using var stream = new FileStream(pending,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true);
        try {
            await ReadProjectData(source,stream,primary.Value<long>("size"),token,hash);
            await stream.FlushAsync(token);
            stream.Close();
            token.ThrowIfCancellationRequested();
            directory.Verify();
            File.Move(pending,Under(root,name),overwrite:false);
            TransferMetrics.FileDone();
        } finally {
            directory.Verify();
            File.Delete(pending);
        }
        Report("已保存 "+name,1);
        return new {id=name};
    }
}

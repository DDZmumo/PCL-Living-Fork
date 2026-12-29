// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private static string[] CurseLoaders(ModLoaders value, ResourceTypes kind) => kind switch {
        ResourceTypes.ResourcePack => ["minecraft"], ResourceTypes.Shader => ["iris"],
        ResourceTypes.DataPack => ["datapack"], ResourceTypes.Map => ["minecraft"],
        _ => new[] {ModLoaders.Fabric,ModLoaders.Forge,ModLoaders.NeoForge,ModLoaders.LiteLoader}
            .Where(x=>value.HasFlag(x)).Select(v=>v.ToString().ToLowerInvariant()).ToArray()
    };

    private static async Task<object> CurseSearch(JObject input,CancellationToken token) {
        var kind = input.Value<string>("kind") ?? "";
        var type = CurseKind(kind);
        string query = input.Value<string>("query")?.Trim() ?? "";
        int limit = input.Value<int?>("limit") ?? 15, offset = input.Value<int>("offset");
        string tag = input.Value<string>("tag") ?? "";
        if (query.Length > 200 || query.Any(char.IsControl) || limit is not (15 or 30 or 40 or 60 or 80) ||
            offset is < 0 or >= 10000 || tag.Length > 8 || !tag.All(char.IsAsciiDigit))
            throw new IOException("CurseForge 搜索条件或分页无效。");
        var request = new ResourceSearchRequestData<ResourceProjectModel,ResourceSearchResultData<ResourceProjectModel>>(
            type,new(),limit) {
            GameVersion = ProjectGameVersion(input), Sources = ResourcePlatforms.CurseForge,
            Tag = tag.Length == 0 ? "" : tag + "/",
            ModLoaders = input.Value<string>("loader") switch {
                "Forge" => ModLoaders.Forge, "NeoForge" => ModLoaders.NeoForge,
                "Fabric" => ModLoaders.Fabric, _ => ModLoaders.None
            }
        };
        var projects = new List<object>();
        int total = 10000, returned = 0;
        // CurseForge limits an individual response to 50 items. Keep LF's 60/80
        // item pages by joining only as many calls as the selected page needs.
        while (returned < limit && offset + returned < total) {
            request.Storage.CurseForgeOffset = offset + returned;
            int size = Math.Min(50,Math.Min(limit-returned,total-offset-returned));
            var result = await CurseRequest(input,request.GetCurseForgeAddress(query,false,size),token);
            if (result["data"] is not JArray rows || rows.Count > size) throw new IOException("无法读取 CurseForge 项目列表。");
            if (rows.Count == 0) {total = offset + returned;break;}
            returned += rows.Count;
            total = Math.Min(10000,result["pagination"]?.Value<int>("totalCount") ?? (offset + returned));
            foreach (var item in rows.OfType<JObject>()) {
                token.ThrowIfCancellationRequested();
                if (item.Value<int>("gameId") != 432 || item.Value<bool?>("isAvailable") == false ||
                    item.Value<string>("name") is not {Length:>0} title || CurseKind(item.Value<int>("classId")) != type)
                    continue;
                var model = CurseModel(item);
                projects.Add(new {
                    id = "cf:"+CurseID(model.Id!), title, kind, icon = model.LogoUrl, website = model.Website,
                    slug=model.Slug,wikiID=ProjectWiki(ResourcePlatforms.CurseForge,model.Slug,title,kind),
                    translatedName=ProjectTranslation(ResourcePlatforms.CurseForge,model.Slug,title,kind),
                    verifiedPairs=model.KnownVersionLoaders.Count==0 ? null:model.KnownVersionLoaders.ToDictionary(
                        pair=>pair.Key,pair=>CurseLoaders(pair.Value,ResourceTypes.Mod)),
                    summary = model.Description ?? "", author = item["authors"]?.First?.Value<string>("name") ?? "",
                    downloads = item.Value<long>("downloadCount"), gameVersions = model.KnownGameVersions,
                    updated = model.LastUpdate.ToUniversalTime().ToString("O",CultureInfo.InvariantCulture),
                    loaders = CurseLoaders(model.ModLoaders,type),tags = model.Tags
                });
            }
        }
        return new {projects,total,returned};
    }

    private static async Task<object> CurseResourceIndex(JObject input,CancellationToken token) {
        string project = CurseID(input.Value<string>("project")!);
        if (input.Value<string>("action") == "translate") {
            var translator = new ResourceDescriptionTranslation { CacheDirectory = Under(Root(input),"DescriptionTranslations") };
            var item = translator.Get(ResourcePlatforms.CurseForge,project,input.Value<string>("summary") ?? "",token);
            return new {text=item?.Translated,current=item?.IsCurrent ?? false};
        }
        if (input.Value<string>("action") == "dependencies") {
            if (input["ids"] is not JArray {Count:>0 and <=64} ids) throw new IOException("依赖列表无效。");
            var numbers = ids.Values<string>().Select(v=>long.Parse(CurseID(v ?? ""))).ToHashSet();
            var data = await CurseRequest(input,CurseOrigin+"mods",token,new JObject { ["modIds"]=new JArray(numbers) });
            if (data["data"] is not JArray projects) throw new IOException("获取依赖失败。");
            return new {names = projects.OfType<JObject>().Where(p=>p.Value<int>("gameId")==432 && numbers.Contains(p.Value<long>("id")))
                .ToDictionary(p=>"cf:"+p["id"],p=>p.Value<string>("name") ?? "")};
        }
        var kind = CurseKind(input.Value<string>("kind") ?? "");
        int? next=null;
        bool paged=input["filePage"]!=null;
        string game=paged ? ProjectGameVersion(input):"";
        var files = await CurseCompatible(input,project,game,"",token,kind,input.Value<int>("filePage"),
            paged ? offset=>next=offset:null);
        if (!paged && files.Length == 0) throw new IOException("没有允许第三方下载且可校验的 CurseForge 文件，请查看项目页面。");
        return new {next,versions = files.Select(file => new {
            id = file.Id, number = file.Display ?? file.FileName, file = file.FileName, sha1 = file.Hash,
            games = file.ExactGameVersions ?? file.GameVersions, loaders = CurseLoaders(file.ModLoaders,kind),
            channel = file.ReleaseTypeCode switch {1=>"release",2=>"beta",_=>"alpha"},
            date = file.ReleaseDate.ToUniversalTime().ToString("O",CultureInfo.InvariantCulture), size = file.Size,
            required = file.RequiredDependencyReferences!.Where(r=>r.ProjectId != null)
                .Select(r=>new {project="cf:"+r.ProjectId})
        })};
    }

    private static async Task<object> CurseSaveResource(JObject input,CancellationToken token) {
        string root = Root(input),name = Name(input.Value<string>("name") ?? "");
        var kind = CurseKind(input.Value<string>("kind") ?? "");
        string dest = Under(root,name);
        if (!name.EndsWith(CurseExtension(kind),StringComparison.OrdinalIgnoreCase) || Path.Exists(dest))
            throw new IOException("文件名无效或文件已存在，请另选名称。");
        var parent = DirectoryBinding.Capture(root);
        TransferMetrics.BeginBatch(1);
        Report("核对 CurseForge 版本",0.02);
        var version = await CurseExact(input,input.Value<string>("project")!,input.Value<string>("revision") ?? "",token,kind);
        if (version.FileName != input.Value<string>("file") || version.Size != input.Value<long>("size") ||
            version.Hash != input.Value<string>("sha1"))
            throw new IOException("CurseForge 文件已发生变化，请刷新并重新选择。");
        string temporary = Under(root,".pcl-curse-"+Guid.NewGuid().ToString("N")+".part");
        parent.Verify();
        await using var file = new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true);
        try {
            Report("下载并校验 CurseForge 文件",0.08);
            await CurseDownload(version,file,token,report:true);
            await file.FlushAsync(token);
            file.Close();
            token.ThrowIfCancellationRequested();
            parent.Verify();
            File.Move(temporary,Under(root,name),false);
            TransferMetrics.FileDone();
        } finally {
            parent.Verify();
            File.Delete(temporary);
        }
        Report("已保存 "+name,1);
        return new {id=name};
    }
}

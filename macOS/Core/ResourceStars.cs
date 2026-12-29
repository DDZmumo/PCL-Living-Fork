// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private sealed record NetworkNode(string id,string name,string detail,string? project=null,string? icon=null);
    private sealed record NetworkLink(string owner,string provider,string kind,bool uncertain,string source);

    private static async Task<object> ReadProjectCard(JObject input,string project,CancellationToken token) {
        JObject raw;
        if (IsCurse(project)) {
            string id = CurseID(project);
            var response = await CurseRequest(input,CurseOrigin+"mods/"+id,token);
            if (response["data"] is not JObject data || data.Value<string>("id")!=id ||
                data.Value<int>("gameId") != 432 || data.Value<bool?>("isAvailable")==false || data.ContainsKey("Tags"))
                throw new IOException("无法确认 CurseForge 项目身份。");
            raw = data;
        } else {
            if (!ProjectID(project) || await ProjectJson("https://api.modrinth.com/v2/project/"+project,token) is not JObject data ||
                data.Value<string>("id") != project || data.ContainsKey("Tags") || data.ContainsKey("summary") ||
                data.Value<string>("project_type") is not ("mod" or "modpack" or "datapack" or "resourcepack" or "shader"))
                throw new IOException("无法确认 Modrinth 项目身份。");
            raw = data;
        }
        var model = CurseModel(raw);
        if (PublicProjectID(model)!=project || string.IsNullOrWhiteSpace(model.RawName)) throw new IOException("平台项目身份不一致。");
        string kind = IsCurse(project) ? CurseKind(raw.Value<int>("classId")).ToString().ToLowerInvariant():raw.Value<string>("project_type")!;
        return ProjectCard(model,raw,kind);
    }

    private static async Task<object> ResourceStars(JObject input,string project,CancellationToken token) {
        string revision = input.Value<string>("revision") ?? "";
        int offset = input.Value<int>("offset");
        if (offset < 0 || offset >= ModStarCatalog.PageSize * ModStarCatalog.MaxPages || offset % ModStarCatalog.PageSize != 0)
            throw new IOException("星图分页位置无效。");
        bool cf = IsCurse(project);
        var platform = cf ? ResourcePlatforms.CurseForge:ResourcePlatforms.Modrinth;
        string id = cf ? CurseID(project):project;
        if (!cf && (!ProjectID(project) || !ProjectID(revision))) throw new IOException("项目或文件编号无效。");
        string detail = cf ? CurseOrigin+"mods/"+id:"https://api.modrinth.com/v2/project/"+id;
        JObject raw = cf ? await CurseMetadata(input,project,token) :
            await ProjectJson(detail,token) as JObject ?? throw new IOException("项目格式无效。");
        var model = ModStarCatalog.Model(platform,raw);
        if (model == null || model.Id!=id) throw new IOException("此项目不是可用的模组。");
        ResourceVersionModel file;
        if (cf) {
            var result = await CurseRequest(input,CurseOrigin+"mods/"+id+"/files/"+CurseID(revision),token);
            if (result["data"] is not JObject entry || entry.Value<string>("id")!=revision ||
                CurseParse(entry,id,ResourceTypes.Mod) is not { } selected || selected.Hash!=input.Value<string>("sha1"))
                throw new IOException("版本信息已变化，请刷新列表。");
            file = selected;
        } else {
            if (await ProjectJson("https://api.modrinth.com/v2/version/"+revision,token) is not JObject row ||
                row.Value<string>("id")!=revision || row.Value<string>("project_id")!=id || row.Value<string>("status")!="listed" ||
                row["files"] is not JArray {Count:>0} files || row["game_versions"] is not JArray || row["loaders"] is not JArray ||
                row["dependencies"] is not JArray {Count:<=2048} || row.ContainsKey("gameId"))
                throw new IOException("文件已下架或不属于此项目。");
            var primary = files.OfType<JObject>().FirstOrDefault(f=>f.Value<bool>("primary")) ?? files.First;
            if (primary?["hashes"]?.Value<string>("sha512") is not {Length:128} digest || digest!=input.Value<string>("sha512"))
                throw new IOException("版本信息已变化，请刷新列表。");
            file = ResourceVersionRules.FromPlatformJson(row,ResourceTypes.Mod,()=>new ResourceVersionModel(
                new ResourceVersionServices {MirrorUrl=u=>u,DebugMode=()=>false}));
        }
        if (file.ProjectId!=id || file.Id!=revision || file.FileName?.EndsWith(".jar",StringComparison.OrdinalIgnoreCase)!=true)
            throw new IOException("文件的模组身份不匹配。");
        using var slots = new SemaphoreSlim(3);
        async Task<JToken> Fetch(string url,CancellationToken ct) {
            if (url == detail) return cf ? new JObject {["data"]=raw.DeepClone()}:raw;
            await slots.WaitAsync(ct);
            try {return cf ? await CurseRequest(input,url,ct):await ProjectJson(url,ct);}
            finally {slots.Release();}
        }
        var relations = await ModStarCatalog.QueryAsync(model,file,Fetch,token,start:offset);
        token.ThrowIfCancellationRequested();
        var network = ModStarNetwork.ForVersion(model,file,_=>null,relations.Relations);
        var selectedGraph = network.Select(network.Origin,256);
        var nodes = selectedGraph.Nodes.Select(node=>new NetworkNode(node.Key,node.Name,node.Detail,
            node.Project?.Id is { } key ? (cf ? "cf:":"")+key:null,node.Project?.LogoUrl));
        var links = selectedGraph.Links.Select(link=>new NetworkLink(link.Owner,link.Provider,
            link.Related ? "optional":"required",link.Uncertain,link.Source ?? $"所选文件 · {file.FileName}"));
        return new {origin=network.Origin,nodes,links,total=selectedGraph.Total,next=relations.NextOffset,incomplete=relations.Incomplete};
    }
}

// SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Globalization;
using Newtonsoft.Json.Linq;
using PCLCS;
using SearchStorage = PCLCS.ResourceSearchResultData<PCLCS.ResourceProjectModel>;

namespace PCLLF.Mac;

internal static partial class Host {
    // A share code is a list of opaque platform IDs only. Resolve metadata from
    // the corresponding official endpoint in the same batches of 50 as LF.
    private static async Task<object> ReadSharedProjects(JObject input,CancellationToken token) {
        bool curse = input.Value<string>("source")=="curseforge";
        if (input["ids"] is not JArray {Count:>0 and <=50} ids || ids.Any(id=>id.Type!=JTokenType.String))
            throw new IOException("收藏项目编号清单无效。");
        var requested = ids.Values<string>().OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        if (requested.Length!=ids.Count || requested.Any(id=>curse ? "cf:"+CurseID(id)!=id:!ProjectID(id)))
            throw new IOException("收藏分享码中的项目编号无效。");
        JArray rows;
        if (curse) {
            var numbers = requested.Select(id=>long.Parse(CurseID(id),CultureInfo.InvariantCulture));
            var response = await CurseRequest(input,CurseOrigin+"mods",token,new JObject {["modIds"]=new JArray(numbers)});
            rows = response["data"] as JArray ?? throw new IOException("无法识别 CurseForge 项目列表。");
        } else {
            string encoded = Uri.EscapeDataString(ids.ToString(Newtonsoft.Json.Formatting.None));
            rows = await ProjectJson("https://api.modrinth.com/v2/projects?ids="+encoded,token) as JArray ??
                throw new IOException("无法识别 Modrinth 项目列表。");
        }
        var resolved = new Dictionary<string,object>(StringComparer.Ordinal);
        foreach (var row in rows.OfType<JObject>().Take(50)) {
            token.ThrowIfCancellationRequested();
            try {
                string key = (curse ? "cf:":"")+row.Value<string>("id");
                if (!requested.Contains(key,StringComparer.Ordinal) || row.ContainsKey("Tags") ||
                    curse && (row.Value<int>("gameId")!=432 || row.Value<bool?>("isAvailable")==false) ||
                    !curse && row["summary"]!=null) continue;
                string kind = curse ? CurseKind(row.Value<int>("classId")).ToString().ToLowerInvariant():
                    row.Value<string>("project_type") ?? "";
                if (kind is not ("mod" or "modpack" or "shader" or "resourcepack" or "datapack" or "map")) continue;
                var model = CurseModel(row);
                if (PublicProjectID(model)!=key || model.RawName is not {Length:>0 and <=500}) continue;
                resolved.TryAdd(key,ProjectCard(model,row,kind));
            } catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) {
                // Keep the rest of the batch. Missing IDs remain visible in the
                // native confirmation and are never inserted as invented rows.
            }
        }
        return new {projects=requested.Where(resolved.ContainsKey).Select(id=>resolved[id])};
    }
    private static int? ProjectWiki(ResourcePlatforms platform,string? slug,string? title,string kind) =>
        kind is "mod" or "datapack" && slug is {Length:>0 and <=200} && title is {Length:>0 and <=500} ?
            ResourceWikiIdentity.Resolve(WikiEntry.All.Value,platform,slug,title)?.Id:null;

    private static string[] ProjectKinds(JObject source,string kind) {
        if (kind is not ("mod" or "datapack")) return [kind];
        var kinds = new HashSet<string>(StringComparer.Ordinal) {kind};
        if (source["all_project_types"] is JArray types)
            foreach (var entry in types.OfType<JValue>()) if (entry.Value is string name && name is "mod" or "datapack") kinds.Add(name);
        foreach (string key in new[] {"categories","loaders"}) {
            if (source[key] is not JArray tags) continue;
            // CurseForge returns category objects. Only flat Modrinth strings
            // can certify that an entry is both a mod and a datapack.
            foreach (var entry in tags.OfType<JValue>()) {
                if (entry.Value is not string tag) continue;
                if (tag == "datapack") kinds.Add("datapack");
                if (tag is "fabric" or "forge" or "neoforge" or "quilt") kinds.Add("mod");
            }
        }
        return kinds.ToArray();
    }

    private static string PublicProjectID(ResourceProjectModel project) =>
        project.Platform == ResourcePlatforms.CurseForge ? "cf:"+CurseID(project.Id!):
        ProjectID(project.Id) ? project.Id! : throw new IOException("项目编号无效。");

    // Project LF's source-specific metadata once. Keep exact loader pairs separate
    // from project tags. The latter do not prove a particular file exists.
    private static object ProjectCard(ResourceProjectModel project,JObject raw,string kind,string? alternateID = null) {
        bool cf = project.Platform == ResourcePlatforms.CurseForge;
        IEnumerable<string> ReadStrings(string key) => (raw[key] as JArray)?.OfType<JValue>()
            .Where(v=>v.Type==JTokenType.String).Select(v=>v.ToString()).Where(t=>t.Length<=100) ?? [];
        string[] knownLoaders = ["fabric","forge","neoforge","quilt","iris","optifine"];
        string[] loaders = cf ? CurseLoaders(project.ModLoaders,CurseKind(kind)):
            ReadStrings("categories").Concat(ReadStrings("loaders")).Where(knownLoaders.Contains).Distinct().ToArray();
        string[] tags = cf ? project.Tags.Distinct().Take(20).ToArray() :
            ReadStrings("categories").Where(t=>!knownLoaders.Contains(t)).Distinct().Take(20).ToArray();
        var pairs = project.KnownVersionLoaders.Count == 0 ? null:project.KnownVersionLoaders.Take(2048)
            .ToDictionary(pair=>pair.Key,pair=>CurseLoaders(pair.Value,ResourceTypes.Mod));
        return new {
            id = PublicProjectID(project),title=project.TranslatedName ?? project.RawName ?? project.Id,
            author=cf ? raw["authors"]?.First?.Value<string>("name") ?? "" : raw.Value<string>("author") ?? "",
            kind,summary=project.Description ?? "",downloads=cf ? raw.Value<long>("downloadCount"):raw.Value<long>("downloads"),
            slug=project.Slug,icon=project.LogoUrl,website=project.Website,gameVersions=project.KnownGameVersions.Take(2048),
            updated=project.LastUpdate.ToUniversalTime().ToString("O",CultureInfo.InvariantCulture),
            tags,loaders,kinds=ProjectKinds(raw,kind),wikiID=project.WikiId>0 ? project.WikiId:(int?)null,
            translatedName=ProjectTranslation(project.Platform,project.Slug,project.RawName,kind),verifiedPairs=pairs,alternateID
        };
    }

    // The mainline search engine owns the parallel providers, Chinese aliases,
    // result ranking, de-duplication and cursor commits. The native session keeps
    // all surplus rows so a page boundary never discards a result.
    private static object SearchAcrossPlatforms(JObject input,CancellationToken token) {
        string kind = input.Value<string>("kind") ?? "";
        var type = ProjectType(kind);
        string query = input.Value<string>("query")?.Trim() ?? "";
        string tag = input.Value<string>("tag") ?? "", curseTag = input.Value<string>("curseTag") ?? "";
        int limit = input.Value<int?>("limit") ?? 15;
        if (query.Length > 200 || query.Any(char.IsControl) || tag.Length > 48 ||
            tag.Any(c=>!char.IsAsciiLetterOrDigit(c) && c!='-') || curseTag.Length > 8 || !curseTag.All(char.IsAsciiDigit) ||
            limit is not (15 or 30 or 40 or 60 or 80)) throw new IOException("跨平台搜索条件无效。");
        bool curseAvailable = CurseAvailable(input);
        var cursor = input["cursor"] as JObject;
        int Position(string field,bool total=false) {
            int value = cursor?.Value<int?>(field) ?? (total ? -1:0);
            if (value < (total ? -1:0) || value > 10000) throw new IOException("搜索游标超出范围，请重新搜索。");
            return value;
        }
        var storage = new SearchStorage {
            ModrinthOffset=Position("modrinth"), ModrinthTotal=Position("modrinthTotal",true),
            CurseForgeOffset=Position("curse"), CurseForgeTotal=Position("curseTotal",true),
            ModrinthDirectOffset=Position("direct"),ModrinthDirectTotal=Position("directTotal")
        };
        var request = new ResourceSearchRequestData<ResourceProjectModel,SearchStorage>(type.Type,storage,limit) {
            PresentationPageSize=limit, SearchText=query, GameVersion=ProjectGameVersion(input),
            Sources=curseAvailable ? ResourcePlatforms.Any:ResourcePlatforms.Modrinth,
            Tag=tag.Length + curseTag.Length == 0 ? "":curseTag+"/"+tag,
            ModLoaders=input.Value<string>("loader") switch {
                "Forge"=>ModLoaders.Forge,"NeoForge"=>ModLoaders.NeoForge,"Fabric"=>ModLoaders.Fabric,
                null or ""=>ModLoaders.None,_=>throw new IOException("无效的加载器。")
            }
        };
        var originals = new ConcurrentDictionary<ResourceProjectModel,JObject>();
        int calls = 0;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(70));
        CancellationToken cancel = deadline.Token;

        JToken Fetch(string url) {
            cancel.ThrowIfCancellationRequested();
            if (Interlocked.Increment(ref calls)>24) throw new IOException("搜索请求过多。");
            // Use the app's existing provider-specific size and host gates. The
            // CurseForge credential is never passed to the Modrinth transport.
            if (url.StartsWith(CurseOrigin+"mods/search?",StringComparison.Ordinal)) {
                var reply = CurseRequest(input,url,cancel).GetAwaiter().GetResult();
                if (reply["data"] is not JArray {Count:<=50} || reply["pagination"] is not JObject pagination)
                    throw new IOException("无法识别 CurseForge 搜索结果。");
                pagination["totalCount"] = Math.Clamp(pagination.Value<int>("totalCount"),0,10000);
                return reply;
            }
            var result = ProjectJson(url,cancel).GetAwaiter().GetResult();
            if (result is JObject listing) {
                if (listing["hits"] is not JArray {Count:<=100}) throw new IOException("无法识别 Modrinth 搜索结果。");
                listing["total_hits"] = Math.Clamp(listing.Value<int>("total_hits"),0,10000);
            } else if (result is not JArray {Count:<=100}) throw new IOException("无法识别 Modrinth 项目列表。");
            return result;
        }

        ResourceProjectModel Build(JObject row) {
            cancel.ThrowIfCancellationRequested();
            bool curse = row["summary"] != null;
            if (row.ContainsKey("Tags") || (curse ? row.Value<int>("gameId")!=432:
                    !ProjectID((row["project_id"] ?? row["id"])?.ToString())) ||
                row.Value<string>(curse ? "name":"title") is not {Length:>0 and <=500})
                throw new IOException("平台返回了无效的项目。");
            // Some very popular projects exceed the shared model's Int32
            // download counter. Clamp it only for ranking, not for display.
            string field = curse ? "downloadCount":"downloads";
            var safe = (JObject)row.DeepClone();
            safe[field] = Math.Clamp(row.Value<long>(field),0,int.MaxValue);
            var model = CurseModel(safe);
            _ = PublicProjectID(model);
            originals.TryAdd(model,row);
            return model;
        }
        var engine = new ResourceSearchEngine<ResourceProjectModel,SearchStorage>(new() {
            Request=Fetch,CreateProject=Build, WikiEntries=()=>WikiEntry.All.Value,SimplifyChinese=value=>value,
            StartThread=(run,name)=>{var thread = new Thread(()=>run()) {Name=name,IsBackground=true};thread.Start();return thread;},
            Info=_=>{},Warning=_=>{},Warn=(_,_)=>{}
        });
        bool exhausted = false;
        try {
            engine.Run(request,new() {IsCanceled=()=>cancel.IsCancellationRequested,Progress=()=>0,SetProgress=_=>{}});
        } catch (Exception error) when (error.Message is "没有搜索结果" or "没有符合条件的结果" or "无搜索结果，请尝试搜索其英文名称") {
            exhausted = true;
        } catch (Exception error) when (error is not OutOfMemoryException) {
            cancel.ThrowIfCancellationRequested();
            throw new IOException("暂时无法读取资源列表，请检查网络或改用单个平台。");
        }
        cancel.ThrowIfCancellationRequested();
        var cards = new List<object>();
        var displayed = new List<ResourceProjectModel>();
        // LF's fuzzy matcher deliberately discards equal release timelines.
        // An exact match from the bundled two-platform wiki, title, slug
        // and author is stronger evidence and only merges display cards.
        // Never transfer a version id, consent or digest between providers.
        bool SameListing(ResourceProjectModel first,ResourceProjectModel second) {
            if (first.Platform==second.Platform) return first.Equals(second);
            if (first.IsLike(second)) return true;
            if (first.WikiId<=0 || first.WikiId!=second.WikiId ||
                first.ModLoaders!=second.ModLoaders || first.Types!=second.Types ||
                string.IsNullOrWhiteSpace(first.RawName) || string.IsNullOrWhiteSpace(first.Slug) ||
                !string.Equals(first.RawName,second.RawName,StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(first.Slug,second.Slug,StringComparison.OrdinalIgnoreCase)) return false;
            string? Author(ResourceProjectModel item) => item.Platform==ResourcePlatforms.CurseForge ?
                originals[item]["authors"]?.First?.Value<string>("name"):originals[item].Value<string>("author");
            var author = Author(first);
            return !string.IsNullOrWhiteSpace(author) && string.Equals(author,Author(second),StringComparison.OrdinalIgnoreCase);
        }
        foreach (var project in storage.Results) {
            var data = originals[project];
            if (!project.Types.HasFlag(type.Type) || data.Value<bool?>("isAvailable")==false ||
                type.Type != ResourceTypes.DataPack && data.Value<string>("client_side")=="unsupported") continue;
            if (displayed.Any(previous=>SameListing(project,previous))) continue;
            displayed.Add(project);
            var alternate = originals.Keys.FirstOrDefault(other=>other.Platform!=project.Platform && SameListing(project,other));
            cards.Add(ProjectCard(project,data,kind,alternate==null ? null:PublicProjectID(alternate)));
        }
        bool more = !exhausted && request.CanContinue &&
            (storage.ModrinthOffset<storage.ModrinthTotal || storage.CurseForgeOffset<storage.CurseForgeTotal ||
             storage.ModrinthDirectOffset<storage.ModrinthDirectTotal);
        string? warning = storage.ErrorMessage ?? (!curseAvailable && (curseTag.Length>0 || tag.Length==0) ?
            "未配置 CurseForge API Key，仅显示 Modrinth 结果。":null);
        return new {projects=cards,more,warning,cursor=new {
            modrinth=Math.Min(storage.ModrinthOffset,10000),modrinthTotal=storage.ModrinthTotal,
            curse=Math.Min(storage.CurseForgeOffset,10000),curseTotal=storage.CurseForgeTotal,
            direct=storage.ModrinthDirectOffset,directTotal=storage.ModrinthDirectTotal
        }};
    }
}

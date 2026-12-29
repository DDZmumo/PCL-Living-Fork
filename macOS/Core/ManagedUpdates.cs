// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

using Inspector = PCLCS.ModDependencyInspection<
    MacDependency.Context, MacDependency.Mod, MacDependency.Requirement, MacDependency.Edge,
    MacDependency.Issue, MacDependency.Impact, MacDependency.Report,
    MacDependency.Project, MacDependency.OnlineRequirement, MacDependency.OnlineFile>;

internal static partial class Host {
    private sealed record ManagedTarget(string Root,string Instance,string Folder,string Game,string Loader,
        string Kind,ProjectKind Type,MacProfile Profile);
    private sealed record ManagedFile(string Name,string Path,string Stamp,string Hash,string Strong,long Size);
    private sealed record UpdateChoice(ManagedFile File,string Project,ResourceVersionModel Current,
        ResourceVersionModel? Next,string? Digest,object Details,string? Translation=null);

    private static ManagedTarget UpdateTarget(JObject input) {
        if (input["approved"]?.Type != JTokenType.Boolean || !input.Value<bool>("approved"))
            throw new IOException("请先确认允许查询文件指纹。");
        string root = Root(input), dir=InstanceDirectory(input);
        var profile = ReadProfile(root,Name(input.Value<string>("id") ?? ""));
        string game = profile.Game.VanillaName;
        string kind = input.Value<string>("kind") switch {
            "mods"=>"mod", "packs"=>"resourcepack", "shaders"=>"shader", _=>throw new IOException("该类型不支持在线更新。")
        };
        var type = ProjectType(kind);
        if (type.Type==ResourceTypes.Mod) {
            if (profile.Game.ModLoaders is not (ModLoaders.Fabric or ModLoaders.Forge or ModLoaders.NeoForge))
                throw new IOException("请先选择有加载器的模组实例。");
            type = type with {Loader=profile.Game.ModLoaders.ToString().ToLowerInvariant()};
        }
        if (!ResourceFavoriteFilter.IsGameVersionLabel(game)) throw new IOException("无法确认实例的游戏版本。");
        return new(root,dir,Under(dir,type.Directory),game,type.Loader,kind,type,profile);
    }

    private static async Task<ManagedFile> Measure(ManagedTarget target,JObject item,CancellationToken token) {
        string name = item.Value<string>("file") ?? "";
        var stem = name.EndsWith(".disabled",StringComparison.OrdinalIgnoreCase) ? name[..^9]:name;
        if (!stem.EndsWith(target.Type.Extension,StringComparison.OrdinalIgnoreCase) || name != Path.GetFileName(name) || name.StartsWith('.'))
            throw new IOException("资源文件名无效。");
        string path = Under(target.Folder,name);
        var source = new FileInfo(path);
        if (!source.Exists || source.Length is <=0 or > 1_073_741_824 || ResourceStamp(source)!=item.Value<string>("stamp"))
            throw new IOException("资源文件已变化，请刷新后再试。");
        string stamp = ResourceStamp(source);
        await using var stream = File.OpenRead(path);
        using var fast = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        using var strong = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        byte[] buffer = new byte[65536];
        int count;
        while ((count=await stream.ReadAsync(buffer,token))>0) {
            TransferMetrics.Read(count);
            fast.AppendData(buffer,0,count);
            strong.AppendData(buffer,0,count);
        }
        if (ResourceStamp(new FileInfo(Under(target.Folder,name)))!=stamp)
            throw new IOException("读取期间文件发生变化。");
        return new(name,path,stamp,Convert.ToHexStringLower(fast.GetHashAndReset()),
            Convert.ToHexStringLower(strong.GetHashAndReset()),source.Length);
    }

    private static bool IsUpgrade(ResourceVersionModel current,ResourceVersionModel next,ManagedTarget target) {
        if (next.ReleaseTypeCode!=1 || !next.DownloadAvailable || next.Size is <=0 or > 1_073_741_824 ||
            next.ProjectId!=current.ProjectId || next.Id==current.Id || next.ReleaseDate<=current.ReleaseDate ||
            next.Hash==current.Hash || next.Hash is not {Length:40} || !next.Hash.All(char.IsAsciiHexDigit) ||
            !next.FileName!.EndsWith(target.Type.Extension,StringComparison.OrdinalIgnoreCase) ||
            !(next.ExactGameVersions??next.GameVersions).Contains(target.Game) ||
            target.Type.Type==ResourceTypes.Mod && !next.ModLoaders.HasFlag(target.Profile.Game.ModLoaders)) return false;
        // Some authors publish retroactive maintenance builds. A newer upload
        // timestamp does not make a lower comparable release an upgrade.
        static Version? Numeric(string? text) => Version.TryParse(text?.TrimStart('v','V').Split('+','-')[0],out var n)?n:null;
        return Numeric(next.Version) is not { } candidate || Numeric(current.Version) is not { } prior || candidate >= prior;
    }

    private static string VersionLabel(ResourceVersionModel version) =>
        version.Version ?? version.Display ?? version.FileName ?? version.Id ?? "";

    // Match LF's version_files/update_individual batch protocol. Reject
    // secondary attachments and recheck source digests before offering a match.
    private static async Task<List<UpdateChoice>> ModrinthUpdates(ManagedTarget target,List<ManagedFile> files,CancellationToken token) {
        List<UpdateChoice> items=[];
        if (files.Count==0) return items;
        var byHash=await Fingerprints(files.Select(f=>f.Hash).Distinct().ToArray(),"",token);
        var found=new Dictionary<string,ResourceVersionModel>(StringComparer.Ordinal);
        ResourceVersionModel Parse(JObject raw) => ResourceVersionRules.FromPlatformJson(raw,target.Type.Type,
            ()=>new ResourceVersionModel(new ResourceVersionServices{MirrorUrl=url=>url}));
        foreach (var file in files) {
            if (byHash[file.Hash] is not JObject raw || !ProjectID(raw.Value<string>("project_id")) ||
                !ProjectID(raw.Value<string>("id")) || raw["files"] is not JArray {Count:>0}) continue;
            var current=Parse(raw);
            var primary=raw["files"]!.OfType<JObject>().FirstOrDefault(f=>f.Value<bool>("primary")) ?? raw["files"]![0];
            if (primary?["hashes"]?.Value<string>("sha512")!=file.Strong ||
                current.Hash!=file.Hash || current.Size!=file.Size) continue;
            found[file.Hash]=current;
        }
        if (found.Count==0) return items;
        string ids=Uri.EscapeDataString(new JArray(found.Values.Select(v=>v.ProjectId).Distinct()).ToString(Formatting.None));
        if (await ProjectJson("https://api.modrinth.com/v2/projects?ids="+ids,token) is not JArray projects)
            throw new IOException("无法读取 Modrinth 项目信息。");
        var lookup=projects.OfType<JObject>().Where(p=>p.Value<string>("project_type")==target.Kind &&
            p.Value<string>("client_side")!="unsupported").ToLookup(p=>p.Value<string>("id"));
        var queries=found.Keys.Select(hash=>new {hash,loaders=new[]{target.Loader},
            game_versions=new[]{target.Game},version_types=new[]{"release"}}).ToArray();
        var changes=await Fingerprints(queries,"/update_individual",token);
        foreach (var file in files) {
            if (!found.TryGetValue(file.Hash,out var current) || lookup[current.ProjectId].FirstOrDefault() is not { } project)
                continue;
            ResourceVersionModel? next=null;
            string? sha=null;
            if (changes[file.Hash] is JObject updated && updated.Value<string>("status")=="listed" &&
                ProjectID(updated.Value<string>("id")) && updated["loaders"] is JArray loaders &&
                loaders.Values<string>().Contains(target.Loader) && updated["files"] is JArray { Count:>0 } updates) {
                var candidate=Parse(updated);
                var primary=updates.OfType<JObject>().FirstOrDefault(f=>f.Value<bool>("primary")) ?? updates[0];
                if (IsUpgrade(current,candidate,target) && primary?["hashes"]?.Value<string>("sha512") is {Length:128} hash &&
                    hash.All(char.IsAsciiHexDigit)) {next=candidate;sha=hash;}
            }
            var model = new ResourceProjectModel(project,new ResourceProjectServices {StoreCache=_=>{},MirrorUrl=url=>url});
            items.Add(new(file,current.ProjectId!,current,next,sha,new {
                id=current.ProjectId,title=model.RawName??current.ProjectId,summary=model.Description??"",author="",
                kind=target.Kind,downloads=model.DownloadCount,icon=model.LogoUrl,website=model.Website,
                slug=model.Slug,wikiID=model.WikiId>0 ? model.WikiId:(int?)null,translatedName=ProjectTranslation(model.Platform,model.Slug,model.RawName,target.Kind)
            },ProjectTranslation(model.Platform,model.Slug,model.RawName,target.Kind)));
        }
        return items;
    }

    private static async Task<UpdateChoice?> CurseUpdate(JObject input,ManagedTarget target,ManagedFile file,CancellationToken token) {
        if (await CurseInstalled(input,file.Path,target.Type.Type,token) is not { } current ||
            current.Hash!=file.Hash || current.ProjectId is not string id) return null;
        var model=await CurseProject(input,id,token);
        if (model.Id!=id || model.Types!=target.Type.Type) return null;
        var versions=await CurseCompatible(input,id,target.Game,target.Loader,token,target.Type.Type);
        var next=versions.Where(v=>IsUpgrade(current,v,target)).OrderByDescending(v=>v.ReleaseDate).FirstOrDefault();
        return new(file,"cf:"+id,current,next,null,new {
            id="cf:"+id,title=model.RawName??id,summary=model.Description??"",author="",
            kind=target.Kind,downloads=model.DownloadCount,icon=model.LogoUrl,website=model.Website,
            slug=model.Slug,wikiID=model.WikiId>0 ? model.WikiId:(int?)null,translatedName=ProjectTranslation(model.Platform,model.Slug,model.RawName,target.Kind)
        },ProjectTranslation(model.Platform,model.Slug,model.RawName,target.Kind));
    }

    static async Task<object> Updates(JObject input,CancellationToken token) {
        var target=UpdateTarget(input);
        if (input["files"] is not JArray batch || batch.Count>2048 || batch.Any(row=>row is not JObject))
            throw new IOException("请选择不超过 2048 个文件。");
        var matches = new List<UpdateChoice>();
        int checkedFiles=0,failed=0;
        foreach (var chunk in batch.Cast<JObject>().Chunk(100)) {
            List<ManagedFile> files=[];
            foreach (var row in chunk) {
                token.ThrowIfCancellationRequested();
                try {files.Add(await Measure(target,row,token));}
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) {failed++;}
                Report("计算文件指纹",0.8*++checkedFiles/batch.Count);
            }
            List<UpdateChoice> mr=[];
            try {mr=await ModrinthUpdates(target,files,token);}
            catch (Exception e) when (e is IOException or HttpRequestException or JsonException) {failed++;}
            matches.AddRange(mr);
            if (CurseAvailable(input) && (!string.IsNullOrEmpty(CurseKey(input)) || input.Value<bool?>("useCurseForge")==true)) {
                var known=mr.Select(m=>m.File.Name).ToHashSet(StringComparer.Ordinal);
                foreach (var file in files.Where(f=>!known.Contains(f.Name))) {
                    try {
                        if (await CurseUpdate(input,target,file,token) is { } cf) matches.Add(cf);
                    } catch (Exception e) when (e is IOException or HttpRequestException or JsonException) {failed++;}
                }
            }
        }
        Under(target.Instance,"PCL","ResourceUpdateLocks.json");
        Report("检查完成",1);
        return new {
            items=matches.Select(m=>{
                var next=ResourceUpdateLocks.IsLocked(LockPath(m.File.Path)) ? null:m.Next;
                return new {file=m.File.Name,stamp=m.File.Stamp,project=m.Details,current=VersionLabel(m.Current),
                    latest=next==null?null:VersionLabel(next),revision=next?.Id};
            }).ToArray(),
            warning=failed>0 ? "部分文件或平台查询失败，请刷新后重试。":null
        };
    }

    static async Task<object> UpdateLocal(JObject input,CancellationToken token) {
        var target=UpdateTarget(input);
        string project=input.Value<string>("project")??"",revision=input.Value<string>("revision")??"";
        var owner=DirectoryBinding.Capture(target.Instance);
        var folder=DirectoryBinding.Capture(target.Folder);
        var file=await Measure(target,input,token);
        Under(target.Instance,"PCL","ResourceUpdateLocks.json");
        using var lease=ResourceUpdateLocks.BeginReplace([LockPath(file.Path)]);
        Report("复核文件及兼容版本",0.04);
        var match=IsCurse(project)?await CurseUpdate(input,target,file,token):
            (await ModrinthUpdates(target,[file],token)).SingleOrDefault();
        if (match?.Project!=project || match?.Next is not { } next || next.Id!=revision)
            throw new IOException("更新候选或本地文件已经变化，请重新检查更新。");
        string name=Name(next.FileName!);
        bool disabled=file.Name.EndsWith(".disabled",StringComparison.OrdinalIgnoreCase);
        string publishedName=MaintainTranslatedName(disabled ? file.Name[..^9]:file.Name,match.Current.FileName!,name,match.Translation);
        string output=disabled ? publishedName+".disabled":publishedName;
        string destination=Under(target.Folder,output);
        void CheckTarget() {
            token.ThrowIfCancellationRequested();
            owner.Verify();folder.Verify();
            var current=UpdateTarget(input);
            if (target.Game!=current.Game || target.Loader!=current.Loader || target.Profile.LoaderLabel!=current.Profile.LoaderLabel)
                throw new IOException("实例的游戏版本或加载器已变化。");
            foreach (string leaf in new[]{name,name+".disabled",publishedName,publishedName+".disabled"})
                if (leaf!=file.Name && Path.Exists(Under(target.Folder,leaf)))
                    throw new IOException("目标同名文件已存在，未覆盖："+leaf);
            if (ResourceStamp(new FileInfo(Under(target.Folder,file.Name)))!=file.Stamp)
                throw new IOException("本地文件已变化。");
        }
        CheckTarget();
        string stage=Under(target.Folder,".pcl-update-"+Guid.NewGuid().ToString("N")+".part");
        TransferMetrics.BeginBatch(1);
        try {
            await using (var stream=new FileStream(stage,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,true)) {
                if (IsCurse(project)) await CurseDownload(next,stream,token);
                else {
                    var source=ProjectAddress(next.DownloadUrls![0],"cdn.modrinth.com");
                    if (Uri.UnescapeDataString(source.AbsolutePath).Split('/') is not ["","data",var id,"versions",var v,var leaf] ||
                        id!=project || v!=revision && v!=next.Version || leaf!=name)
                        throw new IOException("下载文件与项目不匹配。");
                    await ReadProjectData(source,stream,next.Size,token,match.Digest!);
                }
                stream.Position=0;
                if (stream.Length!=next.Size || Convert.ToHexStringLower(await SHA1.HashDataAsync(new TransferMetrics.Reader(stream),token))!=next.Hash)
                    throw new IOException("更新文件校验失败。");
            }
            TransferMetrics.FileDone();
            Report("检查更新文件与备份",0.96);
            if (target.Type.Type == ResourceTypes.Mod) ValidateModUpdate(target,file,stage,token);
            else ValidateLocalFile(stage,target.Type.Type==ResourceTypes.ResourcePack ? 2:3,name,token);
            CheckTarget();
            if (await Measure(target,input,token)!=file) throw new IOException("下载期间原文件已变化。");
            string backup=Under(target.Instance,"PCL","ResourceBackups",Guid.NewGuid().ToString("N"),file.Name);
            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            CheckTarget();
            File.Move(file.Path,backup,overwrite:false);
            try {
                if (ResourceStamp(new FileInfo(backup))!=file.Stamp)
                    throw new IOException("备份的文件与已确认的文件不一致。");
                token.ThrowIfCancellationRequested();
                File.Move(stage,destination,overwrite:false);
            } catch {
                if (!Path.Exists(file.Path)) File.Move(backup,file.Path,overwrite:false);
                throw;
            }
            return new {id=output,warning="旧版已备份到 "+backup};
        } finally {
            folder.Verify();
            File.Delete(stage);
        }
    }

    private static void ValidateModUpdate(ManagedTarget target,ManagedFile file,string stage,CancellationToken token) {
        var context=DependencyContext(target.Instance,target.Profile);
        var candidate=Inspector.ReadSingleArchive(stage,context,token);
        var prior=Inspector.ReadSingleArchive(file.Path,context,token);
        if (candidate.MetadataIncomplete || candidate.Mods.All(m=>m.IsNested || m.IncompatibleLoader || m.Side=="server") ||
            !candidate.Mods.Where(m=>!m.IsNested).Select(m=>m.Id).Intersect(prior.Mods.Where(m=>!m.IsNested).Select(m=>m.Id)).Any())
            throw new IOException("更新文件的声明与现有模组不匹配。");
        if (!file.Name.EndsWith(".disabled",StringComparison.OrdinalIgnoreCase)) {
            var before=Inspector.ScanRaw(target.Folder,context,token,true);
            var after=new MacDependency.Report {Context=context,Builtins=before.Builtins};
            after.Mods.AddRange(before.Mods.Where(m=>m.RootPath!=file.Path).Select(m=>m.CopyWithEnabled(m.Enabled)));
            after.Mods.AddRange(candidate.Mods.Select(m=>m.CopyWithEnabled(true)));
            Inspector.BuildReport(after,token);
            var previous=before.Issues.Where(i=>i.IsError).Select(i=>i.Message).ToHashSet();
            if (after.Issues.FirstOrDefault(i=>i.IsError && !previous.Contains(i.Message)) is { } issue)
                throw new IOException("更新会引入新的依赖冲突："+issue.Message);
        }
    }
}

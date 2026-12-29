// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS;
using Inspector = PCLCS.ModDependencyInspection<
    PCLLF.Mac.MacDependency.Context,PCLLF.Mac.MacDependency.Mod,PCLLF.Mac.MacDependency.Requirement,PCLLF.Mac.MacDependency.Edge,
    PCLLF.Mac.MacDependency.Issue,PCLLF.Mac.MacDependency.Impact,PCLLF.Mac.MacDependency.Report,
    PCLLF.Mac.MacDependency.Project,PCLLF.Mac.MacDependency.OnlineRequirement,PCLLF.Mac.MacDependency.OnlineFile>;

namespace PCLLF.Mac;

internal static partial class Host {
    private sealed record ReviewedFile(string project,string name,string revision,string file,long size,
        string version,string channel,bool primary,bool installed,string digest,bool unverified=false);
    private sealed record ReviewProblem(string project,string reason);
    private sealed record ReviewCandidate(ReviewedFile Info,ResourcePlatforms Platform,ResourceVersionModel Release);
    private sealed class InstallReview {
        internal readonly List<ReviewCandidate> Files = [];
        internal readonly List<ReviewProblem> Skipped = [];
        internal readonly List<ReviewProblem> Missing = [];
        internal readonly List<string> Conflicts = [];
        internal readonly List<string> PrimaryConflicts = [];
        internal readonly HashSet<string> Unverified = new(StringComparer.Ordinal);
        internal bool Incomplete;
        internal object Present(string proof) => new {
            proof, files=Files.Select(f=>f.Info with {unverified=Unverified.Contains(f.Info.project)}),
            skipped=Skipped,missing=Missing,conflicts=Conflicts.Distinct().Take(64),primaryConflicts=PrimaryConflicts.Distinct().Take(64),
            incomplete=Incomplete
        };
        internal ReviewCandidate[] Downloads(bool primaryOnly) => Files
            .Where(c=>!c.Info.installed && (!primaryOnly || c.Info.primary)).ToArray();
    }

    private static int ReleasePolicy(JObject input) => input.Value<string>("policy") switch {
        "release"=>1, "beta"=>2, "all" or null=>3,_=>throw new IOException("版本筛选策略无效。")
    };

    private static string ProposalDigest(JObject input,InstallReview plan,string folder,object local) {
        // Recompute from freshly fetched provider records at commit. Neither the
        // displayed filenames nor the client's digest is a download capability.
        var snapshot = new {
            root=DirectoryBinding.Capture(Root(input)), instance=DirectoryBinding.Capture(VersionDirectory(input)),
            target=DirectoryBinding.Capture(InstanceDirectory(input)),folder,
            shared=input.Value<bool>("shared"),world=input.Value<string>("world"),
            kind=input.Value<string>("kind"),version=input.Value<string>("version"),loader=input.Value<string>("loader"),
            dependencies=input.Value<bool>("checkDependencies"),compatibility=input.Value<bool>("checkCompatibility"),
            policy=ReleasePolicy(input),files=plan.Files.Select(f=>f.Info).ToArray(),skipped=plan.Skipped,missing=plan.Missing,local
        };
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(snapshot))));
    }

    private static void VerifyReview(JObject input,string proof) {
        if (input["confirmed"]?.Type!=JTokenType.Boolean || !input.Value<bool>("confirmed"))
            throw new IOException("请先确认安装清单。");
        if (input.Value<string>("proof") != proof)
            throw new IOException("当前实例或平台文件已变化，请重新检查安装清单。");
    }

    private static string ProjectKey(ResourcePlatforms platform,string id) =>
        platform==ResourcePlatforms.CurseForge ? "cf:"+CurseID(id):id;
    private static string ReviewFailure(Exception error) => error switch {
        IOException when error.Message.Length<=320 => error.Message,
        HttpRequestException => "无法连接资源平台。",
        _ => "无法确认项目、文件或版本信息。"
    };

    private static async Task<object> ReviewedResourceInstall(JObject input,CancellationToken token) {
        token.ThrowIfCancellationRequested();
        if (input["requests"] is not JArray {Count:>0 and <=128} batch || batch.OfType<JObject>().Count()!=batch.Count)
            throw new IOException("每次请选择 1 到 128 个项目。");
        var requests = batch.OfType<JObject>().ToArray();
        var ids = requests.Select(x=>x.Value<string>("project") ?? "").ToArray();
        if (ids.Distinct(StringComparer.Ordinal).Count()!=ids.Length || ids.Any(id=>IsCurse(id) ?
            "cf:"+CurseID(id)!=id:!ProjectID(id))) throw new IOException("项目列表中有无效或重复的编号。");
        if (input.Value<string>("action")=="commit" && input.Value<bool?>("confirmed")!=true)
            throw new IOException("请先确认安装清单。");
        if (input.Value<string>("kind")!="mod") return await ReviewArchives(input,requests,token);
        string version = ProjectGameVersion(input);
        var (directory,_) = ProjectInstance(input,ProjectType("mod"),version);
        string root = Root(input),mods = Under(directory,"mods");
        var target = DirectoryBinding.Capture(directory);
        var instance = DirectoryBinding.Capture(VersionDirectory(input));
        string id = Name(input.Value<string>("id") ?? "");
        var profile = ReadProfile(root,id);
        var context = DependencyContext(directory,profile);
        var settings = profile.Json.ToString(Formatting.None);
        Report("检查本地模组和加载器",0.02);
        var before = Inspector.ScanRaw(mods,context,token,ForceFresh:true);
        var installed = await DependencyInventory(mods,token);
        var catalog = new DependencyCatalog(input,version,profile.Game.ModLoaders,installed,token);
        var plan = new InstallReview {Incomplete=before.MetadataIncomplete};
        bool dependencies = input.Value<bool>("checkDependencies");
        bool preview = input.Value<string>("action")=="review";
        int policy = ReleasePolicy(input);

        void Add(ResourcePlatforms source,ResourceVersionModel release,string? name,bool primary) {
            catalog.CheckFile(release);
            string key = ProjectKey(source,release.ProjectId!);
            string file = primary ? ResourceLeaf(input,key,release.FileName!) : release.FileName!;
            _ = ReviewedSource(source,release);
            string digest = catalog.FileDigest(source,release);
            var prior = plan.Files.FirstOrDefault(x=>x.Info.project==key ||
                (x.Release.Hash==release.Hash && x.Release.Size==release.Size));
            if (prior!=null) {
                if (prior.Info.project==key && prior.Info.revision!=release.Id)
                    throw new IOException("多个项目依赖同一模组的不同版本："+file);
                if (primary && !prior.Info.primary) {
                    int index = plan.Files.IndexOf(prior);
                    plan.Files[index] = prior with {Info=prior.Info with {primary=true}};
                }
                return;
            }
            if (plan.Files.Count>=256) throw new IOException("清单超过 256 个文件，请分批安装。");
            bool present = catalog.IsInstalled(release,token);
            if (!present && (Path.Exists(Under(mods,file)) || Path.Exists(Under(mods,file+".disabled")) ||
                file != release.FileName && (Path.Exists(Under(mods,release.FileName!)) || Path.Exists(Under(mods,release.FileName!+".disabled"))) ||
                plan.Files.Any(x=>string.Equals(x.Info.file,file,StringComparison.OrdinalIgnoreCase))))
                throw new IOException("模组文件名已被占用，原文件将保留："+file);
            var info = new ReviewedFile(key,name ?? release.Display ?? file,release.Id!,file,release.Size,
                release.Display ?? file,release.ReleaseTypeDisplay,primary,present,digest);
            plan.Files.Add(new(info,source,release));
        }
        for (int i=0;i<requests.Length;i++) {
            token.ThrowIfCancellationRequested();
            var item = requests[i];
            string project = ids[i];
            bool cf = IsCurse(project);
            string raw = cf ? CurseID(project):project;
            var platform = cf ? ResourcePlatforms.CurseForge:ResourcePlatforms.Modrinth;
            Report($"匹配版本并解析前置（{i+1}/{requests.Length}）",0.04+0.22*i/requests.Length);
            try {
                var release = item.Value<string>("revision") is {Length:>0} exact ?
                    catalog.Exact(platform,raw,exact,token):
                    catalog.Compatible(platform,raw,token).Where(r=>r.ReleaseTypeCode<=policy)
                        .OrderBy(r=>r.ReleaseTypeCode).ThenByDescending(r=>r.ReleaseDate).FirstOrDefault()
                        ?? throw new IOException("没有符合游戏版本、加载器及发布类型的可用文件。");
                if (item.Value<string>(cf ? "sha1":"sha512") is string expected &&
                    !string.Equals(expected,catalog.FileDigest(platform,release),StringComparison.OrdinalIgnoreCase))
                    throw new IOException("文件校验值与版本列表不一致，请刷新后重试。");
                Add(platform,release,null,true);
                if (!dependencies) continue;
                try {
                    var proposal = catalog.Propose(platform,release);
                    foreach (var message in proposal.Problems) plan.Missing.Add(new(project,message));
                    foreach (var dependency in proposal.Dependencies) {
                        token.ThrowIfCancellationRequested();
                        if (dependency.Version==null || dependency.Failure!=null) {
                            plan.Missing.Add(new(project,dependency.Name+" · "+(dependency.Failure ?? "无法匹配所需的版本。")));
                            continue;
                        }
                        try {Add(platform,dependency.Version,dependency.Name,false);}
                        catch (IOException e) {plan.Missing.Add(new(project,ReviewFailure(e)));}
                    }
                } catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException)) {
                    plan.Missing.Add(new(project,ReviewFailure(error)));
                }
            } catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException)) {
                plan.Skipped.Add(new(project,ReviewFailure(error)));
            }
        }
        token.ThrowIfCancellationRequested();
        instance.Verify();target.Verify();
        string proof = ProposalDigest(input,plan,mods,new {
            files=installed.Values.OrderBy(x=>x.Name,StringComparer.Ordinal),
            manifest=settings,overrides=context.FabricDependencyOverridesContents
        });
        var pending = plan.Downloads(false);
        if (pending.Sum(c=>c.Info.size) > 2L<<30) plan.Conflicts.Add("待下载总量超过 2 GiB，请分批处理。");
        if (preview) {
            if (input.Value<bool>("checkCompatibility") && pending.Length>0) {
                Report("读取文件声明，检查新增冲突",0.4);
                PreviewModCompatibility(plan,before,mods,pending,token);
            } else foreach (var file in pending) plan.Unverified.Add(file.Info.project);
            return plan.Present(proof);
        }
        VerifyReview(input,proof);
        bool primaryOnly = input.Value<bool>("primaryOnly") || !dependencies;
        if (!primaryOnly && (plan.Missing.Count>0 || plan.Conflicts.Count>0))
            throw new IOException("仍有未解决的前置或冲突，请返回安装清单。");
        var downloads = plan.Downloads(primaryOnly);
        if (!downloads.Any(c=>c.Info.primary) && !plan.Files.Any(c=>c.Info.primary && c.Info.installed))
            throw new IOException("没有可安装的项目。");
        if (downloads.Length==0 || downloads.Sum(c=>c.Info.size)>2L<<30)
            throw new IOException("没有待安装的文件或下载总量已超限。");
        void VerifyTarget() {
            token.ThrowIfCancellationRequested();
            target.Verify();instance.Verify();
            if (InstanceDirectory(input)!=directory || ReadProfile(root,id).Json.ToString(Formatting.None)!=settings)
                throw new IOException("实例设置已改变，请重新检查。");
            foreach (var download in downloads)
                if (Path.Exists(Under(mods,download.Info.file)) || Path.Exists(Under(mods,download.Info.file+".disabled")))
                    throw new IOException("目标文件已存在，未覆盖原文件。");
        }
        VerifyTarget();
        Directory.CreateDirectory(mods);
        var parent = DirectoryBinding.Capture(mods);
        string stage = Under(mods,".pcl-reviewed-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        var staged = DirectoryBinding.Capture(stage);
        try {
            await DownloadReview(downloads,stage,staged,(candidate,path,stop)=>
                catalog.Download(candidate.Platform,candidate.Release,path,stop),token);
            VerifyTarget();parent.Verify();staged.Verify();
            var final = await DependencyInventory(mods,token);
            if (installed.Count!=final.Count || installed.Any(pair=>final.GetValueOrDefault(pair.Key)!=pair.Value) ||
                DependencyContext(directory,profile).FabricDependencyOverridesContents!=context.FabricDependencyOverridesContents)
                throw new IOException("下载期间本地模组或依赖设置已变化，请重新检查。");
            var queue = downloads.Select(c=>new AddMod(c.Platform,c.Release,c.Info.file)).ToList();
            Report("复核已下载模组和依赖图",0.93);
            ValidateDependencyGraph(before,stage,queue,false,token,allowMissing:primaryOnly);
            VerifyTarget();
            await PublishDependencies(queue,stage,mods,staged,parent,token);
        } finally {
            parent.Verify();staged.Verify();
            Directory.Delete(stage,true);
        }
        return ReviewReceipt(downloads,plan.Skipped.Count,primaryOnly);
    }

    private static Uri ReviewedSource(ResourcePlatforms platform,ResourceVersionModel release) {
        string url = release.DownloadUrls?.FirstOrDefault() ?? throw new IOException("没有可信下载地址。");
        if (platform==ResourcePlatforms.CurseForge) return CurseSource(url,release.Id!,release.FileName!);
        var address = ProjectAddress(url,"cdn.modrinth.com");
        if (Uri.UnescapeDataString(address.AbsolutePath).Split('/') is not ["","data",var owner,"versions",var revision,var file] ||
            owner!=release.ProjectId || revision!=release.Id && revision!=release.Version || file!=release.FileName)
            throw new IOException("平台文件地址与项目或版本不匹配。");
        return address;
    }

    private static async Task DownloadReview(ReviewCandidate[] downloads,string stage,DirectoryBinding binding,
        Func<ReviewCandidate,string,CancellationToken,Task> download,CancellationToken token) {
        int parallelism = TransferParallelism(4),done=0;
        TransferMetrics.BeginBatch(downloads.Length,parallelism);
        await Parallel.ForEachAsync(downloads,new ParallelOptions {MaxDegreeOfParallelism=parallelism,CancellationToken=token},
            async (candidate,stop)=>{
                binding.Verify();
                await download(candidate,Under(stage,candidate.Info.file),stop);
                TransferMetrics.FileDone();
                int n = Interlocked.Increment(ref done);
                Report($"下载并校验资源（{n}/{downloads.Length}）",0.3+0.58*n/downloads.Length);
            });
    }

    private static object ReviewReceipt(ReviewCandidate[] files,int skipped,bool primaryOnly=false) {
        Report("资源已安装",1);
        return new {id=$"已安装 {files.Length} 个文件"+(skipped>0 ? $"，跳过 {skipped} 个项目":""),
            warning=primaryOnly ? "请在启动前手动核对必需前置。":""};
    }
}

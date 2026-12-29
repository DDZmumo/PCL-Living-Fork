// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

using Inspector = PCLCS.ModDependencyInspection<
    MacDependency.Context, MacDependency.Mod, MacDependency.Requirement, MacDependency.Edge,
    MacDependency.Issue, MacDependency.Impact, MacDependency.Report,
    MacDependency.Project, MacDependency.OnlineRequirement, MacDependency.OnlineFile>;

internal static partial class Host {
    private sealed record InstalledMod(string Name,string Path,bool Enabled,long Size,string Hash);
    private sealed record AddMod(ResourcePlatforms Source,ResourceVersionModel Version,string? TargetName = null) {
        internal string FileName => TargetName ?? Version.FileName!;
    }

    private static async Task<Dictionary<string,InstalledMod>> DependencyInventory(string folder,CancellationToken token) {
        var result = new Dictionary<string,InstalledMod>(StringComparer.Ordinal);
        if (!Directory.Exists(folder)) return result;
        foreach (var item in new DirectoryInfo(folder).EnumerateFiles()) {
            token.ThrowIfCancellationRequested();
            if (!Inspector.IsModFile(item.Name)) continue;
            string path = Under(folder,item.Name);
            await using var stream = File.OpenRead(path);
            string digest = Convert.ToHexStringLower(await SHA1.HashDataAsync(new TransferMetrics.Reader(stream),token));
            result.Add(path,new(item.Name,path,item.Name.EndsWith(".jar",StringComparison.OrdinalIgnoreCase),stream.Length,digest));
        }
        return result;
    }

    static async Task<object> CompleteDependencies(JObject input,CancellationToken token) {
        if (input["approved"]?.Type != JTokenType.Boolean || !input.Value<bool>("approved"))
            throw new IOException("请先确认允许查询并安装模组的必需前置。");
        if (input.Value<string>("action") is "review" or "commit")
            return await ReviewedResourceInstall(input,token);
        token.ThrowIfCancellationRequested();
        string dir = InstanceDirectory(input),root = Root(input),mods = Under(dir,"mods");
        string instance = Name(input.Value<string>("id") ?? "");
        var instanceBinding = DirectoryBinding.Capture(dir);
        var versionBinding = DirectoryBinding.Capture(VersionDirectory(input));
        var profile = ReadProfile(root,instance);
        var context = DependencyContext(dir,profile);
        bool launching = input["project"] == null;
        Report("检查本地模组依赖",0.01);
        var before = Inspector.ScanRaw(mods,context,token,ForceFresh:true);
        var problems = before.Issues.Where(i=>i.IsError && i.KindValue==ModDependencyIssueKind.MissingRequired &&
            i.Owner.Enabled && !i.Owner.IsCandidate && i.Requirement != null &&
            string.IsNullOrEmpty(Inspector.RuntimeOwnerId(i.Requirement.Id,context))).ToArray();
        if (launching && problems.Length == 0) return new {id="没有需要自动下载的前置。"};
        if (profile.Game.ModLoaders is not (ModLoaders.Fabric or ModLoaders.Forge or ModLoaders.NeoForge) ||
            string.IsNullOrWhiteSpace(context.MinecraftVersion))
            throw new IOException("无法确认当前加载器或游戏版本，请先在实例设置中检查。");
        if (!launching) {
            if (input.Value<string>("kind") != "mod") throw new IOException("只有模组支持安装前置。");
            _ = ProjectInstance(input,ProjectType("mod"),ProjectGameVersion(input));
        }
        if (before.Issues.Any(i=>i.IsError && i.KindValue==ModDependencyIssueKind.LoaderMismatch))
            throw new IOException("已有模组与当前加载器不兼容，请先在模组管理中处理。");
        if (launching && problems.Any(i=>i.RelatedMods.Any(mod=>!mod.Enabled)))
            throw new IOException("前置已安装但处于禁用状态，请在模组页确认后启用。");

        instanceBinding.Verify();
        Directory.CreateDirectory(Under(dir,"mods"));
        var modsBinding = DirectoryBinding.Capture(mods);
        var installed = await DependencyInventory(mods,token);
        var catalog = new DependencyCatalog(input,context.MinecraftVersion,profile.Game.ModLoaders,installed,token);
        var planned = new Dictionary<(ResourcePlatforms,string),ResourceVersionModel>();
        var downloads = new List<AddMod>();
        void Choose(ResourcePlatforms source,ResourceVersionModel candidate) {
            catalog.CheckFile(candidate);
            var key = (source,candidate.ProjectId!);
            if (planned.TryGetValue(key,out var previous)) {
                if (previous.Id != candidate.Id) throw new IOException("多个依赖声明要求不同版本，请手动核对："+candidate.FileName);
                return;
            }
            if (planned.Count >= 128) throw new IOException("前置数量超过上限，请分批安装。");
            planned.Add(key,candidate);
            if (catalog.IsInstalled(candidate,token) ||
                downloads.Any(d=>d.Version.Hash==candidate.Hash && d.Version.Size==candidate.Size)) return;
            if (downloads.Any(d=>d.Version.FileName==candidate.FileName))
                throw new IOException("多个前置使用相同文件名："+candidate.FileName);
            downloads.Add(new(source,candidate));
        }
        void Resolve(ResourcePlatforms source,ResourceVersionModel selected,bool installPrimary) {
            catalog.CheckFile(selected);
            var result = catalog.Resolve(source,selected);
            foreach (var item in result.Dependencies) Choose(source,item.Version!);
            if (installPrimary) Choose(source,selected);
        }

        string? primary = null;
        Report("核对必需前置与加载器版本",0.05);
        if (launching) {
            var owners = problems.Select(i=>i.Owner.RootPath).Distinct(StringComparer.Ordinal)
                .Where(installed.ContainsKey).Select(p=>installed[p]).ToArray();
            var identified = await catalog.MatchInstalled(owners);
            foreach (var file in owners) {
                token.ThrowIfCancellationRequested();
                if (identified.TryGetValue(file.Hash,out var release)) Resolve(ResourcePlatforms.Modrinth,release,false);
                else if (await CurseInstalled(input,file.Path,ResourceTypes.Mod,token) is { } curse)
                    Resolve(ResourcePlatforms.CurseForge,curse,false);
            }
            // Some archives declare Fabric API only in fabric.mod.json. Never
            // guess arbitrary project slugs from locally supplied mod IDs.
            if (profile.Fabric!=null && problems.Any(i=>i.Requirement?.Id is "fabric" or "fabric-api") &&
                !planned.ContainsKey((ResourcePlatforms.Modrinth,FabricApiProject))) {
                var api = catalog.Compatible(ResourcePlatforms.Modrinth,FabricApiProject,token).FirstOrDefault();
                if (api!=null) Resolve(ResourcePlatforms.Modrinth,api,true);
            }
        } else {
            string project = input.Value<string>("project") ?? "";
            string revision = input.Value<string>("revision") ?? "";
            var source = IsCurse(project) ? ResourcePlatforms.CurseForge : ResourcePlatforms.Modrinth;
            var selected = catalog.Exact(source,IsCurse(project) ? CurseID(project):project,revision,token);
            Resolve(source,selected,true);
            primary = selected.FileName;
        }
        if (downloads.Count==0) {
            if (launching) return new {id="没有可安全补全的前置，继续检查本地依赖。"};
            return new {id=primary,warning="所选文件及必需前置均已安装。"};
        }
        if (downloads.Sum(item=>item.Version.Size) > 2L<<30) throw new IOException("前置文件总计超过 2 GiB，请分批安装。");
        void Recheck() {
            token.ThrowIfCancellationRequested();
            instanceBinding.Verify();
            versionBinding.Verify();
            modsBinding.Verify();
            var current = ReadProfile(root,instance);
            if (InstanceDirectory(input)!=dir || current.LoaderLabel!=profile.LoaderLabel ||
                current.Game.VanillaName!=profile.Game.VanillaName ||
                current.Json.Value<string>("mainClass")!=profile.Json.Value<string>("mainClass"))
                throw new IOException("实例配置已变化，请重新检查。");
            foreach (var file in downloads) {
                string name = file.Version.FileName!;
                if (Path.Exists(Under(mods,name)) || Path.Exists(Under(mods,name+".disabled")))
                    throw new IOException("实例内已有同名文件，未覆盖："+name);
            }
        }
        Recheck();
        string stage = Under(mods,".pcl-dependencies-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        var stageBinding = DirectoryBinding.Capture(stage);
        try {
            int parallelism=TransferParallelism(4);
            TransferMetrics.BeginBatch(downloads.Count,parallelism);
            int count=0;
            await Parallel.ForEachAsync(downloads,new ParallelOptions {MaxDegreeOfParallelism=parallelism,CancellationToken=token},
                async (download,cancel)=>{
                    stageBinding.Verify();
                    await catalog.Download(download.Source,download.Version,Under(stage,download.Version.FileName!),cancel);
                    TransferMetrics.FileDone();
                    int done = Interlocked.Increment(ref count);
                    Report($"下载并校验模组与必需前置（{done}/{downloads.Count}）",0.1+0.74*done/downloads.Count);
                });
            Recheck();
            stageBinding.Verify();
            var final = await DependencyInventory(mods,token);
            if (installed.Count!=final.Count || installed.Any(p=>final.GetValueOrDefault(p.Key)!=p.Value))
                throw new IOException("下载期间本地模组已变化，请重新检查。");
            Report("验证最终模组依赖图",0.92);
            ValidateDependencyGraph(before,stage,downloads,launching,token);
            Recheck();
            await PublishDependencies(downloads,stage,mods,stageBinding,modsBinding,token);
        } finally {
            modsBinding.Verify();
            stageBinding.Verify();
            Directory.Delete(stage,true);
        }
        Report("依赖补全完成",1);
        return new {id=primary ?? $"已补全 {downloads.Count} 个必需前置。",
            warning=primary!=null && downloads.Count>1 ? $"已安装 {downloads.Count} 个文件（含必需前置）。" : ""};
    }

    private static void ValidateDependencyGraph(MacDependency.Report before,string stage,List<AddMod> downloads,
        bool launching,CancellationToken token,bool allowMissing = false) {
        var fresh = Inspector.ScanRaw(stage,before.Context,token,ForceFresh:true);
        if (fresh.MetadataIncomplete) throw new IOException("新模组缺少完整的加载器元数据，未安装。");
        var existing = before.Mods.Where(m=>!m.IsNested).ToLookup(m=>m.Id,StringComparer.Ordinal);
        var added = new HashSet<string>(StringComparer.Ordinal);
        foreach (var download in downloads) {
            string path = Under(stage,download.FileName);
            var declarations = fresh.Mods.Where(m=>m.RootPath==path && !m.IsNested).ToList();
            if (declarations.Count==0 || declarations.All(m=>m.IncompatibleLoader || m.Side=="server"))
                throw new IOException("新文件不支持当前客户端："+download.Version.FileName);
            foreach (var mod in declarations) {
                if (existing[mod.Id].Any(m=>!m.Enabled)) throw new IOException("同一模组已被禁用，请先手动处理："+mod.Display);
                if (existing.Contains(mod.Id) || !added.Add(mod.Id)) throw new IOException("已存在同一模组 ID 的其他文件："+mod.Display);
            }
        }
        var combined = new MacDependency.Report {Context=before.Context,Builtins=before.Builtins};
        combined.Mods.AddRange(before.Mods.Select(m=>m.CopyWithEnabled(m.Enabled)));
        combined.Mods.AddRange(fresh.Mods.Select(m=>m.CopyWithEnabled(true)));
        Inspector.BuildReport(combined,token);
        var known = before.Issues.Where(i=>i.IsError).Select(i=>(i.KindValue,i.Owner.Key,i.Message)).ToHashSet();
        var errors = combined.Issues.Where(i=>i.IsError && (launching || !known.Contains((i.KindValue,i.Owner.Key,i.Message))) &&
            !(allowMissing && i.KindValue==ModDependencyIssueKind.MissingRequired && Path.GetDirectoryName(i.Owner.RootPath)==stage))
            .Select(i=>i.Message).Take(3).ToList();
        errors.AddRange(combined.Edges.Where(e=>e.Evaluated && !e.ConditionBypassed && e.Requirement.KindValue==ModDependencyKind.Required &&
            e.StateValue!=ModDependencyMatchState.Satisfied && Path.GetDirectoryName(e.Owner.RootPath)==stage &&
            !(allowMissing && e.StateValue==ModDependencyMatchState.Unsatisfied && e.Providers.Count==0))
            .Select(e=>e.Owner.Display+" 需要 "+e.Requirement.Display).Take(3));
        if (errors.Count!=0) throw new IOException("尚未满足依赖或存在冲突，未修改当前模组："+string.Join("；",errors));
    }

    private static async Task PublishDependencies(List<AddMod> downloads,string stage,string mods,DirectoryBinding stageBinding,
        DirectoryBinding modsBinding,CancellationToken token) {
        var written = new List<(string File,DirectoryBinding Binding,string Digest)>();
        static async Task<string> Digest(string path,CancellationToken ct) {
            await using var stream=File.OpenRead(path);
            return Convert.ToHexStringLower(await SHA1.HashDataAsync(new TransferMetrics.Reader(stream),ct));
        }
        try {
            foreach (var item in downloads) {
                token.ThrowIfCancellationRequested();
                stageBinding.Verify();
                modsBinding.Verify();
                string filename = item.FileName;
                string source = Under(stage,filename),target = Under(mods,filename);
                if (Path.Exists(Under(mods,filename+".disabled"))) throw new IOException("已安装禁用版本："+filename);
                var original = DirectoryBinding.Capture(source);
                if (await Digest(source,token)!=item.Version.Hash) throw new IOException("暂存中的模组文件发生变化。");
                token.ThrowIfCancellationRequested();
                modsBinding.Verify();
                original.Verify();
                File.Move(source,target,overwrite:false);
                written.Add((target,original with {Path=target},item.Version.Hash!));
            }
        } catch {
            foreach (var moved in written.AsEnumerable().Reverse()) {
                try {
                    modsBinding.Verify();
                    moved.Binding.Verify();
                    if (await Digest(moved.File,CancellationToken.None)!=moved.Digest) continue;
                    moved.Binding.Verify();
                    File.Delete(moved.File);
                } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                    // Moved, replaced or modified externally. Preserve the new file.
                }
            }
            throw;
        }
    }
}

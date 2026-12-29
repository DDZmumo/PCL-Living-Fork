// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS;
using Change = PCLCS.PackUpdateChangeData<PCLLF.Mac.PackMember>;
using Plan = PCLCS.PackUpdatePlanData<PCLLF.Mac.PackDocument, PCLCS.PackUpdateChangeData<PCLLF.Mac.PackMember>>;
using PackRules = PCLCS.PackUpdateEngine<PCLLF.Mac.PackMember, PCLLF.Mac.PackDocument,
    PCLCS.PackUpdateChangeData<PCLLF.Mac.PackMember>,
    PCLCS.PackUpdatePlanData<PCLLF.Mac.PackDocument, PCLCS.PackUpdateChangeData<PCLLF.Mac.PackMember>>, object>;

namespace PCLLF.Mac;

internal static partial class Host {
    private static string? PackageProject(JObject? info) {
        if (info?["source"] is not JObject source || source.Value<string>("project") is not string project) return null;
        return source.Value<string>("platform") switch {
            "Modrinth" when ProjectID(project) => project,
            "CurseForge" when project.All(char.IsAsciiDigit) => "cf:" + CurseID(project),
            _ => null
        };
    }

    private static object PackageStatus(ComponentState state, JObject? current) {
        var source = current?["source"] as JObject;
        return new {
            name = current?.Value<string>("name") ?? state.Id, version = current?.Value<string>("version") ?? "",
            minecraft = state.Current.Minecraft, loader = state.Current.Label, format = source?.Value<string>("format"),
            project = PackageProject(current), revision = source?.Value<string>("version"),
            needsOriginal = PackRules.RequiresBaselineRepair(current),
            backups = Directory.Exists(Under(state.Folder, "PCL/PackUpdateBackups"))
        };
    }

    private static DirectoryBinding? UpdateCache(JObject input) {
        if (input["cache"] is not JObject cache) return null;
        string folder = Root(cache), name = Path.GetFileName(folder);
        const string prefix = "PCLLF-review-";
        if (!name.StartsWith(prefix,StringComparison.Ordinal) || !Guid.TryParseExact(name[prefix.Length..],"D",out _) ||
            cache.Value<uint?>("device") is not uint device || cache.Value<ulong?>("inode") is not ulong inode)
            throw new IOException("整合包预览缓存不是本次操作的临时目录。");
        var binding = new DirectoryBinding(folder,device,inode);
        binding.Verify();
        return binding;
    }

    // Preview and commit are different IPC children. Reuse only downloaded
    // payloads after measuring them again against the reopened archive's pins.
    private static async Task PreparePackDownloads(Plan plan, string folder, DirectoryBinding? cache, CancellationToken token) {
        var selected = plan.Changes.Where(c => !c.DisplayOnly && c.AllowAuthor && c.Incoming is {Entry:null})
            .Select(c => c.Incoming!).Distinct().ToArray();
        if (selected.Length == 0) return;
        int threads = TransferParallelism(6);
        int count = 0;
        TransferMetrics.BeginBatch(selected.Length, threads);
        var stage = DirectoryBinding.Capture(folder);
        await Parallel.ForEachAsync(selected, new ParallelOptions {MaxDegreeOfParallelism=threads,CancellationToken=token},
            async (item, cancel) => {
                stage.Verify();
                cache?.Verify();
                string? file = cache == null ? null :
                    Under(cache.Path,PackageSignature(new {item.Relative,item.Hash,item.SecondHash,item.Bytes})+".blob");
                if (file != null && File.Exists(file)) {
                    PackageBoundary(cache!.Path,file);
                    if (new FileInfo(file).Length != item.Bytes || !PackRules.Matches(file,item.Hash,cancel) ||
                        item.SecondHash != null && !PackRules.Matches(file,item.SecondHash,cancel))
                        throw new IOException("整合包缓存已变化，请重新预览。");
                    string copy = Under(folder,item.Relative!);
                    Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                    FileTaskProgress.Copy(file,copy,cancel,null);
                    item.Payload = copy;
                    item.Hash = item.SecondHash ?? item.Hash;
                    TransferMetrics.FileDone();
                } else {
                    await SavePackFile(folder,item,cancel);
                    if (file != null) {
                        cache!.Verify();
                        FileTaskProgress.Copy(item.Payload!,file,cancel,null);
                    }
                }
                int done = Interlocked.Increment(ref count);
                Report($"核实更新文件（{done}/{selected.Length}）",0.12 + 0.25*done/selected.Length);
            });
    }

    private static async Task<object> PackUpdate(JObject input, CancellationToken token) {
        var state = ReadComponents(input, token);
        var engine = PackEngine();
        string action = input.Value<string>("action") ?? "";
        var current = engine.Detect(state.Folder);
        if (action == "status") return PackageStatus(state, current);
        if (action == "backups") {
            string path = Under(state.Folder,"PCL/PackUpdateBackups");
            if (!Directory.Exists(path)) throw new IOException("尚未创建更新备份。");
            return new {path};
        }
        if (action is not ("preview" or "review" or "apply")) throw new IOException("未知的整合包更新操作。");
        if (state.Shared) throw new IOException("整包更新会替换多个文件。请先在实例设置中开启版本隔离。");
        if (action == "apply" && input.Value<bool?>("approved") != true)
            throw new IOException("请预览所有变更并确认整合包来源。");
        using var stage = new PackageStage(state.Root);
        Report("核实原始整合包",0.01);
        var baseline = await OriginalManifest(state,stage,current,input,token);
        using var archive = await OpenPackage(input,input.Value<string>("archive") ?? "",token);
        await SetPackOrigin(archive,input,token);
        var next = archive.Pack;
        string? project = PackageProject(current);
        if (project != null && input.Value<string>("project") is string requested && requested != project)
            throw new IOException("在线整合包项目与此实例的来源不一致。");
        if (next.Files.Keys.Any(relative => relative.Split('/')[0].Equals(state.Id+".json",StringComparison.OrdinalIgnoreCase) ||
            relative.Split('/')[0].Equals(state.Id+".jar",StringComparison.OrdinalIgnoreCase)))
            throw new IOException("整合包文件与客户端清单或游戏文件冲突。");
        // A package cannot silently take ownership of saved worlds, screenshots,
        // launcher state or files outside the restore point's coverage.
        var skipped = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in next.Files.Keys.Where(path => !PackManagedPath(path)).ToArray()) {
            skipped.Add(path);
            next.Files.Remove(path);
        }
        foreach (string collection in new[] {"files", "retained"}) {
            if (baseline[collection] is not JObject files) continue;
            foreach (var entry in files.Properties().ToArray()) {
                if (PackManagedPath(PackPath(entry.Name))) continue;
                skipped.Add(entry.Name);
                entry.Remove();
            }
        }
        var originalPaths = OriginalPaths(baseline).ToArray();
        if (originalPaths.Any(path => !PackManagedPath(PackPath(path))))
            throw new IOException("整合包记录指向不受支持的本地路径，无法安全匹配。");
        CheckPackageNames(state.Folder, originalPaths.Concat(next.Files.Keys), token);
        string incoming = Directory.CreateDirectory(Under(stage.Folder,"incoming")).FullName;
        await ExtractPackFiles(archive,incoming,next.Files.Values.Where(f => f.Entry != null).ToList(),token);
        Report("计算整合包文件差异",0.08);
        var plan = engine.Plan(state.Folder,baseline,next,token);
        await PreparePackDownloads(plan,incoming,UpdateCache(input),token);
        stage.Verify();
        Report("检查配置合并、模组冲突和依赖",0.4);
        engine.DownloadChanges(plan,stage.Folder,token);
        Change[] changes = plan.Changes.Concat(plan.PreviewChanges).Distinct()
            .OrderBy(c => c.Relative,StringComparer.Ordinal).ThenBy(c => c.Operation).ThenBy(c => c.PreviewOnly).ToArray();
        if (changes.Length > 50_000) throw new IOException("整合包变更过多，请拆分后重试。");
        var target = new Edition(next.Minecraft!,next.Loader,next.Pin,next.OptiFine);
        bool runtime = target != state.Current;
        string review = ReviewSignature(state, baseline, plan, changes);
        if (action != "preview") {
            if (input.Value<string>("proof") != review) throw new IOException("整合包、实例或本地文件已发生变化，请重新预览。");
            ApplyPackageChoices(changes,input);
        }
        foreach (var change in changes)
            if (change.AffectedPaths().OfType<string>().Any(path => !PackManagedPath(PackPath(path))))
                throw new IOException("更新范围超出实例备份，已停止修改：" + change.Relative);
        state.Verify(token);
        if (action != "apply") {
            var report = engine.ReviewPreview(plan,token);
            var dependencies = report.Dependencies;
            var notices = next.Notices.Concat(plan.Warnings).Concat(plan.RuntimeWarnings).Concat(dependencies.Warnings).Distinct().ToList();
            if (baseline.Value<string>("name") != next.Name)
                notices.Insert(0,"新版与原整合包的名称不同，请确认选择了正确的文件。");
            if (next.Source?["platform"] == null && project != null)
                notices.Insert(0,"本地包未核实平台来源，应用后将清除原有在线项目关联。");
            if (runtime) notices.Insert(0,"将重建游戏组件并保留存档。请先确认新版本可以打开原有世界。");
            Report("已生成整合包更新预览",1);
            return new {
                proof = review, title = next.Name, version = next.Version, format = next.Format, minecraft = target.Minecraft,
                loader = target.Label, optiFine = target.OptiFine, runtime, requiresInstaller = runtime && target.Installer,
                requiresLegacy = runtime && UsesLwjgl2(target.Minecraft), changes = changes.Select(ChangeRow), skipped = skipped.Take(200), skippedCount = skipped.Count,
                warnings = notices.Take(150), errors = dependencies.Errors.Take(150), unknown = dependencies.HasUnknown,
                suggestions = report.Actions.Select(a => new {path = a.Relative, kind = a.Kind.ToString(), details = a.Details})
            };
        }

        plan.AllowUnverifiedDependencies = input.Value<bool?>("allowUnknown") == true;
        engine.ValidateChoices(plan,token);
        var extras = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        if (runtime) {
            var options = (JObject)input.DeepClone();
            options.Remove("optiFabric");
            options.Remove("keepBridge");
            var installed = await StageComponents(state,stage,target,null,false,options,token,RunInstaller,
                bundledBridge:await BundledBridge(next,token));
            foreach (string name in new[] {state.Id+".jar", state.Id+".json", ComponentConfig})
                extras.Add(name,Under(stage.Folder,name));
            foreach (var file in installed.ManagedFiles) {
                if (next.Files.ContainsKey(file.RelativePath) ||
                    Path.Exists(Under(state.Folder,file.RelativePath+".disabled")) ||
                    Path.Exists(Under(state.Folder,file.RelativePath)) && !state.Managed.Any(old => old.RelativePath == file.RelativePath))
                    throw new IOException("新版组件与已有模组冲突：" + file.RelativePath);
                extras.Add(file.RelativePath,Under(stage.Folder,file.RelativePath));
            }
        }
        stage.Verify();
        state.Verify(token);
        engine.ValidateSnapshot(plan,token);
        Report("保存整合包更新前的环境",0.82);
        string point = ProtectInstance(input,"整合包更新前",token);
        stage.Verify();
        state.Verify(token);
        engine.ValidateChoices(plan,token);
        bool applying = false;
        string backup = engine.Commit(plan,state.Folder,token,extras,
            beforeApply:index => {
                if (index == 0) {state.Verify(token); applying = true;}
            },
            progress:fraction => Report(applying ? "正在应用整合包更新" : "正在备份原有文件",0.87 + fraction*0.12),
            validatePolicy:() => {state.Instance.Verify();stage.Verify();});
        Report("整合包更新完成",1);
        return new {id = state.Id, point, backup = Path.GetFileName(backup)};
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using MeloongCore;
using MeloongCore.Extensions;
using PCLCS.Applications;

namespace PCLCS;

public sealed partial class MinecraftInstallEngine<TLoader, TNetFile, TInstance, TState, TCard, TOptiFine, TForgeLike, TForge, TNeo, TLite, TLib, TResource, TRequest> {
    public bool McInstallStart(TRequest request) {
        if (PackGuard.Locked(PackFeature.Create)) { Hint(PackGuard.Reason(PackFeature.Create), 1); return false; }
        try {
            TLoader loader = Combo<string>(request.NewInstanceName + " 安装", McInstallLoadersGet(request));
            Begin(loader, request.InstanceFolder, installState: true);
            return true;
        }
        catch (Exception error) { Logger.Error(error, "开始合并安装失败"); return false; }
    }
    public bool McModificationStart(TRequest request, TInstance instance) {
        try {
            MmcInstanceInspector.AssertLegacyOperationAllowed(instance.PathVersion, "组件修改");
            var original = request.OriginalComponents ?? Configs.McInstallManifest.Get(instance.Config)?.Components;
            var requested = request.Components;
            bool minecraft = (original?.MinecraftVersion ?? instance.Version.VanillaName) != requested.MinecraftVersion;
            bool components = original is null || !(original with { MinecraftVersion = requested.MinecraftVersion }).IsEquivalentTo(requested);
            void ValidateModification() {
                if (minecraft) PackGuard.ThrowIfLocked(PackFeature.Minecraft);
                if (components) PackGuard.ThrowIfLocked(PackFeature.Loader);
            }
            ValidateModification();
            string targetFolder = instance.PathIndie;
            var versionBinding = Applications.DirectoryBinding.Capture(instance.PathVersion);
            var gameBinding = Applications.DirectoryBinding.Capture(targetFolder);
            string instanceParent = Path.GetDirectoryName(versionBinding.LogicalPath)!;
            string minecraftFolder = Path.GetDirectoryName(instanceParent)!;
            string? newName = request.NewInstanceName;
            string[] targets = newName is null ? [instance.PathVersion, targetFolder] :
                [instance.PathVersion, targetFolder, Applications.OrdinaryInstanceRename.Destination(instance.PathVersion, newName)];
            Applications.ComponentInstallation? modification = null;
            List<TLoader> loaders = new() { Task<int, int>("检查 Natives 文件占用", task => {
                versionBinding.Validate(instance.PathVersion);
                gameBinding.Validate(instance.PathIndie);
                instance.Config.Save();
                modification = new(instance.PathVersion, targetFolder, instance.GetJsonPath(), task.Cancellation());
                foreach (string file in DirectoryUtils.EnumerateFiles(host.NativesFolder(instance), includeSubDirectories: true, searchPattern: "*.dll"))
                    if (!FileUtils.IsAvailable(file)) throw new Exception("Natives 文件正在被占用，请关闭游戏后再次尝试：" + file);
            }, show: false) };
            string buildFolder = host.RequestTempFolder(false) + instance.Name + "\\";
            TRequest build = new() { NewInstanceName = instance.Name, InstanceFolder = buildFolder, MinecraftFolder = minecraftFolder, Components = request.Components, MinecraftJson = request.MinecraftJson, ForgeEntry = request.ForgeEntry,
                NeoForgeEntry = request.NeoForgeEntry, FabricApi = request.FabricApi, OptiFabric = request.OptiFabric, LiteLoaderEntry = request.LiteLoaderEntry, IsIntermediateOutput = true };
            loaders.AddRange(McInstallLoadersGet(build));
            bool renameFailed = false;
            TInstance? updated = null;
            string? backup = null;
            loaders.Add(Task<int, int>("修改版本", task => {
                ValidateModification();
                versionBinding.Validate(instance.PathVersion);
                gameBinding.Validate(instance.PathIndie);
                backup = CommitModification(instance, Configs.McInstallManifest.Get(host.NewInstance(buildFolder).Config)!, buildFolder, targetFolder,
                    ValidateModification, task.Cancellation(), modification ?? throw new IOException("缺少已核验的组件修改计划。"));
                if (newName is null) updated = host.NewInstance(instance.PathVersion).Load();
                else {
                    try { updated = instance.RenameWithinLease(newName); }
                    catch (Exception error) {
                        renameFailed = true; Logger.Warn(error, "版本修改成功，但重命名为 " + newName + " 失败：" + error.GetDisplay(false), LogBehavior.None);
                        updated = host.NewInstance(instance.PathVersion).Load();
                    }
                }
                updated ??= host.NewInstance(instance.PathVersion).Load();
                InvalidateCatalog(minecraftFolder);
            }, 1, block: true));
            TLoader loader = Combo<string>(instance.Name + " 修改", loaders);
            var workload = host.FileWorkload(loader, instance.PathVersion);
            RedoableWorker worker = new(() => {
                void Cancel() => host.Loaders.Cancel(loader);
                using var gameWriter = minecraft ? PackGuard.TrackWriter(PackFeature.Minecraft, Cancel) : null;
                using var loaderWriter = components ? PackGuard.TrackWriter(PackFeature.Loader, Cancel) : null;
                workload();
            });
            void Refresh() {
                if (host.Loaders.State(loader) == host.States.Waiting) return;
                // A late cancellation cannot undo a committed transaction.
                var state = backup is not null ? InstallationState.Succeeded : CompletionState(loader);
                host.Session().CompleteInstallation(new(InstallationOperation.Modify, host.Loaders.Name(loader),
                    updated?.PathVersion ?? instance.PathVersion, state) {
                    GameRoot = minecraftFolder, PreviousPath = instance.PathVersion,
                    RenameFailed = renameFailed, Backup = backup, Failure = host.Loaders.Error(loader)?.GetDisplay(true)
                }, updated?.CaptureSelection());
            }
            if (host.StartModification != null) {
                if (!host.StartModification(worker, targets, Refresh)) return false;
            } else if (host.TryAcquire(worker, instance.PathVersion)) {
                worker.Stopped += Refresh;
                worker.Start();
            } else { Logger.Error("版本被其他 Worker 占用，版本修改失败"); return false; }
            host.Loaders.AddTaskbar<string>(loader);
            return true;
        } catch (Exception error) { Logger.Error(error, "开始修改版本失败", LogBehavior.Toast); return false; }
    }
    public void McInstallCommit(TInstance instance, McInstallManifest newManifest, string buildFolder, string targetFolder) =>
        CommitModification(instance, newManifest, buildFolder, targetFolder, null, CancellationToken.None, null);
    private string CommitModification(TInstance instance, McInstallManifest newManifest, string buildFolder, string targetFolder,
        Action? validate, CancellationToken token, Applications.ComponentInstallation? plan) {
        MmcInstanceCapabilities.RequireLegacy(instance.PathVersion, "组件修改");
        MmcInstanceCapabilities.RequireLegacyContainingInstance(targetFolder, "组件修改");
        token.ThrowIfCancellationRequested();
        if (plan is null) {
            instance.Config.Save();
            plan = new(instance.PathVersion, targetFolder, instance.GetJsonPath(), token);
        }
        plan.Validate(instance.PathVersion, instance.PathIndie);
        host.BeforeMinecraftChange(instance, instance.Version.VanillaName, newManifest.Components.MinecraftVersion, token);
        plan.Validate(instance.PathVersion, instance.PathIndie);
        host.CaptureEnvironment(instance, "修改游戏组件前", token);
        plan.Validate(instance.PathVersion, instance.PathIndie);
        instance.Config.Save();
        string backup = plan.Commit(host.ModificationTransactions, newManifest, buildFolder, token, validate);
        Logger.Info("游戏组件修改完成，原文件备份：" + backup);
        return backup;
    }
    private void SaveCompleted(TLoader loader) {
        int state = host.Loaders.State(loader);
        if (state == host.States.Loading || state == host.States.Waiting) return;
        host.Session().CompleteInstallation(new(InstallationOperation.Save, host.Loaders.Name(loader), "", CompletionState(loader)) {
            Failure = host.Loaders.Error(loader)?.GetDisplay(false)
        });
    }
    private InstallationState CompletionState(TLoader loader) {
        int state = host.Loaders.State(loader);
        return state == host.States.Finished ? InstallationState.Succeeded :
            state == host.States.Canceled ? InstallationState.Canceled : InstallationState.Failed;
    }
    private void InvalidateCatalog(string root) {
        try { host.WriteIni(Path.Combine(root, "PCL.ini"), "InstanceCache", ""); }
        catch (Exception error) { Logger.Warn(error, "安装已完成，更新实例列表缓存失败"); }
    }
    public void McInstallState(TLoader loader) {
        int state = host.Loaders.State(loader);
        if (state == host.States.Loading || state == host.States.Waiting) return;
        string folder = host.CleanupInput(loader);
        string? versions = string.IsNullOrEmpty(folder) ? null : Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(folder));
        string? root = string.Equals(Path.GetFileName(versions), "versions", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(versions) : null;
        if (state == host.States.Finished && root != null) InvalidateCatalog(root);
        var result = new InstallationReport(InstallationOperation.Install, host.Loaders.Name(loader), folder, CompletionState(loader)) {
            GameRoot = root, Failure = host.Loaders.Error(loader)?.GetDisplay(true)
        };
        void Publish() => host.Session().CompleteInstallation(result);
        if (state == host.States.Finished) Publish();
        else ScheduleCleanup(loader, Publish);
    }
    public void McInstallFailedClearFolder(object loader) {
        int state = host.CleanupState(loader);
        if (state == host.States.Failed || state == host.States.Canceled) ScheduleCleanup(loader, null);
    }
    private void ScheduleCleanup(object loader, Action? finished) {
        void Cleanup() {
            try {
                Thread.Sleep(1000);
                string folder = host.CleanupInput(loader);
                var tasks = host.CleanupTasks(loader).ToArray();
                if (OrdinaryInstallCleanupProof.HasExclusiveClaim(tasks)) host.DrainOwnedInstall(tasks);
                // An unmarked directory is not evidence of ownership, even when
                // it happens to contain an otherwise ordinary version.
                if (!OrdinaryInstallCleanupProof.TryAuthorize(tasks, folder, out _, out string? refusal)) {
                    Logger.Warn("保留 MMC 或尚未确认归属的安装现场，等待其专用恢复流程：" + folder);
                    if (refusal is not null) Logger.Warn(refusal);
                    return;
                }
                if (DirectoryUtils.Exists(Path.Combine(folder, "saves")) || DirectoryUtils.Exists(Path.Combine(folder, "versions"))) Logger.Warn("由于版本已被独立启动，不清理版本文件夹：" + folder);
                else { Logger.Warn("由于下载失败或取消，清理版本文件夹：" + folder); DirectoryUtils.Delete(folder); }
            } catch (Exception error) { Logger.Warn(error, "下载失败或取消后清理版本文件夹失败"); }
            finally { finished?.Invoke(); }
        }
        if (loader is Loaders.ILegacyTaskbarWork tracked) tracked.ScheduleTaskbarWork(host.RunInThread, Cleanup);
        else host.RunInThread(Cleanup);
    }
}

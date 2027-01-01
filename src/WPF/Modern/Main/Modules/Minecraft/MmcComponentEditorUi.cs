using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PCLCS;
using PCLLF.MMCC.Core;

namespace PCL;

// Original LF host integration; repository LICENCE applies.
public sealed class MmcComponentEditorServices {
    public MmcMetadataStore Metadata { get; init; }
    public MmcArtifactCacheRoots CacheRoots { get; init; }
    public Action<ModLoader.LoaderCombo<string>> RegisterTask { get; init; }
    public Action<MmcInstanceDefinitionChangeResult> Published { get; init; }
    public Action<ModNet.LoaderDownload> DownloadCreated { get; init; }
    public Action<MmcTransactionCheckpoint, int> TransactionObserved { get; init; }
    public Action DecisionReady { get; init; }
}
public sealed record MmcComponentEditorLocalFile(string FileName, string AbsolutePath);
public sealed record MmcComponentEditorFileFact(string FileName, string AbsolutePath, string Sha256, long SizeBytes);
public sealed record MmcComponentEditorChoice(MmcInstanceComponentEdit Edit) {
    public ImmutableArray<MmcComponentEditorLocalFile> LocalFiles { get; init; } = [];
    public string JavaPath { get; init; }
    public MmcComponentEditorFileFact PatchFile { get; init; }
}
public sealed record MmcComponentEditorModel(MmcInstanceInspection Source, MmcSavedInstanceSources Saved,
    MmcRuntimeEnvironment PublishedEnvironment, ImmutableDictionary<string, string> PatchTexts);
public sealed record MmcComponentEditorConfirmation(MmcInstanceDefinitionChangePreviewResult Result,
    ImmutableArray<MmcComponentEditorFileFact> Inputs, MmcComponentEditorFileFact JavaImage = null) {
    public bool CanCommit => MmcComponentInputs.CanCommit(Result);
}

internal static class MmcComponentEditorUi {
    private static int busy;
    internal static bool HasActiveOperation => Volatile.Read(ref busy) != 0;
    internal static Func<ModMinecraft.McInstance, MmcComponentEditorServices> ServicesFactory { get; set; }
    internal static Func<MmcComponentEditorModel, MmcComponentEditorChoice, MmcComponentEditorChoice> SelectEdit { get; set; }
    // 1 commits the fixed preview, 2 cancels, 3 returns to editing.
    internal static Func<MmcComponentEditorConfirmation, int> ConfirmPreview { get; set; }
    internal static Action<Exception, string> ErrorObserved { get; set; }
    internal static void Prompt(ModMinecraft.McInstance instance) {
        try { Start(instance); }
        catch (Exception error) { Report(error, "无法开始修改 MMC 组件"); }
    }
    internal static Task<MmcComponentEditorModel> LoadModelAsync(ModMinecraft.McInstance instance,
        MmcInstanceRepairSelection selection, CancellationToken token = default) => Task.Run(async () => {
        token.ThrowIfCancellationRequested(); AssertSelected(instance, selection);
        var source = ReadSource(instance);
        var environment = await MmcInstanceRepairSelections.ResolvePublishedEnvironmentAsync(selection, token).ConfigureAwait(false);
        var saved = await MmcSavedSourceStore.LoadAsync(source.Paths, source.Definition, token).ConfigureAwait(false);
        var model = new MmcComponentEditorModel(source, saved, environment, MmcComponentInputs.PatchTexts(source, saved, token));
        token.ThrowIfCancellationRequested(); AssertSelected(instance, selection);
        return model;
    }, token);

    internal static ModLoader.LoaderCombo<string> Start(ModMinecraft.McInstance instance) => StartCore(instance, null, null, null);

    internal static ModLoader.LoaderCombo<string> StartWithChoice(ModMinecraft.McInstance instance,
        MmcComponentEditorModel model, MmcComponentEditorChoice choice) {
        ArgumentNullException.ThrowIfNull(model); ArgumentNullException.ThrowIfNull(choice);
        AssertSelected(instance, Selection(model.Source));
        // Capture before any backend settings pause. There is one Java selector in
        // the product: instance settings. Legacy Start/choice.JavaPath remain usable
        // for the existing controlled API checks, but this page cannot override it.
        var preference = MmcLaunchPreferences.CaptureJavaPreference(instance, model.Saved.PackageConfiguration);
        return StartCore(instance, model, choice with { JavaPath = null }, preference);
    }

    private static MmcInstanceRepairSelection Selection(MmcInstanceInspection source) => new(source.Paths.InstanceRoot,
        source.Definition.InstanceId, source.Definition.Generation, source.PrimarySha256);

    private static ModLoader.LoaderCombo<string> StartCore(ModMinecraft.McInstance instance, MmcComponentEditorModel suppliedModel,
        MmcComponentEditorChoice suppliedChoice, MmcLaunchJavaPreference pagePreference) {
        var source = ReadSource(instance);
        if (ModMinecraft.McInstanceLock.IsLocked(instance)) throw new IOException("该实例正在被修改，请稍后再编辑组件。");
        var selected = Selection(suppliedModel?.Source ?? source);
        AssertSelected(instance, selected);
        var services = ServicesFactory?.Invoke(instance) ?? CreateServices(selected.VersionRoot);
        if (services.Metadata is null || services.CacheRoots is null) throw new IOException("MMC 组件编辑缺少下载和元数据服务。");
        // Read before the backend quiesces settings. The callback uses only its
        // supplied game root and this captured value, never a settings provider.
        int retention = BackupPreferences.WorldRetention(instance);
        bool autoBackupWorlds = WorldBackups.AutoEnabled(instance);
        if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) throw new IOException("另一项 MMC 组件修改尚未完成。");
        var fence = new MmcOperationCancellationFence(() => Interlocked.Exchange(ref busy, 0));
        var worker = new MmcOperationWorker<string, MmcInstanceDefinitionChangeResult>(fence, "读取 MMC 组件与个人覆盖", task => {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(task.CreateCancellationToken(), fence.Token);
            var token = linked.Token;
            var model = suppliedModel ?? LoadModelAsync(instance, selected, token).GetAwaiter().GetResult();
            var backend = new MmcInstanceDefinitionChangeBackend<ModNet.NetFile>(services.Metadata, services.CacheRoots, MmcDownloads.BuildFile,
                (files, cancellation) => MmcDownloads.RunBatchAsync(files, cancellation, onLoaderCreated: services.DownloadCreated),
                backupWorlds: (gameRoot, cancellation) => WorldBackups.CaptureFolder(gameRoot, "修改 Minecraft 组件前", retention, cancellation),
                autoBackupWorlds: autoBackupWorlds);
            MmcComponentEditorChoice previous = null;
            for (;;) {
                token.ThrowIfCancellationRequested(); AssertSelected(instance, selected);
                task.Name = "等待选择 MMC 组件修改";
                var choice = suppliedModel is not null ? suppliedChoice : ModBase.RunInUiWait(() => {
                    token.ThrowIfCancellationRequested();
                    return SelectEdit is not null ? SelectEdit(model, previous) : Choose(model, previous);
                });
                if (choice is null) { task.Cancel(); throw new OperationCanceledException(token); }
                token.ThrowIfCancellationRequested(); AssertSelected(instance, selected);
                if (pagePreference is not null) choice = ApplySettingsJava(instance, model, choice, pagePreference, token);
                task.Name = "固定所选组件、补丁和本地文件";
                var frozen = Freeze(model, choice, token);
                task.Name = "计算 MMC 组件实际运行差异";
                var result = backend.PreviewAsync(frozen.Request, token).GetAwaiter().GetResult();
                if (result.Status == MmcInstanceBackendStatus.Cancelled) throw new OperationCanceledException(token);
                var confirmation = new MmcComponentEditorConfirmation(result, frozen.Inputs, frozen.JavaImage);
                task.Name = "等待确认 MMC 组件预览";
                // Preview has returned. No admission lease or configuration pause
                // is held while either native dialog waits for the user's choice.
                int decision = ModBase.RunInUiWait(() => {
                    token.ThrowIfCancellationRequested();
                    return ConfirmPreview is not null ? ConfirmPreview(confirmation) : Confirm(confirmation);
                });
                token.ThrowIfCancellationRequested();
                if (decision == 3) {
                    if (suppliedModel is not null) { task.Cancel(); throw new OperationCanceledException(token); }
                    previous = choice; continue;
                }
                if (decision != 1) { task.Cancel(); throw new OperationCanceledException(token); }
                if (!confirmation.CanCommit) throw new IOException("组件预览仍有错误，无法提交：" + result.Failure);
                if (pagePreference is not null && MmcLaunchPreferences.CaptureJavaPreference(instance, model.Saved.PackageConfiguration) != pagePreference)
                    throw new IOException("实例设置中的 Java 选择已变化，请回到组件页重新预览。");
                AssertSelected(instance, selected); VerifyInputs(frozen.Inputs, token);
                if (frozen.JavaImage is not null) VerifyInputs([frozen.JavaImage], token);
                var preview = result.Preview;
                task.Name = preview.Differences.Any(value => value.Field == "minecraft") ? "备份存档并修改 MMC 组件" : "修改 MMC 组件";
                var feature = choice.Edit.Uid == "net.minecraft" ? PCLCS.PackFeature.Minecraft : PCLCS.PackFeature.Loader;
                void ValidatePolicy() {
                    if (ModModpackMode.Locked(feature)) throw new IOException(PCLCS.PackGuard.Reason(feature));
                }
                ValidatePolicy();
                task.Output = backend.CommitAsync(new(preview, preview.CandidateSha256) {
                    BeforeTransaction = () => {
                        ValidatePolicy();
                        VerifyInputs(frozen.Inputs, token);
                        if (frozen.JavaImage is not null) VerifyInputs([frozen.JavaImage], token);
                    },
                    TransactionCheckpoint = (phase, index) => {
                        services.TransactionObserved?.Invoke(phase, index);
                        if (phase == MmcTransactionCheckpoint.BeforeMutation) ValidatePolicy();
                    },
                    ValidateCommitPolicy = ValidatePolicy,
                    BeforeCommitDecision = () => {
                        // The backend has finished its final world/source scan.
                        // Cancellation remains effective throughout that scan.
                        services.DecisionReady?.Invoke();
                        VerifyInputs(frozen.Inputs, token);
                        if (frozen.JavaImage is not null) VerifyInputs([frozen.JavaImage], token);
                        ValidatePolicy();
                        fence.EnterDecision(token);
                    }
                }, token).GetAwaiter().GetResult();
                if (task.Output.Status == MmcInstanceBackendStatus.Cancelled) throw new OperationCanceledException(token);
                if (task.Output.Status != MmcInstanceBackendStatus.Succeeded)
                    throw new IOException("MMC 组件修改未完成，原配置及恢复现场已保留：" + task.Output.Failure);
                break;
            }
            if (services.Published is not null) services.Published(task.Output);
            else ModBase.RunInUi(() => {
                // Refresh the list without navigating a page opened meanwhile.
                ModMinecraft.McInstanceListForceRefresh = true;
                ModMinecraft.McInstanceListLoader.Start(ModMinecraft.McFolderSelected, IsForceRestart: true);
                ModMain.Hint("MMC 组件已修改，可在环境记录中撤回。", ModMain.HintType.Green);
            });
        }) { InterruptOnCancel = false };
        var combo = new MmcOperationCombo<string>(fence, "修改 MMC 组件：" + instance.Name, [worker]);
        try {
            if (services.RegisterTask is not null) services.RegisterTask(combo);
            else { ModLoader.LoaderTaskbarAdd(combo); ModBase.RunInUi(() => ModMain.FrmMain?.RefreshTaskButton()); }
            combo.Start(selected.VersionRoot); return combo;
        } catch { fence.AbandonUnstarted(); throw; }
    }

    private static MmcComponentEditorChoice ApplySettingsJava(ModMinecraft.McInstance instance, MmcComponentEditorModel model,
        MmcComponentEditorChoice choice, MmcLaunchJavaPreference preference, CancellationToken token) {
        if (preference.Force) {
            if (string.IsNullOrWhiteSpace(preference.Path)) throw new IOException("实例设置缺少强制 Java 路径，请在“实例设置 → Java”中重新选择。");
            string path = Path.GetFullPath(preference.Path);
            if (!Path.GetFileName(path).Equals("java.exe", StringComparison.OrdinalIgnoreCase))
                path = File.Exists(Path.Combine(path, "bin", "java.exe")) ? Path.Combine(path, "bin", "java.exe") : Path.Combine(path, "java.exe");
            // Freeze performs the actual PE/version/bitness/hash probe and the
            // target component preview validates that measured environment.
            return choice with { JavaPath = path };
        }
        if (preference.VersionRange is not null || preference.InstanceFolderOnly) {
            var selected = MmcLaunchJava.SelectAsync(instance, model.Source.Definition, model.Saved.Resolved.Resolution.Profile,
                preference, token).GetAwaiter().GetResult();
            return choice with { JavaPath = selected.Java.JavaExePath };
        }
        // Automatic/inherited selection retains the declared published environment;
        // target component compatibility still has to pass the real backend preview.
        return choice with { JavaPath = null };
    }

    private static MmcComponentEditorFileFact ToHost(MmcComponentFileFact value) =>
        value is null ? null : new(value.FileName, value.AbsolutePath, value.Sha256, value.SizeBytes);
    private static MmcComponentFileFact ToCore(MmcComponentEditorFileFact value) =>
        value is null ? null : new(value.FileName, value.AbsolutePath, value.Sha256, value.SizeBytes);
    private static void VerifyInputs(ImmutableArray<MmcComponentEditorFileFact> inputs, CancellationToken token) =>
        MmcComponentInputs.VerifyInputs(inputs.Select(ToCore).ToImmutableArray(), token);
    internal static MmcComponentEditorFileFact Observe(string name, string path, long maximum, CancellationToken token = default) =>
        ToHost(MmcComponentInputs.Observe(name, path, maximum, token));
    internal static (string Text, MmcComponentEditorFileFact Fact) ReadPatchFile(string path) {
        var result = MmcComponentInputs.ReadPatchFile(path);
        return (result.Text, ToHost(result.Fact));
    }
    private static (MmcInstanceDefinitionChangeRequest Request, ImmutableArray<MmcComponentEditorFileFact> Inputs,
        MmcComponentEditorFileFact JavaImage) Freeze(MmcComponentEditorModel model, MmcComponentEditorChoice choice, CancellationToken token) {
        var frozen = MmcComponentInputs.Freeze(model.Source, model.Saved, model.PublishedEnvironment, choice.Edit,
            choice.LocalFiles.IsDefault ? [] : choice.LocalFiles.Select(value =>
                value is null ? null : new MmcComponentLocalFile(value.FileName, value.AbsolutePath)).ToImmutableArray(),
            ToCore(choice.PatchFile), choice.JavaPath, token);
        return (frozen.Request, frozen.Inputs.Select(ToHost).ToImmutableArray(), ToHost(frozen.JavaImage));
    }
    private static MmcComponentEditorChoice Choose(MmcComponentEditorModel model, MmcComponentEditorChoice previous) {
        var view = new MmcComponentEditorView(model, previous);
        return ModMain.MyMsgBoxConfirmContent("选择一个已有组件，并设置本次修改。下一步会解析真实运行配置。", "修改 MMC 组件", "计算实际预览", () => view, IsWarn: false) == 1
            ? view.ReadChoice() : null;
    }
    private static int Confirm(MmcComponentEditorConfirmation confirmation) {
        var view = new MmcComponentEditorPreviewView(confirmation);
        if (!confirmation.CanCommit) {
            view.SetCanConfirm(true); // This button can only return to editing.
            return ModMain.MyMsgBoxConfirmContent("组件或 Java 要求尚不能满足，请查看诊断并修改选择。需要更换 Java 时，请在“实例设置 → Java”中调整。", "MMC 组件尚不能提交", "修改选择", () => view, IsWarn: false) == 1 ? 3 : 2;
        }
        return ModMain.MyMsgBoxConfirmContent("请确认实际解析后的入口、参数、Java 和运行库差异。提交前会保存可撤回的环境记录；Minecraft 版本变化时先备份当前存档。",
            "确认 MMC 组件修改", "按以上结果修改", () => view, ThirdText: "修改选择", IsWarn: true);
    }
    private static void AssertSelected(ModMinecraft.McInstance instance, MmcInstanceRepairSelection selected) {
        var current = ReadSource(instance);
        if (!MeloongCore.PathUtils.IsSame(current.Paths.InstanceRoot, selected.VersionRoot) || current.Definition.InstanceId != selected.InstanceId ||
            current.Definition.Generation != selected.Generation || current.PrimarySha256 != selected.PrimarySha256)
            throw new IOException("所选实例的身份或组件来源已变化，请重新打开组件编辑。");
    }
    private static MmcInstanceInspection ReadSource(ModMinecraft.McInstance instance) {
        ArgumentNullException.ThrowIfNull(instance); instance.Config.AssertAttached(); var source = MmcInstanceInspector.Read(instance.PathVersion);
        if (!source.IsConsistent || source.Paths is null || source.Definition is null || source.PrimarySha256 is null ||
            instance.Config.ContextStamp.Kind != MmcConfigurationContextKind.Managed || instance.Config.ContextStamp.InstanceId != source.Definition.InstanceId)
            throw new IOException(source.Error ?? "实例管理状态已变化，请重新打开版本页面。");
        return source;
    }
    private static MmcComponentEditorServices CreateServices(string root) {
        string game = Path.GetDirectoryName(Path.GetDirectoryName(root)), cache = Path.Combine(game, "PCL", "MmcCache");
        return new() { Metadata = MmcDownloads.CreateMetadataStore(Path.Combine(cache, "metadata")),
            CacheRoots = new(Path.Combine(game, "libraries"), Path.Combine(game, "assets"), Path.Combine(cache, "sources"), Path.Combine(game, "versions")) };
    }
    internal static void Report(Exception error, string text) {
        if (ErrorObserved is not null) ErrorObserved(error, text);
        else MeloongCore.Logger.Error(error, text, MeloongCore.LogBehavior.Alert);
    }
}

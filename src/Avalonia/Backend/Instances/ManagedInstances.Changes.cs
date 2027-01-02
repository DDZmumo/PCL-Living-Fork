// SPDX-License-Identifier: MPL-2.0
using System.Collections.Immutable;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Platform;
using PCLLF.MMCC.Core;

namespace PCLLF.Desktop.Backend;

public static partial class Downloads
{
    internal static MmcMetadataStore ManagedMetadata(string root) =>
        new(Path.Combine(root, "PCL", "MmcCache", "metadata"), new("https://meta.prismlauncher.org/v1/"), Client);

    internal static Fetch ManagedArtifact(MmcArtifactDownloadSpec file)
    {
        var hash = file.ExpectedSha256 ?? file.ExpectedSha1;
        if (hash == null || !hash.All(Uri.IsHexDigit) || hash.Length != (file.ExpectedSha256 == null ? 40 : 64) ||
            file.ExpectedSize < 0 || file.MaximumSizeBytes <= 0 || file.ExpectedSize > file.MaximumSizeBytes)
            throw new InvalidDataException("此运行文件缺少有效的校验值或大小约束。");
        MmcInstancePaths.EnsureNoLinks(file.DownloadPath);
        foreach (var url in file.Urls)
        {
            Uri source;
            try { source = Trusted(url); }
            catch (Exception ex) when (ex is IOException or UriFormatException) { continue; }
            if (source.Fragment.Length == 0)
                return new(source.AbsoluteUri, file.DownloadPath, hash, file.ExpectedSize) { MaximumBytes = file.MaximumSizeBytes };
        }
        throw new IOException("此运行文件没有受支持的下载来源。");
    }
}

public static partial class ManagedInstances
{
    public static JobAccess WriteAccess(ManagedView view, InstanceOperation operation = InstanceOperation.Update)
    {
        if (view.VersionBinding == null || view.GameBinding == null || view.Status != ManagedStatus.Consistent)
            throw new IOException("请重新选择管理记录完整的 MMC 实例。");
        return new(operation, view.VersionBinding.LogicalPath, view.GameBinding.LogicalPath);
    }

    private static MmcInstanceRepairSelection Selection(ManagedView view)
    {
        _ = WriteAccess(view);
        var details = view.Details!;
        return new(view.Owner.Folder, details.Id, details.Generation, details.PrimarySha256);
    }

    public static MmcRuntimePreferenceEditor Preferences(ManagedView view, CancellationToken token)
    {
        _ = Current(view, token);
        return MmcRuntimePreferenceEditor.Open(Selection(view), token);
    }

    internal static MmcArtifactCacheRoots Caches(string root) =>
        new(Path.Combine(root, "libraries"), Path.Combine(root, "assets"),
            Path.Combine(root, "PCL", "MmcCache", "sources"), Path.Combine(root, "versions"));

    internal static void RequireSuccess(MmcInstanceBackendStatus status, string? failure, CancellationToken token)
    {
        if (status == MmcInstanceBackendStatus.Cancelled) throw new OperationCanceledException(token);
        if (status != MmcInstanceBackendStatus.Succeeded)
            throw new IOException("未完成 MMC 修改，请检查实例和恢复记录。" + failure);
    }

    public static async Task RestoreAsync(ManagedView view, ManagedHistoryItem point, CancellationToken token)
    {
        var target = Selection(view);
        _ = Current(view, token);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var writer = PackGuard.TrackWriter(PackFeature.Restore, linked.Cancel);
        token = linked.Token;
        void Policy()
        {
            PackGuard.ThrowIfLocked(PackFeature.Restore);
            view.VersionBinding!.Validate();
            view.GameBinding!.Validate();
        }
        Policy();
        var result = await new MmcInstanceHistoryBackend().RestoreAsync(new(target.VersionRoot, target.InstanceId,
            target.Generation, target.PrimarySha256, point.Id, point.ManifestSha256) {
                ValidateCommitPolicy = () => PackGuard.ThrowIfLocked(PackFeature.Restore),
                TransactionCheckpoint = (stage, _) =>
                {
                    if (stage == MmcTransactionCheckpoint.BeforeMutation) PackGuard.ThrowIfLocked(PackFeature.Restore);
                    if (stage == MmcTransactionCheckpoint.BeforeDecision) Policy();
                }
            }, token)
            .ConfigureAwait(false);
        RequireSuccess(result.Status, result.Failure, token);
    }

    public static async Task<Editor> OpenEditorAsync(ManagedView view, CancellationToken token)
    {
        var source = Current(view, token);
        var selection = Selection(view);
        var prefs = MmcRuntimePreferenceEditor.Open(selection, token);
        var environment = await MmcInstanceRepairSelections.ResolvePublishedEnvironmentAsync(selection, token).ConfigureAwait(false);
        var saved = await MmcSavedSourceStore.LoadAsync(source.Paths!, source.Definition!, token).ConfigureAwait(false);
        var patches = MmcComponentInputs.PatchTexts(source, saved, token);
        var rows = ComponentRows(saved.Resolved.Resolution.Profile!.Components, source.Definition!.ComponentOverrides, token);
        prefs.ValidateFiles(Current(view, token).Paths!);
        return new(view, source, saved, prefs, environment, rows, patches);
    }

    public sealed class Editor
    {
        private readonly ManagedView view;
        private readonly MmcInstanceInspection source;
        private readonly MmcSavedInstanceSources saved;
        private readonly MmcRuntimePreferenceEditor preferences;
        public MmcRuntimeEnvironment Environment { get; }
        public IReadOnlyList<ManagedComponent> Components { get; }
        public IReadOnlyDictionary<string, string> Patches { get; }

        internal Editor(ManagedView view, MmcInstanceInspection source, MmcSavedInstanceSources saved,
            MmcRuntimePreferenceEditor preferences, MmcRuntimeEnvironment environment,
            IReadOnlyList<ManagedComponent> components, IReadOnlyDictionary<string, string> patches)
        {
            this.view = view;
            this.source = source;
            this.saved = saved;
            this.preferences = preferences;
            Environment = environment;
            Components = components;
            Patches = patches;
        }

        public async Task<Proposal> PreviewAsync(MmcInstanceComponentEdit edit, ImmutableArray<MmcComponentLocalFile> files,
            MmcComponentFileFact? patchFile, JavaRuntime? selected, CancellationToken token)
        {
            preferences.ValidateFiles(Current(view, token).Paths!);
            var feature = edit.Uid == "net.minecraft" ? PackFeature.Minecraft : PackFeature.Loader;
            PackGuard.ThrowIfLocked(feature);
            var component = Components.SingleOrDefault(item => item.Uid == edit.Uid);
            if (component is not { Declared: true } || edit.Enabled == false && !component.CanDisable ||
                edit.Enabled == true && component.Enabled || edit.Reset && !component.Overridden)
                throw new IOException("此组件不支持所选操作。");
            var java = preferences.Java;
            string? path = null;
            // As in WPF, inherited selection retains the published environment. Never
            // probe an executable from the pack, even when the package requests one.
            if (java.Force || java.VersionRange != null || java.InstanceFolderOnly)
            {
                if (selected == null) throw new IOException("请先选择与实例偏好匹配的本机 Java。");
                var chosen = await SelectJava(source, saved, preferences, selected, token).ConfigureAwait(false);
                path = chosen.RuntimeJava.ExecutablePath;
            }
            var inputs = MmcComponentInputs.Freeze(source, saved, Environment, edit, files, patchFile, path, token);
            var root = view.Owner.Root;
            var backend = new MmcInstanceDefinitionChangeBackend<Fetch>(Downloads.ManagedMetadata(root), Caches(root),
                Downloads.ManagedArtifact, (_, _) => throw new InvalidOperationException("预览阶段不能下载运行文件。"));
            var result = await backend.PreviewAsync(inputs.Request, token).ConfigureAwait(false);
            if (result.Status == MmcInstanceBackendStatus.Cancelled) throw new OperationCanceledException(token);
            preferences.ValidateFiles(Current(view, token).Paths!);
            return new(view, preferences, inputs, feature, result);
        }
    }

    public sealed class Proposal
    {
        private readonly ManagedView view;
        private readonly MmcRuntimePreferenceEditor preferences;
        private readonly PackFeature feature;
        public MmcInstanceDefinitionChangePreviewResult Result { get; }
        public ImmutableArray<MmcComponentFileFact> Inputs { get; }
        public bool CanCommit => MmcComponentInputs.CanCommit(Result);

        internal Proposal(ManagedView view, MmcRuntimePreferenceEditor preferences, MmcComponentInputs.Frozen inputs,
            PackFeature feature, MmcInstanceDefinitionChangePreviewResult result)
        {
            this.view = view;
            this.preferences = preferences;
            this.feature = feature;
            Result = result;
            Inputs = inputs.JavaImage == null ? inputs.Inputs : inputs.Inputs.Add(inputs.JavaImage);
        }

        public async Task CommitAsync(string confirmedDigest, int workers, IProgress<Transfer> progress, CancellationToken token)
        {
            if (!CanCommit || Result.Preview is not { } preview || preview.CandidateSha256 != confirmedDigest)
                throw new IOException("请重新预览并确认本次组件修改。");
            void Guard()
            {
                PackGuard.ThrowIfLocked(feature);
                view.VersionBinding!.Validate();
                view.GameBinding!.Validate();
            }
            void Verify()
            {
                Guard();
                MmcComponentInputs.VerifyInputs(Inputs, token);
                token.ThrowIfCancellationRequested();
            }
            void BeforeWrite()
            {
                Verify();
                preferences.ValidateFiles(Current(view, token).Paths!);
            }
            BeforeWrite();
            var root = view.Owner.Root;
            var backend = new MmcInstanceDefinitionChangeBackend<Fetch>(Downloads.ManagedMetadata(root), Caches(root),
                Downloads.ManagedArtifact, (batch, ct) => Downloads.Batch(batch, workers, progress, ct, "下载 MMC 运行文件"),
                backupWorlds: (folder, ct) =>
                {
                    view.GameBinding!.Validate(folder);
                    progress.Report(Transfer.Phase("备份当前存档"));
                    return AutomaticBackups.WorldEngine(DesktopPaths.Data).CaptureFolder(folder, "修改 Minecraft 组件前", 0, ct);
                });
            progress.Report(Transfer.Phase("核对并修改 MMC 组件"));
            var result = await backend.CommitAsync(new(preview, confirmedDigest) {
                BeforeTransaction = BeforeWrite, ValidateCommitPolicy = () => PackGuard.ThrowIfLocked(feature),
                BeforeCommitDecision = Verify,
                TransactionCheckpoint = (stage, _) =>
                {
                    if (stage == MmcTransactionCheckpoint.BeforeMutation) PackGuard.ThrowIfLocked(feature);
                }
            }, token).ConfigureAwait(false);
            RequireSuccess(result.Status, result.Failure, token);
        }
    }

    private static Task<MmcJavaRuntimeSelection> SelectJava(MmcInstanceInspection source, MmcSavedInstanceSources saved,
        MmcRuntimePreferenceEditor prefs, JavaRuntime selected, CancellationToken token)
    {
        if (!selected.Supports(selected.Major) || selected.ProbedVersion == null)
            throw new IOException("请先在 Java 设置中验证本机 Java。");
        var preference = MmcInstanceLaunchPreferences.BindSelectedJava(prefs.Java, selected.Path);
        return MmcJavaRuntimeSelector.SelectAsync(source.Paths!.InstanceRoot, source.Definition!,
            saved.Resolved.Resolution.Profile!, preference, [], token);
    }

    public static async Task<Variant> PreviewVariantAsync(ManagedView view, JavaRuntime selected, CancellationToken token)
    {
        PackGuard.ThrowIfLocked(PackFeature.Java);
        var prefs = Preferences(view, token);
        var source = Current(view, token);
        var saved = await MmcSavedSourceStore.LoadAsync(source.Paths!, source.Definition!, token).ConfigureAwait(false);
        var java = await SelectJava(source, saved, prefs, selected, token).ConfigureAwait(false);
        if (!java.RequiresVariantAdoption) throw new IOException("所选 Java 已可使用当前运行环境。");
        prefs.ValidateFiles(Current(view, token).Paths!);
        return new(view, prefs, java);
    }

    public sealed class Variant
    {
        private readonly ManagedView view;
        private readonly MmcRuntimePreferenceEditor preferences;
        private readonly MmcJavaRuntimeSelection selected;
        public MmcRuntimeEnvironment Environment => selected.Environment;
        public MmcRuntimeJavaSnapshot Java => selected.RuntimeJava;

        internal Variant(ManagedView view, MmcRuntimePreferenceEditor preferences, MmcJavaRuntimeSelection selected) =>
            (this.view, this.preferences, this.selected) = (view, preferences, selected);

        public async Task AdoptAsync(int workers, IProgress<Transfer> progress, CancellationToken token)
        {
            var target = Selection(view);
            void Check()
            {
                PackGuard.ThrowIfLocked(PackFeature.Java);
                view.VersionBinding!.Validate();
                view.GameBinding!.Validate();
                var image = MmcComponentInputs.Observe(DesktopTarget.Current.JavaFile, Java.ExecutablePath, 64 << 20, token);
                if (image.Sha256 != Java.ExecutableSha256) throw new IOException("所选 Java 已变化，请重新预览。");
            }
            Check();
            preferences.ValidateFiles(Current(view, token).Paths!);
            progress.Report(Transfer.Phase("保存运行环境还原点"));
            var undo = await new MmcInstanceHistoryBackend().CaptureAsync(new(target.VersionRoot, target.InstanceId,
                target.Generation, target.PrimarySha256, "切换 Java 环境前"), token).ConfigureAwait(false);
            RequireSuccess(undo.Status, undo.Failure, token);
            preferences.ValidateFiles(Current(view, token).Paths!);
            var root = view.Owner.Root;
            var backend = new MmcInstanceBackend<Fetch>(Downloads.ManagedMetadata(root), Caches(root),
                Downloads.ManagedArtifact, (batch, ct) => Downloads.Batch(batch, workers, progress, ct, "下载 MMC 运行文件"));
            progress.Report(Transfer.Phase("配置 Java 环境"));
            var result = await backend.AdoptVariantAsync(new(target.VersionRoot, Environment, target.InstanceId,
                target.Generation, target.PrimarySha256) {
                TransactionCheckpoint = (stage, index) =>
                {
                    if (stage == MmcTransactionCheckpoint.Prepared)
                        preferences.ValidateFiles(MmcInstancePaths.Resolve(target.VersionRoot, view.Details!.GameLeaf));
                    if (stage == MmcTransactionCheckpoint.BeforeMutation && index == 0 ||
                        stage == MmcTransactionCheckpoint.BeforeDecision) Check();
                }
            }, token).ConfigureAwait(false);
            RequireSuccess(result.Status, result.Failure, token);
        }
    }
}

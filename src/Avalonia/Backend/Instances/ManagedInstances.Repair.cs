// SPDX-License-Identifier: MPL-2.0
using PCLCS;
using PCLCS.Applications;

namespace PCLLF.Desktop.Backend;

public static partial class ManagedInstances
{
    public static async Task<Repair> PreviewRepair(ManagedView view, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        PackGuard.ThrowIfLocked(PackFeature.Restore);
        if (view.Status is not (ManagedStatus.Consistent or ManagedStatus.MissingProjection or ManagedStatus.ChangedProjection) ||
            view.VersionBinding == null) throw new IOException("缺少可核实的实例定义，无法自动修复。");
        view.VersionBinding.Validate(view.Owner.Folder);
        var observed = Inspect(view.Owner, token);
        if (observed.Definition is not { } definition || observed.Paths is not { } paths ||
            view.Owner.ManagedId is { } expected && expected != definition.InstanceId)
            throw new IOException("实例身份已更改，请重新打开实例设置。");
        if (view.Status == ManagedStatus.Consistent) _ = Current(view, token);
        var id = definition.InstanceId;
        MmcProjectionDivergence? difference = null;
        if (view.Status == ManagedStatus.ChangedProjection)
            difference = await MmcInstanceRepairSelections.InspectDivergedProjectionAsync(view.Owner.Folder, id, token).ConfigureAwait(false);
        var selected = difference?.Selection ?? MmcInstanceRepairSelections.Capture(view.Owner.Folder, id,
            requireMissingProjection: view.Status == ManagedStatus.MissingProjection);
        if (selected.PrimarySha256 != observed.PrimarySha256 || selected.Generation != definition.Generation ||
            selected.MissingProjection != (view.Status == ManagedStatus.MissingProjection))
            throw new IOException("实例定义或兼容文件已更改，请刷新后重试。");
        view.VersionBinding.Validate();
        var game = DirectoryBinding.Capture(paths.GameRoot);
        return new(view.Owner.Root, view.VersionBinding, game, selected, difference);
    }

    public sealed class Repair
    {
        private readonly string root;
        private readonly DirectoryBinding folder, game;
        private readonly MmcInstanceRepairSelection selection;
        public MmcProjectionDivergence? Difference { get; }
        public JobAccess Access => new(InstanceOperation.Update, folder.LogicalPath, game.LogicalPath);
        internal Repair(string root, DirectoryBinding folder, DirectoryBinding game,
            MmcInstanceRepairSelection selection, MmcProjectionDivergence? difference)
        {
            this.root = root;
            this.folder = folder;
            this.game = game;
            this.selection = selection;
            Difference = difference;
        }

        public async Task Apply(string? confirmedChangedHash, int workers, IProgress<Transfer> progress, CancellationToken token)
        {
            if (confirmedChangedHash != selection.DivergedProjectionSha256)
                throw new IOException("请先核对并确认已修改的版本 JSON。");
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            using var writer = PackGuard.TrackWriter(PackFeature.Restore, stop.Cancel);
            token = stop.Token;
            void Check()
            {
                PackGuard.ThrowIfLocked(PackFeature.Restore);
                folder.Validate();
                game.Validate();
            }
            Check();
            progress.Report(Transfer.Phase("核对已发布的运行环境"));
            var environment = await MmcInstanceRepairSelections.ResolvePublishedEnvironmentAsync(selection, token).ConfigureAwait(false);
            var backend = new MmcInstanceBackend<Fetch>(Downloads.ManagedMetadata(root), Caches(root),
                Downloads.ManagedArtifact, (batch, ct) => Downloads.Batch(batch, workers, progress, ct, "修复 MMC 运行文件"));
            var result = await backend.RepairAsync(new(selection.VersionRoot, environment, selection.InstanceId,
                AllowRebuildDivergedProjection: Difference != null)
            {
                ExpectedGeneration = selection.Generation, ExpectedPrimarySha256 = selection.PrimarySha256,
                StrictSelection = selection, TransactionCheckpoint = (stage, _) =>
                {
                    if (stage is MmcTransactionCheckpoint.BeforeMutation or MmcTransactionCheckpoint.BeforeDecision) Check();
                }
            }, token).ConfigureAwait(false);
            RequireSuccess(result.Status, result.Failure, token);
        }
    }
}

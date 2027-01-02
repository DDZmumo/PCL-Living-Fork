// SPDX-License-Identifier: MPL-2.0
using System.Collections.Immutable;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Platform;
using PCLLF.MMCC.Core;

namespace PCLLF.Desktop.Backend;

public sealed partial class DesktopPackUpdate
{
    private readonly MmcPlatformOriginCatalog official = MmcPlatformOriginCatalog.CreateDesktop(CurseForgeApplication.Key);
    private MmcInstancePlatformOriginBackend Origins => new(official);
    private Dictionary<CatalogFile, MmcPlatformReleaseDescriptor> managedReleases = new(ReferenceEqualityComparer.Instance);
    public ManagedView Managed => managed ?? throw new IOException("请选择 MMC 实例。");
    private MmcPlatformInstanceSelection Selection => Managed.Details is { } details
        ? new(Game.Folder, details.Id, details.Generation, details.PrimarySha256)
        : throw new IOException("无法核实 MMC 管理记录。");

    public async Task<MmcPlatformReleaseDescriptor[]> OriginCandidates(string original, CancellationToken token,
        ResourcePlatforms platform = ResourcePlatforms.Modrinth, string project = "", string version = "")
    {
        bool byHash = platform == ResourcePlatforms.Modrinth && project.Length == 0 && version.Length == 0;
        if (!byHash)
        {
            if (platform is not (ResourcePlatforms.Modrinth or ResourcePlatforms.CurseForge) ||
                string.IsNullOrEmpty(project) || string.IsNullOrEmpty(version))
                throw new IOException("请同时填写平台项目编号和版本或文件编号。");
            MmcPlatformOriginCodec.ValidateIdentity(new(platform.ToString(), project, version));
        }
        if (!(await InspectManagedZip(original, PackFeature.OnlineUpdate, token).ConfigureAwait(false)).Original)
            throw new IOException("请提供导入时的原始 ZIP，当前文件与实例记录不一致。");
        var candidates = byHash
            ? await official.FindModrinthCandidatesAsync(original, token).ConfigureAwait(false)
            : await official.FindExactCandidatesAsync(original, platform, project, version, token).ConfigureAwait(false);
        Validate(token);
        return candidates.Where(item => ManagedFile(item) != null).ToArray();
    }

    public async Task<MmcPlatformOriginPreview> PreviewOrigin(string original, MmcPlatformReleaseDescriptor release, CancellationToken token)
    {
        PackGuard.ThrowIfLocked(PackFeature.OnlineUpdate);
        Validate(token);
        var result = await Origins.PreviewAsync(new(Selection, original, release), token).ConfigureAwait(false);
        ManagedInstances.RequireSuccess(result.Status, result.Failure, token);
        return result.Preview!;
    }

    public async Task CommitOrigin(MmcPlatformOriginPreview preview, CancellationToken token)
    {
        void Check()
        {
            Validate(token);
            PackGuard.ThrowIfLocked(PackFeature.OnlineUpdate);
            if (PackGuard.ReadPolicy()?[PackFeature.OnlineUpdate] == PackAccess.Preview)
                throw new IOException("整合包仅允许预览更新，无法修改来源。");
            if (preview.Selection.Instance != Selection) throw new IOException("来源核实记录不属于当前实例。");
        }
        Check();
        var result = await Origins.CommitAsync(new(preview, preview.CandidateSha256)
        {
            BeforeTransaction = Check,
            TransactionCheckpoint = (phase, _) =>
            {
                if (phase is MmcTransactionCheckpoint.BeforeMutation or MmcTransactionCheckpoint.BeforeDecision)
                    PackGuard.ThrowIfLocked(PackFeature.OnlineUpdate);
            }
        }, token).ConfigureAwait(false);
        ManagedInstances.RequireSuccess(result.Status, result.Failure, token);
    }

    private async Task<CatalogFile[]> ManagedVersionsAsync(CancellationToken token)
    {
        var releases = await Origins.GetAvailableReleasesAsync(Selection, token).ConfigureAwait(false);
        Validate(token);
        var map = new Dictionary<CatalogFile, MmcPlatformReleaseDescriptor>(ReferenceEqualityComparer.Instance);
        foreach (var item in releases)
            if (ManagedFile(item) is { } file) map.Add(file, item);
        managedReleases = map;
        return map.Keys.ToArray();
    }

    // Ordinary CurseForge archives and .mrpack files cannot be applied as a
    // managed instance. A ZIP candidate still passes through MmcArchiveSourceReader.
    internal static CatalogFile? ManagedFile(MmcPlatformReleaseDescriptor item)
    {
        var file = item.File;
        if (!file.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
            !LauncherContentDownload.IsFileName(file.FileName) || file.SizeBytes is <= 0 or > MmcPlatformOriginCodec.MaximumPackageBytes)
            return null;
        string hash;
        if (item.Platform == ResourcePlatforms.CurseForge)
        {
            if (file.FileId != item.VersionId || file.Sha1 is not { Length: 40 } sha1 || !CurseForgePackFiles.Id(item.ProjectId))
                return null;
            _ = CurseForgePackFiles.Cdn(file.DownloadUrl, item.VersionId, file.FileName);
            hash = sha1;
        }
        else
        {
            if (item.Platform != ResourcePlatforms.Modrinth || file.Sha512 is not { Length: 128 } sha512) return null;
            var location = Downloads.Trusted(file.DownloadUrl);
            if (location.Host != "cdn.modrinth.com" || !location.AbsolutePath.StartsWith(
                $"/data/{item.ProjectId}/versions/", StringComparison.Ordinal)) return null;
            hash = sha512;
        }
        if (!hash.All(char.IsAsciiHexDigit)) return null;
        return new(item.VersionId, item.Display?.Version ?? item.VersionId, file.FileName, file.DownloadUrl,
            hash, file.SizeBytes, [])
        {
            Platform = item.Platform, ProjectId = item.ProjectId,
            Title = (item.Display?.Name ?? item.VersionId) + " · " + file.FileName,
            Channel = item.Display?.ReleaseTypeCode switch { 2 => "Beta", 3 => "Alpha", _ => "Release" },
            GameVersions = item.Display?.GameVersions.ToArray() ?? [],
            Published = item.Display?.Published
        };
    }

    public async Task<ManagedUpdate> PrepareManaged(string? archive, CatalogFile? selected,
        IReadOnlyList<JavaRuntime> java, int workers, IProgress<Transfer> progress, CancellationToken token)
    {
        if ((archive == null) == (selected == null)) throw new IOException("请选择一个本地或在线整合包。");
        var feature = selected == null ? PackFeature.LocalUpdate : PackFeature.OnlineUpdate;
        PackGuard.ThrowIfLocked(feature);
        Validate(token);
        var view = Managed;
        _ = ManagedInstances.WriteAccess(view);
        var selection = Selection;
        var metadata = Downloads.ManagedMetadata(Game.Root);
        var caches = ManagedInstances.Caches(Game.Root);
        Task Batch(ImmutableArray<Fetch> batch, CancellationToken ct) =>
            Downloads.Batch(batch, workers, progress, ct, "核对 MMC 更新文件");
        var backend = new MmcInstancePackageUpdateBackend<Fetch>(metadata, caches, Downloads.ManagedArtifact, Batch,
            (folder, ct) =>
            {
                view.GameBinding!.Validate(folder);
                return AutomaticBackups.WorldEngine(DesktopPaths.Data).CaptureFolder(folder, "更新 MMC 整合包前", 0, ct);
            });
        async Task<MmcRuntimeEnvironment> EnvironmentFor(string path, CancellationToken ct)
        {
            using var source = await MmcArchiveSourceReader.ReadAsync(path, cancellationToken: ct).ConfigureAwait(false);
            var resolved = await MmcMetadataResolution.ResolveAsync(source.Package, metadata, cancellationToken: ct).ConfigureAwait(false);
            if (!resolved.Resolution.IsComplete || resolved.Resolution.Profile == null) throw new IOException("无法解析新版 MMC 组件。");
            return await ManagedInstances.EnvironmentForImport(resolved.Resolution.Profile, java, ct).ConfigureAwait(false);
        }
        MmcInstancePackageUpdatePreviewResult result;
        if (archive != null)
        {
            var environment = await EnvironmentFor(archive, token).ConfigureAwait(false);
            result = await backend.PrepareAsync(new(Game.Folder, selection.ExpectedInstanceId, selection.ExpectedGeneration,
                selection.ExpectedPrimarySha256, archive, environment), token).ConfigureAwait(false);
        }
        else
        {
            if (!Online || !managedReleases.TryGetValue(selected!, out var release) || IsCurrent(selected!))
                throw new IOException("请选择当前已核实项目的其他版本。");
            Fetch Artifact(MmcArtifactDownloadSpec file)
            {
                if (file.Artifact.ComponentUid != "pcllf.mmc.platform-origin") return Downloads.ManagedArtifact(file);
                if (ManagedFile(release) is not { } pack || file.Urls.Length != 1 || file.Urls[0] != pack.Url ||
                    file.ExpectedSha1 != release.File.Sha1 || file.ExpectedSize != pack.Size || file.MaximumSizeBytes < pack.Size)
                    throw new IOException("无法核实此整合包文件。");
                MmcInstancePaths.EnsureNoLinks(file.DownloadPath);
                return new(pack.Url, file.DownloadPath, pack.Hash, pack.Size)
                {
                    MaximumBytes = MmcPlatformOriginCodec.MaximumPackageBytes, VerifiedManagedArchive = true,
                    CurseForgeFileId = pack.Platform == ResourcePlatforms.CurseForge ? pack.VersionId : null
                };
            }
            var online = new MmcInstancePlatformOnlineBackend<Fetch>(official, backend, caches, Artifact, Batch);
            result = await online.PrepareAsync(selection, release, EnvironmentFor, token).ConfigureAwait(false);
        }
        ManagedInstances.RequireSuccess(result.Status, result.Failure, token);
        return new(view, feature, backend, result.Preview!);
    }

    public sealed class ManagedUpdate(ManagedView view, PackFeature feature,
        MmcInstancePackageUpdateBackend<Fetch> backend, MmcInstancePackageUpdatePreview preview) : IAsyncDisposable
    {
        public MmcInstancePackageUpdatePreview Preview { get; private set; } = preview;
        private bool preserve;
        private bool closed;

        private void Check(string digest)
        {
            if (closed || digest != Preview.PreviewSha256) throw new IOException("请重新查看并确认最新更新方案。");
            PackGuard.ThrowIfLocked(feature);
            view.VersionBinding!.Validate();
            view.GameBinding!.Validate();
        }

        public async Task Choose(string digest, MmcInstancePackageUpdateChoices choices, CancellationToken token)
        {
            Check(digest);
            var result = await backend.SelectAsync(Preview, digest, choices, token).ConfigureAwait(false);
            ManagedInstances.RequireSuccess(result.Status, result.Failure, token);
            Preview = result.Preview!;
        }

        public string? Refusal => Preview.CreatePolicyCheck(feature == PackFeature.OnlineUpdate)();

        public async Task Apply(string digest, IProgress<Transfer> progress, CancellationToken token)
        {
            Check(digest);
            if (Preview.RequiresChoices || Preview.Errors.Length > 0) throw new IOException("请先解决更新中的冲突。");
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
            using var writer = PackGuard.TrackWriter(feature, linked.Cancel);
            var policy = Preview.CreatePolicyCheck(feature == PackFeature.OnlineUpdate, PackGuard.ReadPolicy() != null);
            void Guard()
            {
                Check(digest);
                if (policy() is { } refusal) throw new IOException(refusal);
            }
            Guard();
            progress.Report(Transfer.Phase("核对更新、创建还原点并写入 MMC 实例"));
            var result = await backend.CommitAsync(new(Preview, digest)
            {
                BeforeTransaction = Guard, ValidateCommitPolicy = Guard, BeforeCommitDecision = Guard
            }, linked.Token).ConfigureAwait(false);
            preserve = result.Status == MmcInstanceBackendStatus.NeedsRecovery;
            closed = true;
            ManagedInstances.RequireSuccess(result.Status, result.Failure, linked.Token);
        }

        public async ValueTask DisposeAsync()
        {
            if (preserve) return;
            closed = true;
            preserve = true;
            var cleanup = await backend.DiscardAsync(Preview.WorkingRoot, Preview.OperationId).ConfigureAwait(false);
            if (cleanup.Status != MmcInstanceBackendStatus.Succeeded)
                throw new IOException("无法清理 MMC 更新暂存目录，请保留现场并核对。" + cleanup.Failure);
        }
    }
}

// SPDX-License-Identifier: MPL-2.0
using PCLCS;
using PCLCS.Applications;
using PCLLF.MMCC.Core;

namespace PCLLF.Desktop.Backend;

public enum ManagedStatus
{
    Consistent, Replaced, Pending, Unsupported, MissingProjection, ChangedProjection, NeedsRepair, Unavailable
}

public sealed record ManagedDetails(Guid Id, long Generation, string PrimarySha256, string Minecraft,
    IReadOnlyList<string> Loaders, string Profile, string PackageName, string GameLeaf, bool HasInactiveTree,
    bool HasGameDirectory, int Overrides, int Locks, string? Platform, string? PublishedRuntime);

public sealed record ManagedComponent(string Uid, string? Version, bool Enabled, bool Automatic,
    string Source, string? AuthorVersion, bool Overridden, string PatchSha256, string Requires, string Conflicts)
{
    public bool Declared { get; init; }
    public bool CanDisable { get; init; }
}

public sealed record ManagedHistoryItem(Guid Id, string Label, DateTime CreatedUtc, long Generation, int Files,
    long Bytes, bool FullCoverage, int ExtraPaths, string ManifestSha256);

public sealed record ManagedView(Instance Owner, ManagedStatus Status, string? Diagnostic, ManagedDetails? Details = null)
{
    internal DirectoryBinding? VersionBinding { get; init; }
    internal DirectoryBinding? GameBinding { get; init; }
}

/// <summary>Offline display and identity checks. Writes require an explicit, bound selection.</summary>
public static partial class ManagedInstances
{
    internal static Instance CatalogEntry(string root, PCLCS.Applications.InstanceCatalogEntry entry, CancellationToken token)
    {
        var game = new Instance(root, Path.GetFileName(entry.Id), entry.MinecraftVersion ?? "", "请在实例设置中检查 MMC 管理记录。")
            { ManagedId = entry.ManagedId };
        if (game.ManagedId == null) return game;
        try
        {
            var observed = Inspect(game, token);
            var definition = observed.Definition;
            if (!observed.IsConsistent || definition?.InstanceId != game.ManagedId || observed.PrimarySha256 == null ||
                observed.Paths == null || observed.Manifest?.Components is not { } components ||
                components.ModLoaderVersions == null || string.IsNullOrWhiteSpace(components.MinecraftVersion) ||
                !Directory.Exists(observed.Paths.GameRoot)) return game;
            var runtime = definition!.InstalledProjection?.RuntimeEnvironment;
            if (runtime == null || runtime.JavaMajor <= 0)
                return game with { Problem = "此 MMC 实例尚未发布运行环境，请在实例设置中确认。" };
            if (runtime.OperatingSystem != PCLLF.Desktop.Platform.DesktopTarget.Current.MinecraftOS || runtime.JavaBitness != 64 ||
                !PCLLF.Desktop.Platform.DesktopTarget.Current.MatchesArchitecture(runtime.Architecture))
                return game with { Problem = "此 MMC 实例的运行环境与本机不符，请在原平台启动或先转换环境。" };
            var loader = components.ModLoaderVersions.FirstOrDefault();
            return game with {
                Version = components.MinecraftVersion, Problem = null, Java = runtime.JavaMajor, Isolated = true,
                Component = components.ModLoaderVersions.Count == 0 ? null : new(loader.Key.ToString(), loader.Value),
                ManagedSelection = new(root, game.Id, definition.InstanceId, definition.Generation,
                    observed.PrimarySha256, observed.Paths.GameRootLeaf)
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            return game with { Problem = "无法读取 MMC 实例，详情请在实例设置中查看。" };
        }
    }

    private static MmcInstanceInspection Inspect(Instance game, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (game.HasDataDirectory || !Path.IsPathFullyQualified(game.Root) ||
            string.IsNullOrWhiteSpace(game.Id) || game.Id is "." or ".." || game.Id.IndexOfAny(['/', '\\', ':', '\0']) >= 0)
            throw new IOException("请从实例列表重新选择要检查的受管或异常实例。");
        var paths = MmcInstancePaths.Resolve(game.Folder);
        if (!Directory.Exists(paths.InstanceRoot)) throw new DirectoryNotFoundException("实例目录已移动或不可读取。");
        var inspection = MmcInstanceInspector.Read(paths.InstanceRoot);
        token.ThrowIfCancellationRequested();
        return inspection;
    }

    public static ManagedView Read(Instance game, CancellationToken token)
    {
        var observed = Inspect(game, token);
        var management = observed.Management;
        var definition = observed.Definition;
        var id = definition?.InstanceId ?? management.Envelope?.InstanceId;
        if (id.HasValue && game.ManagedId.HasValue && id != game.ManagedId)
            return new(game, ManagedStatus.Replaced, null);
        if (management.State == MmcManagementState.PendingTransaction)
            return new(game, ManagedStatus.Pending, observed.Error);
        if (management.State == MmcManagementState.ManagedUnsupported)
            return new(game, ManagedStatus.Unsupported, observed.Error);
        if (observed.IsLegacy)
            return new(game, game.ManagedId.HasValue ? ManagedStatus.Replaced : ManagedStatus.Unavailable,
                observed.Error ?? game.Problem);
        if (!observed.IsConsistent || definition == null || observed.Paths == null ||
            observed.PrimarySha256 == null || observed.Manifest?.Components is not { } components)
            return new ManagedView(game, DiagnoseProjection(observed, token), observed.Error)
            {
                VersionBinding = DirectoryBinding.Capture(game.Folder)
            };

        // A now-healthy replacement at a formerly unidentified location must first be selected afresh.
        if (game.ManagedId != definition.InstanceId) return new(game, ManagedStatus.Replaced, null);
        if (components.ModLoaderVersions == null || string.IsNullOrWhiteSpace(components.MinecraftVersion))
            return new(game, ManagedStatus.NeedsRepair, "安装清单中的组件信息不完整。");
        var loaders = components.ModLoaderVersions.Select(pair => $"{pair.Key} {pair.Value}").ToList();
        if (components.FabricApiVersion is { } api) loaders.Add("Fabric API " + api);
        if (components.OptiFabricVersion is { } opti) loaders.Add("OptiFabric " + opti);
        var environment = definition.InstalledProjection?.RuntimeEnvironment;
        var platform = definition.Origin.PlatformProjectIdentity;
        var details = new ManagedDetails(definition.InstanceId, definition.Generation, observed.PrimarySha256,
            components.MinecraftVersion, loaders, definition.FormatProfile, definition.Origin.OriginalName,
            observed.Paths.GameRootLeaf, observed.Paths.HasInactiveGameTree, Directory.Exists(observed.Paths.GameRoot),
            definition.ComponentOverrides.Length, definition.ArtifactLocks.Length,
            platform == null ? null : $"{platform.Platform} · {platform.ProjectId}",
            environment == null ? null : $"{environment.OperatingSystem} · {environment.Architecture}" +
                (environment.JavaMajor > 0 ? $" · Java {environment.JavaMajor}" : ""));
        return new(game, ManagedStatus.Consistent, null, details) {
            VersionBinding = DirectoryBinding.Capture(observed.Paths.InstanceRoot),
            GameBinding = details.HasGameDirectory ? DirectoryBinding.Capture(observed.Paths.GameRoot) : null
        };
    }

    private static ManagedStatus DiagnoseProjection(MmcInstanceInspection observation, CancellationToken token)
    {
        // Capture and CaptureDivergedProjection are read-only. Never run the repair transaction here.
        if (observation.Definition is not { } definition || observation.Paths is not { } paths ||
            !observation.Management.ObservationComplete) return ManagedStatus.NeedsRepair;
        try
        {
            token.ThrowIfCancellationRequested();
            var projection = paths.ResolveRelative(MmcPathRole.Instance, Path.GetFileName(paths.InstanceRoot) + ".json");
            var check = File.Exists(projection)
                ? MmcInstanceRepairSelections.CaptureDivergedProjection(paths.InstanceRoot, definition.InstanceId)
                : MmcInstanceRepairSelections.Capture(paths.InstanceRoot, definition.InstanceId, requireMissingProjection: true);
            token.ThrowIfCancellationRequested();
            if (check.Generation != definition.Generation || check.PrimarySha256 != observation.PrimarySha256)
                return ManagedStatus.Replaced;
            if (check.MissingProjection) return ManagedStatus.MissingProjection;
            if (check.DivergedProjectionSha256 != null) return ManagedStatus.ChangedProjection;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            // Conflicting management evidence is not authority to reconstruct a missing file.
        }
        return ManagedStatus.NeedsRepair;
    }

    private static MmcInstanceInspection Current(ManagedView view, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (view.Status != ManagedStatus.Consistent || view.Details is not { } expected ||
            expected.Id != view.Owner.ManagedId) throw new IOException("实例身份尚未确认。");
        view.VersionBinding?.Validate(view.Owner.Folder);
        var current = Inspect(view.Owner, token);
        if (!current.IsConsistent || current.Definition?.InstanceId != expected.Id ||
            current.Definition.Generation != expected.Generation || current.PrimarySha256 != expected.PrimarySha256 ||
            current.Paths?.GameRootLeaf != expected.GameLeaf)
            throw new IOException("实例身份或管理记录已变化，请返回实例列表重新选择。");
        view.GameBinding?.Validate(current.Paths.GameRoot);
        return current;
    }

    public static string ExistingDirectory(ManagedView view, MmcPathRole role, CancellationToken token)
    {
        var paths = Current(view, token).Paths!;
        string directory = role switch
        {
            MmcPathRole.Instance => paths.InstanceRoot,
            MmcPathRole.Game => paths.GameRoot,
            _ => throw new IOException("该目录不对外开放。")
        };
        if (!Directory.Exists(directory)) throw new DirectoryNotFoundException("目录不存在或已移动。");
        return directory;
    }

    public static async Task<IReadOnlyList<ManagedComponent>> ComponentsAsync(ManagedView view, CancellationToken token)
    {
        var current = Current(view, token);
        var definition = current.Definition!;
        var sources = await MmcSavedSourceStore.LoadAsync(current.Paths!, definition, token).ConfigureAwait(false);
        var profile = sources.Resolved.Resolution.Profile ?? throw new InvalidDataException("未能解析本地组件来源。");
        var rows = ComponentRows(profile.Components, definition.ComponentOverrides, token);
        _ = Current(view, token);
        return rows;
    }

    internal static IReadOnlyList<ManagedComponent> ComponentRows(IEnumerable<MmcResolvedComponent> components,
        IEnumerable<MmcStoredComponentOverride> changes, CancellationToken token)
    {
        var overrides = changes.Select(change => change.Uid).ToHashSet(StringComparer.Ordinal);
        var rows = new List<ManagedComponent>();
        foreach (var c in components)
        {
            token.ThrowIfCancellationRequested();
            rows.Add(new(c.Uid, c.Version, c.Enabled, c.IsAutomatic, c.SourceKind switch
            {
                MmcComponentSourceKind.PackageLocal => "整合包补丁",
                MmcComponentSourceKind.RemoteMetadata => "已保存的元数据",
                MmcComponentSourceKind.UserPatch => "个人补丁",
                _ => "未知来源"
            }, c.OriginalDeclaration?.RequestedVersion ?? c.OriginalDeclaration?.CachedVersion,
                overrides.Contains(c.Uid), c.Patch.ContentSha256, Describe(c.Patch.Requires), Describe(c.Patch.Conflicts)) {
                    Declared = c.OriginalDeclaration != null,
                    CanDisable = c.Enabled && c.OriginalDeclaration is { Important: false, DependencyOnly: false }
                });
        }
        return rows;

        static string Describe(IEnumerable<MmcRequirement> items) =>
            string.Join("、", items.Select(item => item.Uid + (item.EqualsVersion is { } version ? " " + version : "")));
    }

    public static async Task<IReadOnlyList<ManagedHistoryItem>> HistoryAsync(ManagedView view, CancellationToken token)
    {
        var current = Current(view, token);
        var points = await new MmcInstanceHistoryBackend().ListAsync(current.Paths!.InstanceRoot, token).ConfigureAwait(false);
        _ = Current(view, token);
        return HistoryRows(view.Details!, points);
    }

    internal static IReadOnlyList<ManagedHistoryItem> HistoryRows(ManagedDetails details, IReadOnlyList<MmcInstanceHistoryPoint> points)
    {
        if (points.Any(p => p.InstanceId != details.Id || p.GameRootLeaf != details.GameLeaf))
            throw new IOException("有还原点属于不同实例或游戏目录，已停止显示，请核对原始实例。");
        return points.Select(p => new ManagedHistoryItem(p.PointId, p.Label, p.CreatedUtc, p.Generation, p.FileCount,
            p.TotalBytes, p.FullSafeEnvironment, p.AdditionalEnvironmentPaths.Length, p.ManifestSha256)).ToArray();
    }
}

// SPDX-License-Identifier: MPL-2.0
using System.Collections.Immutable;
using PCLLF.MMCC.Core;

namespace PCLCS.Applications;

/// <summary>Published, measured instance facts only. No paths, account values, command text or raw arguments.</summary>
public sealed record ManagedGamePlan(Guid ManagedId, long Generation, string BoundFingerprint, string GameRootLeaf,
    string MinecraftVersion, string MainClass, string OperatingSystem, string Architecture, int JavaMajor, int JavaBitness,
    int Libraries, int NativeArtifacts, int VerifiedFiles, int RequiredClasses, bool RequiresCommandConfirmation,
    bool HostSupportsExecution);

public enum ManagedGameDecision { Commands, Variant, Java }

public sealed class ManagedGameDecisionRequiredException(ManagedGameDecision required) : InvalidOperationException {
    public ManagedGameDecision Required => required;
}

public sealed partial class LauncherSession {
    public InstalledGameService GamesIn(LauncherWorkspace workspace) => new(this, workspace);
}

public sealed partial class InstalledGameService {
    /// <summary>Rebind a published variant on any host without running Java, adopting a variant or repairing the instance.</summary>
    public async Task<ManagedGamePlan> InspectManagedAsync(string instance, CancellationToken token = default) {
        token.ThrowIfCancellationRequested();
        var inspection = MmcInstanceInspector.Read(workspace.Resolve("versions", instance));
        return await InspectManagedCoreAsync(session, new(workspace, null, null), inspection, token).ConfigureAwait(false);
    }

    private static async Task<ManagedGamePlan> InspectManagedCoreAsync(LauncherSession session, ManagedScope scope,
        MmcInstanceInspection inspection, CancellationToken token) {
        var target = ManagedTarget(scope, inspection);
        using var reservation = session.Instances.TryReserve(InstanceOperation.Snapshot, target.Version, target.Game)
            ?? throw new IOException("实例正在使用。");
        var version = DirectoryBinding.Capture(target.Version);
        var game = DirectoryBinding.Capture(target.Game);
        var saved = await MmcSavedSourceStore.LoadAsync(inspection.Paths!, inspection.Definition!, token).ConfigureAwait(false);
        var preferences = ManagedPreferences.Read(inspection, saved.PackageConfiguration, token);
        var environment = inspection.Definition!.InstalledProjection!.RuntimeEnvironment
            ?? throw new InvalidDataException("旧版定义没有已发布的 Java 环境，请先在桌面端核实。");
        var result = await PrepareManagedAsync(scope, inspection, saved, environment, [], token).ConfigureAwait(false);
        var prepared = result.Snapshot!;
        var classes = await MmcClasspathInspector.ObservePublishedAsync(prepared, preferences.Jvm, preferences.Game, token)
            .ConfigureAwait(false);
        using var quiet = MmcConfigurationCoordinator.Quiesce(target.Version, token);
        using var lease = MmcAdmissionGate.Acquire(target.Version, prepared.Definition.InstanceId, TimeSpan.Zero, token);
        scope.Validate();
        version.Validate();
        game.Validate();
        preferences.Revalidate();
        MmcInstanceBackend<object>.ValidatePreparedLaunch(lease, prepared, token);
        MmcClasspathInspector.RevalidatePublishedManifestInputs(prepared, classes, token);
        token.ThrowIfCancellationRequested();
        return Describe(prepared, classes, preferences.RequiresCommandConfirmation);
    }

    private static LaunchLocation ManagedTarget(ManagedScope scope, MmcInstanceInspection inspection) {
        if (!inspection.IsConsistent || !inspection.Management.ObservationComplete || inspection.PrimarySha256 is null)
            throw new InvalidDataException("受管实例未通过身份和投影检查。");
        var paths = inspection.Paths!;
        scope.Check(paths.InstanceRoot);
        scope.Check(paths.GameRoot);
        if (File.Exists(paths.ResolveRelative(MmcPathRole.Instance, ".pclignore")))
            throw new IOException("版本尚未安装完成。");
        return new(paths.InstanceRoot, paths.GameRoot);
    }

    private static async Task<MmcInstancePrepareLaunchResult> PrepareManagedAsync(ManagedScope scope, MmcInstanceInspection inspection,
        MmcSavedInstanceSources saved, MmcRuntimeEnvironment environment,
        ImmutableArray<MmcInstanceLaunchSupportInput> support, CancellationToken token) {
        scope.Validate();
        var definition = inspection.Definition!;
        var result = await MmcInstanceBackend<object>.PrepareOfflineLaunchAsync(new(inspection.Paths!.InstanceRoot,
            environment, definition.InstanceId, definition.Generation, RepairIncomplete: false) {
            ExpectedPrimarySha256 = inspection.PrimarySha256,
            PreloadedSources = saved, PreloadedSourcesPrimarySha256 = inspection.PrimarySha256, SupportInputs = support
        }, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (result.Status == MmcInstanceBackendStatus.Cancelled) throw new OperationCanceledException(token);
        if (result.Status != MmcInstanceBackendStatus.Succeeded || result.Snapshot == null || result.Repaired)
            throw new InvalidDataException("受管实例的已发布环境不完整或已变化。");
        return result;
    }

    private static ManagedGamePlan Describe(MmcPreparedInstanceLaunch prepared, MmcClasspathInspection classes,
        bool commands) {
        var profile = prepared.BoundPlan.CompiledProfile;
        var environment = profile.Environment;
        return new(prepared.Definition.InstanceId, prepared.Definition.Generation, prepared.BoundPlan.BoundFingerprint,
            prepared.Paths.GameRootLeaf, profile.MinecraftVersion, profile.MainClass, environment.OperatingSystem,
            environment.Architecture, environment.JavaMajor, environment.JavaBitness, profile.Classpath.Length,
            profile.NativeArtifacts.Length, prepared.Files.Length, classes.EffectiveClasses.Length,
            commands, MmcJavaRuntimeSelector.MatchesHost(environment) && (!commands || OperatingSystem.IsWindows()));
    }
}

// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using PCLLF.Agent.Core.Workspace;

namespace PCLLF.Agent.Core.Bridges;

public enum LauncherShellKind
{
    Classic = 0,
    GlassWorkbench = 1
}

public sealed record LauncherInstanceSummary(
    string Id,
    string Name,
    string GameRoot,
    string InstanceDirectory,
    string? MinecraftVersion,
    string? LoaderSummary,
    bool IsSelected,
    bool IsIsolated,
    bool IsLocked);

public sealed record LauncherModEntry(
    string FileName,
    string FullPath,
    string? ModId,
    string? DisplayName,
    string? Version,
    string? Loader,
    bool IsEnabled);

public sealed record LauncherModIssue(
    string Severity,
    string Kind,
    string ModId,
    string Message,
    string? Suggestion = null);

public sealed record LauncherModInspectionResult(
    string InstanceName,
    string ModsDirectory,
    IReadOnlyList<LauncherModEntry> Mods,
    IReadOnlyList<LauncherModIssue> Issues)
{
    public IReadOnlyList<PCLCS.ModCandidateGroup> CandidateGroups { get; init; } = [];
    public PCLCS.ModReplacementEvidence? Replacement { get; init; }
    public bool MetadataIncomplete { get; init; }
}

public sealed record LauncherEnvironmentChangeItem(
    string ChangeType,
    string RelativePath,
    string? Detail = null);

public sealed record LauncherCrashAnalysisResult(
    string InstanceName,
    string? CrashReportPath,
    string? LatestLogPath,
    string? RuleEngineSummary,
    IReadOnlyList<LauncherEnvironmentChangeItem> RecentChanges,
    string? KeyLogExcerpts);

public enum LauncherRestorePointStatus
{
    NotApplicable = 0,
    Created = 1,
    Failed = 2
}

public sealed record LauncherRestorePointOutcome(
    LauncherRestorePointStatus Status,
    LauncherRestorePointInfo? RestorePoint = null,
    string? InstanceName = null,
    string? FailureReason = null)
{
    public static LauncherRestorePointOutcome NotApplicable() => new(LauncherRestorePointStatus.NotApplicable);
    public static LauncherRestorePointOutcome Created(LauncherRestorePointInfo info) => new(LauncherRestorePointStatus.Created, info, info.InstanceName);
    public static LauncherRestorePointOutcome Failed(string? instanceName, string reason) => new(LauncherRestorePointStatus.Failed, null, instanceName, reason);
}

public sealed record LauncherRestorePointInfo(
    string Id,
    DateTimeOffset CreatedAt,
    string Reason,
    string InstanceName);

public sealed record LauncherResourceSearchHit(
    string Source,
    string ProjectId,
    string Title,
    string Summary,
    string? Url,
    IReadOnlyList<string> SupportedLoaders);

/// <summary>
/// Sanitized account metadata returned to the LLM. Never includes OAuth tokens, passwords, or raw ciphertext.
/// </summary>
public sealed record LauncherAccountSummary(
    string Provider,
    string DisplayName,
    string? Uuid,
    bool IsActive,
    string? StatusNote = null);

public sealed record LauncherSkinSiteSummary(
    string Name,
    string ApiUrl,
    bool IsSelected);

public sealed record LauncherAccountsSnapshot(
    string ActiveProvider,
    string? ActiveDisplayName,
    IReadOnlyList<LauncherAccountSummary> Accounts,
    IReadOnlyList<string> OfflineProfiles,
    IReadOnlyList<LauncherSkinSiteSummary> SkinSites);

public sealed record LauncherAccountActionResult(
    bool Success,
    string Message,
    string? ActiveDisplayName = null);

public sealed record SystemHardwareSnapshot(
    string OsDescription,
    string Architecture,
    int CpuLogicalCores,
    long? TotalMemoryMb,
    long? AvailableMemoryMb,
    IReadOnlyList<string> DiscoveredJavaPaths,
    string? ProxySummary = null);

/// <summary>
/// Workspace, instance lock, and restore-point bridge implemented by Main.
/// </summary>
public interface ILauncherWorkspaceBridge
{
    AgentWorkspaceSnapshot GetWorkspaceSnapshot();
    bool IsPathInLockedInstance(string fullPath, out string? instanceName);
    Task<LauncherRestorePointInfo?> EnsureRestorePointAsync(
        string targetPath,
        string reason,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Attempts to hold an exclusive instance write lock across restore-point creation and file mutation.
    /// Returns true if the target does not belong to a managed instance (lease = null) or the lock was acquired (lease != null).
    /// Returns false if the owning instance is already locked by another operation or if this bridge cannot provide an exclusive lock for a managed path.
    /// </summary>
    bool TryAcquireInstanceWriteLock(string fullPath, string reason, out IDisposable? lease, out string? lockedInstanceName)
    {
        lease = null;
        if (IsPathInLockedInstance(fullPath, out lockedInstanceName))
        {
            return false;
        }

        if (LauncherWorkspaceBridgeDefaults.TryMatchManagedInstance(GetWorkspaceSnapshot(), fullPath, out string? managedInstanceName))
        {
            lockedInstanceName = managedInstanceName ?? "managed instance";
            return false;
        }

        lockedInstanceName = null;
        return true;
    }

    async Task<LauncherRestorePointOutcome> EnsureRestorePointDetailedAsync(
        string targetPath,
        string reason,
        CancellationToken cancellationToken = default)
    {
        LauncherRestorePointInfo? info;
        try
        {
            info = await EnsureRestorePointAsync(targetPath, reason, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AgentWorkspaceSnapshot errSnapshot = GetWorkspaceSnapshot();
            LauncherWorkspaceBridgeDefaults.TryMatchManagedInstance(errSnapshot, targetPath, out string? errInstanceName);
            return LauncherRestorePointOutcome.Failed(errInstanceName ?? errSnapshot.ActiveInstanceName, ex.Message);
        }

        if (info is not null)
        {
            return LauncherRestorePointOutcome.Created(info);
        }

        AgentWorkspaceSnapshot snapshot = GetWorkspaceSnapshot();
        if (LauncherWorkspaceBridgeDefaults.TryMatchManagedInstance(snapshot, targetPath, out string? instanceName))
        {
            return LauncherRestorePointOutcome.Failed(
                instanceName ?? snapshot.ActiveInstanceName,
                "未能为所属实例创建环境还原点。");
        }

        return LauncherRestorePointOutcome.NotApplicable();
    }
}

internal static class LauncherWorkspaceBridgeDefaults
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>
    /// Determines whether <paramref name="targetPath"/> falls inside any managed Minecraft instance
    /// (active instance, inactive instance under a game root's versions/ or instances/ tree, or any
    /// non-launcher game root where instance ownership cannot be ruled out).
    /// Resolves both logical and physical paths so junctions and symlinks cannot bypass managed-path checks.
    /// </summary>
    internal static bool TryMatchManagedInstance(
        AgentWorkspaceSnapshot snapshot,
        string targetPath,
        out string? instanceName)
    {
        string? normalizedTarget = AgentWorkspaceGuard.TryNormalizePath(targetPath);
        if (normalizedTarget is null)
        {
            instanceName = snapshot.ActiveInstanceName ?? "未知实例";
            return true;
        }

        string physicalTarget = AgentWorkspaceGuard.ResolvePhysicalPath(normalizedTarget);

        // 1. Active instance directory.
        if (IsWithinRootLogicalOrPhysical(normalizedTarget, physicalTarget, snapshot.ActiveInstanceDirectory, out string? matchedActiveRoot))
        {
            instanceName = !string.IsNullOrWhiteSpace(snapshot.ActiveInstanceName)
                ? snapshot.ActiveInstanceName
                : ExtractLeafName(matchedActiveRoot) ?? "当前实例";
            return true;
        }

        string? launcherBaseNorm = AgentWorkspaceGuard.TryNormalizePath(snapshot.LauncherBaseDirectory);
        string? launcherBasePhys = launcherBaseNorm is null ? null : AgentWorkspaceGuard.ResolvePhysicalPath(launcherBaseNorm);

        // Collect all managed game roots (SelectedGameDirectory + non-LauncherBase roots).
        var gameRoots = new List<(string Name, string Path, bool IsDistinctFromLauncherBase)>();
        var seen = new HashSet<string>(PathComparer);

        void AddGameRoot(string name, string? rawPath)
        {
            string? norm = AgentWorkspaceGuard.TryNormalizePath(rawPath);
            if (norm is null || !seen.Add(norm)) return;
            string phys = AgentWorkspaceGuard.ResolvePhysicalPath(norm);
            bool distinct = !string.Equals(norm, launcherBaseNorm, PathComparison)
                && !string.Equals(phys, launcherBasePhys, PathComparison);
            gameRoots.Add((name, norm, distinct));
        }

        if (!string.IsNullOrWhiteSpace(snapshot.SelectedGameDirectory))
        {
            AddGameRoot(ExtractLeafName(snapshot.SelectedGameDirectory) ?? "SelectedGameFolder", snapshot.SelectedGameDirectory);
        }

        foreach (AgentWorkspaceRoot root in snapshot.Roots)
        {
            if (root.Kind != AgentWorkspaceRootKind.LauncherBase)
            {
                AddGameRoot(root.Name, root.Path);
            }
        }

        // 2. Check versions/<instance> and instances/<instance> under every game root (active or inactive).
        foreach ((string rootName, string rootPath, _) in gameRoots)
        {
            if (TryMatchContainerChild(normalizedTarget, physicalTarget, Path.Combine(rootPath, "versions"), out string? versionInstance))
            {
                instanceName = versionInstance ?? rootName;
                return true;
            }

            if (TryMatchContainerChild(normalizedTarget, physicalTarget, Path.Combine(rootPath, "instances"), out string? mmcInstance))
            {
                instanceName = mmcInstance ?? rootName;
                return true;
            }
        }

        // 3. Any target inside a registered/selected game root distinct from LauncherBase may belong
        // to a non-isolated instance or shared game directory; fail closed when ownership cannot be ruled out.
        foreach ((string rootName, string rootPath, bool isDistinct) in gameRoots)
        {
            if (isDistinct && IsWithinRootLogicalOrPhysical(normalizedTarget, physicalTarget, rootPath, out _))
            {
                instanceName = string.IsNullOrWhiteSpace(rootName) ? ExtractLeafName(rootPath) : rootName;
                return true;
            }
        }

        instanceName = null;
        return false;
    }

    private static bool TryMatchContainerChild(
        string normalizedTarget,
        string physicalTarget,
        string containerPath,
        out string? childName)
    {
        if (!IsWithinRootLogicalOrPhysical(normalizedTarget, physicalTarget, containerPath, out string? matchedContainer))
        {
            childName = null;
            return false;
        }

        string candidate = AgentWorkspaceGuard.IsPathWithinRoot(normalizedTarget, matchedContainer!)
            ? normalizedTarget
            : physicalTarget;
        string rel = Path.GetRelativePath(matchedContainer!, candidate);
        if (string.IsNullOrWhiteSpace(rel) || rel == ".")
        {
            childName = null;
            return true;
        }

        int sep = rel.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]);
        string firstSegment = sep >= 0 ? rel[..sep] : rel;
        childName = string.IsNullOrWhiteSpace(firstSegment) || firstSegment is "." or ".." ? null : firstSegment;
        return true;
    }

    private static bool IsWithinRootLogicalOrPhysical(
        string normalizedTarget,
        string physicalTarget,
        string? rawRoot,
        out string? matchedRoot)
    {
        string? normRoot = AgentWorkspaceGuard.TryNormalizePath(rawRoot);
        if (normRoot is null)
        {
            matchedRoot = null;
            return false;
        }

        if (AgentWorkspaceGuard.IsPathWithinRoot(normalizedTarget, normRoot)
            || AgentWorkspaceGuard.IsPathWithinRoot(physicalTarget, normRoot))
        {
            matchedRoot = normRoot;
            return true;
        }

        string physRoot = AgentWorkspaceGuard.ResolvePhysicalPath(normRoot);
        if (!string.Equals(physRoot, normRoot, PathComparison)
            && (AgentWorkspaceGuard.IsPathWithinRoot(normalizedTarget, physRoot)
                || AgentWorkspaceGuard.IsPathWithinRoot(physicalTarget, physRoot)))
        {
            matchedRoot = physRoot;
            return true;
        }

        matchedRoot = null;
        return false;
    }

    private static string? ExtractLeafName(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string name = Path.GetFileName(trimmed);
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }
}

/// <summary>
/// Live launcher settings bridge (marshaled to UI dispatcher in Main for hot-reload callbacks).
/// </summary>
public interface ILauncherSettingsBridge
{
    LauncherShellKind ActiveShell { get; }
    // Resolve once, before approval, so switching instances cannot redirect an edit or its undo.
    Task<string?> ResolveInstancePathAsync(string? instanceId, CancellationToken cancellationToken);
    Task<object?> GetSettingAsync(string key, string? instanceId = null, CancellationToken cancellationToken = default);
    Task SetSettingAsync(string key, object? value, string? instanceId = null, CancellationToken cancellationToken = default);
}

/// <summary>
/// Dedicated account management bridge. Credentials stay strictly inside local memory/registry.
/// </summary>
public interface ILauncherAccountBridge
{
    Task<LauncherAccountsSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default);
    Task<LauncherAccountActionResult> SwitchAccountAsync(string provider, string accountIdentifier, CancellationToken cancellationToken = default);
    Task<LauncherAccountActionResult> ManageOfflineProfileAsync(string action, string playerName, CancellationToken cancellationToken = default);
    Task<LauncherAccountActionResult> StartMicrosoftSignInAsync(CancellationToken cancellationToken = default);
    Task<LauncherAccountActionResult> SignOutMicrosoftAsync(string? accountIdentifier = null, CancellationToken cancellationToken = default);
    Task<LauncherAccountActionResult> ManageSkinSiteAsync(string action, string? name, string? apiUrl, CancellationToken cancellationToken = default);
    Task<LauncherAccountActionResult> ResetCredentialsAsync(string provider, CancellationToken cancellationToken = default);
}

/// <summary>
/// Diagnostics bridge wrapping PCLLF's ModCrash, RecentEnvironmentChanges, ModDependencyInspector, and ResourceSearcher.
/// </summary>
public interface ILauncherDiagnosticsBridge
{
    Task<IReadOnlyList<LauncherInstanceSummary>> ListInstancesAsync(CancellationToken cancellationToken = default);
    Task<LauncherModInspectionResult> InspectModsAsync(string? instanceId = null, CancellationToken cancellationToken = default);
    Task<LauncherModInspectionResult> InspectModCandidatesAsync(string dependencyId, string? instanceId = null,
        CancellationToken cancellationToken = default) => InspectModsAsync(instanceId, cancellationToken);
    Task<LauncherCrashAnalysisResult> AnalyzeCrashAsync(string? instanceId = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<LauncherRestorePointInfo>> ListRestorePointsAsync(string? instanceId = null, CancellationToken cancellationToken = default);
    Task<LauncherRestorePointInfo> CreateRestorePointAsync(string reason, string? instanceId = null, CancellationToken cancellationToken = default);
    Task<string> ToggleModAsync(string fileNameOrModId, bool enable, string? instanceId = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<LauncherResourceSearchHit>> SearchResourcesAsync(
        string query,
        string resourceType = "mod",
        string? minecraftVersion = null,
        string? loader = null,
        int limit = 10,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Platform/system adapter (Windows Job Object, hardware/Java info, Explorer, clipboard, optional GUI automation).
/// </summary>
public interface ISystemPlatformBridge
{
    Task<SystemHardwareSnapshot> GetSystemInfoAsync(CancellationToken cancellationToken = default);
    Task<bool> OpenPathInExplorerAsync(string fullPath, CancellationToken cancellationToken = default);
    Task<string?> ReadClipboardTextAsync(CancellationToken cancellationToken = default);
    Task WriteClipboardTextAsync(string text, CancellationToken cancellationToken = default);

    /// <summary>
    /// Optional hook to attach spawned child processes to a Windows Job Object so no orphan processes survive host exit.
    /// </summary>
    void TrackChildProcess(System.Diagnostics.Process process);
}

public sealed record WorldPreviewTarget(string Seed,string Version,int Dimension,int X,int Z);
public sealed record StructurePrediction(string Name,int X,int Z,string GeneratorVersion);
public interface IWorldPreviewBridge {
    Task<StructurePrediction?> FindAsync(WorldPreviewTarget query,string structure,CancellationToken token);
    Task<bool> OpenAsync(WorldPreviewTarget query,CancellationToken token);
}

/// <summary>Aggregated host bridges passed into PclAgentRuntime. Optional bridges may be omitted in headless setups.</summary>
public sealed class LauncherAgentHostBridges
{
    public required ILauncherWorkspaceBridge Workspace { get; init; }
    public ILauncherSettingsBridge? Settings { get; init; }
    public ILauncherAccountBridge? Accounts { get; init; }
    public ILauncherDiagnosticsBridge? Diagnostics { get; init; }
    public ISystemPlatformBridge? Platform { get; init; }
    public IWorldPreviewBridge? WorldPreview { get; init; }
    public ILauncherRepairHost? RepairHost { get; init; }
}

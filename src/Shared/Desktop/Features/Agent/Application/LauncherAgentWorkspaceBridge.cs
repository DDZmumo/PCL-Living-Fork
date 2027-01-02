// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeloongCore;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLLF.Agent.Core.Bridges;
using PCLLF.Agent.Core.Workspace;

namespace PCL;

/// <summary>
/// Connects PCLLF.Agent.Core to PCLLF's live Paths.Base, registry LaunchFolders,
/// active game folder, active instance, instance locks, and EnvironmentHistory restore points.
/// </summary>
internal sealed class LauncherAgentWorkspaceBridge : ILauncherWorkspaceBridge
{
    public AgentWorkspaceSnapshot GetWorkspaceSnapshot()
    {
        string baseDir = Paths.Base;
        string? rawLaunchFolders = null;
        string? rawSelected = null;

        try { rawLaunchFolders = Settings.Get<string>("LaunchFolders"); } catch { }
        try { rawSelected = ModMinecraft.McFolderSelected; } catch { }

        List<(string Name, string Path)> liveFolders = new();
        try
        {
#if PCLLF_CLASSIC
            foreach (ModMinecraft.McFolder folder in ModMinecraft.McFolderList)
#else
            foreach (ModMinecraft.McFolder folder in LauncherGameFolders.Read())
#endif
            {
                if (!string.IsNullOrWhiteSpace(folder.Location))
                {
                    liveFolders.Add((folder.Name ?? string.Empty, folder.Location));
                }
            }
        }
        catch { }

        ModMinecraft.McInstance? selectedInstance = ModMinecraft.McInstanceSelected;
        string? activeInstanceDir = selectedInstance?.PathIndie;
        string? activeInstanceName = selectedInstance?.Name;

        return AgentWorkspaceGuard.BuildSnapshot(
            launcherBaseDirectory: baseDir,
            rawLaunchFoldersRegistry: rawLaunchFolders,
            rawSelectedFolder: rawSelected,
            liveFolders: liveFolders,
            activeInstanceDirectory: activeInstanceDir,
            activeInstanceName: activeInstanceName);
    }

    public bool IsPathInLockedInstance(string fullPath, out string? instanceName)
    {
        ModMinecraft.McInstance? matched = FindOwningInstance(fullPath);
        if (matched is not null && ModMinecraft.McInstanceLock.IsLocked(matched))
        {
            instanceName = matched.Name;
            return true;
        }

        instanceName = null;
        return false;
    }

    public bool TryAcquireInstanceWriteLock(string fullPath, string reason, out IDisposable? lease, out string? lockedInstanceName)
    {
        ModMinecraft.McInstance? matched = FindOwningInstance(fullPath);
        if (matched is null)
        {
            if (TryFindUnloadedInstanceName(GetWorkspaceSnapshot(), fullPath, out string? unloadedName))
            {
                lease = null;
                lockedInstanceName = unloadedName ?? "未加载实例";
                return false;
            }

            lease = null;
            lockedInstanceName = null;
            return true;
        }

        var worker = new AgentInstanceLockWorker();
        if (!ModMinecraft.McInstanceLock.TryAcquire(worker, matched.PathVersion))
        {
            lease = null;
            lockedInstanceName = matched.Name;
            return false;
        }

        lease = new InstanceLockLease(worker, matched.PathVersion);
        lockedInstanceName = null;
        return true;
    }

    private sealed class InstanceLockLease(AgentInstanceLockWorker worker, string instancePath) : IDisposable
    {
        private int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            worker.Finish();
            ModMinecraft.McInstanceLock.Release(worker, instancePath);
        }
    }

    private sealed class AgentInstanceLockWorker : IWorker
    {
        private volatile bool _running = true;
        public bool Running => _running;
        public bool HasSucceeded => !_running;
        public bool LastSucceeded => !_running;
        public ProgressProvider Progress { get; } = new();
        public event Action? Started;
        public event Action? Stopped;
        public event Action? Succeeded;
        public event Action<Exception>? Failed;
        public event Action? Canceled;
        public void Start(CancellationToken cancellationToken = default, ProgressProvider? progressOverride = null) => Started?.Invoke();
        public void Cancel() { Finish(); Canceled?.Invoke(); }
        public bool WaitIfRunning(int millisecondsTimeout = -1, CancellationToken cancellationToken = default) => !_running;
        public Task<bool> WaitIfRunningAsync(int millisecondsTimeout = -1, CancellationToken cancellationToken = default) => Task.FromResult(!_running);
        internal void Finish()
        {
            if (!_running) return;
            _running = false;
            Succeeded?.Invoke();
            Stopped?.Invoke();
            _ = Failed;
        }
    }

    public async Task<LauncherRestorePointInfo?> EnsureRestorePointAsync(
        string targetPath,
        string reason,
        CancellationToken cancellationToken = default)
    {
        LauncherRestorePointOutcome outcome = await EnsureRestorePointDetailedAsync(targetPath, reason, cancellationToken).ConfigureAwait(false);
        return outcome.RestorePoint;
    }

    public Task<LauncherRestorePointOutcome> EnsureRestorePointDetailedAsync(
        string targetPath,
        string reason,
        CancellationToken cancellationToken = default)
    {
        ModMinecraft.McInstance? instance = FindOwningInstance(targetPath);
        if (instance is null)
        {
            if (TryFindUnloadedInstanceName(GetWorkspaceSnapshot(), targetPath, out string? unloadedName))
            {
                return Task.FromResult(LauncherRestorePointOutcome.Failed(
                    unloadedName,
                    "目标文件属于未加载的游戏实例，无法自动创建环境还原点。"));
            }

            return Task.FromResult(LauncherRestorePointOutcome.NotApplicable());
        }

        IReadOnlyList<string> coveredKeys = GetCoveredEnvironmentHistoryKeys(instance, targetPath);
        if (coveredKeys.Count == 0)
        {
            return Task.FromResult(LauncherRestorePointOutcome.Failed(
                instance.Name,
                "目标文件不在实例环境还原点的覆盖范围内，无法通过还原点自动回滚。"));
        }

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (!File.Exists(targetPath))
                    return LauncherRestorePointOutcome.Failed(instance.Name, "还原点不能移除本次新建的文件。继续创建后需手动删除该文件。");
                string? id = EnvironmentHistory.CaptureInstance(instance, reason, cancellationToken);
                if (string.IsNullOrWhiteSpace(id))
                {
                    Logger.Warn($"Agent 自动创建环境还原点未返回有效编号（实例：{instance.Name}）");
                    return LauncherRestorePointOutcome.Failed(instance.Name, "环境还原点未返回有效编号");
                }

                if (!IsTargetRecordedInPoint(instance.PathVersion, id, coveredKeys))
                {
                    Logger.Warn($"Agent 创建的环境还原点 {id} 未收录目标文件（实例：{instance.Name}，路径：{targetPath}）");
                    return LauncherRestorePointOutcome.Failed(
                        instance.Name,
                        "已创建环境还原点，但目标文件未被收录进还原点清单，无法通过还原点自动回滚。");
                }

                return LauncherRestorePointOutcome.Created(
                    new LauncherRestorePointInfo(id, DateTimeOffset.UtcNow, reason, instance.Name));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, $"Agent 自动创建环境还原点失败（实例：{instance.Name}）");
                return LauncherRestorePointOutcome.Failed(instance.Name, ex.Message);
            }
        }, cancellationToken);
    }

    internal static IReadOnlyList<ModMinecraft.McInstance> EnumerateLoadedInstances()
    {
        var results = new List<ModMinecraft.McInstance>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(ModMinecraft.McInstance? inst)
        {
            if (inst is null || string.IsNullOrWhiteSpace(inst.PathVersion)) return;
            if (seen.Add(inst.PathVersion)) results.Add(inst);
        }

        TryAdd(ModMinecraft.McInstanceSelected);

        if (ModMinecraft.McInstanceList is { } groups)
        {
            foreach (List<ModMinecraft.McInstance> group in groups.Values)
            {
                if (group is null) continue;
                foreach (ModMinecraft.McInstance inst in group)
                {
                    TryAdd(inst);
                }
            }
        }

        return results;
    }

    internal static ModMinecraft.McInstance? ResolveInstance(string? instanceId)
    {
        IReadOnlyList<ModMinecraft.McInstance> all = EnumerateLoadedInstances();
        if (string.IsNullOrWhiteSpace(instanceId))
        {
            return ModMinecraft.McInstanceSelected ?? all.FirstOrDefault();
        }

        string? normId = AgentWorkspaceGuard.TryNormalizePath(instanceId);
        string? physId = normId is null ? null : AgentWorkspaceGuard.ResolvePhysicalPath(normId);

        bool MatchesRoot(string? candidateRoot)
        {
            string? normRoot = AgentWorkspaceGuard.TryNormalizePath(candidateRoot);
            if (normRoot is null || normId is null) return false;
            if (string.Equals(normRoot, normId, StringComparison.OrdinalIgnoreCase)) return true;
            string physRoot = AgentWorkspaceGuard.ResolvePhysicalPath(normRoot);
            return string.Equals(physRoot, normId, StringComparison.OrdinalIgnoreCase)
                || (physId is not null && (string.Equals(normRoot, physId, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(physRoot, physId, StringComparison.OrdinalIgnoreCase)));
        }

        return all.FirstOrDefault(i =>
            string.Equals(i.Name, instanceId, StringComparison.OrdinalIgnoreCase)
            || MatchesRoot(i.PathVersion)
            || MatchesRoot(i.PathIndie));
    }

    internal static ModMinecraft.McInstance? FindOwningInstance(string fullPath)
    {
        string? normalized = AgentWorkspaceGuard.TryNormalizePath(fullPath);
        if (normalized is null) return null;
        string physical = AgentWorkspaceGuard.ResolvePhysicalPath(normalized);

        ModMinecraft.McInstance? best = null;
        int bestLen = -1;

        foreach (ModMinecraft.McInstance inst in EnumerateLoadedInstances())
        {
            foreach (string? root in new[] { inst.PathIndie, inst.PathVersion })
            {
                string? normRoot = AgentWorkspaceGuard.TryNormalizePath(root);
                if (normRoot is null) continue;
                string physRoot = AgentWorkspaceGuard.ResolvePhysicalPath(normRoot);

                if ((AgentWorkspaceGuard.IsPathWithinRoot(normalized, normRoot)
                        || AgentWorkspaceGuard.IsPathWithinRoot(physical, normRoot))
                    && normRoot.Length > bestLen)
                {
                    best = inst;
                    bestLen = normRoot.Length;
                }

                if (!string.Equals(physRoot, normRoot, StringComparison.OrdinalIgnoreCase)
                    && (AgentWorkspaceGuard.IsPathWithinRoot(normalized, physRoot)
                        || AgentWorkspaceGuard.IsPathWithinRoot(physical, physRoot))
                    && physRoot.Length > bestLen)
                {
                    best = inst;
                    bestLen = physRoot.Length;
                }
            }
        }

        return best;
    }

    internal static IReadOnlyList<string> GetCoveredEnvironmentHistoryKeys(
        ModMinecraft.McInstance instance,
        string targetPath)
    {
        var keys = new List<string>(2);
        string? normalizedTarget = AgentWorkspaceGuard.TryNormalizePath(targetPath);
        if (normalizedTarget is null) return keys;
        string physicalTarget = AgentWorkspaceGuard.ResolvePhysicalPath(normalizedTarget);

        // 1. Game-directory files covered by EnvironmentHistoryRules ("g/<relative>")
        if (TryGetRelativePathUnderRoot(normalizedTarget, physicalTarget, instance.PathIndie, out string? gameRelative)
            && EnvironmentHistoryRules.IsGameFile(gameRelative!))
        {
            keys.Add("g/" + gameRelative);
        }

        // 2. Version-directory metadata files covered by EnvironmentHistory ("v/<relative>")
        if (TryGetRelativePathUnderRoot(normalizedTarget, physicalTarget, instance.PathVersion, out string? versionRelative))
        {
            bool isTopLevelMetadata = !versionRelative!.Contains('/')
                && (versionRelative.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                    || versionRelative.EndsWith(".jar", StringComparison.OrdinalIgnoreCase));
            bool isPclMetadata = string.Equals(versionRelative, "PCL/Setup.ini", StringComparison.OrdinalIgnoreCase)
                || string.Equals(versionRelative, "PCL/config.json", StringComparison.OrdinalIgnoreCase)
                || string.Equals(versionRelative, "PCL/ModpackOrigin.json", StringComparison.OrdinalIgnoreCase);

            if (isTopLevelMetadata || isPclMetadata)
            {
                keys.Add("v/" + versionRelative);
            }
        }

        return keys;
    }

    private static bool IsTargetRecordedInPoint(
        string versionFolder,
        string pointId,
        IReadOnlyList<string> coveredKeys)
    {
        List<JObject> points = EnvironmentHistory.Points(versionFolder);
        JObject? point = points.FirstOrDefault(p => string.Equals(p["id"]?.ToString(), pointId, StringComparison.Ordinal));
        if (point?["files"] is not JObject files)
        {
            return false;
        }

        foreach (JProperty prop in files.Properties())
        {
            foreach (string key in coveredKeys)
            {
                if (string.Equals(prop.Name, key, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryGetRelativePathUnderRoot(
        string normalizedTarget,
        string physicalTarget,
        string? rawRoot,
        out string? relative)
    {
        relative = null;
        string? normRoot = AgentWorkspaceGuard.TryNormalizePath(rawRoot);
        if (normRoot is null) return false;

        string physRoot = AgentWorkspaceGuard.ResolvePhysicalPath(normRoot);
        string? matchedCandidate = null;
        string? matchedRoot = null;

        if (AgentWorkspaceGuard.IsPathWithinRoot(physicalTarget, physRoot))
        {
            matchedCandidate = physicalTarget;
            matchedRoot = physRoot;
        }
        else if (AgentWorkspaceGuard.IsPathWithinRoot(normalizedTarget, normRoot))
        {
            matchedCandidate = normalizedTarget;
            matchedRoot = normRoot;
        }
        else if (AgentWorkspaceGuard.IsPathWithinRoot(physicalTarget, normRoot))
        {
            matchedCandidate = physicalTarget;
            matchedRoot = normRoot;
        }
        else if (AgentWorkspaceGuard.IsPathWithinRoot(normalizedTarget, physRoot))
        {
            matchedCandidate = normalizedTarget;
            matchedRoot = physRoot;
        }

        if (matchedCandidate is null || matchedRoot is null) return false;
        if (string.Equals(matchedCandidate, matchedRoot, StringComparison.OrdinalIgnoreCase)) return false;

        string rel = Path.GetRelativePath(matchedRoot, matchedCandidate).Replace('\\', '/').TrimStart('/');
        if (string.IsNullOrWhiteSpace(rel) || rel == "." || rel == ".." || rel.StartsWith("../", StringComparison.Ordinal))
        {
            return false;
        }

        relative = rel;
        return true;
    }

    private static bool TryFindUnloadedInstanceName(
        AgentWorkspaceSnapshot snapshot,
        string targetPath,
        out string? instanceName)
    {
        instanceName = null;
        string? normalizedTarget = AgentWorkspaceGuard.TryNormalizePath(targetPath);
        if (normalizedTarget is null) return false;
        string physicalTarget = AgentWorkspaceGuard.ResolvePhysicalPath(normalizedTarget);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IEnumerable<string?> gameRoots = snapshot.Roots
            .Where(r => r.Kind != AgentWorkspaceRootKind.LauncherBase)
            .Select(r => (string?)r.Path)
            .Prepend(snapshot.SelectedGameDirectory);

        foreach (string? rawRoot in gameRoots)
        {
            string? normRoot = AgentWorkspaceGuard.TryNormalizePath(rawRoot);
            if (normRoot is null || !seen.Add(normRoot)) continue;

            foreach (string containerName in new[] { "versions", "instances" })
            {
                string container = Path.Combine(normRoot, containerName);
                if (TryGetRelativePathUnderRoot(normalizedTarget, physicalTarget, container, out string? rel))
                {
                    int sep = rel!.IndexOf('/');
                    string leaf = sep >= 0 ? rel[..sep] : rel;
                    if (!string.IsNullOrWhiteSpace(leaf) && leaf is not "." and not "..")
                    {
                        instanceName = leaf;
                        return true;
                    }
                }
            }
        }

        return false;
    }
}

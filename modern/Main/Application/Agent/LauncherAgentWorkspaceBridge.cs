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
            return Task.FromResult(LauncherRestorePointOutcome.NotApplicable());
        }

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                string? id = EnvironmentHistory.CaptureInstance(instance, reason, cancellationToken);
                if (string.IsNullOrWhiteSpace(id))
                {
                    Logger.Warn($"Agent 自动创建环境还原点未返回有效编号（实例：{instance.Name}）");
                    return LauncherRestorePointOutcome.Failed(instance.Name, "环境还原点未返回有效编号");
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

        return all.FirstOrDefault(i =>
            string.Equals(i.Name, instanceId, StringComparison.OrdinalIgnoreCase)
            || string.Equals(i.PathVersion.TrimEnd('\\'), instanceId.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
            || string.Equals(i.PathIndie.TrimEnd('\\'), instanceId.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
    }

    internal static ModMinecraft.McInstance? FindOwningInstance(string fullPath)
    {
        string? normalized = AgentWorkspaceGuard.TryNormalizePath(fullPath);
        if (normalized is null) return null;

        ModMinecraft.McInstance? best = null;
        int bestLen = -1;

        foreach (ModMinecraft.McInstance inst in EnumerateLoadedInstances())
        {
            foreach (string? root in new[] { inst.PathIndie, inst.PathVersion })
            {
                string? normRoot = AgentWorkspaceGuard.TryNormalizePath(root);
                if (normRoot is null) continue;
                if (AgentWorkspaceGuard.IsPathWithinRoot(normalized, normRoot) && normRoot.Length > bestLen)
                {
                    best = inst;
                    bestLen = normRoot.Length;
                }
            }
        }

        return best;
    }
}

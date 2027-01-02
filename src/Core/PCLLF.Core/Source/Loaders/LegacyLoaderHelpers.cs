using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using MeloongCore;
using Microsoft.VisualBasic.CompilerServices;

namespace PCLCS.Loaders;

/// <summary>Legacy row ownership and admission conflicts. Presentation and dispatch belong to the shell.</summary>
public sealed class LegacyLoaderTaskbar<TLoader, TState, TLoadingState>
    where TLoader : LegacyLoaderBase<TLoader, TState, TLoadingState> {
    private readonly LegacyLoaderHost<TLoader, TState, TLoadingState> host;
    private readonly Func<ConcurrentList<TLoader>> readTasks;
    // The UI can dismiss canceled/failed rows before their workers finish. Keep
    // observing the real loaders without retaining old installation graphs.
    private readonly Dictionary<int, WeakReference<TLoader>> tracked = new();
    private bool Occupied(TLoader task) => task.IsState(task.State, host.Waiting) ||
        task.IsState(task.State, host.Loading) || task.HasPendingTaskbarWork || task.HasActiveWorkload != false;
    private void Track(TLoader task) {
        lock (tracked) {
            if (tracked.Count >= 32)
                foreach (int id in tracked.Where(pair => !pair.Value.TryGetTarget(out _)).Select(pair => pair.Key).ToArray())
                    tracked.Remove(id);
            tracked[task.Uuid] = new(task);
        }
    }
    public IEnumerable<string> ConflictingNames(string? targetPath = null) {
        var candidates = new Dictionary<int, TLoader>();
        foreach (var task in readTasks()) candidates[task.Uuid] = task;
        KeyValuePair<int, WeakReference<TLoader>>[] snapshot;
        lock (tracked) snapshot = tracked.ToArray();
        foreach (var pair in snapshot) {
            if (pair.Value.TryGetTarget(out var task) && Occupied(task)) {
                candidates[pair.Key] = task;
                continue;
            }
            lock (tracked) {
                if (tracked.TryGetValue(pair.Key, out var current) && ReferenceEquals(current, pair.Value))
                    tracked.Remove(pair.Key);
            }
        }
        return candidates.Values.Where(task => Occupied(task) &&
            (targetPath is null || task.TaskTargetPath is null || PathUtils.IsSame(task.TaskTargetPath, targetPath)))
            .Select(task => task.Name);
    }
    public LegacyLoaderTaskbar(LegacyLoaderHost<TLoader, TState, TLoadingState> host, Func<ConcurrentList<TLoader>> readTasks) {
        this.host = host;
        this.readTasks = readTasks;
    }
    public void Add(TLoader Loader) {
        Track(Loader);
        var rows = readTasks();
        lock (rows.SyncRoot) {
            if (rows.Any(item => ReferenceEquals(item, Loader))) return;
            rows.Add(Loader);
        }
        Logger.Info($"{Loader.Name} 已加入任务列表");
    }
    public double GetProgress() {
        try {
            if (!readTasks().Any()) return 1;
            return MathUtils.Clamp(readTasks().Select(loader => loader.Progress).Average(), 0d, 1d);
        } catch (Exception error) { Logger.Error(error, "获取任务栏进度出错"); return 0.5; }
    }
    /// <summary>Return retired rows to the adapter without invoking UI callbacks under the collection lock.</summary>
    public IReadOnlyList<TLoader> Refresh(bool detach = false) {
        var rows = readTasks();
        List<TLoader> retired = [];
        lock (rows.SyncRoot) {
            bool busy = !detach && rows.Any(loader => loader.IsState(loader.State, host.Loading));
            for (int index = rows.Count - 1; index >= 0; --index) {
                var task = rows[index];
                if (busy && !task.IsState(task.State, host.Waiting) && !task.IsState(task.State, host.Canceled)) continue;
                rows.RemoveAt(index);
                retired.Add(task);
            }
        }
        foreach (var task in retired) {
            if (Occupied(task)) Track(task);
            Logger.Info($"{task.Name} 已移出任务列表");
        }
        return retired;
    }
}

public sealed class LegacyLoaderFolders<TLoader, TState, TLoadingState>
    where TLoader : LegacyLoaderBase<TLoader, TState, TLoadingState> {
    private readonly Dictionary<TLoader, Stamp> stamps = new();
    private struct Stamp {
        internal DateTime? LastCheckTime;
        internal string? FolderPath;
        public override bool Equals(object? obj) => obj is Stamp other &&
            EqualityComparer<DateTime?>.Default.Equals(LastCheckTime, other.LastCheckTime) &&
            Operators.CompareString(FolderPath, other.FolderPath, false) == 0;
        public override int GetHashCode() => base.GetHashCode();
    }
    public bool Run(TLoader Loader, string? FolderPath, LegacyLoaderFolderRunType Type, int MaxDepth = 0, string? ExtraPath = "", bool WaitForExit = false) {
        Stamp value = new() { FolderPath = FolderPath + ExtraPath, LastCheckTime = null };
        try {
            DirectoryInfo info = DirectoryUtils.GetInfo(FolderPath + ExtraPath);
            value.LastCheckTime = info.Exists ? GetActualLastWriteTimeUtc(info, MaxDepth) : null;
            // Two folders without a versions directory still represent different inventories.
            if (Type == LegacyLoaderFolderRunType.RunOnUpdated && stamps.TryGetValue(Loader, out var previous) && value.Equals(previous))
                return false;
        } catch (Exception error) { Logger.Warn(error, "文件夹加载器启动检测出错"); }
        stamps[Loader] = value;
        if (Type == LegacyLoaderFolderRunType.UpdateOnly) return false;
        if (WaitForExit) Loader.WaitForExit(FolderPath, IsForceRestart: true);
        else Loader.Start(FolderPath, IsForceRestart: true);
        return true;
    }
    private static DateTime GetActualLastWriteTimeUtc(DirectoryInfo FolderInfo, int MaxDepth) {
        DateTime time = FolderInfo.LastWriteTimeUtc;
        if (MaxDepth > 0) foreach (DirectoryInfo folder in FolderInfo.EnumerateDirectories()) {
            DateTime childTime = GetActualLastWriteTimeUtc(folder, checked(MaxDepth - 1));
            if (childTime > time) time = childTime;
        }
        return time;
    }
}

/// <summary>The file lease lasts through the actual workload's finally/rollback, including cancellation.</summary>
public static class LegacyLoaderFileOperation {
    public static Action CreateWorkload<TLoader, TState, TLoadingState>(TLoader Loader, string? Input, ProgressProvider? Progress = null)
        where TLoader : LegacyLoaderBase<TLoader, TState, TLoadingState> {
        object gate = new(); int running = 0; bool closed = false;
        Loader.GuardWorkload(work => () => {
            lock (gate) {
                if (closed) throw new OperationCanceledException();
                running = checked(running + 1);
            }
            try { work(); }
            finally {
                lock (gate) { running = checked(running - 1); Monitor.PulseAll(gate); }
            }
        });
        return () => {
            try {
                Loader.StartFileWorkload(Input);
                Loader.WaitForExit(StartIfNeeded: false, p: Progress);
                Progress?.Set(1);
            } finally {
                lock (gate) {
                    closed = true;
                    while (running != 0) Monitor.Wait(gate);
                }
            }
        };
    }
}

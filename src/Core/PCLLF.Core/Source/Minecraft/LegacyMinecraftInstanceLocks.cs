using System.Collections.Concurrent;
using MeloongCore;

namespace PCLCS;

// LF LegacyMinecraftContracts.cs. Preserve the original worker identity and
// dictionary contract. Only the host creates a lock table, never a window.
public enum InstanceOperation { Cleanup, Launch, Restore, Snapshot, Install, Update, Clone, Delete, MoveBackups }

public sealed class InstanceReservation : IDisposable {
    internal InstanceReservation(LegacyMinecraftInstanceLocks owner, InstanceOperation operation, string[] keys) {
        Owner = owner; Operation = operation; Keys = keys;
    }
    internal LegacyMinecraftInstanceLocks Owner { get; }
    internal string[] Keys { get; }
    public InstanceOperation Operation { get; }
    public void Dispose() => Owner.Release(this);
}

public sealed class LegacyMinecraftInstanceLocks(ConcurrentDictionary<string, LegacyMinecraftInstanceLease> lockedPaths) {
    internal static StringComparer PathComparer => OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
    private readonly object gate = new();
    private readonly Dictionary<string, InstanceReservation> reservations = new(lockedPaths.Comparer);
    private InstanceReservation? cleanup;
    private readonly InstanceProcessLocks processes = new();

    // Key generation and all user callbacks stay outside the admission monitor.
    private static string Key(string path) {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (File.Exists(path)) {
            var file = Path.GetFullPath(path);
            return PathUtils.ForCompare(Path.Combine(Applications.DirectoryBinding.Resolve(Path.GetDirectoryName(file)!), Path.GetFileName(file)));
        }
        return PathUtils.ForCompare(Applications.DirectoryBinding.Resolve(path));
    }
    private string[] Keys(IEnumerable<string> paths) =>
        paths.Select(Key).Distinct(lockedPaths.Comparer).ToArray();
    public bool IsCleaning { get { lock (gate) return cleanup?.Operation == InstanceOperation.Cleanup; } }
    internal bool IsMovingBackups { get { lock (gate) return cleanup?.Operation == InstanceOperation.MoveBackups; } }
    internal bool OwnsBackupChange(InstanceReservation lease) {
        lock (gate) return lease.Operation == InstanceOperation.MoveBackups && ReferenceEquals(lease, cleanup);
    }
    public bool IsAnyLocked { get { lock (gate) return cleanup != null || reservations.Count != 0 || !lockedPaths.IsEmpty; } }
    public IReadOnlyList<IWorker> ActiveWorkers {
        get { lock (gate) return lockedPaths.Values.Select(v => v.Worker).Distinct().ToArray(); }
    }

    private bool Conflict(string path, InstanceReservation? parent) =>
        cleanup is not null || lockedPaths.ContainsKey(path) ||
        (reservations.TryGetValue(path, out var value) ? !ReferenceEquals(parent, value) : parent is not null);

    public InstanceReservation? TryReserve(InstanceOperation operation, params string[] paths) {
        string[] keys = Keys(paths);
        bool global = operation is InstanceOperation.Cleanup or InstanceOperation.MoveBackups;
        if (global != (keys.Length == 0))
            throw new ArgumentException("Only global operations have no instance paths.", nameof(paths));
        lock (gate) {
            if (global) {
                if (IsAnyLocked || !processes.TryEnter(keys)) return null;
                return cleanup = new(this, operation, keys);
            }
            if (keys.Any(key => Conflict(key, null)) || !processes.TryEnter(keys)) return null;
            var lease = new InstanceReservation(this, operation, keys);
            foreach (string key in keys) reservations.Add(key, lease);
            return lease;
        }
    }

    internal void Release(InstanceReservation lease) {
        lock (gate) {
            if (ReferenceEquals(lease, cleanup)) {
                cleanup = null;
                processes.ReleaseActivityIfIdle();
            }
            foreach (string key in lease.Keys) {
                if (reservations.GetValueOrDefault(key) != lease) continue;
                reservations.Remove(key);
                if (!lockedPaths.ContainsKey(key)) processes.Release(key);
            }
        }
    }

    public bool TryAcquire(IWorker worker, string instancePath) => TryAcquireGroup(worker, true, [instancePath]);
    public bool TryAcquireSnapshot(IWorker worker, string instancePath) => TryAcquireGroup(worker, false, [instancePath]);
    public bool TryAcquireGroup(IWorker worker, bool blocksNavigation, string[] paths, InstanceReservation? launch = null) =>
        (launch is null || launch.Owner == this && launch.Operation == InstanceOperation.Launch) &&
        Bind(worker, blocksNavigation, Keys(paths), launch, out _);

    private void RemoveWorker(string key, LegacyMinecraftInstanceLease held) {
        if (((ICollection<KeyValuePair<string, LegacyMinecraftInstanceLease>>)lockedPaths).Remove(new(key, held))
            && !reservations.ContainsKey(key)) processes.Release(key);
    }

    private bool Bind(IWorker worker, bool blocksNavigation, string[] keys, InstanceReservation? parent, out Action unbind) {
        ArgumentNullException.ThrowIfNull(worker);
        if (keys.Length == 0) throw new ArgumentException("Missing destination.", nameof(keys));
        var held = new LegacyMinecraftInstanceLease { Worker = worker, BlocksNavigation = blocksNavigation };
        void ReleaseGroup() {
            worker.Stopped -= ReleaseGroup;
            lock (gate)
                foreach (string key in keys)
                    RemoveWorker(key, held);
        }
        unbind = ReleaseGroup;
        lock (gate) {
            if (keys.Any(key => Conflict(key, parent)) || parent == null && !processes.TryEnter(keys)) return false;
            foreach (string key in keys) lockedPaths[key] = held;
        }
        try { worker.Stopped += ReleaseGroup; }
        catch { ReleaseGroup(); throw; }
        return true;
    }

    /// <summary>Worker.Stopped is the commit/rollback boundary, not Cancel or 100% progress.</summary>
    public bool TryStart(IWorker worker, bool blocksNavigation, string[] paths, Action stopped, Action? start = null) {
        if (!Bind(worker, blocksNavigation, Keys(paths), null, out var unbind)) return false;
        return StartBound(worker, stopped, start, unbind);
    }

    // Bind only the exact group already admitted by the application, never a
    // second set of paths computed from the current page or a replaced folder.
    internal bool TryStartReserved(IWorker worker, InstanceReservation lease, Action stopped) {
        if (lease.Owner != this || lease.Operation is not (InstanceOperation.Snapshot or InstanceOperation.Restore or InstanceOperation.Clone))
            return false;
        if (!Bind(worker, lease.Operation != InstanceOperation.Snapshot, lease.Keys, lease, out var unbind)) return false;
        return StartBound(worker, stopped, null, unbind);
    }

    private static bool StartBound(IWorker worker, Action stopped, Action? start, Action unbind) {
        int finished = 0;
        void Complete() {
            worker.Stopped -= Complete;
            if (Interlocked.Exchange(ref finished, 1) == 0) stopped();
        }
        try {
            worker.Stopped += Complete;
            if (start is null) worker.Start(); else start();
            return true;
        } catch {
            unbind();
            Complete();
            throw;
        }
    }

    public bool IsLocked(string? instancePath, InstanceReservation? except = null) {
        if (instancePath is null) return false;
        string key = Key(instancePath);
        lock (gate) {
            if (cleanup != null || lockedPaths.ContainsKey(key)) return true;
            return reservations.TryGetValue(key, out var value) ? value != except : InstanceProcessLocks.IsBusy(key);
        }
    }
    public void Release(IWorker worker, string instancePath) {
        string key = Key(instancePath);
        lock (gate) {
            if (lockedPaths.TryGetValue(key, out var held) && ReferenceEquals(held.Worker, worker))
                RemoveWorker(key, held);
        }
    }
    public bool BlocksNavigation(string? instancePath) {
        if (instancePath is null) return false;
        string key = Key(instancePath);
        lock (gate) return lockedPaths.TryGetValue(key, out var held) && held.BlocksNavigation ||
            reservations.TryGetValue(key, out var reservation) &&
            reservation.Operation is not (InstanceOperation.Snapshot or InstanceOperation.Launch);
    }
}

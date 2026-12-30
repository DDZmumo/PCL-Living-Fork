// SPDX-License-Identifier: MPL-2.0
// Storage ownership and admission adapted from 58ee3737 macOS/Core/BackupStorage.cs.
using MeloongCore;

namespace PCLCS.Applications;

public sealed partial class LauncherSession {
    private BackupApplicationService? backups;
    public BackupApplicationService Backups => LazyInitializer.EnsureInitialized(ref backups, () => new(Instances));
}

/// <summary>Both shells use the same profile, location change and instance reservations.</summary>
public sealed class BackupApplicationService {
    private readonly object gate = new();
    private readonly LegacyMinecraftInstanceLocks instances;
    private BackupStorageLocation? location;
    private string? profile;
    private int managedClones;
    public bool HasManagedClone => Volatile.Read(ref managedClones) != 0;

    internal ManagedCloneOperation BeginManagedClone(MmcInstanceInspection source, string name, MmcInstanceCloneOptions options,
        Action released) {
        var operation = new ManagedCloneOperation(this, source, name, options, () => {
            Interlocked.Decrement(ref managedClones);
            released();
        });
        Interlocked.Increment(ref managedClones);
        return operation;
    }

    internal BackupApplicationService(LegacyMinecraftInstanceLocks instances) => this.instances = instances;

    public BackupStorageLocation Location(string profileRoot, Func<IBackupStoragePreference?> preference) {
        string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(profileRoot));
        lock (gate) {
            if (location is null || !BackupDirectory.Same(profile!, path)) {
                location = BackupStorageLocation.OpenForSettings(path, preference());
                profile = path;
            } else if (location.IsBlocked && !IsChanging) {
                // If a redirected profile was repaired outside the launcher, let
                // the next settings read open it normally. Keep a pending plan
                // bound to the same resolver while its obstruction still exists.
                try { location = new(path, preference()); }
                catch (BackupStorageLinkException) { }
            }
            return location;
        }
    }

    public bool IsChanging => instances.IsMovingBackups;
    public static string MinecraftRoot(string versionPath) => BackupDirectory.MinecraftRoot(versionPath);

    // The global LF preference covers shared saves and every installed version.
    // Check pending game transactions even when their original shell has exited.
    public static void VerifyIdle(IEnumerable<string> roots, string destination, Func<string, bool> active,
        Func<string, bool> pendingPack, CancellationToken token) {
        string target = DirectoryBinding.Resolve(destination);
        foreach (var root in roots.Where(path => !string.IsNullOrWhiteSpace(path)).Select(DirectoryBinding.Resolve)
            .Distinct(LegacyMinecraftInstanceLocks.PathComparer)) {
            token.ThrowIfCancellationRequested();
            if (!Directory.Exists(root)) continue;
            if (Contains(root, target) || Contains(target, root)) throw new IOException("请选择游戏目录以外的独立空文件夹。");
            if (active(root)) throw new IOException("请先关闭使用共用存档目录的游戏。");
            string versions = Path.Combine(root, "versions");
            MmcInstancePaths.EnsureNoLinks(versions);
            if (!Directory.Exists(versions)) continue;
            foreach (string version in Directory.EnumerateDirectories(versions)) {
                token.ThrowIfCancellationRequested();
                if (Path.GetFileName(version).StartsWith('.')) continue;
                MmcInstancePaths.EnsureNoLinks(version);
                if (active(version) || pendingPack(version))
                    throw new IOException("请先关闭游戏并完成未结束的还原或整合包事务。");
            }
        }
        static bool Contains(string parent, string path) {
            string relative = Path.GetRelativePath(parent, path);
            return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
        }
    }

    // A version can outlive the shell's folder selection. Its shared directory
    // stays with its own versions parent, including during exit-time capture.
    public static string GameFolder<TInstance, TState, TCard>(LegacyMcInstance<TInstance, TState, TCard> instance)
        where TInstance : LegacyMcInstance<TInstance, TState, TCard>
        where TState : struct, Enum where TCard : struct, Enum =>
        MmcInstanceInspector.Read(instance.PathVersion).IsLegacy
            ? instance.ResolveGameDirectory(BackupDirectory.MinecraftRoot(instance.PathVersion))
            : instance.ResolveGameDirectory();

    // LF has one profile-wide preference. Moving it affects every game using this
    // session. An ordinary backup only owns its version and the actual game root.
    public InstanceReservation? TryBeginChange() => instances.TryReserve(InstanceOperation.MoveBackups);

    public BackupStorageMoveResult Change(InstanceReservation admission, BackupStorageChange plan,
        object worldGate, object historyGate, Action verifyIdle, CancellationToken token, Action<double>? progress = null) {
        void VerifyAuthority() {
            token.ThrowIfCancellationRequested();
            if (!instances.OwnsBackupChange(admission)) throw new IOException("备份位置更改已失效。");
            lock (gate) {
                if (location != null && !ReferenceEquals(location, plan.Location)) throw new IOException("用户资料已切换，请重新选择备份位置。");
            }
        }
        void Verify() {
            VerifyAuthority();
            verifyIdle();
            VerifyAuthority();
        }
        if (!Monitor.TryEnter(worldGate)) throw new IOException("世界备份正在处理，请稍后再试。");
        try {
            if (!Monitor.TryEnter(historyGate)) throw new IOException("环境还原点正在处理，请稍后再试。");
            try {
                Verify();
                return plan.Commit(token, progress, Verify, VerifyAuthority);
            } finally { Monitor.Exit(historyGate); }
        } finally { Monitor.Exit(worldGate); }
    }

    internal InstanceReservation? TryBegin(InstanceOperation operation, params string[] paths) =>
        instances.TryReserve(operation, paths);

    internal bool Start(BackupWork work, InstanceOperation operation, string[] paths,
        Action acquired, Action released, Action changed, Func<bool> start) {
        var lease = TryBegin(operation, paths);
        if (lease is null) return false;
        acquired();
        work.Attach(lease, released, changed);
        try {
            if (start()) return true;
            work.Refuse();
            return false;
        } catch {
            // A taskbar or notification failure after Start must not unlock a
            // worker which is still committing or rolling its transaction back.
            work.Refuse();
            throw;
        }
    }
}

/// <summary>A single accepted request. Its work and completion cannot be replayed by a retired view.</summary>
public abstract class BackupWork {
    public string StepName = null!, Title = null!;
    public Action<CancellationToken, Action<string?>> Execute = null!;
    public Action<double>? Progress;
    public Action Stopped = null!;
    private InstanceReservation? lease;
    private int attached, executed;
    private Action? release;

    internal void Attach(InstanceReservation reservation, Action released, Action changed) {
        lease = reservation;
        release = released;
        var execute = Execute;
        Execute = (token, output) => {
            if (Interlocked.Exchange(ref executed, 1) != 0 || Volatile.Read(ref lease) is null)
                throw new InvalidOperationException("备份或克隆任务已结束，不能重复执行。");
            token.ThrowIfCancellationRequested();
            execute(token, output);
        };
        Stopped = () => { if (Finish()) changed(); };
    }

    private bool Finish() {
        var reservation = Interlocked.Exchange(ref lease, null);
        if (reservation == null) return false;
        reservation.Dispose();
        release!();
        return true;
    }

    internal void Refuse() {
        if (Volatile.Read(ref attached) == 0) Finish();
    }

    public bool TryStart(IWorker worker) {
        var reservation = Volatile.Read(ref lease);
        if (reservation == null || Interlocked.CompareExchange(ref attached, 1, 0) != 0) return false;
        try {
            if (reservation.Owner.TryStartReserved(worker, reservation, Stopped)) return true;
            Finish();
            return false;
        } catch { Finish(); throw; }
    }
}

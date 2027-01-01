// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using System.Diagnostics;

namespace PCLCS.Applications;

public sealed record LaunchLocation(string Version, string Game);
public enum GameProcessChange { Created, Ready, Followed, Crashed, ProcessesExited, Exited }
public sealed record GameProcessSnapshot(Guid SessionId, string InstancePath, int ProcessId, bool Ready, int? ExitCode) {
    public GameProcessChange Change { get; internal init; }
    public long Revision { get; internal init; }
    public bool Crashed { get; internal init; }
    public bool ProcessesExited { get; internal init; }
    public bool NormalExit { get; internal init; }
    public bool FirstGame { get; internal init; }
    public bool LastGame { get; internal init; }
    public bool AllNormal { get; internal init; }
}

public sealed partial class LauncherSession {
    // Quick Play history and personal options share one profile even when two
    // games were started by different shells and finish at the same time.
    public object GameDataGate { get; } = new();
    private LaunchLifetime? launching;
    private readonly Dictionary<Guid, (LaunchLifetime Owner, GameProcessSnapshot Game)> games = [];
    private readonly Queue<GameProcessSnapshot> publications = [];
    private bool publishing, allNormal;
    private long gameRevision;
    internal object GameGate { get; } = new();
    public LaunchLifetime? Launching => Volatile.Read(ref launching);
    public IReadOnlyList<GameProcessSnapshot> Games {
        get { lock (GameGate) return games.Values.Select(entry => entry.Game).ToArray(); }
    }
    public bool HasRunningGames { get { lock (GameGate) return games.Count != 0; } }
    public bool HasActiveGame { get { lock (GameGate) return games.Values.Any(entry => !entry.Game.ProcessesExited); } }
    public event Action<GameProcessSnapshot>? GameChanged;

    public bool HasGameAt(string path, Process? except = null) {
        string key = PathUtils.ForCompare(DirectoryBinding.Resolve(path));
        lock (GameGate) return games.Values.Any(entry => !entry.Owner.CanExclude(except) &&
            entry.Owner.Lease.Keys.Contains(key, LegacyMinecraftInstanceLocks.PathComparer));
    }

    // Actions retain only the identity of the game that the user saw. A later launch
    // (or a recycled PID) can never become the target of an old stop button.
    public bool StopGame(Guid id) {
        LaunchLifetime? lifetime;
        lock (GameGate) lifetime = games.GetValueOrDefault(id).Owner;
        return lifetime?.RequestStop() == true;
    }

    public LaunchLifetime? TryBeginLaunch(LaunchLocation target) {
        var lease = Instances.TryReserve(InstanceOperation.Launch, target.Version, target.Game);
        if (lease is null) return null;
        var lifetime = new LaunchLifetime(this, lease, target);
        if (Interlocked.CompareExchange(ref launching, lifetime, null) is null) return lifetime;
        lease.Dispose();
        return null;
    }

    internal void FinishLaunch(LaunchLifetime lifetime) => Interlocked.CompareExchange(ref launching, null, lifetime);

    // State changes and their sequence numbers commit together. Observers run outside
    // GameGate, in order even when one observer synchronously requests cancellation.
    internal void Record(LaunchLifetime owner, GameProcessSnapshot value) {
        bool first = games.Count == 0 && !value.ExitCode.HasValue;
        if (first) allNormal = true;
        bool last = false;
        if (value.ExitCode.HasValue) {
            games.Remove(value.SessionId);
            allNormal &= value.NormalExit;
            last = games.Count == 0;
        }
        value = value with { Revision = ++gameRevision, FirstGame = first, LastGame = last, AllNormal = last && allNormal };
        if (!value.ExitCode.HasValue) games[value.SessionId] = (owner, value);
        publications.Enqueue(value);
    }

    internal void PublishGames() {
        lock (GameGate) {
            if (publishing) return;
            publishing = true;
        }
        while (true) {
            GameProcessSnapshot value;
            lock (GameGate) {
                if (publications.Count == 0) { publishing = false; return; }
                value = publications.Dequeue();
            }
            if (GameChanged is not { } handlers) continue;
            foreach (Action<GameProcessSnapshot> listener in handlers.GetInvocationList()) {
                try { listener(value); }
                catch (Exception error) { Trace.TraceWarning("Game observer: {0}", error.GetType().Name); }
            }
        }
    }
}

/// <summary>The launch ends when its producers drain. The game owns its lease until exit and finalization.</summary>
public sealed class LaunchLifetime {
    private readonly LauncherSession owner;
    private object Gate => owner.GameGate;
    private readonly TaskCompletionSource settled = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private GameProcessSnapshot? game;
    private bool launchEnded, armed, requested, managedPending, stopRequested, callbacksStarted;
    private volatile bool watchingGroup;
    private bool startupAnnounced;
    private Action? cancel, stop;
    private Process? entry;
    private LegacyJavaProcessGroup? pendingGroup;
    private Func<ApplicationTaskSnapshot>? progress;
    public ApplicationTaskSnapshot? ReadProgress() => Volatile.Read(ref progress)?.Invoke();
    public void TrackProgress(Func<ApplicationTaskSnapshot> snapshot) {
        lock (Gate) if (!launchEnded) Volatile.Write(ref progress, snapshot);
    }
    public Guid SessionId { get; } = Guid.NewGuid();
    public InstanceReservation Lease { get; }
    public LaunchLocation Target { get; }
    private LaunchRequest? request;
    public LaunchRequest? Request => Volatile.Read(ref request);
    public bool IsWatchingGame => watchingGroup;
    public void Capture(LaunchRequest input) {
        input.Validate(Target);
        foreach (var binding in new[] { input.Version, input.Game })
            if (!Lease.Keys.Contains(PathUtils.ForCompare(binding.PhysicalPath), LegacyMinecraftInstanceLocks.PathComparer))
                throw new IOException("预约后启动目录发生变化。");
        if (Interlocked.CompareExchange(ref request, input, null) is not null)
            throw new InvalidOperationException("启动请求已建立。");
    }
    public Task Settled => settled.Task;
    public bool CancellationRequested { get { lock (Gate) return requested; } }
    internal bool StopRequested { get { lock (Gate) return stopRequested; } }
    public bool PreserveNativeDirectory { get; private set; }

    internal LaunchLifetime(LauncherSession owner, InstanceReservation lease, LaunchLocation target) {
        this.owner = owner;
        Lease = lease;
        Target = target;
    }

    // A UI can cancel between admission and the combo acquiring its subscription.
    public void ArmCancellation(Action cancelOperation) {
        bool invoke;
        lock (Gate) {
            if (armed || launchEnded) return;
            armed = true;
            invoke = requested;
            if (!invoke) cancel = cancelOperation;
        }
        if (invoke) cancelOperation();
    }

    public bool RequestCancellation() {
        Action? action;
        lock (Gate) {
            if (launchEnded || requested) return false;
            requested = true;
            action = cancel;
            cancel = null;
        }
        action?.Invoke();
        return true;
    }

    // Admission may have been canceled before the process runner has a stop callback.
    internal void CheckProcessStart(CancellationToken token) {
        lock (Gate) {
            token.ThrowIfCancellationRequested();
            if (requested) throw new OperationCanceledException();
            if (launchEnded || game != null) throw new InvalidOperationException("当前启动不再接受游戏进程。");
        }
    }

    // Keep log actions bound to this exact launch, even when selection changes.
    // A followed JVM may have a different PID. Only expose a handle owned by
    // this lifetime to thread-dump capture, never reopen a PID for that purpose.
    public void AttachLog(MinecraftLaunchLog log) {
        log.RunId = SessionId;
        log.AttachGame(() => {
            lock (Gate) return game is { ProcessesExited: false, ExitCode: null } current &&
                entry?.Id == current.ProcessId ? entry : null;
        }, () => RequestStop(), () => {
            lock (Gate) return game is { ProcessesExited: false, ExitCode: null } current
                ? new[] { current.ProcessId } : Array.Empty<int>();
        });
    }

    internal bool RequestStop() {
        Action? action;
        lock (Gate) {
            if (stopRequested || game is not { ProcessesExited: false }) return false;
            stopRequested = true;
            action = stop;
        }
        try { action?.Invoke(); }
        catch {
            lock (Gate) stopRequested = false;
            throw;
        }
        return true;
    }

    public void Created(int processId) => Created(processId, false);
    internal void RegisterManagedProcess(int processId) => Created(processId, true);

    private void Created(int processId, bool managed) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(processId);
        lock (Gate) {
            if (game?.ProcessId == processId) {
                if (managed && game.ExitCode is null) managedPending = true;
                return;
            }
            if (launchEnded) throw new InvalidOperationException("启动已结束。");
            if (game is not null) throw new InvalidOperationException("已关联游戏进程。");
            managedPending = managed;
            owner.Record(this, game = new(SessionId, Target.Version, processId, false, null));
        }
        owner.PublishGames();
    }

    // Acquire the Java observation job immediately, before journals, local skin
    // attachment and the wait loader can give a short-lived relay time to exit.
    internal void AttachEntry(Process process) {
        lock (Gate) entry = process;
        pendingGroup = LegacyJavaProcessGroup.TryAttach(process);
        Created(process.Id);
    }

    internal LegacyJavaProcessGroup? TakeJavaGroup() => Interlocked.Exchange(ref pendingGroup, null);

    // The watcher can transfer to a successor Java process and owns pipe drainage.
    // Its verified completion supersedes the entry process handle.
    internal void WatchProcessGroup(Action terminate, Process? anchor = null) {
        bool invoke;
        lock (Gate) {
            watchingGroup = true;
            if (game is not { ProcessesExited: false }) return;
            entry = anchor;
            stop = terminate;
            invoke = stopRequested;
        }
        if (invoke) terminate();
    }

    internal void Follow(int processId) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(processId);
        lock (Gate) {
            if (game is not { ProcessesExited: false } || game.ProcessId == processId) return;
            owner.Record(this, game = game with { ProcessId = processId, Change = GameProcessChange.Followed });
        }
        owner.PublishGames();
    }

    internal void CompleteManagedProcess(int code) {
        Exited(code);
        lock (Gate) {
            if (!managedPending) return;
            managedPending = false;
            if (!launchEnded) return;
        }
        Release();
    }

    internal bool TryAnnounceStartup() {
        lock (Gate) {
            if (startupAnnounced || requested || stopRequested || game is not { Ready: true, Crashed: false }) return false;
            return startupAnnounced = true;
        }
    }

    internal void Stopping() { lock (Gate) stopRequested = true; }
    internal void StopFailed() { lock (Gate) stopRequested = false; }

    public void Ready() {
        lock (Gate) {
            if (game is not { Ready: false, ProcessesExited: false, Crashed: false } || stopRequested || requested) return;
            owner.Record(this, game = game with { Ready = true, Change = GameProcessChange.Ready });
        }
        owner.PublishGames();
    }

    internal void Crashed() {
        lock (Gate) {
            if (game is not { Crashed: false, ExitCode: null } || stopRequested || requested) return;
            owner.Record(this, game = game with { Crashed = true, Change = GameProcessChange.Crashed });
        }
        owner.PublishGames();
    }

    internal void ProcessesExited() {
        lock (Gate) {
            if (game is not { ProcessesExited: false }) return;
            stop = null;
            owner.Record(this, game = game with { ProcessesExited = true, Change = GameProcessChange.ProcessesExited });
        }
        owner.PublishGames();
    }

    internal void BeginStopCallbacks() { lock (Gate) callbacksStarted = true; }
    internal bool CanExclude(Process? except) => callbacksStarted && except != null && ReferenceEquals(entry, except);

    public void Exited(int code) => Exited(code, true);

    // A Unix launcher can outlive its entry JVM. EOF is the last evidence we
    // can await here, not proof that the successor has unloaded native code.
    internal void DeferExitUntilPipeEof(Process process, Task pipes, int code) {
        lock (Gate) {
            stopRequested = true;
            stop = null;
            PreserveNativeDirectory = true;
        }
        _ = FinishAsync();
        async Task FinishAsync() {
            try { await pipes.ConfigureAwait(false); }
            catch (Exception error) { Trace.TraceWarning("Game pipe drainage: {0}", error.GetType().Name); }
            finally {
                process.Dispose();
                Exited(code, normal: false);
            }
        }
    }

    internal void Exited(int code, bool normal) {
        bool release;
        lock (Gate) {
            if (game == null || game.ExitCode.HasValue) return;
            stop = null;
            entry = null;
            bool clean = normal && code == 0 && game.Ready && !game.Crashed && !stopRequested && !requested;
            bool crashed = game.Crashed || code != 0 && normal && !stopRequested && !requested;
            owner.Record(this, game = game with { ExitCode = code, ProcessesExited = true, NormalExit = clean,
                Crashed = crashed, Change = GameProcessChange.Exited });
            release = launchEnded && !managedPending;
        }
        if (release) Release();
        owner.PublishGames();
    }

    public void EndLaunch() {
        bool release;
        lock (Gate) {
            if (launchEnded) return;
            launchEnded = true;
            Volatile.Write(ref progress, null);
            cancel = null;
            release = !managedPending && (game is null || game.ExitCode.HasValue);
        }
        owner.FinishLaunch(this);
        if (release) Release();
    }

    private void Release() {
        Lease.Dispose();
        settled.TrySetResult();
    }

    internal async Task DrainAsync(Func<bool> active, Func<Process?> readProcess) {
        // Don't wait on a UI thread or block the root loader in its own finally.
        while (active()) await Task.Delay(25).ConfigureAwait(false);
        Process? process;
        bool observed;
        lock (Gate) {
            observed = watchingGroup || managedPending || game?.ExitCode != null;
            process = entry;
        }
        if (observed) { EndLaunch(); return; }
        process ??= readProcess();
        if (process is null) { EndLaunch(); return; }

        // A child can be created just before a launch step fails or gets canceled.
        // Without a watcher no one drains its output or owns the handoff. Stop only
        // our own entry/group and keep the reservation until termination is proven.
        using var group = TakeJavaGroup();
        bool warned = false;
        while (true) {
            try {
                Created(process.Id);
                EndLaunch();
                if (group is not null && group.HasActiveJava()) group.TerminateJava();
                if (!process.HasExited) GameProcessRunner.Stop(process);
                await process.WaitForExitAsync().ConfigureAwait(false);
                if (group?.HasActiveJava() != true) {
                    Exited(process.ExitCode, false);
                    return;
                }
            } catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException) {
                EndLaunch();
                if (!warned) Trace.TraceWarning("Game process observation: {0}", error.GetType().Name);
                warned = true;
            }
            await Task.Delay(250).ConfigureAwait(false);
        }
    }
}

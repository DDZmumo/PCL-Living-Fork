// SPDX-License-Identifier: MPL-2.0
using JsonException = System.Text.Json.JsonException;

namespace PCLCS.Applications;

public sealed partial class LauncherSession {
    public MultiplayerSession Multiplayer { get; } = new();
}

public enum TerracottaOperation { None, Enable, Create, Join, Leave, Disable, Repair, Install, UseBundled, Uninstall }
public enum TerracottaResult { Succeeded, Rejected, Canceled, Failed }
public sealed record TerracottaFailure(TerracottaOperation Operation, string Message);

public sealed record TerracottaSnapshot(long Revision, TerracottaRoom? Room, string? Difficulty,
    TerracottaOperation Operation, TerracottaFailure? Failure, bool Closed) {
    public bool IsIdle => !Closed && Operation == TerracottaOperation.None;
    public bool IsHost => Room?.State is "host-ok" or "host-scanning" or "host-starting";
    public bool HasActiveRoom => IsHost || Room?.State is "guest-connecting" or "guest-starting" or "guest-ok";
    public bool CanChangeComponent => IsIdle && Room?.State is null or "waiting" or "exception";
    public string? ShareValue => Room?.State switch { "host-ok" => Room.Code, "guest-ok" => Room.Address, _ => null };
}

/// <summary>One helper, command admission gate and state reader per launcher. Views only subscribe and read snapshots.</summary>
public sealed class MultiplayerSession {
    private readonly object gate = new();
    private readonly CancellationTokenSource lifetime = new();
    private TerracottaSnapshot snapshot = new(0, null, null, TerracottaOperation.None, null, false);
    private TerracottaConnection? connection;
    private TaskCompletionSource? operation, polling, shutdown;
    private int failures;

    internal MultiplayerSession() { }

    public TerracottaSnapshot ReadSnapshot() { lock (gate) return snapshot; }
    public event Action? Changed;

    public Task<TerracottaResult> EnableAsync(Func<CancellationToken, Task<TerracottaConnection>> start,
        CancellationToken token = default) {
        ArgumentNullException.ThrowIfNull(start);
        return RunAsync(TerracottaOperation.Enable, token, start: start);
    }

    public Task<TerracottaResult> CreateAsync(string? player, CancellationToken token = default) =>
        RunAsync(TerracottaOperation.Create, token, player: player);

    public Task<TerracottaResult> JoinAsync(string code, string? player, CancellationToken token = default) =>
        RunAsync(TerracottaOperation.Join, token, player: player, code: code);

    public Task<TerracottaResult> LeaveAsync(CancellationToken token = default) =>
        RunAsync(TerracottaOperation.Leave, token);

    public Task<TerracottaResult> DisableAsync(CancellationToken token = default) =>
        RunAsync(TerracottaOperation.Disable, token);

    // Hold admission until the installer drains, including cancellation and cleanup. Only explicit
    // confirmation permits uninstalling a component currently used by a room.
    public Task<TerracottaResult> ChangeComponentAsync(TerracottaOperation kind, Func<CancellationToken, Task> change,
        bool leaveRoom = false, CancellationToken token = default) =>
        ChangeComponentAsync(kind, change, leaveRoom, token, validate: null);

    // Keep the command reservation while validating a queued request. A stale request must not
    // disconnect a waiting helper, and the storage check must never run under the snapshot lock.
    public Task<TerracottaResult> ChangeComponentAsync(TerracottaOperation kind, Func<CancellationToken, Task> change,
        bool leaveRoom, CancellationToken token, Action? validate) {
        if (kind is not (TerracottaOperation.Repair or TerracottaOperation.Install or
            TerracottaOperation.UseBundled or TerracottaOperation.Uninstall)) throw new ArgumentOutOfRangeException(nameof(kind));
        ArgumentNullException.ThrowIfNull(change);
        return RunAsync(kind, token, change: change, leaveRoom: leaveRoom, validate: validate);
    }

    private async Task<TerracottaResult> RunAsync(TerracottaOperation kind, CancellationToken token,
        Func<CancellationToken, Task<TerracottaConnection>>? start = null, string? code = null, string? player = null,
        Func<CancellationToken, Task>? change = null, bool leaveRoom = false, long? lostRevision = null, Action? validate = null) {
        TerracottaConnection? current;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate) {
            if (!snapshot.IsIdle || lostRevision.HasValue && snapshot.Revision != lostRevision)
                return TerracottaResult.Rejected;
            bool allowed = kind switch {
                TerracottaOperation.Enable => connection is null,
                TerracottaOperation.Join or TerracottaOperation.Create => snapshot.Room?.State == "waiting",
                TerracottaOperation.Leave => snapshot.Room is not null && snapshot.Room.State != "waiting",
                TerracottaOperation.Disable => connection is not null,
                _ => snapshot.CanChangeComponent || kind == TerracottaOperation.Uninstall && leaveRoom
            };
            if (!allowed) return TerracottaResult.Rejected;
            if (token.IsCancellationRequested) return TerracottaResult.Canceled;
            current = connection;
            operation = done;
            snapshot = snapshot with { Revision = snapshot.Revision + 1, Operation = kind, Failure = null };
            if (kind == TerracottaOperation.Disable || change is not null && validate is null) ResetRoom();
        }

        Notify();
        TerracottaResult result = TerracottaResult.Succeeded;
        TerracottaFailure? failure = null;
        TerracottaConnection? candidate = null;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        try {
            if (kind == TerracottaOperation.Disable || change is not null) {
                if (validate is not null) {
                    await Task.Run(validate, request.Token).ConfigureAwait(false);
                    lock (gate) {
                        request.Token.ThrowIfCancellationRequested();
                        if (snapshot.Closed) throw new OperationCanceledException();
                        if (current is not null) {
                            ResetRoom();
                            snapshot = snapshot with { Revision = snapshot.Revision + 1 };
                        }
                    }
                    if (current is not null) Notify();
                }
                if (current is not null) await current.DisposeAsync().ConfigureAwait(false);
                if (lostRevision is not null)
                    throw new IOException("与陶瓦联机组件的连接已中断，请重新启用。");
                if (change is not null) await Task.Run(() => change(request.Token), request.Token).ConfigureAwait(false);
                request.Token.ThrowIfCancellationRequested();
            } else {
                if (start is not null) {
                    candidate = await Task.Run(() => start(request.Token), request.Token).ConfigureAwait(false);
                    request.Token.ThrowIfCancellationRequested();
                    current = candidate;
                } else {
                    await (kind switch {
                        TerracottaOperation.Join => current!.JoinAsync(code!, player, request.Token),
                        TerracottaOperation.Create => current!.CreateAsync(player, request.Token),
                        _ => current!.LeaveAsync(request.Token)
                    }).ConfigureAwait(false);
                }
                var room = await current!.ReadAsync(request.Token).ConfigureAwait(false);
                lock (gate) {
                    // A late factory or read must never publish a connection after cancellation or exit.
                    request.Token.ThrowIfCancellationRequested();
                    if (snapshot.Closed) throw new OperationCanceledException();
                    connection = current;
                    candidate = null;
                    SetRoom(room);
                }
                if (start is not null) _ = MonitorAsync(current, lifetime.Token);
            }
        } catch (OperationCanceledException error) when (request.IsCancellationRequested || error.InnerException is not TimeoutException) {
            result = TerracottaResult.Canceled;
            failure = new(kind, "操作已取消，可以重试。");
        } catch (Exception error) {
            result = TerracottaResult.Failed;
            failure = new(kind, error is HttpRequestException or JsonException or OperationCanceledException
                ? "陶瓦联机暂时没有响应，请稍后重试。" : error.Message);
        } finally {
            try {
                if (candidate is not null) await candidate.DisposeAsync().ConfigureAwait(false);
            } finally {
                lock (gate) {
                    operation = null;
                    snapshot = snapshot with { Revision = snapshot.Revision + 1, Operation = TerracottaOperation.None, Failure = failure };
                }
                done.TrySetResult();
                Notify();
            }
        }
        return result;
    }

    private async Task MonitorAsync(TerracottaConnection source, CancellationToken token) {
        try {
            while (true) {
                await Task.Delay(500, token).ConfigureAwait(false);
                lock (gate) if (!ReferenceEquals(connection, source)) return;
                await RefreshAsync().ConfigureAwait(false);
            }
        } catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    public Task RefreshAsync() {
        TerracottaConnection source;
        long revision;
        TaskCompletionSource done;
        lock (gate) {
            if (!snapshot.IsIdle || connection is null) return Task.CompletedTask;
            if (polling is not null) return polling.Task;
            source = connection;
            revision = snapshot.Revision;
            polling = done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        return RefreshAsync(source, revision, done);
    }

    private async Task RefreshAsync(TerracottaConnection source, long revision, TaskCompletionSource done) {
        bool changed = false, lost = false;
        try {
            var room = await source.ReadAsync(lifetime.Token).ConfigureAwait(false);
            lock (gate) {
                // Even a larger index is stale if the read began before a foreground command or reconnection.
                if (snapshot.Revision == revision && SetRoom(room)) {
                    snapshot = snapshot with { Revision = revision + 1 };
                    changed = true;
                }
            }
        } catch (Exception error) when (error is IOException or InvalidDataException or HttpRequestException or
            JsonException or OperationCanceledException or ObjectDisposedException) {
            lock (gate) lost = snapshot.Revision == revision && ++failures >= 5;
        } finally {
            lock (gate) polling = null;
            done.TrySetResult();
        }
        if (changed) Notify();
        if (lost) await RunAsync(TerracottaOperation.Disable, default, lostRevision: revision).ConfigureAwait(false);
    }

    private bool SetRoom(TerracottaRoom room) {
        failures = 0;
        if (snapshot.Room is { } previous && room.Index <= previous.Index) return false;
        snapshot = snapshot with {
            Room = room,
            Difficulty = room.State switch {
                "guest-starting" => room.Difficulty ?? "UNKNOWN",
                "guest-ok" => room.Difficulty ?? snapshot.Difficulty,
                _ => null
            }
        };
        return true;
    }

    private void ResetRoom() {
        connection = null;
        failures = 0;
        snapshot = snapshot with { Room = null, Difficulty = null };
    }

    private void Notify() {
        if (Changed is not { } listeners) return;
        foreach (Action listener in listeners.GetInvocationList()) {
            try { listener(); }
            catch (Exception e) { System.Diagnostics.Trace.TraceWarning("Terracotta observer: {0}", e.GetType().Name); }
        }
    }

    /// <summary>Only final application exit calls this. Closing any number of views leaves the same session alive.</summary>
    public Task ShutdownAsync(bool hasRunningMinecraft) {
        TaskCompletionSource done;
        Task pending;
        lock (gate) {
            if (shutdown is not null) return shutdown.Task;
            shutdown = done = new(TaskCreationOptions.RunContinuationsAsynchronously);
            snapshot = snapshot with { Revision = snapshot.Revision + 1, Closed = true };
            Changed = null;
            pending = Task.WhenAll(operation?.Task ?? Task.CompletedTask, polling?.Task ?? Task.CompletedTask);
        }
        _ = FinishAsync();
        return done.Task;

        async Task FinishAsync() {
            try {
                // An installer cancellation callback must not be able to skip process cleanup.
                try { await lifetime.CancelAsync().ConfigureAwait(false); }
                catch (AggregateException e) { System.Diagnostics.Trace.TraceWarning("Terracotta cancellation: {0}", e.InnerExceptions.Count); }
                await pending.ConfigureAwait(false);
                TerracottaConnection? active;
                bool keepRoom;
                lock (gate) {
                    active = connection;
                    keepRoom = hasRunningMinecraft && snapshot.HasActiveRoom;
                    ResetRoom();
                }
                if (active is not null) await active.ReleaseAsync(keepRoom).ConfigureAwait(false);
                done.TrySetResult();
            } catch (Exception e) { done.TrySetException(e); }
            finally { lifetime.Dispose(); }
        }
    }
}

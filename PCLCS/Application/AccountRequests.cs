// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
namespace PCLCS.Applications;

public sealed partial class LauncherSession {
    public AccountRequests Accounts { get; } = new();

    // Claim only after the handoff (or rollback) is complete. The check and the
    // claim take place in one critical section, with no UI callbacks under either lock.
    public AccountLoginPrompt? TakeAccountPrompt(ShellKind shell, long generation) {
        lock (Accounts.SyncRoot) lock (shellGate)
            return transition == null && activeShell == shell ? Accounts.TakePrompt(generation) : null;
    }

    public AccountLoginFailure? TakeAccountFailure(ShellKind shell, long generation) {
        lock (Accounts.SyncRoot) lock (shellGate)
            return transition == null && activeShell == shell ? Accounts.TakeFailure(generation) : null;
    }
}

/// <summary>Public progress never contains the request input, a challenge or a credential-bearing error.</summary>
public sealed record AccountLoginSnapshot(long Generation, long Version, AccountProvider Provider, ApplicationTaskSnapshot Task);

public sealed class AccountLoginFailure {
    [Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
    public MicrosoftLoginFailure? Network { get; }
    public string Message { get; }
    internal AccountLoginFailure(AccountProvider provider, Exception error) {
        Network = MicrosoftLoginFailure.Find(error);
        Message = Network?.Message ?? (error is MicrosoftLoginMessage ? error.Message[1..] :
            provider == AccountProvider.Microsoft ? "未能完成正版登录，请稍后重试。" : "未能完成登录，请稍后重试。");
    }
}

/// <summary>One display request. The owner continues polling, including while no window is active.</summary>
public sealed class AccountLoginPrompt {
    private readonly TaskCompletionSource<bool> response = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal AccountLoginPrompt(MicrosoftDeviceChallenge challenge) => Challenge = challenge;
    internal AccountLoginPrompt(MicrosoftAccountIssue issue) => Issue = issue;
    [Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
    public MicrosoftDeviceChallenge? Challenge { get; }
    public MicrosoftAccountIssue? Issue { get; }
    public void Answer(bool accepted) => response.TrySetResult(accepted);
    internal bool Wait(CancellationToken cancellation) => response.Task.WaitAsync(cancellation).GetAwaiter().GetResult();
    internal bool Presented;
}

/// <summary>The existing store and both frontends serialize account changes on the same transaction gate.</summary>
public sealed class AccountRequests {
    private long generation, version;
    private AccountRequest? active;
    private AccountLoginSnapshot? snapshot;
    private AccountLoginFailure? failure;
    private AccountLoginPrompt? prompt;
    public object SyncRoot { get; } = new();
    public long Generation { get { lock (SyncRoot) return generation; } }
    public bool IsBusy { get { lock (SyncRoot) return active != null; } }
    public bool HasPendingDecision { get { lock (SyncRoot) return prompt != null; } }
    public AccountLoginSnapshot? ReadSnapshot() { lock (SyncRoot) return snapshot; }

    // Subscribers request a fresh snapshot on their own thread. Only the active
    // presenter may take a prompt or failure, including after a failed handoff.
    public event Action? Updated;
    // A progress observer alone is not an interactive host.
    public event Action? PromptAvailable;
    public bool HasPresenter => PromptAvailable != null;
    private void Signal() => Notify(Updated);
    private static void Notify(Action? listeners) {
        if (listeners == null) return;
        foreach (Action listener in listeners.GetInvocationList()) {
            try { listener(); }
            catch (Exception error) { System.Diagnostics.Trace.TraceWarning("Login observer: {0}", error.GetType().Name); }
        }
    }

    /// <summary>Resolve a temporary offline identity. Settle its generation without writing a desktop profile.</summary>
    public OfflineAccount AuthorizeOffline(string playerName, Version? version, CancellationToken cancellation = default) {
        string name = playerName.Trim();
        using var attempt = Begin(new(AccountProvider.Offline, name), cancellation);
        try {
            var account = OfflineLoginPolicy.Authorize(name, version, useSavedOverride: false);
            attempt.Commit(static () => { });
            return account;
        } catch (Exception error) {
            attempt.Fail(error);
            throw;
        }
    }

    // Replacement is explicit. A delayed worker must use TryBegin with the
    // generation captured when its credentials were selected.
    public AccountRequest Begin(AccountReference account, CancellationToken cancellation = default) =>
        Start(account, cancellation, null, replace: true, selectionBound: false)!;
    public AccountRequest? TryBegin(AccountReference account, long? expectedGeneration = null, CancellationToken cancellation = default,
        bool selectionBound = false) => Start(account, cancellation, expectedGeneration, replace: false, selectionBound);

    private AccountRequest? Start(AccountReference account, CancellationToken cancellation, long? expectedGeneration, bool replace,
        bool selectionBound) {
        AccountRequest? prior;
        AccountRequest next;
        lock (SyncRoot) {
            cancellation.ThrowIfCancellationRequested();
            if (!replace && (active != null || expectedGeneration.HasValue && expectedGeneration != generation)) return null;
            prior = active;
            active = next = new(this, account, ++generation, cancellation) { SelectionBound = selectionBound };
            prompt = null;
            failure = null;
            Update(next, ApplicationTaskState.Running, 0, true);
        }
        // Cancellation callbacks may reenter the launcher. Never run them under the store lock.
        prior?.Cancel();
        next.ObserveCancellation();
        Signal();
        return next;
    }

    // User and Agent pickers are scoped to their original instance. A shell
    // replacement rehydrates that same selection and must not cancel them.
    public void InstanceSelectionChanged() {
        long observed;
        lock (SyncRoot) {
            if (active is not { SelectionBound: true }) return;
            observed = active.Generation;
        }
        RequestCancellation(observed);
    }

    public bool RequestCancellation(long observedGeneration) {
        AccountRequest request;
        lock (SyncRoot) {
            if (active == null || observedGeneration != generation || active.Finishing || active.Canceled) return false;
            request = active;
            request.CancelRequested = true;
            Update(request, ApplicationTaskState.CancellationRequested, snapshot!.Task.Progress, true);
        }
        request.Cancel();
        Signal();
        return true;
    }

    internal void ObserveCancellation(AccountRequest request) {
        lock (SyncRoot) {
            if (active != request || request.CancelRequested || request.Finishing) return;
            request.CancelRequested = true;
            Update(request, ApplicationTaskState.CancellationRequested, snapshot!.Task.Progress, true);
        }
        Signal();
    }

    public void Invalidate() => Change(() => {});
    public void Change(Action persist) => ChangeIf(() => { persist(); return true; });
    public void ChangeIf(Func<bool> persist) {
        AccountRequest? previous;
        lock (SyncRoot) {
            if (!persist()) return;
            previous = active;
            active = null;
            prompt = null;
            failure = null;
            snapshot = null;
            ++generation;
        }
        previous?.Cancel();
        Signal();
    }

    internal bool Owns(AccountRequest request, AccountReference account) {
        lock (SyncRoot) return active == request && !request.Canceled && !request.Finishing && request.Account == account;
    }

    internal void Commit(AccountRequest request, Action persist) {
        lock (SyncRoot) {
            RequireCurrent(request);
            // Even a failed transaction is never retried by a second observer.
            request.Finishing = true;
            try {
                persist();
                request.Committed = true;
            } catch (Exception error) {
                request.Fail(error);
                throw;
            }
        }
    }
    private void RequireCurrent(AccountRequest request) {
        if (active != request || request.Canceled || request.Finishing || request.Failure != null) throw new OperationCanceledException();
    }

    private void Update(AccountRequest request, ApplicationTaskState state, double progress, bool busy) =>
        snapshot = new(request.Generation, ++version, request.Account.Provider,
            new ApplicationTaskSnapshot(unchecked((int)request.Generation), "登录", state, progress, busy,
                state == ApplicationTaskState.Failed ? failure?.Network?.GetType().FullName ?? nameof(AccountLoginFailure) : null));

    internal void Progress(AccountRequest request, double value) {
        lock (SyncRoot) {
            RequireCurrent(request);
            if (!double.IsFinite(value) || value <= snapshot!.Task.Progress) return;
            Update(request, ApplicationTaskState.Running, Math.Clamp(value, 0, 1), true);
        }
        Signal();
    }

    internal bool Present(AccountRequest request, AccountLoginPrompt next) {
        lock (SyncRoot) {
            RequireCurrent(request);
            if (!HasPresenter) return false;
            prompt = next;
            Update(request, ApplicationTaskState.Running, snapshot!.Task.Progress, true);
        }
        next.Challenge?.WhenClosed(_ => Dismiss(next));
        Notify(PromptAvailable);
        return true;
    }
    internal void Dismiss(AccountLoginPrompt current) {
        lock (SyncRoot) {
            if (current != prompt) return;
            prompt = null;
        }
    }
    internal AccountLoginPrompt? TakePrompt(long observedGeneration) {
        lock (SyncRoot) {
            if (generation != observedGeneration || active is not { Canceled: false } || prompt is not { Presented: false } ||
                prompt.Challenge?.ExpiresAt <= DateTimeOffset.UtcNow) return null;
            prompt.Presented = true;
            return prompt;
        }
    }
    internal AccountLoginFailure? TakeFailure(long observedGeneration) {
        lock (SyncRoot) {
            if (generation != observedGeneration || active != null) return null;
            var result = failure;
            failure = null;
            return result;
        }
    }
    internal void Close(AccountRequest request) {
        lock (SyncRoot) {
            if (active != request) return;
            active = null;
            prompt = null;
            failure = request.Committed || request.Canceled ? null : request.Failure;
            var state = request.Committed ? ApplicationTaskState.Succeeded :
                failure == null ? ApplicationTaskState.CancellationRequested : ApplicationTaskState.Failed;
            Update(request, state, request.Committed ? 1 : snapshot!.Task.Progress, false);
        }
        Signal();
    }
}

public sealed class AccountRequest : IDisposable {
    private readonly AccountRequests owner;
    private readonly CancellationTokenSource source;
    private int disposed;
    internal bool SelectionBound { get; init; }
    internal bool CancelRequested, Finishing, Committed;
    internal bool Canceled => CancelRequested || Token.IsCancellationRequested;
    internal AccountLoginFailure? Failure;
    [Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
    public CancellationToken Token { get; }
    public long Generation { get; }
    [Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
    public AccountReference Account { get; }
    internal AccountRequest(AccountRequests owner, AccountReference account, long generation, CancellationToken token) {
        this.owner = owner;
        Account = account;
        Generation = generation;
        source = CancellationTokenSource.CreateLinkedTokenSource(token);
        Token = source.Token;
    }
    public void ReportProgress(double value) => owner.Progress(this, value);
    public void Commit(Action persist) => owner.Commit(this, persist);
    public void Fail(Exception error) {
        if (!error.IsCanceled()) Failure ??= new(Account.Provider, error);
    }
    internal bool TryPresent(MicrosoftDeviceChallenge challenge) => owner.Present(this, new(challenge));
    internal bool? Decide(MicrosoftAccountIssue issue, CancellationToken cancellation) {
        var prompt = new AccountLoginPrompt(issue);
        if (!owner.Present(this, prompt)) return null;
        try { return prompt.Wait(cancellation); }
        finally { owner.Dismiss(prompt); }
    }
    internal void ObserveCancellation() =>
        Token.UnsafeRegister(static state => {
            var request = (AccountRequest)state!;
            request.owner.ObserveCancellation(request);
        }, this);
    internal void Cancel() {
        try { source.Cancel(); }
        catch (ObjectDisposedException) { } // a superseded worker already exited
        catch (AggregateException e) { System.Diagnostics.Trace.TraceWarning("Login cancellation: {0}", e.InnerExceptions.Count); }
    }
    public void Dispose() {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        owner.Close(this);
        source.Dispose();
    }
}

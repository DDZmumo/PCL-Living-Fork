using System;
using System.Collections.Generic;
using System.Threading;
using MeloongCore;
using Microsoft.VisualBasic.CompilerServices;

namespace PCLCS.Loaders;

public interface ILegacyTaskbarWork {
    void ScheduleTaskbarWork(Action<Action> dispatch, Action work);
    void OnWorkCompletion(Action work);
}

/// <summary>Common LF state owns one set of fields; TLoader/state values are the original closed types.</summary>
public abstract class LegacyLoaderBase<TLoader, TState, TLoadingState> : ILegacyTaskbarWork, Applications.IApplicationTaskGeneration
    where TLoader : LegacyLoaderBase<TLoader, TState, TLoadingState> {
    protected LegacyLoaderBase(LegacyLoaderHost<TLoader, TState, TLoadingState> host) {
        Host = host;
        Uuid = host.NewUuid(); Name = "未命名任务 " + Uuid + "#";
        state = host.Waiting;
    }
    internal LegacyLoaderHost<TLoader, TState, TLoadingState> Host { get; }
    protected TLoader Self => (TLoader)this;
    public bool IsLoader => true;
    public int Uuid;
    public string Name;
    // Optional destination for task admission. Display names can repeat across game roots.
    public string? TaskTargetPath { get; set; }
    // Completion handlers can enqueue a delayed directory deletion. Keep this
    // separate from HasActiveWorkload: cleanup itself waits on that property.
    private int pendingTaskbarWork;
    public bool HasPendingTaskbarWork => Volatile.Read(ref pendingTaskbarWork) != 0;
    public void ScheduleTaskbarWork(Action<Action> dispatch, Action work) {
        int claimed = 0;
        Interlocked.Increment(ref pendingTaskbarWork);
        try {
            dispatch(() => {
                if (Interlocked.Exchange(ref claimed, 1) != 0) return;
                try { work(); }
                finally { Interlocked.Decrement(ref pendingTaskbarWork); }
            });
        } catch {
            if (Interlocked.Exchange(ref claimed, 1) == 0) Interlocked.Decrement(ref pendingTaskbarWork);
            throw;
        }
    }
    private Action? completion;
    // Register before starting the producer. A terminal UI event may be delayed
    // indefinitely or never reach a window that has been replaced.
    public void OnWorkCompletion(Action work) => ScheduleTaskbarWork(callback => {
        lock (LockState) {
            if (AtOrAfterFinished) throw new InvalidOperationException("任务已结束，无法追加安装提交。");
            completion += callback;
        }
    }, work);

    private void CompleteWork(TState next) {
        if (!IsState(next, Host.Finished) && !IsState(next, Host.Failed) && !IsState(next, Host.Canceled)) return;
        var batch = Interlocked.Exchange(ref completion, null);
        if (batch == null) return;
        _ = Task.Run(async () => {
            // Never wait on the producer thread or on its dispatcher. The
            // pending-work count also protects follow-up cleanup enqueued here.
            while (HasActiveWorkload != false) await Task.Delay(25).ConfigureAwait(false);
            foreach (Action callback in batch.GetInvocationList()) {
                try { callback(); }
                catch (Exception error) { Logger.Warn(error, "安装收尾失败"); }
            }
        });
    }

    public void OnTaskbarCompletion(Action<TLoader> work) => ScheduleTaskbarWork(callback => {
        void OnTerminal(TLoader loader, TState next, TState previous) {
            if (!IsState(next, Host.Finished) && !IsState(next, Host.Canceled) && !IsState(next, Host.Failed)) return;
            StateChanged -= OnTerminal;
            callback();
        }
        StateChanged += OnTerminal;
    }, () => work(Self));
    public readonly object LockState = new();
    // A waiting combo is already a distinct operation. Its first Start, or a
    // cancellation before Start, keeps the identity seen by the task manager.
    private long generation = 1;
    public long RunGeneration => Volatile.Read(ref generation);
    internal void RestartGeneration() => Interlocked.Increment(ref generation);
    public virtual bool TryCancel(long expected) {
        lock (LockState) {
            if (RunGeneration != expected || !(IsState(state, Host.Loading) || IsState(state, Host.Waiting))) return false;
            Cancel();
            return true;
        }
    }
    public TLoader? Parent;
    public TLoader? RealParent {
        get {
            try {
                TLoader? value = Parent;
                while (value is not null && value.Parent is not null) value = value.Parent;
                return value;
            } catch (Exception error) { Logger.Error(error, $"获取父加载器失败（{Name}）"); return null; }
        }
    }
    public virtual void InitParent(TLoader? Parent) => this.Parent = Parent;
    // A process-wide task (the launcher's login loader) must not retain every
    // combo that ever borrowed it. Ordinary children still use their events.
    public bool SharedAcrossCombos { get; init; }
    internal Action<TLoader, TState, TState>? ComboListener;
    internal int ComboGeneration;
    public bool HasOnStateChangedThread;
    /// <summary>Published on the producer thread. No observer or message loop is required.</summary>
    public event Action<TLoader, TState, TState>? StateChanged;
    protected abstract void ConnectThreadHandler(Action<TLoader, TState, TState> handler);
    protected abstract void RaiseStateThread(TLoader Loader, TState NewState, TState OldState);
    protected abstract void RaiseProgress(double NewProgress, double OldProgress);
    protected abstract void RaisePreviewFinishCore(TLoader Loader);
    protected abstract void ApplyFileWorkloadGuard(Func<Action, Action> Wrap);
    protected internal virtual bool RecheckComboInput(object? input, bool blocked, bool force, Func<bool> ownsRun) =>
        throw new MissingMethodException();
    // Shared tasks capture their input before checking and committing the
    // owning subscription under LockState. A detached request stops this pass.
    protected virtual LegacySharedTaskUpdate ScheduleSharedTask(object? input, bool blocked, bool force,
        Action<TLoader, TState, TState> listener) => throw new NotSupportedException();
    internal LegacySharedTaskUpdate UpdateSharedTask(object? input, bool blocked, bool force,
        Action<TLoader, TState, TState> listener) => ScheduleSharedTask(input, blocked, force, listener);
    protected virtual object? ReadTaskOutput() => throw new MissingFieldException();
    protected void RaisePreviewFinish() => RaisePreviewFinishCore(Self);
    internal void NotifyPreviewFinish() => RaisePreviewFinish();
    internal void AddThreadHandler(Action<TLoader, TState, TState> handler) => ConnectThreadHandler(handler);
    internal void GuardWorkload(Func<Action, Action> Wrap) => ApplyFileWorkloadGuard(Wrap);
    internal object? TaskOutput => ReadTaskOutput();
    internal bool IsState(TState value, TState expected) => EqualityComparer<TState>.Default.Equals(value, expected);
    internal bool AtOrAfterFinished => Convert.ToInt32(State) >= Convert.ToInt32(Host.Finished);

    // Allocate a wait gate only for operations that report launch progress.
    private object? progressGate;
    public void WaitForProgressTick(int milliseconds) {
        object gate = LazyInitializer.EnsureInitialized(ref progressGate);
        lock (gate) {
            if (IsState(state, Host.Loading)) Monitor.Wait(gate, milliseconds);
        }
    }

    private TState state;
    public TState State {
        get => state;
        set {
            if (IsState(state, value)) return;
            TState previous = state;
            if (IsState(value, Host.Finished) && Host.DebugFinishDelay()) Thread.Sleep(Host.RandomInteger(100, 2000));
            // Capture before publishing the state. A late callback from an earlier
            // launch must neither complete nor cancel a new combo.
            var listener = Volatile.Read(ref ComboListener);
            state = value;
            // Publish the new state before advancing the counter. An observer
            // seeing the new generation must never see the old terminal state.
            if (IsState(value, Host.Waiting) || IsState(value, Host.Loading) && !IsState(previous, Host.Waiting))
                RestartGeneration();
            PublishState(value, previous, listener);
        }
    }

    // Preview handlers and the debug delay may cancel or restart this task.
    // Recheck the worker when committing, then run callbacks outside LockState:
    // those callbacks can synchronously capture the next child's input.
    internal void FinishTask(Func<bool> commit, bool allowWaiting = false) {
        if (Host.DebugFinishDelay()) Thread.Sleep(Host.RandomInteger(100, 2000));
        Action<TLoader, TState, TState>? listener;
        TState previous;
        lock (LockState) {
            previous = state;
            if (!IsState(previous, Host.Loading) && !(allowWaiting && IsState(previous, Host.Waiting))) return;
            if (!commit()) return;
            listener = Volatile.Read(ref ComboListener);
            state = Host.Finished;
        }
        PublishState(Host.Finished, previous, listener);
    }
    private void PublishState(TState value, TState previous, Action<TLoader, TState, TState>? listener) {
        if (Volatile.Read(ref progressGate) is { } gate) {
            lock (gate) Monitor.PulseAll(gate);
        }
        CompleteWork(value);
        if (IsState(value, Host.Canceled)) cancellationTokenSource?.Cancel();
        Logger.Log($"加载器 {GetType().Name} {Name} 状态改变：{value}", IsState(value, Host.Failed) ? LogLevel.Error : LogLevel.Info);
        // A detached or broken observer must not stop a child transition from
        // reaching the combo scheduler, or strand a producer in Loading.
        foreach (var observer in Delegate.EnumerateInvocationList(StateChanged)) {
            try { observer(Self, value, previous); }
            catch (Exception error) { Logger.Warn(error, $"加载器 {Name} 的状态通知失败", LogBehavior.None); }
        }
        if (HasOnStateChangedThread) Host.RunInThread(() => {
            RaiseStateThread(Self, value, previous);
            if (listener != null && ReferenceEquals(listener, Volatile.Read(ref ComboListener)))
                listener(Self, value, previous);
        });
    }
    public Exception? Error { get; set; }
    public bool Block = true, Show = true, IsForceRestarting;
    private double progress = -1;
    public virtual double Progress {
        get => IsState(State, Host.Waiting) ? 0 : IsState(State, Host.Loading) ? progress == -1 ? 0 : progress : 1;
        set {
            if (progress == value) return;
            double previous = progress; progress = value;
            RaiseProgress(value, previous);
        }
    }
    public ProgressProvider CreateSyncProgressProvider(double FromPercentage = 0, double ToPercentage = 1) {
        ProgressProvider provider = new();
        provider.ProgressChanged += _ => {
            var raw = provider.GetRaw();
            Progress = FromPercentage + (raw.actual + raw.skiped) * (ToPercentage - FromPercentage);
        };
        return provider;
    }
    public double ProgressWeight { get; set; } = 1;
    public abstract void Start(object? Input = null, bool IsForceRestart = false);

    // Acquiring a file lease does not authorize reviving a pre-canceled loader.
    // Combo/task engines apply this check inside their own admission lock, then
    // release it before they ask for input. Plain workers have no input source.
    internal void CheckFileAdmission() {
        if (IsState(State, Host.Canceled)) throw new OperationCanceledException();
    }
    protected internal virtual void StartFileWorkload(object? input) {
        lock (LockState) {
            CheckFileAdmission();
            Start(input);
        }
    }
    public abstract void Cancel();
    public abstract void Failed(Exception Ex);
    /// <summary>Actual workload lifetime where supported; unknown must never be interpreted as completed cleanup.</summary>
    public virtual bool? HasActiveWorkload => null;
    private CancellationTokenSource? cancellationTokenSource;
    internal void CancelPreviousToken() {
        var previous = cancellationTokenSource;
        cancellationTokenSource = null;
        previous?.Cancel();
    }
    public CancellationToken CreateCancellationToken() {
        lock (LockState) {
            if (cancellationTokenSource is null || cancellationTokenSource.IsCancellationRequested) {
                var source = cancellationTokenSource = new CancellationTokenSource();
                source.Token.Register(() => { if (ReferenceEquals(cancellationTokenSource, source)) Cancel(); });
            }
            if (IsState(State, Host.Canceled)) cancellationTokenSource.Cancel();
            return cancellationTokenSource.Token;
        }
    }
    public const string WaitForExitTimeoutMessage = "等待加载器执行超时。";
    public void WaitForExit(object? Input = null, TLoader? LoaderToSyncProgress = null, bool IsForceRestart = false,
        CancellationToken c = default, ProgressProvider? p = null, bool StartIfNeeded = true) {
        if (StartIfNeeded) Start(Input, IsForceRestart);
        while (IsState(State, Host.Loading)) {
            if (LoaderToSyncProgress is not null) LoaderToSyncProgress.Progress = Progress;
            p?.Set(Progress); c.ThrowIfCancellationRequested(); Thread.Sleep(10);
        }
        if (IsState(State, Host.Finished)) return;
        if (IsState(State, Host.Canceled)) throw new OperationCanceledException("加载器执行已中断");
        if (Error is null) throw new Exception("未知错误！");
        throw new Exception(Error.Message, Error);
    }
    public void WaitForExitTime(int Timeout, object? Input = null, string TimeoutMessage = WaitForExitTimeoutMessage,
        object? LoaderToSyncProgress = null, bool IsForceRestart = false) {
        Start(Input, IsForceRestart);
        while (IsState(State, Host.Loading)) {
            if (LoaderToSyncProgress is not null) NewLateBinding.LateSet(LoaderToSyncProgress, null, "Progress", new object?[] { Progress }, null, null);
            Thread.Sleep(10); Timeout = checked(Timeout - 10);
            if (Timeout < 0) throw new TimeoutException(TimeoutMessage);
        }
        if (IsState(State, Host.Finished)) return;
        if (IsState(State, Host.Canceled)) throw new OperationCanceledException("加载器执行已中断");
        if (Error is null) throw new Exception("未知错误！");
        throw Error;
    }
    public override bool Equals(object? obj) => obj is TLoader other && Uuid == other.Uuid;
    // LF overrides Equals but keeps Object's identity hash; do not invent UUID hashing.
    public override int GetHashCode() => base.GetHashCode();
}

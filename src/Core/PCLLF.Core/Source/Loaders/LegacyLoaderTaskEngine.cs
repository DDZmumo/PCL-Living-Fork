using System;
using System.Threading;
using MeloongCore;
using MeloongCore.Extensions;
using Microsoft.VisualBasic.CompilerServices;

namespace PCLCS.Loaders;

public enum LegacySharedTaskUpdate { Detached, Finished, Running, Pending }

/// <summary>LF Thread-based task algorithm; actual legacy fields remain behind the constrained data interface.</summary>
public sealed class LegacyLoaderTaskEngine<TTask, TIn, TOut, TLoader, TState, TLoadingState>
    where TLoader : LegacyLoaderBase<TLoader, TState, TLoadingState>
    where TTask : TLoader, ILegacyLoaderTaskData<TTask, TIn, TOut> {
    private readonly TTask owner;
    private LegacyLoaderHost<TLoader, TState, TLoadingState> Host => owner.Host;
    public LegacyLoaderTaskEngine(TTask owner) => this.owner = owner;
    public event Action<Exception, string>? InputRejected;
    private int activeWorkloads;
    private int inputVersion;
    private bool readingInput;
    private int runningParentGeneration;
    private bool PreviousComboRun => runningParentGeneration != 0 && owner.Parent is { } parent &&
        Volatile.Read(ref parent.ComboGeneration) != runningParentGeneration;
    public bool HasActiveWorkload => owner.IsState(owner.State, Host.Loading) || Volatile.Read(ref activeWorkloads) != 0;
    private static TIn ConvertInput(object? value) => Conversions.ToGenericParameter<TIn>(value)!;
    public bool IsCanceled => IsCanceledWithThread(Thread.CurrentThread);
    public bool IsCanceledWithThread(Thread Thread) => owner.CoreLastRunningThread is null ||
        !ReferenceEquals(Thread, owner.CoreLastRunningThread) || owner.IsState(owner.State, Host.Canceled) ||
        owner.IsState(owner.State, Host.Waiting) ||
        (owner.IsState(owner.State, Host.Loading) && PreviousComboRun);
    public bool ShouldStart(ref TIn Input, bool IsForceRestart = false, bool IgnoreReloadTimeout = false) =>
        ResolveInput(ref Input, IsForceRestart, IgnoreReloadTimeout, startWithForce: null);

    // null probes only. When a combo rechecks an existing child, force is
    // forwarded to a changed run but must not invalidate a matching result.
    private bool ResolveInput(ref TIn input, bool force, bool ignoreTimeout, bool? startWithForce,
        bool fileWorkload = false, Func<bool>? ownsRun = null) {
        // Input capture can reenter Start or Cancel. Keep it outside LockState
        // and only commit the newest request (including errors).
        int version;
        var parent = owner.Parent is { AtOrAfterFinished: false } active ? active : null;
        int generation = parent is null ? 0 : Volatile.Read(ref parent.ComboGeneration);
        bool StillCurrent() {
            if (version != inputVersion) return false;
            readingInput = false;
            if (ownsRun is not null && !ownsRun()) return false;
            // The parent's cancellation sweep and next scheduler pass may both
            // still be queued, before either one has reached this child.
            return parent is null || (ReferenceEquals(owner.Parent, parent) && !parent.AtOrAfterFinished &&
                generation == Volatile.Read(ref parent.ComboGeneration));
        }
        lock (owner.LockState) {
            if (fileWorkload) owner.CheckFileAdmission();
            if (ownsRun is not null && !ownsRun()) return false;
            version = ++inputVersion;
            readingInput = true;
        }
        TIn resolved;
        try { resolved = owner.CaptureInput(input); }
        catch (Exception error) {
            lock (owner.LockState) {
                if (!StillCurrent()) return false;
                InputFailed(error);
            }
            return false;
        }
        lock (owner.LockState) {
            if (!StillCurrent()) return false;
            input = resolved;
            if (!ShouldStartResolved(resolved, force, ignoreTimeout)) return false;
            if (startWithForce is bool restart) StartResolved(resolved, restart);
            return true;
        }
    }
    private void InputFailed(Exception error) {
        bool canceled = error.IsCanceled();
        if (owner.IsState(owner.State, Host.Loading) && owner.CoreInterruptOnCancel) TriggerThreadInterrupt();
        owner.Error = canceled ? null : error;
        owner.State = canceled ? Host.Canceled : Host.Failed;
        if (canceled) return;
        string message = $"加载输入获取失败（{owner.Name}）";
        Logger.Error(error, message, LogBehavior.None);
        foreach (var observer in Delegate.EnumerateInvocationList(InputRejected)) {
            try { observer(error, message); }
            catch (Exception failure) { Logger.Warn(failure, "加载输入错误通知失败", LogBehavior.None); }
        }
    }
    private bool ShouldStartResolved(TIn Input, bool IsForceRestart, bool IgnoreReloadTimeout) {
        if (IsForceRestart) return true;
        if (owner.IsState(owner.State, Host.Loading) && PreviousComboRun) return true;
        if ((Input is null) != (owner.CoreInput is null) || (Input is not null && !Input.Equals(owner.CoreInput))) return true;
        if ((owner.IsState(owner.State, Host.Loading) || owner.IsState(owner.State, Host.Finished)) &&
            (IgnoreReloadTimeout || owner.CoreReloadTimeout == -1 || owner.CoreLastFinishedTime == 0 || checked(Host.Clock() - owner.CoreLastFinishedTime) < owner.CoreReloadTimeout)) return false;
        return true;
    }
    public bool RecheckComboInput(object? input, bool blocked, bool force, Func<bool> ownsRun) {
        TIn typed = ConvertInput(input);
        return ResolveInput(ref typed, force: false, ignoreTimeout: true,
            startWithForce: blocked ? null : force, ownsRun: ownsRun);
    }
    public void Start(object? Input = null, bool IsForceRestart = false, bool fileWorkload = false) {
        TIn typed = ConvertInput(Input);
        ResolveInput(ref typed, IsForceRestart, false, startWithForce: IsForceRestart, fileWorkload);
    }
    public LegacySharedTaskUpdate UpdateSharedTask(object? input, bool blocked, bool force, Action<TLoader, TState, TState> listener) {
        bool OwnsTask() => ReferenceEquals(Volatile.Read(ref owner.ComboListener), listener) &&
            owner.Parent is { AtOrAfterFinished: false };
        int version;
        lock (owner.LockState) {
            if (!OwnsTask()) return LegacySharedTaskUpdate.Detached;
            if (blocked && !owner.IsState(owner.State, Host.Finished) && !owner.IsState(owner.State, Host.Loading))
                return LegacySharedTaskUpdate.Pending;
            version = ++inputVersion;
            readingInput = true;
        }
        TIn typed;
        try {
            // Input capture may synchronously cancel the launch.
            // Do not call ShouldStart: its failure path also publishes Error/State.
            typed = owner.CaptureInput(ConvertInput(input));
        } catch (Exception error) {
            lock (owner.LockState) {
                if (version != inputVersion) return LegacySharedTaskUpdate.Detached;
                readingInput = false;
                if (!OwnsTask()) return LegacySharedTaskUpdate.Detached;
                InputFailed(error);
            }
            return LegacySharedTaskUpdate.Detached;
        }
        lock (owner.LockState) {
            if (version != inputVersion) return LegacySharedTaskUpdate.Detached;
            readingInput = false;
            if (!OwnsTask()) return LegacySharedTaskUpdate.Detached;
            if (!ShouldStartResolved(typed, false, true))
                return owner.IsState(owner.State, Host.Finished) ? LegacySharedTaskUpdate.Finished : LegacySharedTaskUpdate.Running;
            if (!blocked) StartResolved(typed, force);
            return LegacySharedTaskUpdate.Pending;
        }
    }
    private void StartResolved(TIn typed, bool IsForceRestart) {
        if (owner.IsState(owner.State, Host.Loading)) {
            bool superseded = PreviousComboRun;
            if (!superseded || owner.CoreInterruptOnCancel) TriggerThreadInterrupt();
            else owner.CoreLastRunningThread = null;
            if (superseded) owner.CancelPreviousToken();
        }
        runningParentGeneration = !owner.SharedAcrossCombos && owner.Parent is { } parent
            ? Volatile.Read(ref parent.ComboGeneration) : 0;
        owner.CoreInput = typed;
        owner.Error = null;
        int registered = 1;
        void ReleaseWorkload() { if (Interlocked.Exchange(ref registered, 0) != 0) Interlocked.Decrement(ref activeWorkloads); }
        Thread thread = new(() => {
            try {
                owner.IsForceRestarting = IsForceRestart;
                Logger.Trace(() => $"加载线程 {owner.Name} 已{(owner.IsForceRestarting ? "强制" : "")}启动");
                owner.CoreLoadDelegate!(owner);
                if (IsCanceled) {
                    Logger.Warn($"加载线程 {owner.Name} 已中断但线程正常运行至结束，输出被弃用（最新线程：{(owner.CoreLastRunningThread is null ? -1 : owner.CoreLastRunningThread.ManagedThreadId)}）");
                    return;
                }
                Logger.Trace(() => $"加载线程 {owner.Name} 已完成");
                owner.NotifyPreviewFinish();
                owner.FinishTask(() => {
                    if (IsCanceled) return false;
                    owner.CoreLastFinishedTime = Host.Clock();
                    return true;
                });
            } catch (Exception error) {
                if (error.IsCanceled()) {
                    Logger.Trace(error, $"加载线程 {owner.Name} 已取消，当前已完成 {Math.Round(owner.Progress * 100)}%");
                    lock (owner.LockState) {
                        if (!IsCanceled && owner.IsState(owner.State, Host.Loading)) owner.State = Host.Canceled;
                    }
                } else Failed(error);
            } finally { ReleaseWorkload(); }
        }) { Name = "L/" + owner.Name, Priority = owner.CoreThreadPriority };
        owner.CoreLastRunningThread = thread;
        Interlocked.Increment(ref activeWorkloads);
        try {
            if (owner.IsState(owner.State, Host.Loading)) owner.RestartGeneration();
            owner.State = Host.Loading;
            owner.Progress = -1;
            if (IsCanceledWithThread(thread) || owner.AtOrAfterFinished) { ReleaseWorkload(); return; }
            try { thread.Start(); }
            catch (ThreadStateException) { Thread.Sleep(500); thread.Start(); }
        } catch { if (!thread.IsAlive) ReleaseWorkload(); throw; }
    }
    public void Failed(Exception ex) {
        lock (owner.LockState) {
            if (IsCanceled || !owner.IsState(owner.State, Host.Loading)) return;
            owner.Error = ex;
            owner.CoreLastRunningThread = null;
            owner.State = Host.Failed;
        }
        Logger.Warn(ex, $"加载线程 {owner.Name} 出错，已完成 {Math.Round(owner.Progress * 100)}%");
    }
    public void Cancel() {
        lock (owner.LockState) {
            if (!readingInput && !owner.IsState(owner.State, Host.Loading)) return;
            ++inputVersion;
            readingInput = false;
            if (owner.CoreInterruptOnCancel) TriggerThreadInterrupt();
            owner.Error = null;
            owner.State = Host.Canceled;
        }
    }
    private void TriggerThreadInterrupt() {
        Thread? previous = owner.CoreLastRunningThread;
        owner.CoreLastRunningThread = null;
        if (previous is { IsAlive: true } && !ReferenceEquals(previous, Thread.CurrentThread)) {
            previous.Interrupt();
            Logger.Trace(() => $"加载线程 {owner.Name} 已中断");
        }
    }
    public void GuardFileWorkload(Func<Action, Action> Wrap) {
        Action<TTask>? work = owner.CoreLoadDelegate;
        owner.CoreInterruptOnCancel = false;
        owner.CoreLoadDelegate = current => {
            Action guarded = Wrap(() => {
                current.CreateCancellationToken().ThrowIfCancellationRequested();
                work!(current);
            });
            guarded();
        };
    }
}

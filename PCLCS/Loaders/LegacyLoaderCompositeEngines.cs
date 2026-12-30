using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using MeloongCore;

namespace PCLCS.Loaders;

public sealed class LegacyLoaderWorkerEngine<TLoader, TState, TLoadingState>
    where TLoader : LegacyLoaderBase<TLoader, TState, TLoadingState> {
    private readonly TLoader owner;
    private readonly Func<IWorker> readWorker;
    private LegacyLoaderHost<TLoader, TState, TLoadingState> Host => owner.Host;
    public LegacyLoaderWorkerEngine(TLoader owner, Func<IWorker> readWorker) { this.owner = owner; this.readWorker = readWorker; }
    public void BindInitialProgress(IWorker Worker) => Worker.Progress.ProgressChanged += raw => owner.Progress = raw.actual + raw.skiped;
    public void Start(object? Input = null, bool IsForceRestart = false) {
        lock (owner.LockState) owner.State = Host.Loading;
        Logger.Trace(() => $"Worker {owner.Name} 已启动");
        owner.IsForceRestarting = IsForceRestart;
        readWorker().Start();
    }
    public void Succeeded() {
        Logger.Trace(() => $"Worker {owner.Name} 已完成");
        long generation = owner.RunGeneration;
        owner.NotifyPreviewFinish();
        owner.FinishTask(() => owner.RunGeneration == generation);
    }
    public void Cancel() {
        lock (owner.LockState) {
            if (!owner.IsState(owner.State, Host.Loading)) return;
            owner.State = Host.Canceled;
        }
        Logger.Trace(() => $"Worker {owner.Name} 已取消，当前已完成 {Math.Round(owner.Progress * 100)}%");
        readWorker().Cancel();
    }
    public void Failed(Exception Ex) {
        lock (owner.LockState) {
            if (owner.AtOrAfterFinished) return;
            owner.State = Host.Failed;
        }
        Logger.Warn(Ex, $"Worker {owner.Name} 出错，已完成 {Math.Round(owner.Progress * 100)}%");
        owner.Error = Ex;
        readWorker().Cancel();
    }
}

public sealed class LegacyLoaderComboEngine<TCombo, TIn, TLoader, TState, TLoadingState>
    where TLoader : LegacyLoaderBase<TLoader, TState, TLoadingState>
    where TCombo : TLoader, ILegacyLoaderComboData<TLoader, TIn> {
    private readonly TCombo owner;
    private Action<TLoader, TState, TState>? subscription;
    private LegacyLoaderHost<TLoader, TState, TLoadingState> Host => owner.Host;
    public LegacyLoaderComboEngine(TCombo owner) => this.owner = owner;
    public void Initialize(string Name, IEnumerable<TLoader?> Loaders) {
        owner.CoreLoaders.Clear();
        foreach (TLoader? loader in Loaders) {
            if (loader is null) continue;
            owner.CoreLoaders.Add(loader);
            if (!loader.SharedAcrossCombos) loader.AddThreadHandler(SubTaskStateChanged);
            loader.HasOnStateChangedThread = true;
        }
        owner.InitParent(null);
        owner.Name = Name;
    }
    public void InitParent(TLoader? Parent) {
        owner.Parent = Parent;
        foreach (TLoader child in owner.CoreLoaders)
            if (!child.SharedAcrossCombos) child.InitParent(owner);
    }

    private void AttachSharedChildren() {
        foreach (TLoader child in owner.CoreLoaders) {
            if (!child.SharedAcrossCombos) continue;
            lock (child.LockState) {
                if (child.Parent is { } previous && !previous.AtOrAfterFinished)
                    throw new InvalidOperationException("共享任务已有正在运行的父任务。");
                child.Parent = owner;
                Volatile.Write(ref child.ComboListener, subscription);
                // Repeated input failures/cancellations before Loading still
                // need a fresh state transition for this subscription.
                if (child.IsState(child.State, Host.Failed) || child.IsState(child.State, Host.Canceled))
                    child.State = Host.Waiting;
            }
        }
    }

    private void ReleaseSharedChildren(Action<TLoader, TState, TState>? current, bool cancel) {
        if (current == null) return;
        foreach (TLoader child in owner.CoreLoaders) {
            if (!child.SharedAcrossCombos) continue;
            lock (child.LockState) {
                if (!ReferenceEquals(child.ComboListener, current)) continue;
                Volatile.Write(ref child.ComboListener, null);
                Interlocked.CompareExchange(ref child.Parent, null, owner);
                if (cancel) child.Cancel();
            }
        }
    }
    public double Progress {
        get {
            if (owner.IsState(owner.State, Host.Waiting)) return 0;
            if (!owner.IsState(owner.State, Host.Loading)) return 1;
            double total = 0, finished = 0;
            foreach (TLoader child in owner.CoreLoaders) {
                total += child.ProgressWeight; finished += child.ProgressWeight * child.Progress;
            }
            return total == 0 ? 0 : finished / total;
        }
        set => throw new Exception("多重加载器不支持设置进度");
    }
    public void GuardFileWorkload(Func<Action, Action> Wrap) {
        foreach (TLoader child in owner.CoreLoaders) child.GuardWorkload(Wrap);
    }
    public void Start(object? Input = null, bool IsForceRestart = false, bool fileWorkload = false) {
        Action<TLoader, TState, TState>? current;
        lock (owner.LockState) {
            if (fileWorkload) owner.CheckFileAdmission();
            owner.IsForceRestarting = IsForceRestart;
            if (owner.IsState(owner.State, Host.Loading)) return;
            owner.CoreInput = Microsoft.VisualBasic.CompilerServices.Conversions.ToGenericParameter<TIn>(Input)!;
            try {
                // Distinguish queued callbacks even in a combo with no shared children.
                subscription = new Action<TLoader, TState, TState>(SubTaskStateChanged);
                AttachSharedChildren();
                current = subscription;
                Interlocked.Increment(ref owner.ComboGeneration);
                owner.Error = null;
                owner.State = Host.Loading;
            } catch {
                ReleaseSharedChildren(subscription, false);
                subscription = null;
                throw;
            }
        }
        foreach (TLoader child in owner.CoreLoaders) {
            // A running ordinary task still owns a thread and cancellation
            // token. Let its engine retire both before replacing the run.
            if (!child.SharedAcrossCombos && child.IsState(child.State, Host.Loading)) {
                LegacyLoaderKind kind = Host.Kind(child);
                if (kind == LegacyLoaderKind.Task) continue;
                // A queued cancellation can leave a nested combo looking
                // active. Reenter its scheduler to invalidate its own children.
                if (kind == LegacyLoaderKind.Combo && owner.ComboGeneration > 1) {
                    child.State = Host.Waiting;
                    continue;
                }
            }
            if (!IsForceRestart && (child.SharedAcrossCombos ||
                (!child.IsState(child.State, Host.Failed) && !child.IsState(child.State, Host.Canceled)) ||
                Host.Kind(child) != LegacyLoaderKind.Task)) continue;
            if (!child.SharedAcrossCombos) child.State = Host.Waiting;
            else lock (child.LockState) {
                if (current == null || !ReferenceEquals(child.ComboListener, current)) return;
                child.State = Host.Waiting;
            }
        }
        try { Host.RunInThread(() => Update(current)); }
        catch (Exception error) {
            FailRun(error, current);
            throw;
        }
    }
    public void Cancel() {
        Action<TLoader, TState, TState>? current;
        lock (owner.LockState) {
            if (!owner.IsState(owner.State, Host.Loading) && !owner.IsState(owner.State, Host.Waiting)) return;
            current = subscription;
            subscription = null;
            owner.State = Host.Canceled;
        }
        // Do not leave a queued cancellation pointing at the login singleton:
        // the next caller may start it independently, without a new parent.
        ReleaseSharedChildren(current, true);
        Host.RunInThread(() => {
            if (owner.IsState(owner.State, Host.Canceled)) CancelOwnedChildren();
        });
    }
    public void Failed(Exception Ex) => FailRun(Ex);
    private void FailRun(Exception Ex, Action<TLoader, TState, TState>? expected = null) {
        Action<TLoader, TState, TState>? current;
        lock (owner.LockState) {
            if (owner.AtOrAfterFinished || expected != null && !ReferenceEquals(expected, subscription)) return;
            owner.Error = Ex;
            current = subscription;
            subscription = null;
            owner.State = Host.Failed;
        }
        ReleaseSharedChildren(current, true);
        CancelOwnedChildren();
    }
    private void CancelOwnedChildren() {
        foreach (TLoader child in owner.CoreLoaders)
            if (!child.SharedAcrossCombos) child.Cancel();
    }
    private void SubTaskStateChanged(TLoader Loader, TState NewState, TState OldState) {
        if (!owner.IsState(Loader.State, NewState) || !owner.IsState(owner.State, Host.Loading)) return;
        if (owner.IsState(NewState, Host.Loading) || owner.IsState(NewState, Host.Waiting)) return;
        if (owner.IsState(NewState, Host.Finished)) Update(Volatile.Read(ref subscription));
        else if (owner.IsState(NewState, Host.Canceled)) Cancel();
        else if (owner.IsState(NewState, Host.Failed)) Failed(new Exception(Loader.Name + "失败", Loader.Error));
    }
    private int activeUpdates;
    public bool IsUpdating => Volatile.Read(ref activeUpdates) != 0;

    private void Update(Action<TLoader, TState, TState>? current) {
        // After cancellation, a queued scheduler callback cannot start work behind a drain.
        lock (owner.LockState) {
            if (owner.AtOrAfterFinished || !ReferenceEquals(current, subscription)) return;
            Interlocked.Increment(ref activeUpdates);
        }
        try { UpdateChildren(current); }
        catch (Exception error) {
            // A synchronous child admission failure has no terminal event to
            // wake its parent. Only the scheduling generation may fail it.
            if (current != null) FailRun(error, current);
        }
        finally { Interlocked.Decrement(ref activeUpdates); }
    }

    private void UpdateChildren(Action<TLoader, TState, TState>? current) {
        bool isFinished = true, blocked = false;
        bool OwnsRun() => !owner.AtOrAfterFinished && ReferenceEquals(current, Volatile.Read(ref subscription));
        object? input = owner.CoreInput;
        foreach (TLoader child in owner.CoreLoaders) {
            if (!OwnsRun()) return;
            LegacyLoaderKind kind = Host.Kind(child);
            if (child.SharedAcrossCombos) {
                if (current == null) return;
                object? candidate = input is not null && child.GetType().GenericTypeArguments.First() == input.GetType() ? input : null;
                var result = child.UpdateSharedTask(candidate, blocked, owner.IsForceRestarting, current);
                if (result == LegacySharedTaskUpdate.Detached) return;
                if (result == LegacySharedTaskUpdate.Finished) input = child.TaskOutput;
                else isFinished = false;
                if (result == LegacySharedTaskUpdate.Running || (child.Block && !isFinished)) blocked = true;
                continue;
            }
            bool restart = false;
            if (owner.IsState(child.State, Host.Finished)) {
                if (kind == LegacyLoaderKind.Task) {
                    object? candidate = input is not null && child.GetType().GenericTypeArguments.First() == input.GetType() ? input : null;
                    if (child.RecheckComboInput(candidate, blocked, owner.IsForceRestarting, OwnsRun)) {
                        Logger.Info($"由于输入条件变更，重启已完成的加载器 {child.Name}"); restart = true;
                    } else {
                        if (!owner.IsState(child.State, Host.Finished)) return;
                        input = child.TaskOutput;
                    }
                }
                if (!restart) { if (child.Block && !isFinished) blocked = true; continue; }
            } else if (owner.IsState(child.State, Host.Loading)) {
                if (kind == LegacyLoaderKind.Task) {
                    object? candidate = input is not null && child.GetType().GenericTypeArguments.First() == input.GetType() ? input : null;
                    if (child.RecheckComboInput(candidate, blocked, owner.IsForceRestarting, OwnsRun)) {
                        Logger.Warn($"由于输入条件变更，重启进行中的加载器 {child.Name}"); restart = true;
                    }
                }
                if (!restart) { isFinished = false; blocked = true; continue; }
            }
            isFinished = false;
            if (blocked) continue;
            if (!restart && !OwnsRun()) return;
            // The reuse probe already started a changed child from the same
            // snapshot, even if the captured value was null or default(T).
            if (!restart && input is not null) {
                if (kind is LegacyLoaderKind.Task or LegacyLoaderKind.Combo)
                    child.Start(child.GetType().GenericTypeArguments.First() == input.GetType() ? input : null, owner.IsForceRestarting);
                else if (kind == LegacyLoaderKind.Worker) child.Start(IsForceRestart: owner.IsForceRestarting);
                else if (kind == LegacyLoaderKind.Download) child.Start(Host.IsDownloadInput(input) ? input : null, owner.IsForceRestarting);
                else throw new Exception("未知的加载器类型（" + child.GetType().Name + "）");
            } else if (!restart) child.Start(IsForceRestart: owner.IsForceRestarting);
            if (owner.AtOrAfterFinished) {
                child.Cancel();
                return;
            }
            if (owner.IsState(child.State, Host.Canceled) || owner.IsState(child.State, Host.Failed)) return;
            if (child.Block) blocked = true;
        }
        if (isFinished && !owner.AtOrAfterFinished && ReferenceEquals(current, Volatile.Read(ref subscription))) {
            owner.NotifyPreviewFinish();
            owner.FinishTask(() => {
                if (!ReferenceEquals(current, subscription)) return false;
                ReleaseSharedChildren(subscription, false);
                subscription = null;
                return true;
            });
        }
    }
    public List<TLoader> GetLoaderList(bool RequireShow = true) {
        List<TLoader> list = new(); AppendLoaderList(owner, ref list, RequireShow); return list;
    }
    public void GetLoaderList(ref List<TLoader> List, bool RequireShow = true) => AppendLoaderList(owner, ref List, RequireShow);
    public void AppendLoaderList(object Loader, ref List<TLoader> List, bool RequireShow = true) =>
        LegacyLoaderLists.Append(Loader, ref List, RequireShow, Host.Kind);
}

public static class LegacyLoaderLists {
    // Keep the public legacy Object input's genuine VB late member access.
    public static void Append<TLoader>(object Loader, ref List<TLoader> List, bool RequireShow,
        Func<object, LegacyLoaderKind> Kind) {
        var children = (System.Collections.IEnumerable)Microsoft.VisualBasic.CompilerServices.NewLateBinding.LateGet(
            Loader, null, "Loaders", Array.Empty<object>(), null, null, null)!;
        foreach (object child in children) {
            bool show = Microsoft.VisualBasic.CompilerServices.Conversions.ToBoolean(
                Microsoft.VisualBasic.CompilerServices.NewLateBinding.LateGet(child, null, "Show", Array.Empty<object>(), null, null, null));
            if (show || !RequireShow) List.Add(Microsoft.VisualBasic.CompilerServices.Conversions.ToGenericParameter<TLoader>(child));
            // LF deliberately restores the default RequireShow for recursive combinations.
            if (Kind(child) == LegacyLoaderKind.Combo) Append(child, ref List, true, Kind);
        }
    }
}

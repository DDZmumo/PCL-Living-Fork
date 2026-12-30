using System;
using System.Collections.Generic;
using System.Threading;

namespace PCL;

internal interface IMmcTaskOperation {
    bool DecisionStarted { get; }
    bool CancellationRequested { get; }
    bool ProducerCompleted { get; }
}

internal static class MmcOperationLoaders {
    internal static bool HasBlockingCommit => LauncherApplicationServices.Session.Tasks.HasBlockingCommit;
}
// Original LF host integration; repository LICENCE applies.
internal sealed class MmcOperationCancellationFence {
    private readonly object gate = new();
    private readonly CancellationTokenSource source = new();
    private readonly CancellationToken token;
    private Action released, abandon;
    private int workersRemaining;
    private IDisposable commit;
    private volatile bool finishing, completed;
    private bool workerScheduled;
    public MmcOperationCancellationFence(Action onReleased = null) : this(onReleased, 1) { }
    internal MmcOperationCancellationFence(Action onReleased, int workerCount) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workerCount);
        token = source.Token;
        released = onReleased;
        workersRemaining = workerCount;
    }
    public CancellationToken Token => token;
    internal bool IsCompleted => completed;
    internal bool DecisionStarted => finishing;
    public void Cancel(Action standardCancel) => CancelCore(standardCancel, null, 0);
    internal bool TryCancel(ModLoader.LoaderBase root, long generation, Action standardCancel) =>
        CancelCore(standardCancel, root, generation);

    private bool CancelCore(Action standardCancel, ModLoader.LoaderBase root, long generation) {
        Action release = null;
        try {
            lock (gate) {
                if (finishing) return false;
                // A task manager command must report actual acceptance. The old
                // scheduler also calls Cancel after the worker has already returned.
                if (root != null) {
                    if (completed || token.IsCancellationRequested) return false;
                    lock (root.LockState) {
                        if (root.RunGeneration != generation ||
                            root.State is not (ModBase.LoadState.Loading or ModBase.LoadState.Waiting)) return false;
                        Request();
                    }
                } else if (completed) {
                    standardCancel();
                    return false;
                } else Request();
                return true;
            }
        } finally { release?.Invoke(); }

        void Request() {
            try { source.Cancel(); }
            finally {
                try { standardCancel(); }
                finally { if (!workerScheduled) release = CompleteUnderGate(); }
            }
        }
    }
    public void EnterDecision(CancellationToken token) {
        lock (gate) {
            token.ThrowIfCancellationRequested();
            if (completed) throw new InvalidOperationException("任务已结束，无法提交文件操作。");
            if (finishing) return;
            commit = LauncherApplicationServices.Session.Tasks.EnterCommit();
            finishing = true;
        }
    }
    internal bool ScheduleWorker(Action start,Func<Thread> actualThread) {
        Action release=null;
        try {lock(gate){
            if(completed||workerScheduled||token.IsCancellationRequested)return false;
            workerScheduled=true;
            try {start();}
            finally {
                var thread=actualThread();
                // No real Thread.Start means no producer can later enter this operation. Once
                // a thread is scheduled, cancellation waits for ExecuteWorker's real finally.
                if(thread is null||(thread.ThreadState&System.Threading.ThreadState.Unstarted)!=0)release=CompleteUnderGate();
            }
            return true;
        }}finally{release?.Invoke();}
    }
    internal void ExecuteWorker(Action work) {
        bool succeeded = false;
        try { token.ThrowIfCancellationRequested(); work(); succeeded = true; }
        finally {
            Action release = null;
            lock (gate) {
                workerScheduled = false;
                workersRemaining--;
                if (!succeeded || workersRemaining == 0 || token.IsCancellationRequested)
                    release = CompleteUnderGate();
            }
            release?.Invoke();
        }
    }
    internal void AttachRoot(Action cancel) {
        lock (gate) if (!completed) abandon = cancel;
    }

    public void AbandonUnstarted() {
        // Registration may succeed just before a host error stops Start.
        // Cancel the waiting root as well as its token, or it would remain
        // permanently visible and keep its session reservation.
        Action cancel;
        lock (gate) cancel = abandon;
        if (cancel != null) cancel();
        else Cancel(() => {});
    }
    private Action CompleteUnderGate(){
        if(completed)return null;
        abandon = null;
        completed = true;
        commit?.Dispose();
        commit = null;
        source.Dispose();var callback=released;released=null;return callback;
    }
}

// The original scheduler reads concrete generic input types. Preserve that contract.
internal sealed class MmcOperationWorker<TIn, TOut> : ModLoader.LoaderTask<TIn, TOut> {
    private readonly MmcOperationCancellationFence fence;
    internal bool OperationCompleted=>fence.IsCompleted;
    internal MmcOperationWorker(MmcOperationCancellationFence fence,string name,Action<ModLoader.LoaderTask<TIn,TOut>> work)
        :base(name,task=>fence.ExecuteWorker(()=>work(task))){this.fence=fence;}
    public override void Start(object input=null,bool IsForceRestart=false){
        if(!fence.ScheduleWorker(()=>base.Start(input,IsForceRestart),()=>LastRunningThread)&&State==ModBase.LoadState.Waiting)State=ModBase.LoadState.Canceled;
    }
    public override void Cancel() => fence.Cancel(() => base.Cancel());
}
internal sealed class MmcOperationCombo<TIn> : ModLoader.LoaderCombo<TIn>, IMmcTaskOperation {
    private readonly MmcOperationCancellationFence fence;
    public MmcOperationCombo(MmcOperationCancellationFence fence, string name, IEnumerable<ModLoader.LoaderBase> children)
        : base(name, children) {
        this.fence = fence;
        fence.AttachRoot(Cancel);
    }

    public bool DecisionStarted => fence.DecisionStarted;
    public bool CancellationRequested => fence.Token.IsCancellationRequested;
    public bool ProducerCompleted => fence.IsCompleted;
    public override bool TryCancel(long generation) => fence.TryCancel(this, generation, () => base.Cancel());
    public override void Cancel() => fence.Cancel(() => base.Cancel());
}

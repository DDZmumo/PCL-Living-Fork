// SPDX-License-Identifier: MPL-2.0
using System.Runtime.CompilerServices;
using PCLCS.Applications;

internal static class TaskHandoverTests {
    internal static IEnumerable<(string Name, Action Run)> Cases() {
        yield return ("two unrelated producer types share progress, stages, network totals and only accepted cancellation", SharedRows);
        yield return ("dismissing a settled failure from the other shell cannot revive it or remove another row", Dismissal);
        yield return ("commit leases block exit in the observing session, with idempotent independent release", CommitLifetimes);
        yield return ("subscription replay precedes concurrent updates and disposal drops queued work", Replay);
        yield return ("forty presentation lifetimes and retained diagnostics do not pin listeners or producers", Lifetimes);
        yield return ("a delayed terminal sample cannot settle an automatically restarted operation", RestartWhileSampling);
    }

    private static void Check(bool condition, string message) {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class FirstProducer {
        public int Calls;
        public string Detail = "unpacking";
        public bool CanCancel;
        public bool Busy = true;
        public bool Show = true;
        public ApplicationTaskSnapshot Read() => new(7, "same", Calls == 0
            ? ApplicationTaskState.Running : ApplicationTaskState.CancellationRequested, .5, Busy,
            show: Show, cancellationAllowed: CanCancel && Calls == 0);
    }
    private sealed class SecondProducer : IApplicationTaskGeneration {
        public long Generation = 1;
        public long RunGeneration => Volatile.Read(ref Generation);
        public double Progress = .25;
        public bool Failed;
        public bool Busy = true;
        public ApplicationTaskSnapshot Read() => new(7, "same", Failed
            ? ApplicationTaskState.Failed : Busy ? ApplicationTaskState.Running : ApplicationTaskState.Succeeded,
            Progress, Busy);
        public bool TryCancel(long generation) => throw new InvalidOperationException("A command targeted the wrong job");
    }

    private static void SharedRows() {
        var session = new LauncherSession();
        var registry = session.Tasks;
        var first = new TaskApplicationService<FirstProducer>(x => x.Read(), x => Interlocked.Increment(ref x.Calls),
            () => registry, (job, _) => new([new("phase", TaskStageState.Running, .25, job.Detail)], TaskStageKind.MmcImport),
            () => new(40, 2, false, 2, 3));
        var second = new TaskApplicationService<SecondProducer>(x => x.Read(), _ => throw new InvalidOperationException(),
            () => registry, network: () => new(60, 4, true, 3, 8));
        var a = new FirstProducer();
        var b = new SecondProducer();
        var hidden = new FirstProducer { Show = false };
        first.RuntimeTasks.Add(a);
        var owner = first.Track(a);
        var other = second.Track(b);
        first.Track(hidden);
        var rows = second.ReadRows();
        Check(first.ReadRows().Count == 2 && rows.Count == 2 && rows[0].OperationId == other.OperationId &&
            rows[1].OperationId == owner.OperationId && first.GetTasks().Count == 3, "Hidden, local or same-number rows duplicated");
        Check(first.ReadProgress(true) == .375 && second.ReadProgress(false) == 1.25 / 3,
            "Task manager progress included the hidden row, or Windows progress excluded it");
        Check(first.ReadNetwork() == new TaskNetworkSample(100, 6, true, 5, 11) && second.ReadNetwork() == first.ReadNetwork(),
            "Per-source network rates were double counted or omitted");
        Check(!rows[1].Snapshot.CanCancel && !owner.RequestCancellation(true) && a.Calls == 0,
            "A producer rejected cancellation but its decision was ignored");
        var revisions = new ConcurrentQueue<TaskUpdate>();
        using var listener = registry.Subscribe(update => {
            if (update.OperationId == owner.OperationId) revisions.Enqueue(update);
        }, replay: true);
        a.Detail = "sealing";
        registry.Refresh();
        registry.Refresh();
        Check(SpinWait.SpinUntil(() => revisions.Count >= 2, 5000) && revisions.Count == 2 &&
            revisions.Last().Details?.Stages.Single().Detail == "sealing",
            "Stage-only progress was lost or the same update was delivered twice");
        first.Retire(a);
        first.RuntimeTasks.Clear();
        a.CanCancel = true;
        var remote = second.GetTasks().Single(handle => handle.OperationId == owner.OperationId);
        Check(remote.RequestCancellation() && !owner.RequestCancellation() && a.Calls == 1, "Cross-shell cancellation not forwarded exactly once");
        var draining = second.ReadRows().Single(row => row.OperationId == owner.OperationId);
        Check(!draining.Snapshot.IsSettled && draining.Snapshot.State == ApplicationTaskState.CancellationRequested,
            "Canceled job disappeared before its workload drained");
        a.Busy = false;
        Check(second.ReadRows().Single().OperationId == other.OperationId &&
            !registry.HasVisibleWork(except: other.OperationId), "Retired job or hidden job counted as visible work");
        b.Busy = false;
        hidden.Busy = false;
        hidden.Calls = 1;
        Check(registry.GetTasks().Count == 0 && !registry.HasVisibleRows, "Settlement left an active operation");
    }

    private static void Dismissal() {
        var registry = new LauncherTaskRegistry();
        var owner = new TaskApplicationService<SecondProducer>(job => job.Read(), _ => {}, () => registry);
        var other = new TaskApplicationService<FirstProducer>(job => job.Read(), _ => {}, () => registry);
        var first = new SecondProducer { Failed = true, Busy = false };
        var second = new SecondProducer { Failed = true, Busy = false };
        owner.RuntimeTasks.Add(first);
        owner.RuntimeTasks.Add(second);
        var failed = owner.Track(first);
        var preserved = owner.Track(second);
        Check(other.ReadRows().Count == 2 && other.DismissFailure(failed.OperationId), "Cross-shell dismissal failed");
        Check(owner.ReadRows().Single().OperationId == preserved.OperationId, "Old native row resurrected a dismissed failure");
        owner.Retire(first);
        Check(!other.DismissFailure(failed.OperationId) && owner.DismissFailure(preserved.OperationId) &&
            owner.ReadRows().Count == 0 && !owner.HasVisibleRows && !registry.HasVisibleRows, "Same-number rows were merged or retirement replayed a failure");
    }

    private static void CommitLifetimes() {
        var session = new LauncherSession();
        var other = new LauncherSession();
        using var first = session.Tasks.EnterCommit();
        using var second = session.Tasks.EnterCommit();
        Check(!other.Tasks.HasBlockingCommit && session.Tasks.HasBlockingCommit, "Commit leaked into an unrelated host");
        Parallel.For(0, 20, _ => first.Dispose());
        Check(session.Tasks.HasBlockingCommit && !session.TryBeginCleanup(),
            "Repeated disposal released another commit or admitted cleanup before publication");
        second.Dispose();
        Check(!session.Tasks.HasBlockingCommit && session.TryBeginCleanup(), "Last commit never released the exit block");
        session.EndCleanup();
    }

    private static void Replay() {
        var registry = new LauncherTaskRegistry();
        var service = new TaskApplicationService<SecondProducer>(x => x.Read(), _ => {}, () => registry);
        var job = new SecondProducer();
        service.Track(job);
        var seen = new ConcurrentQueue<TaskUpdate>();
        using ManualResetEventSlim entered = new(), release = new();
        var subscribe = Task.Run(() => registry.Subscribe(update => {
            seen.Enqueue(update);
            if (seen.Count != 1) return;
            entered.Set();
            release.Wait(5000);
        }, replay: true));
        try {
            Check(entered.Wait(5000), "Current task was not replayed");
            job.Progress = .75;
            registry.Refresh();
            Check(seen.Count == 1, "A live update overtook the snapshot callback");
        } finally { release.Set(); }
        using var subscription = subscribe.GetAwaiter().GetResult();
        Check(seen.Count == 2 && seen.First().Revision < seen.Last().Revision &&
            seen.Last().Snapshot.Progress == .75, "Replay omitted or reordered current progress");

        int messages = 0;
        using var disposed = new ManualResetEventSlim();
        IDisposable? retiring = null;
        retiring = registry.Subscribe(_ => {
            Interlocked.Increment(ref messages);
            job.Progress = .85;
            registry.Refresh(); // A second notification is queued on the current listener.
            retiring!.Dispose();
            disposed.Set();
        });
        job.Progress = .8;
        registry.Refresh();
        Check(disposed.Wait(5000) && messages == 1, "Disposed callback was re-entered or received pending notifications");
        job.Busy = false;
        registry.Refresh();
        Check(SpinWait.SpinUntil(() => seen.Last().Snapshot.IsSettled, 5000) && messages == 1,
            "Retirement lost the live observer or kept the old one");
    }

    private sealed class Page {
        public int Updates;
        public void Receive(TaskUpdate _) => Updates++;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference ReplacePage(LauncherTaskRegistry registry) {
        var page = new Page();
        using var registration = registry.Subscribe(page.Receive, replay: true);
        Check(page.Updates == 1, "New view did not receive exactly one current value");
        return new(page);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference, Guid) Fail(LauncherTaskRegistry registry) {
        var service = new TaskApplicationService<SecondProducer>(x => x.Read(), _ => {}, () => registry,
            (_, _) => new([], error: "copyable diagnostic"));
        var producer = new SecondProducer();
        var handle = service.Track(producer);
        // A quick failure can beat both native retirement and the handoff.
        producer.Failed = true;
        registry.Refresh();
        Check(!registry.DismissFailure(handle.OperationId) && !registry.GetUpdates().Single().Snapshot.IsSettled,
            "A failure was dismissible before producer cleanup");
        producer.Busy = false;
        registry.Refresh();
        Check(registry.GetUpdates().SingleOrDefault()?.OperationId == handle.OperationId,
            "The failure vanished before the native row could retire");
        service.Retire(producer);
        return (new(producer), handle.OperationId);
    }

    private static void Lifetimes() {
        var registry = new LauncherTaskRegistry();
        var (producer, operation) = Fail(registry);
        WeakReference[] refs = Enumerable.Range(0, 40).Select(_ => ReplacePage(registry)).ToArray();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Check(registry.SubscriberCount == 0 && !producer.IsAlive && refs.All(reference => !reference.IsAlive),
            "A diagnostic or subscription pinned a retired object");
        var failed = registry.GetUpdates().Single();
        Check(failed.Details?.Error == "copyable diagnostic" && failed.IsVisible && registry.GetTasks().Count == 0 &&
            !registry.HasVisibleWork() && registry.HasVisibleRows, "Failed history incorrectly represents active work");
        Check(registry.DismissFailure(operation) && !registry.DismissFailure(operation) &&
            registry.GetUpdates().Count == 0 && !registry.HasVisibleRows, "Failure was resurrected or dismissed twice");
    }

    private static void RestartWhileSampling() {
        var registry = new LauncherTaskRegistry();
        var job = new SecondProducer();
        int delayedThread = 0;
        using ManualResetEventSlim captured = new(), release = new();
        var service = new TaskApplicationService<SecondProducer>(x => {
            if (Environment.CurrentManagedThreadId != Volatile.Read(ref delayedThread)) return x.Read();
            captured.Set();
            release.Wait(5000);
            return new(7, "same", ApplicationTaskState.Succeeded, 1, false);
        }, _ => {}, () => registry);
        var old = service.Track(job);
        var reader = Task.Run(() => {
            Volatile.Write(ref delayedThread, Environment.CurrentManagedThreadId);
            try { registry.Refresh(); }
            finally { Volatile.Write(ref delayedThread, 0); }
        });
        try {
            Check(captured.Wait(5000), "Previous producer sample was not captured");
            Interlocked.Increment(ref job.Generation);
        } finally { release.Set(); }
        reader.GetAwaiter().GetResult();
        var current = registry.GetTasks().Single();
        Check(current.OperationId != old.OperationId && service.ReadRows().Single().OperationId == current.OperationId,
            "The old terminal sample retired the new producer");
        job.Busy = false;
        registry.Refresh();
    }
}

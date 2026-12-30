// SPDX-License-Identifier: MPL-2.0
using PCLCS;
using PCLCS.Applications;

internal static class LauncherSessionTests {
    internal static IEnumerable<(string Name, Action Run)> Cases() {
        foreach (var test in SessionSelectionTests.Cases()) yield return test;
        foreach (var test in MultiplayerSessionTests.Cases()) yield return test;
        yield return ("session operation sets acquire all paths atomically, including shared roots and global cleanup", Reservations);
        yield return ("session keeps rollback leases through exceptions and rejects stale completion", WorkerLifetime);
        yield return ("session generations deduplicate cancellation and detach retiring subscribers without canceling work", Tasks);
        yield return ("a delayed task sample cannot overwrite newer progress or settle another generation", OverlappingSamples);
        yield return ("observing a restarted active job from a second shell preserves its installation reservation", Handover);
        foreach (var test in TaskHandoverTests.Cases()) yield return test;
        yield return ("early launch cancellation, real game lifetime and duplicate exit protect the right directory", ProcessLifetime);
        yield return ("launch admission remains atomic on workers without a synchronization context", Admission);
    }

    private static void Check(bool result, string message) {
        if (!result) throw new InvalidOperationException(message);
    }

    private static void Reservations() {
        var session = new LauncherSession();
        var locks = session.Instances;
        using var root = new TemporaryRoot();
        string a = root.Create("一 号"), b = root.Create("other"), shared = root.Create("shared");
        using var launch = locks.TryReserve(InstanceOperation.Launch, a, shared)!;
        Check(launch is not null && locks.IsLocked(a), "missing launch lease");
        Check(locks.TryReserve(InstanceOperation.Restore, b, shared) == null, "shared save admitted");
        Check(!locks.IsLocked(b), "partial group retained");
        using var independent = locks.TryReserve(InstanceOperation.Install, b)!;
        Check(independent != null && !session.TryBeginCleanup(), "global cleanup overlapped independent work");
        Check(!locks.TryAcquire(new RedoableWorker(() => {}), Path.Combine(a, ".")), "path alias bypassed lock");
        var child = new RedoableWorker(() => {});
        Check(locks.TryAcquireGroup(child, true, [a], launch), "authorized dependency repair refused");
        Check(!locks.TryAcquireGroup(child, true, [b], launch), "repair escaped launch scope");
        locks.Release(child, a);
        Check(locks.IsLocked(a), "child released its parent");
        independent!.Dispose();
        launch!.Dispose();
        Check(session.TryBeginCleanup() && !session.TryBeginCleanup(), "cleanup admission not exclusive");
        Check(!locks.TryAcquireSnapshot(child, a) && locks.TryReserve(InstanceOperation.Launch, b) == null, "cleanup lost exclusivity");
        session.EndCleanup();
        Parallel.For(0, 40, _ => {
            using var race = locks.TryReserve(InstanceOperation.Restore, a, b);
            if (race != null && locks.TryReserve(InstanceOperation.Launch, b, a) != null)
                throw new InvalidOperationException("conflicting operations overlapped");
        });
        Check(!locks.IsAnyLocked, "lease leaked");
    }

    private static void WorkerLifetime() {
        var locks = new LauncherSession().Instances;
        using var root = new TemporaryRoot();
        string path = root.Create("data"), saved = root.Create("saved");
        using ManualResetEventSlim entered = new(), release = new(), done = new();
        var worker = new RedoableWorker(() => {
            try { throw new IOException("rollback"); }
            finally { entered.Set(); release.Wait(5000); }
        });
        Check(locks.TryStart(worker, false, [path, saved], done.Set), "start failed");
        try {
            Check(entered.Wait(5000), "worker did not run");
            worker.Cancel(); worker.Cancel();
            Check(locks.IsLocked(saved) && !locks.BlocksNavigation(saved), "early unlock");
        } finally { release.Set(); }
        Check(done.Wait(5000) && !locks.IsAnyLocked, "rollback did not release");
        try {
            locks.TryStart(worker, true, [path, saved], () => {}, () => throw new IOException("start failure"));
            throw new Exception("start failure swallowed");
        } catch (IOException) { }
        Check(!locks.IsAnyLocked, "failed start leaked reservations");
        using var old = locks.TryReserve(InstanceOperation.Install, path)!;
        old.Dispose();
        using var current = locks.TryReserve(InstanceOperation.Install, path)!;
        old.Dispose();
        Check(locks.IsLocked(path), "stale release removed current generation");
    }

    private static void Tasks() {
        var session = new LauncherSession();
        var job = new Job();
        var first = new TaskApplicationService<Job>(j => j.Read(), j => j.Cancel(), () => session.Tasks);
        var next = new TaskApplicationService<Job>(j => j.Read(), j => j.Cancel(), () => session.Tasks);
        int received = 0;
        using var listener = session.Tasks.Subscribe(_ => Interlocked.Increment(ref received));
        var original = first.Track(job);
        var replay = next.Track(job);
        Check(original.OperationId == replay.OperationId && next.GetTasks().Count == 1, "duplicate registration");
        listener.Dispose();
        int before = received;
        Parallel.For(0, 50, i => (i % 2 == 0 ? original : replay).RequestCancellation());
        Check(job.Cancels == 1 && received == before, "duplicate cancel or stale subscriber");
        job.State = ApplicationTaskState.CancellationRequested;
        Check(!session.TryBeginCleanup() && next.GetTasks().Count == 1, "dismissal released workload");
        job.Active = false;
        session.Tasks.Refresh();
        Check(session.TryBeginCleanup(), "settled task retained");
        session.EndCleanup();
        job.Generation++;
        job.Active = true;
        job.State = ApplicationTaskState.Running;
        var restarted = first.Track(job);
        Check(!original.RequestCancellation() && restarted.OperationId != original.OperationId &&
            restarted.RequestCancellation() && job.Cancels == 2, "restart retained old cancellation authority");
        job.Active = false;
        job.State = ApplicationTaskState.Succeeded;
        session.Tasks.Refresh();
        Check(session.Tasks.GetTasks().Count == 0, "settled registration retained");
    }

    private static void OverlappingSamples() {
        var session = new LauncherSession();
        var job = new Job();
        using ManualResetEventSlim entered = new(), release = new();
        var seen = new ConcurrentQueue<double>();
        int staleThread = 0;
        var service = new TaskApplicationService<Job>(value => {
            if (Environment.CurrentManagedThreadId != Volatile.Read(ref staleThread)) return value.Read();
            entered.Set();
            if (!release.Wait(5000)) throw new TimeoutException("Delayed progress sample was not released");
            return new(5, "work", ApplicationTaskState.Running, .2, true);
        }, value => value.Cancel(), () => session.Tasks);
        service.Track(job);
        using var listener = session.Tasks.Subscribe(update => seen.Enqueue(update.Snapshot.Progress));
        var delayed = Task.Run(() => {
            Volatile.Write(ref staleThread, Environment.CurrentManagedThreadId);
            try { session.Tasks.Refresh(); }
            finally { Volatile.Write(ref staleThread, 0); }
        });
        try {
            Check(entered.Wait(5000), "Delayed sample was not taken");
            job.Progress = .9;
            session.Tasks.Refresh();
        } finally { release.Set(); }
        delayed.GetAwaiter().GetResult();
        Check(SpinWait.SpinUntil(() => !seen.IsEmpty, 5000) && seen.SequenceEqual([.9]),
            "Late sample replaced a newer observation");
        job.State = ApplicationTaskState.Succeeded;
        job.Active = false;
        session.Tasks.Refresh();
    }

    private static void Handover() {
        using var root = new TemporaryRoot();
        string target = root.Create("switch");
        var session = new LauncherSession();
        var job = new Job();
        var owner = new TaskApplicationService<Job>(value => value.Read(), value => value.Cancel(), () => session.Tasks);
        var targetView = new TaskApplicationService<Job>(value => value.Read(), value => value.Cancel(), () => session.Tasks);
        session.StartInstallation(owner, job, target, () => { });
        var old = owner.Observe(job);
        job.Generation++;
        var current = targetView.Observe(job);
        Check(!old.RequestCancellation() && old.OperationId != current.OperationId, "Retired button reached the new generation");
        Check(session.Tasks.GetTasks().SingleOrDefault() == current && session.Instances.IsLocked(target),
            "Observe detached the active producer or released a live installation");
        job.State = ApplicationTaskState.Succeeded;
        session.Tasks.Refresh();
        Check(session.Instances.IsLocked(target), "Finishing UI state released a working producer");
        job.Active = false;
        session.Tasks.Refresh();
        Check(!session.Instances.IsLocked(target), "The replacement generation leaked the installation lease");
    }

    private sealed class Job : IApplicationTaskGeneration {
        internal long Generation = 1;
        internal int Cancels;
        internal double Progress = .4;
        internal bool Active = true;
        internal ApplicationTaskState State = ApplicationTaskState.Running;
        public long RunGeneration => Generation;
        public bool TryCancel(long generation) {
            if (Generation != generation) return false;
            Cancel();
            return true;
        }
        internal void Cancel() => Interlocked.Increment(ref Cancels);
        internal ApplicationTaskSnapshot Read() => new(5, "work", State, Progress, Active);
    }

    private static void ProcessLifetime() {
        var session = new LauncherSession();
        var events = new List<GameProcessSnapshot>();
        session.GameChanged += events.Add;
        using var root = new TemporaryRoot();
        var target = new LaunchLocation(root.Create("version"), root.Create("game"));
        var first = session.TryBeginLaunch(target)!;
        int cancels = 0;
        Check(first.RequestCancellation() && !first.RequestCancellation(), "duplicate cancel accepted");
        first.ArmCancellation(() => cancels++);
        first.EndLaunch();
        Check(cancels == 1 && first.Settled.IsCompleted && events.Count == 0, "unarmed cancel lost");
        var launch = session.TryBeginLaunch(target)!;
        launch.Created(23);
        launch.Ready();
        launch.EndLaunch();
        Check(!launch.Settled.IsCompleted && session.Launching is null && session.Games.Single().Ready &&
            session.Instances.TryReserve(InstanceOperation.Restore, target.Game) == null, "game released on launch completion");
        var other = session.TryBeginLaunch(new(root.Create("other"), root.Create("saves")))!;
        other.Created(27);
        other.EndLaunch();
        Check(session.Games.Count == 2, "lost a live game");
        launch.Exited(17);
        launch.Exited(0);
        Check(events.Count == 4 && events.Last().ExitCode == 17 && launch.Settled.IsCompleted &&
            !session.Instances.IsLocked(target.Game) && session.Games.Count == 1, "duplicate exit or missing release");
        other.Exited(0);
        Check(!session.Instances.IsAnyLocked && session.Games.Count == 0, "last exit retained locks");
    }

    private static void Admission() {
        using ManualResetEventSlim entered = new(), release = new();
        int starts = 0;
        var service = new LaunchApplicationService<object, object, object, object, object>(new() {
            IsActive = () => false, ReportBusy = () => {}, ResolveTarget = _ => new(),
            Start = _ => { Interlocked.Increment(ref starts); entered.Set(); return release.Wait(5000); }
        });
        var first = Task.Run(() => service.Start());
        try {
            Check(entered.Wait(5000), "admission needs a UI thread");
            Check(!service.Start() && starts == 1, "overlapping launch");
        } finally { release.Set(); }
        Check(first.GetAwaiter().GetResult(), "lost admission");
    }

    private sealed class TemporaryRoot : IDisposable {
        private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("lf-session-");
        public string Create(string name) => root.CreateSubdirectory(name).FullName;
        public void Dispose() => root.Delete(true);
    }
}

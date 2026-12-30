// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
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
        yield return ("a canceled admission never starts the owned child or publishes its PID", CanceledBeforeStart);
        if (OperatingSystem.IsWindows()) {
            yield return ("headless cancellation stops an inherited-pipe successor after the relay exits", () => Relay(true));
            yield return ("headless launch retains both roots after pipe EOF and reports the successor exit code", () => Relay(false));
            yield return ("a delayed JVM behind a non-Java relay reports readiness and its own crash code", () => Relay(true, delayed: true));
        } else if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            yield return ("headless cancellation interrupts inherited Unix pipes without signaling an unverified orphan", UnixPipes);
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

    private static void CanceledBeforeStart() {
        using var root = new TemporaryRoot();
        var session = new LauncherSession();
        int events = 0;
        session.GameChanged += _ => events++;
        var launch = session.TryBeginLaunch(new(root.Create("version"), root.Create("game")))!;
        var start = Program.CreateChildStartInfo(["--launch-boundary-child", "0", "must not run"]);
        start.WorkingDirectory = launch.Target.Game;
        Check(launch.RequestCancellation(), "early cancel was refused");
        try {
            GameProcessRunner.RunAsync(launch, start, default).GetAwaiter().GetResult();
            throw new Exception("pre-canceled launch returned success");
        } catch (OperationCanceledException) { }
        Check(events == 0 && !File.Exists(Path.Combine(start.WorkingDirectory, "args")) &&
            launch.Settled.IsCompleted && !session.Instances.IsAnyLocked, "canceled launch created a child or retained its lease");
    }

    private static bool EntryExited(int pid) {
        try { using var entry = Process.GetProcessById(pid); return entry.HasExited; }
        catch (ArgumentException) { return true; }
    }

    private static void Relay(bool inheritPipes, bool delayed = false) {
        using var root = new TemporaryRoot();
        var session = new LauncherSession();
        var events = new ConcurrentQueue<GameProcessSnapshot>();
        session.GameChanged += events.Enqueue;
        string directory = root.Create("game");
        // Match the desktop's JVM classifier with a controlled executable, no installed Java needed.
        string java = Path.Combine(directory, "java.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), java);
        string release = Path.Combine(directory, "exit");
        string wrapper = Directory.CreateDirectory(Path.Combine(directory, "wrapper")).FullName;
        string relay = delayed ? "\"%ComSpec%\" /d /q /c wrapper.cmd" : ".\\java.exe /d /q /c game.cmd";
        File.WriteAllText(Path.Combine(directory, "relay.cmd"),
            "@echo off\r\nstart \"\" /b " + relay + (inheritPipes ? "" : " >nul 2>&1") + "\r\nexit /b 0\r\n");
        var child = Program.CreateChildStartInfo(["--launch-boundary-child", "23", GameHandoffTests.ChildMode]);
        var start = new ProcessStartInfo(java, "/d /q /c relay.cmd") {
            WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true
        };
        start.Environment["LF_TEST_EXE"] = child.FileName;
        string args = string.Join(" ", child.ArgumentList.Select((argument, index) => {
            start.Environment["LF_TEST_ARG" + index] = argument;
            return $"\"%LF_TEST_ARG{index}%\"";
        }));
        File.WriteAllText(Path.Combine(directory, "game.cmd"), $"@echo off\r\n\"%LF_TEST_EXE%\" {args}\r\nexit /b %errorlevel%\r\n");
        if (delayed) {
            start.Environment["ComSpec"] = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            File.WriteAllText(Path.Combine(directory, "wrapper.cmd"),
                $"@echo off\r\ncd wrapper\r\n\"%LF_TEST_EXE%\" {args} >nul 2>&1\r\ncd ..\r\n.\\java.exe /d /q /c game.cmd\r\n");
        }
        using var unrelated = Process.Start(new ProcessStartInfo(java, "/d /q /c set /p waiting=") {
            WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        })!;
        var launch = session.TryBeginLaunch(new(root.Create("version"), directory))!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var run = GameProcessRunner.RunAsync(launch, start, timeout.Token);
        try {
            if (delayed) {
                Check(SpinWait.SpinUntil(() => EntryExited(events.First().ProcessId), 5000) && !run.IsCompleted &&
                    session.Instances.IsLocked(directory), "the non-Java wrapper lost its reservation");
                File.WriteAllText(Path.Combine(wrapper, "exit"), "");
            }
            Check(SpinWait.SpinUntil(() => events.Any(e => e.Change == GameProcessChange.Followed) &&
                (!inheritPipes || events.Any(e => e.Ready)), 8000), "the owned successor was not observed");
            var successor = events.Single(e => e.Change == GameProcessChange.Followed);
            using var observed = Process.GetProcessById(successor.ProcessId);
            Check(!run.IsCompleted && !observed.HasExited && !launch.Settled.IsCompleted &&
                session.Instances.IsLocked(directory) && session.Instances.IsLocked(launch.Target.Version),
                "entry exit or pipe EOF released the game early");
            if (inheritPipes && !delayed) {
                timeout.Cancel();
                try {
                    run.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                    throw new Exception("inherited pipe cancellation returned success");
                } catch (OperationCanceledException) { }
            } else {
                File.WriteAllText(release, "");
                var result = run.WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
                Check(result.ProcessId == observed.Id && result.ExitCode == 23 && result.Ready == inheritPipes,
                    "the successful relay masked the successor's readiness or crash");
            }
            Check(observed.HasExited && !unrelated.HasExited && launch.Settled.IsCompleted &&
                events.Count(e => e.LastGame) == 1 && !session.HasRunningGames && !session.Instances.IsAnyLocked,
                "process cancellation crossed the job boundary or failed to settle exactly once");
        } finally {
            File.WriteAllText(Path.Combine(wrapper, "exit"), "");
            File.WriteAllText(release, "");
            timeout.Cancel();
            unrelated.StandardInput.Close();
            Check(unrelated.WaitForExit(5000), "unrelated control did not exit");
            try { run.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult(); } catch (OperationCanceledException) { }
        }
    }

    private static void UnixPipes() {
        using var root = new TemporaryRoot();
        var session = new LauncherSession();
        string directory = root.Create("game");
        var launch = session.TryBeginLaunch(new(root.Create("version"), directory))!;
        var start = new ProcessStartInfo("/bin/sh") { WorkingDirectory = directory, UseShellExecute = false };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("""
            ( echo 'Created textures test-atlas'
              i=0
              while [ ! -f exit ] && [ "$i" -lt 150 ]; do sleep 0.1; i=$((i+1)); done
              : > finished ) &
            """);
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var run = GameProcessRunner.RunAsync(launch, start, cancel.Token);
        try {
            Check(SpinWait.SpinUntil(() => session.Games.SingleOrDefault() is { Ready: true } game &&
                EntryExited(game.ProcessId), 5000), "relay did not exit while leaving the pipes open");
            Check(!run.IsCompleted && session.Instances.IsLocked(directory), "pipe owner was ignored before cancellation");
            cancel.Cancel();
            try {
                run.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
                throw new Exception("canceling inherited pipes returned success");
            } catch (OperationCanceledException) { }
            Check(!launch.Settled.IsCompleted && session.HasActiveGame && session.Instances.IsLocked(directory) &&
                launch.PreserveNativeDirectory && !session.StopGame(launch.SessionId),
                "cancellation published an unverified exit or allowed native library cleanup");
        } finally {
            File.WriteAllText(Path.Combine(directory, "exit"), "");
            Check(SpinWait.SpinUntil(() => File.Exists(Path.Combine(directory, "finished")), 3000),
                "unverified process was stopped or failed to finish");
        }
        Check(launch.Settled.Wait(3000) && !session.HasRunningGames && !session.Instances.IsAnyLocked &&
            launch.PreserveNativeDirectory, "pipe EOF did not finish the reservation safely");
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

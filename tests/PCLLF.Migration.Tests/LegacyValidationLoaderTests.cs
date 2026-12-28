using System.Collections.ObjectModel;
using MeloongCore;
using PCLCS.Loaders;
using PCLCS.Validation;

// Assertions come from LF ModValidate.vb / ModLoader.vb / LoaderFileOperation.vb
// at f4aa0fae62c3ee8af24c81e61844c8fdd13c8983, including Test-ReviewFixes Lock.
// This runs the real production engines and pinned Shared worker. The small typed
// adapters below only supply fields/events and synchronous non-WPF host primitives.
// Windows facade/Dispatcher/Err and instance-lock integration remain separate gates.
internal static class LegacyValidationLoaderTests {
    internal static IEnumerable<(string Name, Action Run)> Cases() {
        yield return ("legacy validation keeps null acceptance error short circuit and deferred exceptions", ValidationOrdering);
        yield return ("legacy filename validation retains Object parent requirement and real duplicate policy", FileNameParentOption);
        yield return ("legacy folder validation defers real discovery and preserves live ignore and error ordering", FolderDiscovery);
        yield return ("legacy loader chain forwards null restarts changed input and preserves VB conversion failures", LoaderChain);
        yield return ("shared login does not retain old launch combos or forward stale callbacks", SharedLoginLifetime);
        yield return ("shared login reports consecutive input failures to each launch combo", SharedLoginInputFailures);
        yield return ("shared login drops canceled UI input and errors before replacing another login", SharedLoginInputBarrier);
        yield return ("legacy input cancellation stops parent and never runs fallback input", InputCancellation);
        yield return ("queued completion cannot reset a new run's UI state", LateCompletion);
        yield return ("legacy canceled or superseded input cannot replace a newer run", StaleInput);
        yield return ("legacy input respects parent restart before queued cancellation or startup", QueuedParentRestart);
        yield return ("legacy queued cancellation replaces an active same-input child", () => RunningParentRestart(false));
        yield return ("legacy queued cancellation interrupts the replaced child on force restart", () => RunningParentRestart(true));
        yield return ("legacy queued cancellation replaces an active nested same-input child", () => RunningParentRestart(false, nested: true));
        yield return ("legacy canceled non-interruptible worker cannot fail a reset task", ResetDuringCleanup);
        yield return ("legacy loader discards abandoned thread completion without completing its replacement twice", AbandonedThread);
        yield return ("legacy file loader cancellation retains real worker until flat payload cleanup and rejects late work", () => FileCancellation(false));
        yield return ("legacy file loader cancellation retains mixed generic nested payload through cleanup", () => FileCancellation(true));
        yield return ("legacy worker adapter reports cancellation before the real worker finishes cleanup", WorkerAdapterCancellation);
        yield return ("legacy loader workload observation retains canceled and superseded thread cleanup", WorkloadObservation);
    }

    private static void LateCompletion() {
        var task = new TestTask<string, string>("queued UI", _ => { });
        var dispatch = Host.RunInUi;
        var pending = new Queue<Action>();
        int completed = 0;
        task.OnTaskbarCompletion(_ => completed++);
        task.State = State.Loading;
        try {
            Host.RunInUi = pending.Enqueue;
            task.State = State.Finished;
        } finally { Host.RunInUi = dispatch; }
        task.State = State.Loading;
        while (pending.TryDequeue(out var notify)) notify();
        Equal(UiState.Run, task.LoadingState);
        Equal(1, completed);
    }

    private static void InputCancellation() {
        foreach (Exception error in new Exception[] { new OperationCanceledException(), new ThreadInterruptedException(),
            new AggregateException(new OperationCanceledException()), new IOException("broken input") }) {
            bool canceled = error is not IOException;
            State terminal = canceled ? State.Canceled : State.Failed;
            int calls = 0;
            var probe = new TestTask<string, string>("probe", _ => calls++) { CoreInputDelegate = new Func<string>(() => throw error) };
            Equal(false, probe.Engine.ShouldStartForCombo(null, true));
            Equal(terminal, probe.State);
            Equal(canceled ? null : error, probe.Error);
            foreach (bool shared in new[] { false, true }) {
                var child = new TestTask<string, string>("input", _ => calls++) {
                    SharedAcrossCombos = shared, CoreInputDelegate = new Func<string>(() => throw error)
                };
                var tail = new TestTask<string, string>("tail", _ => calls++);
                var combo = new TestCombo<string>("combo", child, tail);
                for (int attempt = 0; attempt < 2; attempt++) {
                    combo.Start();
                    Finish(combo, terminal);
                    Equal(terminal, child.State);
                    Equal(canceled ? null : error, combo.Error?.InnerException);
                    Equal(State.Waiting, tail.State);
                    if (shared) Equal<Root?>(null, child.Parent);
                }
                Equal(0, calls);
                child.CoreInputDelegate = null;
                combo.Start("retry");
                Finish(combo, State.Finished);
                Join(child.CoreLastRunningThread); Join(tail.CoreLastRunningThread);
                Equal<Exception?>(null, child.Error); Equal<Exception?>(null, combo.Error);
                Equal(2, calls);
                calls = 0;
            }
        }
    }

    private static void ResetDuringCleanup() {
        using ManualResetEventSlim entered = new(), release = new();
        var child = new TestTask<string, string>("non-interruptible cleanup", _ => {
            entered.Set();
            release.Wait(5000);
            throw new IOException("late failure");
        }) { CoreInterruptOnCancel = false };
        child.Start("first");
        Thread? old = child.CoreLastRunningThread;
        try {
            True(entered.Wait(5000), "Non-interruptible worker did not start.");
            child.Cancel();
            child.State = State.Waiting;
            Equal(true, child.HasActiveWorkload);
        } finally { release.Set(); Join(old); }
        Equal(State.Waiting, child.State);
        Equal<Exception?>(null, child.Error);
        Equal(false, child.HasActiveWorkload);
    }

    private static void RunningParentRestart(bool force, bool nested = false) {
        using ManualResetEventSlim entered = new(), release = new(), interrupted = new(), replacement = new();
        var dispatch = Host.RunInThread;
        Queue<Action> pending = new();
        int starts = 0;
        var child = new TestTask<string, string>("active child", task => {
            if (Interlocked.Increment(ref starts) == 1) {
                entered.Set();
                try { release.Wait(5000); }
                catch (ThreadInterruptedException) { interrupted.Set(); throw; }
            } else { task.CoreOutput = "replacement"; replacement.Set(); }
        });
        var parent = new TestCombo<string>("same input", nested ? new TestCombo<string>("nested", child) : child);
        parent.Start("same");
        Thread? old = child.CoreLastRunningThread;
        try {
            True(entered.Wait(5000), "Old run never started.");
            Host.RunInThread = pending.Enqueue;
            parent.Cancel();
            parent.Start("same", force);
            Host.RunInThread = dispatch;
            while (pending.TryDequeue(out var callback)) callback();
            True(replacement.Wait(1500), "The new combo reused the old child.");
            True(interrupted.Wait(1500), "Old child was left running.");
            Finish(parent, State.Finished);
            Equal("replacement", child.CoreOutput);
            Equal(2, starts);
        } finally {
            Host.RunInThread = dispatch;
            release.Set(); Join(old); Join(child.CoreLastRunningThread);
        }
    }

    private static void QueuedParentRestart() {
        var dispatch = Host.RunInThread;
        Queue<Action> pending = new();
        int starts = 0;
        var child = new TestTask<string, string>("old input", task => {
            Interlocked.Increment(ref starts); task.CoreOutput = task.CoreInput;
        });
        var parent = new TestCombo<string>("restarted", child);
        child.CoreInputDelegate = new Func<string>(() => {
            Host.RunInThread = pending.Enqueue;
            parent.Cancel();
            parent.Start("replacement");
            throw new IOException("superseded input");
        });
        try { parent.Start(); }
        finally { Host.RunInThread = dispatch; }
        Equal(State.Loading, parent.State);
        Equal(State.Waiting, child.State);
        Equal<Exception?>(null, child.Error);
        while (pending.TryDequeue(out var callback)) callback();
        Finish(parent, State.Finished); Join(child.CoreLastRunningThread);
        Equal(1, starts); Equal("replacement", child.CoreOutput);
    }

    private static void StaleInput() {
        foreach (bool cancel in new[] { true, false })
        foreach (Exception? error in new Exception?[] { null, new IOException("old"), new ThreadInterruptedException() }) {
            using ManualResetEventSlim entered = new(), release = new();
            int runs = 0;
            var child = new TestTask<string, string>("overlapping starts", task => {
                Interlocked.Increment(ref runs); task.CoreOutput = task.CoreInput;
            }) { CoreInputDelegate = new Func<string>(() => {
                entered.Set();
                if (!release.Wait(5000)) throw new TimeoutException();
                if (error is not null) throw error;
                return "stale";
            }) };
            var previous = Task.Run(() => child.Start());
            try {
                True(entered.Wait(5000), "Input was not requested.");
                if (cancel) {
                    child.Cancel();
                    Equal(State.Canceled, child.State);
                }
                child.Start("replacement", true);
                Finish(child, State.Finished); Join(child.CoreLastRunningThread);
            } finally { release.Set(); True(previous.Wait(5000), "Old input did not return."); }
            Equal("replacement", child.CoreOutput); Equal("replacement", child.CoreInput);
            Equal(State.Finished, child.State); Equal<Exception?>(null, child.Error);
            Equal(1, runs);
        }
    }

    private static void WorkloadObservation() {
        using ManualResetEventSlim enteredFirst = new(), enteredSecond = new(), releaseFirst = new(), releaseSecond = new();
        int starts = 0;
        var task = new TestTask<int, int>("owned workload lifetime", _ => {
            bool first = Interlocked.Increment(ref starts) == 1;
            (first ? enteredFirst : enteredSecond).Set();
            if (!(first ? releaseFirst : releaseSecond).Wait(10000)) throw new TimeoutException("Owned workload was not released.");
        }) { CoreInterruptOnCancel = false };
        ConcurrentList<Root> rows = new();
        var taskbar = new LegacyLoaderTaskbar<Root, State, UiState>(Host, new() {
            ReadTasks = () => rows, ReadProgress = () => 1, ReadLastState = () => 0,
            WriteProgress = _ => { }, WriteLastState = _ => { }, SetExtraDownloadProgress = _ => { },
            SetTaskbarValue = _ => { }, SetTaskbarState = _ => { }, RemoveTaskFromSpeedPage = _ => { },
            RefreshTaskOnSpeedPage = _ => { }
        });
        taskbar.Add(task);
        taskbar.Refresh();
        Equal(true, taskbar.ConflictingNames().Contains(task.Name));
        Thread? firstThread = null, secondThread = null;
        try {
            task.Start(1); firstThread = task.CoreLastRunningThread;
            if (!enteredFirst.Wait(5000)) throw new TimeoutException("First real loader thread did not enter.");
            task.Cancel();
            Equal(State.Canceled, task.State); Equal(true, task.HasActiveWorkload);
            taskbar.Refresh();
            Equal(0, rows.Count);
            Equal(true, taskbar.ConflictingNames().Contains(task.Name));
            task.Start(2, true); secondThread = task.CoreLastRunningThread;
            if (!enteredSecond.Wait(5000)) throw new TimeoutException("Replacement real loader thread did not enter.");
            releaseSecond.Set();
            if (!secondThread!.Join(5000)) throw new TimeoutException("Replacement loader did not finish.");
            Equal(State.Finished, task.State); Equal(true, task.HasActiveWorkload);
            Equal(true, taskbar.ConflictingNames().Contains(task.Name));
            releaseFirst.Set();
            if (!firstThread!.Join(5000)) throw new TimeoutException("Superseded cleanup did not finish.");
            Equal(false, task.HasActiveWorkload); Equal(1, task.PreviewFinishes);
            Equal(false, taskbar.ConflictingNames().Contains(task.Name));
            // The install UI callback can itself enqueue a delayed directory
            // cleanup. Neither delay should leave an admission gap.
            var ui = Host.RunInUi;
            try {
                Queue<Action> callbacks = new();
                Host.RunInUi = callbacks.Enqueue;
                var deferred = new TestTask<int, int>("install cleanup", _ => { });
                bool cleanup = false;
                deferred.OnTaskbarCompletion(loader => loader.ScheduleTaskbarWork(callbacks.Enqueue, () => cleanup = true));
                taskbar.Add(deferred);
                deferred.State = State.Failed;
                taskbar.Refresh();
                Equal(true, taskbar.ConflictingNames().Contains(deferred.Name));
                callbacks.Dequeue()();
                Equal(false, cleanup);
                Equal(true, taskbar.ConflictingNames().Contains(deferred.Name));
                while (callbacks.TryDequeue(out var callback)) callback();
                Equal(true, cleanup);
                Equal(false, taskbar.ConflictingNames().Contains(deferred.Name));
            } finally { Host.RunInUi = ui; }
        } finally {
            releaseFirst.Set(); releaseSecond.Set();
            if (firstThread is not null && !firstThread.Join(5000)) throw new TimeoutException("Owned first loader cleanup failed.");
            if (secondThread is not null && !secondThread.Join(5000)) throw new TimeoutException("Owned replacement loader cleanup failed.");
        }
    }

    private static void ValidationOrdering() {
        int laterCalls = 0;
        LegacyValidationRule later = new LegacyValidateFunc(_ => { laterCalls++; throw new IOException("Unexpected later rule."); });
        Equal("", LegacyValidation.Validate(null, new[] { new LegacyValidateNullable(), later }));
        Equal("输入内容不能为空！", LegacyValidation.Validate(" ", new[] { new LegacyValidateNullOrWhiteSpace(), later }));
        Equal(0, laterCalls);
        bool readTail = false;
        IEnumerable<LegacyValidationRule> StopBeforeTail() {
            yield return new LegacyValidateFunc(_ => "first error");
            readTail = true;
            throw new IOException("Unexpected enumeration tail.");
        }
        Equal("first error", LegacyValidation.Validate("value", StopBeforeTail()));
        Equal(false, readTail);
        IOException expected = new("fixture deferred exception");
        IEnumerable<LegacyValidationRule> FailAfterPass() {
            yield return new LegacyValidateFunc(_ => "");
            throw expected;
        }
        Same(expected, Throws<IOException>(() => LegacyValidation.Validate("value", FailAfterPass())));
        Same(expected, Throws<IOException>(() => LegacyValidation.Validate("value", new[] { new LegacyValidateFunc(_ => throw expected) })));
        Collection<string?> words = ["forbidden"];
        LegacyValidateExcept mutable = new(words, null);
        Equal("", mutable.Validate("FORBIDDEN"));
        Equal("", mutable.ErrorMessage); // LF mutates a null message when a fragment matches.
        words.Add("live");
        mutable.ErrorMessage = "cannot contain %";
        Equal("cannot contain live", mutable.Validate("LIVE"));
    }

    private static void FileNameParentOption() {
        using Fixture fixture = new();
        string missing = Path.Combine(fixture.Root, "missing");
        LegacyValidateFileName rule = new() { ParentFolder = missing };
        Equal(typeof(object), typeof(LegacyValidateFileName).GetProperty(nameof(rule.RequireParentFolderExists))!.PropertyType);
        foreach (object? optional in new object?[] { null, false, 0, "False" }) {
            rule.RequireParentFolderExists = optional;
            Equal("", rule.Validate("save.bin"));
        }
        foreach (object required in new object[] { true, -1, "True" }) {
            rule.RequireParentFolderExists = required;
            Equal("父文件夹不存在：" + missing, rule.Validate("save.bin"));
        }
        rule.RequireParentFolderExists = "not a Boolean";
        True(rule.Validate("save.bin").StartsWith("错误：", StringComparison.Ordinal), "Invalid Object conversion did not remain a validation error.");
        rule.ParentFolder = fixture.Root;
        Equal("", rule.Validate("save.bin")); // The option is converted only when the parent is missing.
        File.WriteAllText(Path.Combine(fixture.Root, "slot.bin"), "fixture");
        Equal("不可与现有文件重名！", rule.Validate("SLOT.bin"));
        rule.IgnoreCase = false;
        Equal("", rule.Validate("SLOT.bin"));
    }

    private static void FolderDiscovery() {
        using Fixture fixture = new();
        List<string> ignored = new();
        LegacyValidateFolderName rule = new(fixture.Root, true, ignored);
        Directory.CreateDirectory(Path.Combine(fixture.Root, "Taken")); // Created after the validator, before enumeration.
        Equal("不可与现有文件夹重名！", rule.Validate("taken"));
        ignored.Add("TAKEN");
        Equal("", rule.Validate("taken"));
        ignored.Clear();
        Equal("不可与现有文件夹重名！", rule.Validate("taken"));
        int enumerations = 0;
        IEnumerable<string> BrokenPaths() {
            enumerations++;
            throw new IOException("fixture folder enumeration");
#pragma warning disable CS0162 // A deferred iterator must have a yield without executing the throw eagerly.
            yield break;
#pragma warning restore CS0162
        }
        LegacyValidateFolderName broken = new(fixture.Root, true, null, BrokenPaths());
        Equal("文件夹名不能以空格开头！", broken.Validate(" bad"));
        Equal(0, enumerations);
        Equal("错误：fixture folder enumeration", broken.Validate("candidate"));
        Equal(1, enumerations);
    }

    private static void SharedLoginLifetime() {
        int completions = 0;
        var login = new TestTask<string, string>("shared login", task => task.CoreOutput = task.CoreInput) { SharedAcrossCombos = true };
        login.ObserveThread((_, next, _) => { if (next == State.Finished) Interlocked.Increment(ref completions); });
        var launches = Enumerable.Range(0, 8).Select(i => RunSharedLaunch(login, i)).ToArray();
        login.Start("independent");
        Finish(login, State.Finished);
        Join(login.CoreLastRunningThread);
        Equal(17, completions);
        Equal<Root?>(null, login.Parent);
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        True(launches.All(launch => !launch.IsAlive), "The shared login loader retained a previous launch tree.");
        GC.KeepAlive(login);

        // Queue a late failed-state notification and the old launch's cancellation
        // sweep, then assign the same login task to the next launch before dispatch.
        var dispatch = Host.RunInThread;
        Queue<Action> pending = new();
        try {
            Host.RunInThread = pending.Enqueue;
            var first = new TestCombo<string>("old launch", login);
            first.Start("first");
            login.State = State.Failed;
            first.Cancel();
            var next = new TestCombo<string>("new launch", login);
            next.Start("second");
            login.State = State.Loading;
            pending.Dequeue()(); // the first scheduler wake-up
            pending.Dequeue()(); // the first failure
            pending.Dequeue()(); // the first cancellation sweep
            Same(next, login.Parent);
            Equal(State.Loading, login.State);
            Equal(State.Loading, next.State);
            next.Cancel();
            Equal(State.Canceled, login.State);
            Equal<Root?>(null, login.Parent);
            login.State = State.Loading; // a standalone login starts before the old sweep
            while (pending.TryDequeue(out var callback)) callback();
            Equal(State.Loading, login.State);
            Equal<Root?>(null, login.Parent);
            var failed = new TestCombo<string>("failed launch", login);
            failed.Start("third");
            failed.Failed(new IOException("fixture"));
            while (pending.TryDequeue(out var failureCallback)) failureCallback();
            Equal(State.Failed, failed.State);
            Equal(State.Canceled, login.State);
            Equal<Root?>(null, login.Parent);
        } finally { Host.RunInThread = dispatch; }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference RunSharedLaunch(TestTask<string, string> login, int number) {
        var post = new TestTask<string, string>("post-login", task => task.CoreOutput = task.CoreInput + "-ready");
        var combo = new TestCombo<string>("launch", login, post);
        foreach (string input in new[] { "first-" + number, "retry-" + number }) {
            combo.Start(input);
            Finish(combo, State.Finished);
            Join(login.CoreLastRunningThread);
            Join(post.CoreLastRunningThread);
            Equal(input + "-ready", post.CoreOutput);
            Equal<Root?>(null, login.Parent);
            Same(combo, post.Parent);
        }
        return new WeakReference(combo);
    }

    private static void SharedLoginInputFailures() {
        var login = new TestTask<string, string>("shared login", _ => throw new InvalidOperationException("Unexpected login."))
            { SharedAcrossCombos = true };
        for (int attempt = 1; attempt <= 2; attempt++) {
            var failure = new InvalidOperationException($"Login input failed on attempt {attempt}.");
            login.CoreInputDelegate = new Func<string>(() => throw failure);
            var combo = new TestCombo<string>("launch", login);
            combo.Start();
            Equal(State.Failed, combo.State);
            Same(failure, combo.Error?.InnerException);
            Equal(State.Failed, login.State);
            Equal<Root?>(null, login.Parent);
        }
    }

    private static void SharedLoginInputBarrier() {
        foreach (bool failRead in new[] { false, true })
        foreach (bool restartCombo in new[] { false, true }) {
            using ManualResetEventSlim reading = new(), release = new(), running = new(), finish = new();
            int staleRuns = 0;
            var login = new TestTask<string, string>("shared login", task => {
                if (task.CoreInput != "replacement") { Interlocked.Increment(ref staleRuns); return; }
                running.Set();
                if (!finish.Wait(5000)) throw new TimeoutException("Replacement login was not released.");
                task.CoreOutput = task.CoreInput;
            }) { SharedAcrossCombos = true };
            // A finished task takes the scheduler's reuse probe. A waiting task
            // resolves its input at startup. Both must recheck after UI dispatch.
            if (restartCombo) login.State = State.Finished;
            login.CoreInputDelegate = new Func<string>(() => {
                reading.Set();
                if (!release.Wait(5000)) throw new TimeoutException("Input barrier was not released.");
                if (failRead) throw new InvalidOperationException("Abandoned login input failed.");
                return "abandoned";
            });
            var combo = new TestCombo<string>("launch", login);
            var oldStart = Task.Run(() => combo.Start());
            try {
                True(reading.Wait(5000), "The shared login did not request UI input.");
                True(Task.Run(combo.Cancel).Wait(2000), "Cancellation waited on a lock held across UI input.");
                Equal(State.Canceled, combo.State);
                login.CoreInputDelegate = null;
                if (restartCombo) combo.Start("replacement");
                else login.Start("replacement");
                True(running.Wait(5000), "The replacement did not start.");
                Thread worker = login.CoreLastRunningThread ?? throw new InvalidOperationException("Replacement worker missing.");
                release.Set();
                True(oldStart.Wait(5000), "A canceled input request never returned.");
                Equal(0, staleRuns);
                Equal("replacement", login.CoreInput);
                Equal(State.Loading, login.State);
                Same(worker, login.CoreLastRunningThread);
                Equal<Exception?>(null, login.Error);
            } finally {
                release.Set();
                finish.Set();
                Join(login.CoreLastRunningThread);
            }
            Finish(login, State.Finished);
            Equal("replacement", login.CoreOutput);
            Equal(restartCombo ? State.Finished : State.Canceled, combo.State);
            Equal<Root?>(null, login.Parent);
        }
    }

    private static void LoaderChain() {
        int firstRuns = 0, secondRuns = 0;
        TestTask<string?, string?> first = new("first", task => { Interlocked.Increment(ref firstRuns); task.CoreOutput = task.CoreInput is null ? null : task.CoreInput + "-a"; });
        TestTask<string?, string?> second = new("second", task => { Interlocked.Increment(ref secondRuns); task.CoreOutput = task.CoreInput is null ? "null payload" : task.CoreInput + "-b"; });
        TestCombo<string?> combo = new("chain", first, second);
        combo.Start();
        Finish(combo, State.Finished); Join(first.CoreLastRunningThread); Join(second.CoreLastRunningThread);
        Equal("null payload", second.CoreOutput);
        Same(combo, first.RealParent); Equal<Root?>(null, combo.RealParent);
        combo.Start("changed");
        Finish(combo, State.Finished); Join(first.CoreLastRunningThread); Join(second.CoreLastRunningThread);
        Equal("changed-a-b", second.CoreOutput);
        combo.Start("changed");
        Finish(combo, State.Finished);
        Equal(2, firstRuns); Equal(2, secondRuns);
        TestTask<int, int> number = new("numeric payload", task => task.CoreOutput = task.CoreInput + 1);
        number.Start("41"); Finish(number, State.Finished); Join(number.CoreLastRunningThread);
        Equal(42, number.CoreOutput); // Production VB generic conversion, not a fixture cast.
        int delegateCalls = 0;
        TestTask<int, int> incompatible = new("stored delegate", _ => { });
        incompatible.CoreInputDelegate = () => { delegateCalls++; return 7; };
        Throws<InvalidCastException>(() => incompatible.Engine.StartGetInput());
        int input = 0;
        Equal(false, incompatible.Engine.ShouldStart(ref input));
        Equal(0, input); Equal(0, delegateCalls); Equal(State.Failed, incompatible.State);
        True(incompatible.Error is InvalidCastException, "The stored Func<object> was adapted instead of preserving LF's delegate cast.");
    }

    private static void AbandonedThread() {
        using ManualResetEventSlim entered = new(), release = new();
        int oldWasCanceled = 0;
        TestTask<int, int> task = new("replacement identity", current => {
            if (current.CoreInput != 1) return;
            entered.Set();
            // A native copy can keep running after Thread.Interrupt; no managed wait here.
            while (!release.IsSet) Thread.SpinWait(10000);
            if (current.Engine.IsCanceled) Interlocked.Exchange(ref oldWasCanceled, 1);
        });
        task.Start(1);
        Thread? abandoned = task.CoreLastRunningThread;
        try {
            True(entered.Wait(5000), "Original payload never entered.");
            task.Start(2);
            Finish(task, State.Finished); Join(task.CoreLastRunningThread);
            Equal(1, task.PreviewFinishes);
        } finally {
            release.Set(); Join(abandoned);
        }
        Equal(1, oldWasCanceled); Equal(1, task.PreviewFinishes); Equal(State.Finished, task.State);
    }

    private static void FileCancellation(bool nested) {
        using Fixture fixture = new();
        using ManualResetEventSlim entered = new(), release = new(), cleaned = new(), stopped = new();
        int executions = 0;
        Action<CancellationToken> payload = token => {
            Interlocked.Increment(ref executions); entered.Set();
            try { release.Wait(); token.ThrowIfCancellationRequested(); }
            finally { File.WriteAllText(Path.Combine(fixture.Root, "cleanup.txt"), "complete"); cleaned.Set(); }
        };
        Root leaf;
        TestCombo<string> combo;
        if (nested) {
            TestTask<int, int> typed = new("mixed leaf", task => payload(task.CreateCancellationToken()));
            leaf = typed; combo = new("outer", new TestCombo<int>("inner", typed));
        } else {
            TestTask<string, string> typed = new("flat leaf", task => payload(task.CreateCancellationToken()));
            leaf = typed; combo = new("outer", typed);
        }
        Action workload = LegacyLoaderFileOperation.CreateWorkload<Root, State, UiState>(combo, "input");
        IWorker worker = new RedoableWorker(workload);
        worker.Stopped += () => stopped.Set();
        try {
            worker.Start(); True(entered.Wait(5000), "Real file payload never entered.");
            combo.Cancel();
            Equal(State.Canceled, combo.State);
            True(!stopped.Wait(150), "Displayed cancellation released the real worker before cleanup.");
            True(worker.Running && !cleaned.IsSet, "The workload lifetime ended at the loader's canceled state.");
        } finally {
            release.Set(); True(stopped.Wait(5000), "Canceled file worker never stopped.");
            True(worker.WaitIfRunning(5000), "File worker thread remained active after Stopped.");
        }
        True(cleaned.IsSet && File.Exists(Path.Combine(fixture.Root, "cleanup.txt")), "Worker stopped before its actual payload finally.");
        leaf.Start(IsForceRestart: true); Finish(leaf, State.Canceled);
        Equal(1, executions); // A late queued child must fail at the closed production gate.
        TestTask<string, string> preLeaf = new("pre-canceled", _ => Interlocked.Increment(ref executions));
        TestCombo<string> preCombo = new("pre-canceled combo", preLeaf);
        Action preWorkload = LegacyLoaderFileOperation.CreateWorkload<Root, State, UiState>(preCombo, "input");
        preCombo.Cancel();
        Throws<OperationCanceledException>(preWorkload);
        Equal(1, executions);
    }

    private static void WorkerAdapterCancellation() {
        using ManualResetEventSlim entered = new(), release = new(), cleaned = new(), stopped = new();
        IWorker worker = new RedoableWorker(token => {
            entered.Set();
            try { release.Wait(); token!.Value.ThrowIfCancellationRequested(); }
            finally { cleaned.Set(); }
        });
        TestWorker loader = new(worker);
        worker.Stopped += () => stopped.Set();
        try {
            loader.Start(); True(entered.Wait(5000), "Shared worker payload never entered.");
            loader.Cancel(); Equal(State.Canceled, loader.State);
            True(worker.Running && !cleaned.IsSet && !stopped.Wait(100), "Worker adapter confused cancellation request with payload completion.");
        } finally {
            release.Set(); True(stopped.Wait(5000), "Actual worker did not complete cancellation.");
            True(worker.WaitIfRunning(5000), "Actual worker did not leave its run.");
        }
        True(cleaned.IsSet, "Worker adapter lost actual payload cleanup.");
        Equal(State.Canceled, loader.State); Equal(0, loader.PreviewFinishes);
    }

    private static void Equal<T>(T expected, T actual) { if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new InvalidOperationException($"Expected {expected}, got {actual}."); }
    private static void Same(object expected, object? actual) => True(ReferenceEquals(expected, actual), "Object identity changed.");
    private static void True(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private static T Throws<T>(Action run) where T : Exception { try { run(); } catch (T exception) { return exception; } throw new InvalidOperationException("Expected " + typeof(T).Name); }
    private static void Finish(Root loader, State state) => True(SpinWait.SpinUntil(() => loader.State == state, 5000), $"Expected {state}: {loader.Name}, got {loader.State}, {loader.Error}");
    private static void Join(Thread? thread) { if (thread is not null) True(thread.Join(5000), "Payload thread never exited."); }

    // These are closed type values and host wiring, never a replacement loader algorithm.
    private enum State { Waiting, Loading, Finished, Failed, Canceled }
    private enum UiState { Run, Stop, Error }
    private static int nextUuid;
    private static readonly LegacyLoaderHost<Root, State, UiState> Host = new() {
        Waiting = State.Waiting, Loading = State.Loading, Finished = State.Finished, Failed = State.Failed, Canceled = State.Canceled,
        UiRun = UiState.Run, UiStop = UiState.Stop, UiError = UiState.Error,
        NewUuid = () => Interlocked.Increment(ref nextUuid), Clock = () => Environment.TickCount64,
        DebugFinishDelay = () => false, RandomInteger = (minimum, _) => minimum,
        RunInUi = work => work(), RunInUiWait = work => work(), RunInThread = work => work(), RefreshExtraDownload = () => { },
        Kind = value => GeneralUtils.IsGenericInstanceOf(value, typeof(TestTask<,>)) ? LegacyLoaderKind.Task :
            GeneralUtils.IsGenericInstanceOf(value, typeof(TestCombo<>)) ? LegacyLoaderKind.Combo : value is TestWorker ? LegacyLoaderKind.Worker : LegacyLoaderKind.Other,
        IsDownloadInput = _ => false
    };
    private abstract class Root : LegacyLoaderBase<Root, State, UiState> {
        private event Action<Root, State, State>? UiChanged, ThreadChanged;
        internal int PreviewFinishes;
        protected Root() : base(LegacyValidationLoaderTests.Host) { }
        internal void ObserveThread(Action<Root, State, State> callback) => ThreadChanged += callback;
        protected override void ConnectUiHandler(Action<Root, State, State> handler) => UiChanged += handler;
        protected override void ConnectThreadHandler(Action<Root, State, State> handler) => ThreadChanged += handler;
        protected override void RaiseStateUi(Root loader, State next, State before) => UiChanged?.Invoke(loader, next, before);
        protected override void RaiseStateThread(Root loader, State next, State before) => ThreadChanged?.Invoke(loader, next, before);
        protected override void RaiseLoadingState(UiState next, UiState before) { }
        protected override void RaiseProgress(double next, double before) { }
        protected override void RaisePreviewFinishCore(Root loader) => Interlocked.Increment(ref PreviewFinishes);
        protected override void ApplyFileWorkloadGuard(Func<Action, Action> wrap) { }
    }
    private sealed class TestTask<TIn, TOut> : Root, ILegacyLoaderTaskData<TestTask<TIn, TOut>, TIn, TOut> {
        public override bool? HasActiveWorkload => Engine.HasActiveWorkload;
        internal readonly LegacyLoaderTaskEngine<TestTask<TIn, TOut>, TIn, TOut, Root, State, UiState> Engine;
        internal TestTask(string name, Action<TestTask<TIn, TOut>> work) { Name = name; CoreLoadDelegate = work; Engine = new(this); }
        public ThreadPriority CoreThreadPriority { get; set; } = ThreadPriority.Normal;
        public Action<TestTask<TIn, TOut>>? CoreLoadDelegate { get; set; }
        public Func<object?>? CoreInputDelegate { get; set; }
        public int CoreReloadTimeout { get; set; } = -1;
        public long CoreLastFinishedTime { get; set; }
        public Thread? CoreLastRunningThread { get; set; }
        public bool CoreInterruptOnCancel { get; set; } = true;
        public TIn CoreInput { get; set; } = default!;
        public TOut CoreOutput { get; set; } = default!;
        public override void Start(object? Input = null, bool IsForceRestart = false) => Engine.Start(Input, IsForceRestart);
        public override void Cancel() => Engine.Cancel();
        public override void Failed(Exception Ex) => Engine.Failed(Ex);
        protected override bool ProbeTaskStart(object? input, bool ignoreReloadTimeout) => Engine.ShouldStartForCombo(input, ignoreReloadTimeout);
        protected override LegacySharedTaskUpdate ScheduleSharedTask(object? input, bool blocked, bool force,
            Action<Root, State, State> listener) => Engine.UpdateSharedTask(input, blocked, force, listener);
        protected override object? ReadTaskOutput() => CoreOutput;
        protected override void ApplyFileWorkloadGuard(Func<Action, Action> wrap) => Engine.GuardFileWorkload(wrap);
    }
    private sealed class TestCombo<TIn> : Root, ILegacyLoaderComboData<Root, TIn> {
        private readonly LegacyLoaderComboEngine<TestCombo<TIn>, TIn, Root, State, UiState> engine;
        internal TestCombo(string name, params Root[] children) { engine = new(this); engine.Initialize(name, children); }
        public List<Root> CoreLoaders { get; set; } = new();
        public TIn CoreInput { get; set; } = default!;
        public override double Progress { get => engine.Progress; set => engine.Progress = value; }
        public override void InitParent(Root? Parent) => engine.InitParent(Parent);
        public override void Start(object? Input = null, bool IsForceRestart = false) => engine.Start(Input, IsForceRestart);
        public override void Cancel() => engine.Cancel();
        public override void Failed(Exception Ex) => engine.Failed(Ex);
        protected override void ApplyFileWorkloadGuard(Func<Action, Action> wrap) => engine.GuardFileWorkload(wrap);
    }
    private sealed class TestWorker : Root {
        private readonly LegacyLoaderWorkerEngine<Root, State, UiState> engine;
        internal TestWorker(IWorker worker) {
            engine = new(this, () => worker); engine.BindInitialProgress(worker);
            worker.Succeeded += engine.Succeeded; worker.Canceled += Cancel; worker.Failed += Failed;
        }
        public override void Start(object? Input = null, bool IsForceRestart = false) => engine.Start(Input, IsForceRestart);
        public override void Cancel() => engine.Cancel();
        public override void Failed(Exception Ex) => engine.Failed(Ex);
    }
    private sealed class Fixture : IDisposable {
        internal string Root { get; } = Path.Combine(Path.GetTempPath(), "PclLegacyValidationLoader-" + Guid.NewGuid().ToString("N"));
        internal Fixture() => Directory.CreateDirectory(Root);
        public void Dispose() {
            string full = Path.GetFullPath(Root), prefix = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(prefix, StringComparison.Ordinal) || !Path.GetFileName(full).StartsWith("PclLegacyValidationLoader-", StringComparison.Ordinal)) throw new InvalidOperationException("Unsafe fixture cleanup.");
            Directory.Delete(full, true);
        }
    }
}

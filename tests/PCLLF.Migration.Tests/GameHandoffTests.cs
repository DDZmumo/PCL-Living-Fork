// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using PCLCS;
using PCLCS.Applications;

internal static class GameHandoffTests {
    internal const string ChildMode = "owned-handoff-child";
    internal static IEnumerable<(string Name, Action Run)> Cases() {
        yield return ("two watched processes survive handoff, delayed pipes, crash reporting and exactly one last exit", Handoff);
        yield return ("the active shell stops the original process once without touching an unrelated child", Stop);
        yield return ("a replacement cancels the actual starting game and cannot begin another launch concurrently", CancelStarting);
        yield return ("failed process handoff and failed watcher attachment reap their owned child and release both roots", FailedHandoff);
        yield return ("game callbacks stay ordered and terminal under reentrant and competing notifications", Ordered);
        yield return ("desktop game arguments keep a captured empty, server or world target despite later edits", Destination);
    }
    private static void Check(bool value, string message) {
        if (!value) throw new InvalidOperationException(message);
    }

    internal static int Child(int exit) {
        Console.WriteLine("Created textures resource-atlas");
        Console.Error.WriteLine("owned stderr");
        Console.Error.WriteLine("Authorization: Bearer synthetic-private-marker");
        Console.Error.WriteLine("    synthetic-private-continuation");
        Console.WriteLine("--accessToken synthetic-private-token");
        if (!SpinWait.SpinUntil(() => File.Exists("exit"), 20000)) return 97;
        if (exit != 0) {
            Console.Error.WriteLine("Crash report saved to controlled fixture");
            Console.Out.WriteLine("Crash report saved to second controlled fixture");
        }
        Console.WriteLine("last owned stdout");
        return exit;
    }

    private static Process Start(string directory, int exit = 0) {
        ProcessStartInfo start = new(Environment.ProcessPath!) {
            WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(GameHandoffTests).Assembly.Location);
        start.ArgumentList.Add("--launch-boundary-child");
        start.ArgumentList.Add(exit.ToString());
        start.ArgumentList.Add(ChildMode);
        return GameProcessRunner.Start(start, info => Process.Start(info)!, default);
    }

    private enum State { Loading, Running, Crashed, Ended, Canceled }
    private sealed class Watch(LauncherSession owner, int exit) : ILegacyWatcherData<string, Process, State>, IDisposable {
        private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("lf-watch-");
        internal readonly ManualResetEventSlim Pipes = new(false);
        private readonly ManualResetEventSlim finished = new(false);
        internal readonly ManualResetEventSlim Analyzed = new(false);
        internal int Stops, Finalized, Kills;
        internal bool Healthy, ExclusionWorked;
        public Process CoreGameProcess { get; set; } = null!;
        public string CoreInstance { get; set; } = "";
        public Process CoreLoader { get; set; } = null!;
        public State CoreState { get => Watcher.State; set => Watcher.State = value; }
        public List<string> CoreWaitingLog { get; set; } = [];
        public ConcurrentQueue<string> CoreLatestLog { get; set; } = new();
        internal LaunchLifetime Lifetime = null!;
        internal LegacyWatcher<Watch, string, Process, State> Watcher = null!;
        internal string Folder => root.FullName;

        internal void Run(bool failAttach = false, bool failScheduling = false) {
            var version = root.CreateSubdirectory("version");
            Lifetime = owner.TryBeginLaunch(new(version.FullName, Folder))!;
            CoreLoader = Start(Folder, exit);
            Lifetime.AttachEntry(CoreLoader);
            var host = new LegacyWatcherHost<Watch, string, Process, State> {
                Loading = State.Loading, Running = State.Running, Crashed = State.Crashed,
                Ended = State.Ended, Canceled = State.Canceled,
                SharedActivity = true,
                PublishGameNotice = (_, _, notice) => {
                    owner.GameNotifications.Post(notice);
                    if (notice is GameNotice.Analyze) Analyzed.Set();
                },
                LoaderInput = process => process, LoaderCanceled = _ => false,
                LoaderProgress = (_, _) => { }, LaunchLog = (_, _) => { },
                RunInNewThread = (action, name) => {
                    if (failScheduling) throw new IOException("controlled scheduler failure");
                    new Thread(() => action()) { IsBackground = true, Name = name }.Start();
                },
                EnumWindows = (_, _) => { }, WindowType = () => 1,
                InstancePath = path => path, InstanceName = _ => "version",
                IndiePath = _ => Folder, BasePath = () => Folder, ReleaseTime = _ => new DateTime(2020, 1, 1),
                ProcessStopped = (_, process, normal) => {
                    Interlocked.Increment(ref Stops);
                    Healthy = normal;
                    ExclusionWorked = process.HasExited && ReferenceEquals(process, CoreLoader) &&
                        owner.HasGameAt(Folder) && !owner.HasGameAt(Folder, process) &&
                        owner.Instances.IsLocked(Folder) && owner.Instances.IsLocked(version.FullName);
                },
                MarkHealthy = (_, _, _) => Interlocked.Increment(ref Finalized)
            };
            Watcher = new(this, host, new(host)) { Lifetime = Lifetime };
            Watcher.Initialize(CoreLoader, version.FullName, "",
                BeforeMonitoring: _ => { if (failAttach) throw new IOException("controlled attach failure"); },
                OnMonitoringFinished: finished.Set,
                ArePipesDrained: () => Pipes.IsSet,
                CustomTerminate: () => {
                    Interlocked.Increment(ref Kills);
                    GameProcessRunner.Stop(CoreLoader);
                });
            Check(SpinWait.SpinUntil(() => CoreState == State.Running, 8000), "child did not reach readiness");
            Check(Lifetime.IsWatchingGame && !Lifetime.Settled.IsCompleted, "watcher did not assume ownership");
            Lifetime.EndLaunch();
        }
        internal void Exit() {
            File.WriteAllText(Path.Combine(Folder, "exit"), "1");
            Check(CoreLoader.WaitForExit(8000), "controlled process did not exit");
        }
        internal void WaitFinished() {
            Check(finished.Wait(8000) && Lifetime.Settled.IsCompleted, "watcher failed to settle");
            Check(!owner.Instances.IsLocked(Folder) && !owner.Instances.IsLocked(Lifetime.Target.Version),
                "a root remained locked after callbacks");
            Check(Stops == 1 && Finalized == 1, "missing or repeated stop callback");
        }
        public void Dispose() {
            Pipes.Set();
            if (CoreLoader is not null) {
                if (!CoreLoader.HasExited) GameProcessRunner.Stop(CoreLoader);
                if (Watcher is not null) finished.Wait(3000);
                CoreLoader.Dispose();
            }
            Lifetime?.EndLaunch();
            root.Delete(true);
            Pipes.Dispose();
            Analyzed.Dispose();
            finished.Dispose();
        }
    }

    private static void Handoff() {
        var session = new LauncherSession();
        var notices = session.GameNotifications;
        var history = new ConcurrentQueue<GameProcessSnapshot>();
        session.GameChanged += history.Enqueue;
        using var a = new Watch(session, 23);
        using var b = new Watch(session, 0);
        a.Run();
        b.Run();
        Check(session.Games.Count == 2 && session.Games.All(game => game.Ready) && session.Launching == null,
            "another shell lost a ready game or retained the launch slot");
        Check(session.HasGameAt(a.Folder, a.CoreLoader), "the entry excluded itself before verified callbacks");
        Check(!session.TryBeginCleanup(), "cleanup was admitted while games owned their reservations");
        while (notices.TryTake(out _)) { }

        // Both observers are awake during handoff. Only the chosen target drains queued effects.
        int signals = 0;
        void Wake() => Interlocked.Increment(ref signals);
        notices.Available += Wake;
        notices.Available += Wake;
        const int switches = 50;
        for (int i = 0; i < switches; i++) {
            var source = session.ActiveShell;
            var target = source == ShellKind.Classic ? ShellKind.Modern : ShellKind.Classic;
            bool rollback = i % 7 == 0;
            using (var handoff = session.TrySwitch(target)!) {
                notices.Post(new GameNotice.Focus());
                Check(!session.TryTakeGameNotice(source, out _) && !session.TryTakeGameNotice(target, out _),
                    "a switching window consumed an active notification");
                if (!rollback) handoff.Commit();
            }
            Check(!session.TryTakeGameNotice(rollback ? target : source, out _) &&
                session.TryTakeGameNotice(rollback ? source : target, out var value) && value is GameNotice.Focus &&
                !session.TryTakeGameNotice(session.ActiveShell, out _), "a queued effect was duplicated or lost");
        }
        notices.Available -= Wake;
        notices.Available -= Wake;
        Check(signals == switches * 2, "one of the two wakeups disappeared");
        using (notices.BeginDecision()) Check(notices.HasDecision, "lost pending business decision");
        Check(!notices.HasDecision, "a completed decision blocked handoff");

        a.Exit();
        Check(SpinWait.SpinUntil(() => !a.Watcher.IsGameActive, 5000), "physical exit did not reach the lobby");
        Check(a.Stops == 0 && session.Games.Count == 2 && session.HasActiveGame && session.HasGameAt(a.Folder),
            "a delayed drain released an instance or displaced the second game");
        a.Pipes.Set();
        a.WaitFinished();
        Check(a.ExclusionWorked && !a.Healthy && a.CoreState == State.Crashed, "wrong crash or stop identity");
        Check(session.Games.Single().ProcessId == b.CoreLoader.Id, "a second child was detached");
        b.Pipes.Set();
        b.Exit();
        b.WaitFinished();
        Check(b.Healthy && b.ExclusionWorked && b.CoreState == State.Ended, "normal exit lost its backup callbacks");
        Check(!session.HasRunningGames && !session.Instances.IsAnyLocked, "last game kept a lease");
        Check(a.Analyzed.Wait(7000), "delayed analysis did not survive shell handoff");
        List<GameNotice> observed = [];
        while (notices.TryTake(out var notice)) observed.Add(notice);
        var analysis = observed.OfType<GameNotice.Analyze>().Single();
        Check(ReferenceEquals(analysis.Entry, a.CoreLoader) && analysis.GamePath == a.Folder &&
            analysis.LatestLog.Contains("owned stderr") && analysis.LatestLog.Contains("last owned stdout"),
            "crash analysis changed instance, entry or final log");
        Check(analysis.LatestLog.All(line => !line.Contains("synthetic-private", StringComparison.Ordinal)),
            "the crash handoff retained a test credential");
        Check(!analysis.ExtraFiles.Any(path => path.EndsWith(".bat", StringComparison.OrdinalIgnoreCase)),
            "a crash inherited an unrelated launcher script");
        Check(observed.OfType<GameNotice.CrashReported>().Count() == 1, "repeated crash markers raised multiple hints");
        var endings = observed.OfType<GameNotice.Ended>().ToArray();
        Check(endings.Length == 2 && !endings[0].Last && endings[1].Last && !endings[1].AllNormal,
            "a normal last exit forgot the previous crash or triggered more than once");
        Check(history.Count(game => game.FirstGame) == 1 && history.Count(game => game.LastGame) == 1 &&
            history.Count(game => game.Change == GameProcessChange.Crashed) == 1, "incorrect aggregate event history");
    }

    private static void Stop() {
        var session = new LauncherSession();
        using var watch = new Watch(session, 0);
        using var other = new Watch(session, 0);
        watch.Run();
        other.Run();
        var id = watch.Lifetime.SessionId;
        int accepted = 0;
        Parallel.For(0, 16, _ => {
            if (session.StopGame(id)) Interlocked.Increment(ref accepted);
            watch.Watcher.Kill();
        });
        Check(accepted <= 1 && watch.Kills == 1 && watch.CoreLoader.WaitForExit(8000) && !other.CoreLoader.HasExited,
            "cancellation duplicated the kill, or crossed the process boundary");
        Check(session.Instances.IsLocked(watch.Folder), "the stop request released the lock before the pipes");
        watch.Pipes.Set();
        watch.WaitFinished();
        Check(!watch.Healthy && watch.CoreState == State.Canceled && !session.StopGame(id),
            "a canceled game was healthy or a stale stop remained available");
        other.Pipes.Set();
        other.Exit();
        other.WaitFinished();
    }

    private static void CancelStarting() {
        var directory = Directory.CreateTempSubdirectory("lf-starting-");
        try {
            var session = new LauncherSession();
            var launch = session.TryBeginLaunch(new(directory.FullName, directory.FullName))!;
            var names = new List<string>();
            var replacement = new LaunchApplicationService<object, object, object, object, object>(new() {
                CurrentLaunch = () => session.Launching,
                IsActive = () => false,
                ReportBusy = () => names.Add("busy"),
                Start = _ => throw new InvalidOperationException("Started two games during the same launch."),
                Cancel = () => throw new InvalidOperationException("Canceled a stale local loader.")
            });
            var start = new ProcessStartInfo(Environment.ProcessPath!) {
                WorkingDirectory = directory.FullName, UseShellExecute = false, CreateNoWindow = true
            };
            if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(typeof(GameHandoffTests).Assembly.Location);
            start.ArgumentList.Add("--launch-boundary-child");
            start.ArgumentList.Add("-1");
            start.ArgumentList.Add("owned loading process");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var game = GameProcessRunner.RunAsync(launch, start, timeout.Token);
            try {
                launch.TrackProgress(() => new(42, "waiting", ApplicationTaskState.Running, 0.8, true));
                using (var handoff = session.TrySwitch(ShellKind.Classic)!) handoff.Commit();
                Check(launch.IsWatchingGame && session.Launching?.ReadProgress()?.Id == 42 &&
                    !replacement.Start() && names.SequenceEqual(["busy"]), "lost the pending game or accepted reentry");
                replacement.RequestCancellation();
                replacement.RequestCancellation();
                try { game.GetAwaiter().GetResult(); throw new Exception("canceled child reported success"); }
                catch (OperationCanceledException) when (!timeout.IsCancellationRequested) { }
                Check(launch.Settled.IsCompleted && launch.ReadProgress() is null &&
                    !session.Instances.IsAnyLocked && !session.HasRunningGames, "cancellation leaked its observer or reservation");
            } finally {
                timeout.Cancel();
                try { game.GetAwaiter().GetResult(); } catch (OperationCanceledException) { }
            }
        } finally { directory.Delete(true); }
    }

    private static void FailedHandoff() {
        var session = new LauncherSession();
        foreach (bool scheduling in new[] { false, true }) {
            using var watch = new Watch(session, 0);
            watch.Pipes.Set();
            try {
                watch.Run(!scheduling, scheduling);
                throw new Exception("watcher initialization failure was swallowed");
            } catch (IOException error) when (error.Message.StartsWith("controlled", StringComparison.Ordinal)) { }
            watch.Lifetime.EndLaunch();
            watch.WaitFinished();
            Check(!watch.Healthy && watch.CoreLoader.HasExited && watch.Kills == 1, "startup exception orphaned the game");
        }

        var root = Directory.CreateTempSubdirectory("lf-abort-");
        try {
            using var child = Start(root.FullName);
            LaunchLifetime? launch = null;
            var service = new LaunchApplicationService<object, object, object, object, object>(new() {
                IsActive = () => false, ResolveTarget = _ => new(),
                Reserve = _ => launch = session.TryBeginLaunch(new(root.FullName, root.FullName)),
                Start = _ => {
                    launch!.AttachEntry(child);
                    throw new IOException("after creation, before storing the handle");
                }
            });
            try { service.Start(); throw new Exception("throwing start returned"); }
            catch (IOException) { }
            Check(launch!.Settled.Wait(8000) && child.HasExited && !session.Instances.IsAnyLocked &&
                session.Games.Count == 0 && session.Launching == null, "the rejected startup leaked its child or lock");
        } finally { root.Delete(true); }
    }

    private sealed class Instance(string path) : LegacyMcInstance<Instance, DayOfWeek, DayOfWeek>(path,
        new LegacyMinecraftInstanceHost<Instance>());
    private sealed class Options : ILegacyLaunchOptions<Instance> {
        public string ServerIp { get; set; } = "";
        public string SaveBatch { get; set; } = null!;
        public Instance Instance { get; set; } = null!;
        public List<string> ExtraGameArgs { get; } = [];
        public string QuickPlayWorld { get; set; } = null!;
        public PersonalOptionsSessionData PersonalOptions { get; set; } = null!;
        public QuickPlaySessionData QuickPlay { get; set; } = null!;
        public string EnvironmentPoint { get; set; } = "";
    }

    private static void Destination() {
        var root = Directory.CreateTempSubdirectory("lf-destination-");
        try {
            var session = new LauncherSession();
            string version = root.CreateSubdirectory("versions").CreateSubdirectory("example").FullName;
            var instance = new Instance(version) {
                JsonText = "{}", JsonObject = new JObject(), Version = new McVersion("1.20.1")
            };
            var target = new LaunchLocation(version, version);
            var options = new Options { Instance = instance };
            int hints = 0;
            var engine = new LegacyLaunchEngine<Instance, DayOfWeek, DayOfWeek, Options, ILegacyLaunchLoginData,
                ILegacyLaunchServerData, ILegacyLaunchMicrosoftData, ILegacyLaunchOfflineData, object>(new() {
                Options = () => options, StoreOptions = value => options = value, SelectedInstance = () => instance,
                LaunchLifetime = () => session.Launching, Hint = (_, _) => hints++,
                ReadInteger = (_, _) => 1, ReadString = (name, _) => name == "VersionServerEnter"
                    ? throw new Exception("The launch re-read the server from the active shell.") : "",
                PrepareQuickPlay = (_, world, args, script) => {
                    if (script) throw new Exception("A later script path took effect.");
                    if (world is not null) QuickPlayWorldRules.ApplyTarget(args, instance.Version, world, null);
                    return null!;
                }
            });
            foreach (string? server in new[] { null, "localhost:25570" })
                foreach (string? world in new[] { null, "World" }) {
                    if (world != null && server != null) continue;
                    var launch = session.TryBeginLaunch(target)!;
                    try {
                        launch.Capture(new(target, root.FullName, new(AccountProvider.Offline, "local"),
                            new(0, null), 1024, new(854, 480), [], server, world));
                        options.SaveBatch = "later.bat";
                        options.QuickPlayWorld = world is null ? "LaterWorld" : null!;
                        options.ServerIp = "";
                        string[] expected = world is not null ? ["--quickPlaySingleplayer", world] :
                            server is not null ? ["--quickPlayMultiplayer", server] : [];
                        if (!engine.McLaunchArgumentsGame().SequenceEqual(expected))
                            throw new Exception("A later destination replaced the admitted one.");
                    } finally { launch.EndLaunch(); }
                }
            if (engine.McLaunchStart(new Options { Instance = instance, ServerIp = "localhost", QuickPlayWorld = "World" }) ||
                hints != 1) throw new Exception("Conflicting explicit targets did not stop at admission.");
        } finally { root.Delete(true); }
    }

    private static void Ordered() {
        var directory = Directory.CreateTempSubdirectory("lf-reentrant-");
        try {
            var session = new LauncherSession();
            var launch = session.TryBeginLaunch(new(directory.FullName, directory.FullName))!;
            var observed = new ConcurrentQueue<GameProcessSnapshot>();
            session.GameChanged += update => {
                if (update.Change == GameProcessChange.Created) launch.Ready();
                if (update.Change == GameProcessChange.Ready) launch.Exited(23);
            };
            session.GameChanged += _ => throw new IOException("a detached observer");
            session.GameChanged += observed.Enqueue;
            launch.Created(901);
            Parallel.For(0, 16, _ => {
                launch.Ready();
                launch.EndLaunch();
                launch.Exited(0);
            });
            Check(observed.Select(value => value.Revision).SequenceEqual([1L, 2, 3]) &&
                observed.Last() is { ExitCode: 23, LastGame: true, Crashed: true } && session.Games.Count == 0 &&
                launch.Settled.IsCompleted, "reentrant callbacks resurrected the game or reordered the final exit");
        } finally { directory.Delete(true); }
    }
}

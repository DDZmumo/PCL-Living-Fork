// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using PCLCS;
using PCLCS.Applications;

internal static partial class MmcSessionTests {
    internal static IEnumerable<(string Name, Action Run)> HeadlessMonitorCases() {
        yield return ("MMC registration failures terminate the owned child and preserve its pin until reconciliation",
            FailedHeadlessRegistration);
        yield return ("MMC exit retry retains the instance lease and reports nonzero PostExit once without changing game exit",
            () => MonitorExitRetry(false).GetAwaiter().GetResult());
        yield return ("MMC failed PostExit emits only a stage diagnostic and cannot block verified exit",
            () => MonitorExitRetry(true).GetAwaiter().GetResult());
        foreach (string outcome in new[] { "clean", "crash", "cancel", "stop" }) {
            yield return ("Headless verified MMC process, pipes and durable Java pin through " + outcome,
                () => MonitorHeadless(outcome).GetAwaiter().GetResult());
        }
    }

    private sealed class RetryExitPin(IMmcJavaSessionPin pin, Action firstFailure) : IMmcJavaSessionPin {
        internal int Attempts { get; private set; }
        public MmcExecutableIdentity Identity => pin.Identity;
        public void KeepForRecovery() => pin.KeepForRecovery();
        public void Dispose() => pin.Dispose();
        public void CompleteVerifiedExit() {
            if (++Attempts == 1) {
                firstFailure();
                throw new IOException("Transient test pin release failure.");
            }
            pin.CompleteVerifiedExit();
        }
    }

    private static async Task MonitorExitRetry(bool throwInHook) {
        using Fixture fixture = new();
        var input = fixture.Request();
        input.StartInfo.RedirectStandardOutput = true;
        input.StartInfo.RedirectStandardError = true;
        input.StartInfo.ArgumentList.Add("--headless-monitor");
        input.StartInfo.ArgumentList.Add("clean");
        var owner = new LauncherSession();
        var lifetime = owner.TryBeginLaunch(new(fixture.Root, input.StartInfo.WorkingDirectory))!;
        var id = Guid.NewGuid();
        string exit = Path.Combine(fixture.Sessions, id.ToString("N"), "Exited.record");
        bool protectedDuringRetry = false, hookAfterExit = false;
        int hooks = 0;
        var diagnostics = new List<string>();
        RetryExitPin? retry = null;
        try {
            MmcRunningSession running;
            using (var lease = fixture.Lease()) {
                running = MmcSessions.Launch(lease, input with { SessionId = id }, () => { }, (_, image) =>
                    retry = new(new FixturePin(image, fixture.PinFile), () => {
                        protectedDuringRetry = owner.ManagedGames.HasActive && owner.Instances.IsLocked(fixture.Root) &&
                            !lifetime.Settled.IsCompleted && File.Exists(fixture.PinFile) && File.Exists(exit);
                    }));
            }
            // A typed callback stands in for PostExit. No command is executed.
            var result = await GameProcessRunner.MonitorManagedAsync(owner, lifetime, running, default, (error, text) => {
                if (error && text.StartsWith("MMC PostExitCommand")) diagnostics.Add(text.ToString());
            }, () => {
                hooks++;
                hookAfterExit = File.Exists(exit) && File.Exists(fixture.PinFile);
                if (throwInHook) throw new IOException("sensitive fixture command text");
                return 23;
            }).WaitAsync(TimeSpan.FromSeconds(20));
            Equal(0, result.ExitCode);
            Equal(true, result.Ready);
        } finally { lifetime.EndLaunch(); }
        Equal(2, retry!.Attempts);
        Equal(1, hooks);
        Equal(true, hookAfterExit && protectedDuringRetry);
        Equal(throwInHook ? "MMC PostExitCommand · failed\n" : "MMC PostExitCommand · exit 23\n", diagnostics.Single());
        Equal(true, lifetime.Settled.IsCompleted && !owner.Instances.IsAnyLocked && !owner.ManagedGames.HasActive);
        Equal(false, File.Exists(fixture.PinFile));
        Equal(false, owner.HasRunningGames);
        Equal(true, File.Exists(Path.Combine(fixture.Root, "PCL", "MmcSessionHistory", id.ToString("N"), "Exited.record")));
    }

    private static void FailedHeadlessRegistration() {
        foreach (var fault in new[] { MmcSessionCheckpoint.ProcessCreated, MmcSessionCheckpoint.RunningPersisted }) {
            using Fixture fixture = new();
            var store = new MmcJavaPinStore(Path.Combine(fixture.Scope, "pins"));
            var input = fixture.Request();
            using var lease = fixture.Lease();
            Process? child = null;
            Guid id = Guid.NewGuid();
            try {
                Throws<IOException>(() => MmcSessions.Launch(lease, input with { SessionId = id }, () => { },
                    (sessionId, identity) => store.Acquire(sessionId, identity, fixture.Id, fixture.Root), checkpoint => {
                        if (checkpoint != fault) return;
                        fixture.WaitChild();
                        child = Process.GetProcessById(fixture.ChildPid());
                        throw new IOException("Controlled registration interruption");
                    }));
                Equal(true, child != null && child.WaitForExit(3000));
                string home = Path.GetDirectoryName(input.JavaIdentity.ExecutablePath)!;
                Throws<IOException>(() => store.EnterMaintenance(home, TimeSpan.Zero).Dispose());
                Equal(true, File.Exists(Path.Combine(fixture.Sessions, id.ToString("N"), "Exited.record")));
                var settled = MmcSessions.Reconcile(lease, id, new MmcSessionProcessInspector(), store.ReleaseVerified);
                Equal(MmcSessionObservation.ProvenExited, settled.Observation);
                using var maintenance = store.EnterMaintenance(home, TimeSpan.Zero);
                MmcSessions.AssertNoActive(lease);
            } finally { child?.Dispose(); }
        }
    }

    // This is a real owned child, not a Java or Windows platform capability simulation.
    private static int HeadlessMonitorChild(string outcome, string stopFile) {
        Console.Out.WriteLine(new string('a', 100_000));
        Console.Error.WriteLine("Created textures test-atlas");
        Console.Error.Flush();
        if (outcome is "stop" or "cancel") {
            var elapsed = Stopwatch.StartNew();
            while (!File.Exists(stopFile) && elapsed.ElapsedMilliseconds < 15000) Thread.Sleep(10);
            return 99;
        }
        Console.Error.WriteLine(new string('b', 100_000));
        return outcome == "crash" ? 23 : 0;
    }

    private static async Task MonitorHeadless(string outcome) {
        using Fixture fixture = new();
        string pins = Path.Combine(fixture.Scope, "pins");
        var store = new MmcJavaPinStore(pins);
        var session = new LauncherSession();
        var input = fixture.Request();
        var lifetime = session.TryBeginLaunch(new(fixture.Root, input.StartInfo.WorkingDirectory))!;
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var events = new List<GameProcessSnapshot>();
        bool active = false, protectedJava = false;
        string javaHome = Path.GetDirectoryName(input.JavaIdentity.ExecutablePath)!;
        session.GameChanged += value => {
            events.Add(value);
            if (!value.Ready || value.ProcessesExited) return;
            active = session.Instances.IsAnyLocked && session.ManagedGames.HasActive;
            try { using var lease = store.EnterMaintenance(javaHome, TimeSpan.Zero); }
            catch (IOException) { protectedJava = true; }
            if (outcome == "cancel") cancel.Cancel();
            if (outcome == "stop") session.StopGame(value.SessionId);
        };
        input.StartInfo.RedirectStandardOutput = true;
        input.StartInfo.RedirectStandardError = true;
        input.StartInfo.ArgumentList.Add("--headless-monitor");
        input.StartInfo.ArgumentList.Add(outcome);
        Guid sessionId = Guid.NewGuid();
        var binding = new MmcSessionRuntimeBinding(new string('b', 64));
        CreateMutable(fixture.Root, sessionId, binding);
        try {
            MmcRunningSession running;
            using (var lease = fixture.Lease()) {
                running = MmcSessions.Launch(lease, input with { SessionId = sessionId, RuntimeBinding = binding },
                    () => { }, (id, identity) => store.Acquire(id, identity, fixture.Id, fixture.Root));
            }
            var monitor = GameProcessRunner.MonitorManagedAsync(session, lifetime, running, cancel.Token);
            try {
                var result = await monitor;
                Equal(true, result.Ready);
                if (outcome == "stop") Equal(true, result.ExitCode != 99);
                else Equal(outcome == "crash" ? 23 : 0, result.ExitCode);
                Equal(false, outcome == "cancel");
            } catch (OperationCanceledException) when (outcome == "cancel" && cancel.IsCancellationRequested) { }
        } finally { lifetime.EndLaunch(); }
        Equal(true, active && protectedJava);
        Equal(true, lifetime.Settled.IsCompleted && !session.Instances.IsAnyLocked && !session.ManagedGames.HasActive);
        Equal(false, session.HasRunningGames);
        Equal(true, events.Count >= 3 && events[0].FirstGame && events[^1].LastGame);
        Equal(true, events[^1].ProcessesExited && events[^1].ExitCode.HasValue);
        Equal(outcome == "clean", events[^1].NormalExit);
        Equal(false, session.StopGame(lifetime.SessionId));
        Equal(false, Directory.EnumerateFiles(pins, "*.json", SearchOption.AllDirectories).Any());
        using var maintenance = store.EnterMaintenance(javaHome, TimeSpan.Zero);
        Equal(0, Directory.GetFileSystemEntries(fixture.Sessions).Length);
        Equal(true, File.Exists(Path.Combine(fixture.Root, "PCL", "MmcSessionHistory", sessionId.ToString("N"), "Exited.record")));
        Equal(false, Directory.Exists(Path.Combine(fixture.Root, "PCL", "MmcRuntime", "sessions", sessionId.ToString("N"))));
    }
}

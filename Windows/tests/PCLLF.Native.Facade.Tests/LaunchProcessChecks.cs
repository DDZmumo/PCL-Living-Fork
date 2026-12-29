using System.Diagnostics;
using Newtonsoft.Json.Linq;
using PCL;
using PCLCS;

namespace PCLLF.Native.Facade.Tests;

// LF's real Main process/wait adapters, LoaderCombo, Watcher and local-session
// callbacks stay in use. The OS executable boundary is an explicitly controlled
// cmd.exe script, not Minecraft; login, Java discovery, remote files and HWND
// discovery are outside this fixture and are never reported as game validation.
// Behavior provenance: LF f4aa0fae62c3ee8af24c81e61844c8fdd13c8983 and
// 50b028da5fcad2226d74d901a41d8c43a249bfb2/ModLaunch.vb, ModWatcher.vb,
// PersonalGameSettings.vb and QuickPlayWorlds.vb; upstream PCL
// 5ef81e490ae46b1100d61e33d0183094c7a80ca8. No CE code is copied here.
internal static class LaunchProcessChecks
{
    internal static void Run(FixtureEnvironment environment)
    {
        CheckLaunchWakeup();
        CheckRepairBarrier();
        RunExit(environment, 0);
        RunExit(environment, 23);
        RunCancel(environment);
        RunForcedExit(environment);
        RunQuietExit(environment);
        RunClosingNotice(environment);
        environment.AssertNoForbiddenIo();
    }

    private static void CheckRepairBarrier()
    {
        var service = Native.Field(typeof(ModLaunch), "Service").GetValue(null)!;
        foreach (bool preserve in new[] { false, true })
        foreach (bool optimize in new[] { false, true })
        foreach (var expected in new[] { LegacyLaunchState.Finished, LegacyLaunchState.Failed, LegacyLaunchState.Canceled }) {
            using var started = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            int recovered = 0, inspected = 0, memoryRuns = 0;
            var task = new ModLoader.LoaderTask<string, int>("Delayed client repair", _ => {
                started.Set();
                if (!release.Wait(5000)) throw new TimeoutException("Fixture did not release the repair.");
                if (expected == LegacyLaunchState.Failed) throw new IOException("Simulated repair failure");
            });
            var combo = new ModLoader.LoaderCombo<string>("Client repair", new ModLoader.LoaderBase[] { task }) { Block = false };
            var repair = new LegacyLaunchExistingStep { Name = "Client repair", Block = false,
                Task = new LegacyLaunchTaskPort { Source = combo }, PreserveMetadata = preserve };
            var memory = optimize ? new LegacyLaunchIntStep { Name = "Memory", Work = _ => Interlocked.Increment(ref memoryRuns) } : null;
            var steps = (List<LegacyLaunchStep>)Native.Call(service.GetType(), "BuildClientLaunchSteps", service, repair, memory)!;
            int fix = steps.IndexOf(repair);
            Native.Check(fix == (optimize ? 3 : 2) && (!optimize || ReferenceEquals(memory, steps[fix - 1])) &&
                steps[fix + 1].Name == "恢复未完成的存档操作" && steps[fix + 2].Name == "检查模组依赖" &&
                steps[fix + 3] is LegacyLaunchStringStep && steps.FindIndex(s => s is LegacyLaunchProcessStep) > fix + 3,
                "The production launch plan did not put file repair before recovery and launch readers.");
            // Run the actual plan segment. Exclude Java/login and process creation from
            // this offline fixture; replace only the work delegates of the file readers.
            ((LegacyLaunchIntStep)steps[fix + 1]).Work = _ => Interlocked.Increment(ref recovered);
            ((LegacyLaunchIntStep)steps[fix + 2]).Work = _ => Interlocked.Increment(ref inspected);
            steps.RemoveRange(fix + 3, steps.Count - fix - 3);
            steps.RemoveRange(0, 2);
            var operation = (LegacyLaunchOperation)Native.Static("PCL.ModLaunch", "CreateLaunchCombo", "Repair barrier", steps)!;
            try {
                operation.Start();
                VisualAssetChecks.Pump(() => started.IsSet && (!optimize || Volatile.Read(ref memoryRuns) == 1),
                    "delayed file repair", 4000);
                VisualAssetChecks.Observe(75);
                Native.Check(combo.Block && recovered == 0 && inspected == 0,
                    "A launch reader ran while the repair was still blocked.");
                if (expected == LegacyLaunchState.Canceled) operation.Cancel();
                release.Set();
                VisualAssetChecks.Pump(() => operation.State == expected, $"repair state {expected}", 4000);
                VisualAssetChecks.Drain();
                int allowed = expected == LegacyLaunchState.Finished ? 1 : 0;
                Native.Check(recovered == allowed && inspected == allowed, "Repair failure or cancellation let later launch steps run.");
            } finally {
                release.Set();
                if (operation.State == LegacyLaunchState.Loading) operation.Cancel();
            }
        }
        Console.WriteLine("PASS delayed, failed and canceled client repair gates recovery and dependencies with both metadata policies and memory optimization on and off.");
    }

    private static void CheckLaunchWakeup()
    {
        var loader = new ModLoader.LoaderTask<int, int>("Launch wait fixture", _ => { });
        loader.State = ModBase.LoadState.Loading;
        using var entered = new ManualResetEventSlim();
        var waiter = new Thread(() => {
            entered.Set();
            loader.WaitForProgressTick(3000);
        }) { IsBackground = true };
        waiter.Start();
        Native.Check(entered.Wait(2000) && SpinWait.SpinUntil(() =>
            (waiter.ThreadState & System.Threading.ThreadState.WaitSleepJoin) != 0, 1500) && !waiter.Join(25),
            "The progress waiter returned before the state change.");
        var elapsed = Stopwatch.StartNew();
        loader.State = ModBase.LoadState.Finished;
        Native.Check(waiter.Join(1500) && loader.State == ModBase.LoadState.Finished,
            "Launch completion failed to wake the waiting worker.");
        Console.WriteLine($"PASS launch worker woke {elapsed.ElapsedMilliseconds} ms after the state change.");
    }

    private static void RunForcedExit(FixtureEnvironment environment)
    {
        using LaunchProcessChecksScope scope = new(environment, "forced-stop-no-final-log", 0);
        try
        {
            scope.CheckLegacyServerArguments();
            scope.Prepare(); scope.Start();
            scope.Wait(() => ModLaunch.McLaunchWatcher is not null, "forced-stop watcher construction");
            scope.Child.StandardInput.WriteLine("begin"); scope.Child.StandardInput.Flush();
            scope.Wait(() => scope.Plan.State == ModBase.LoadState.Finished && ModLaunch.McLaunchWatcher.State == ModWatcher.Watcher.MinecraftState.Running &&
                ModLaunch.McLaunchWatcher.WaitingLog.Count == 0, "forced-stop Running and drained output");
            scope.CheckTracked();
            ModLaunch.McLaunchWatcher.Kill();
            scope.WaitStopped();
            scope.Wait(() => scope.LiveLog.ExitedGameDirectory == scope.ExpectedGameDirectory, "log directory after forced exit");
            Native.Check(scope.Child.HasExited && !ModWatcher.HasRunningMinecraft &&
                scope.ProcessStopped == 1 && scope.PersonalFinished == 1 && scope.QuickFinished == 1 && scope.HealthyCalls == 1 && !scope.LastHealthy && !scope.HasSessionFiles(),
                "Forced-stop real Watcher skipped exactly-once exit/session cleanup after the last log was drained.");
            Native.Check(scope.Analyzers == 0 && scope.CrashHints == 0,
                "Explicit forced stop must not produce a crash analysis or a healthy checkpoint.");
            scope.CheckLaunchProtection();
            Console.WriteLine("PASS native launch-process forced stop: real Kill/exit without final logs cleans sessions exactly once after process exit.");
        }
        catch (Exception error) { scope.RecordPrimary(error); throw; }
    }

    private static void RunQuietExit(FixtureEnvironment environment)
    {
        using LaunchProcessChecksScope scope = new(environment, "physical-exit-empty-log-tail", 0);
        try
        {
            scope.Prepare(); scope.Start();
            scope.Wait(() => ModLaunch.McLaunchWatcher is not null, "quiet-exit watcher construction");
            scope.Child.StandardInput.WriteLine("begin"); scope.Child.StandardInput.Flush();
            scope.Wait(() => scope.Plan.State == ModBase.LoadState.Finished && ModLaunch.McLaunchWatcher.State == ModWatcher.Watcher.MinecraftState.Running,
                "quiet-exit Running");
            object monitor = Native.Get(ModLaunch.McLaunchWatcher, "Native")!;
            // Serialize the real log handoff so the owned process has exited
            // but EOF notifications cannot serve as an accidental exit trigger.
            lock (Native.Get(monitor, "waitingLogLock")!)
            {
                scope.Child.StandardInput.WriteLine("finish"); scope.Child.StandardInput.Flush(); scope.Child.StandardInput.Close();
                Native.Check(scope.Child.WaitForExit(5000), "Owned quiet-exit process did not end.");
                ModLaunch.McLaunchWatcher.WaitingLog.Clear();
                Native.Call(monitor.GetType(), "TimerLog", monitor);
                Native.Check(scope.ProcessStopped == 1 && scope.PersonalFinished == 1 && scope.QuickFinished == 1 && scope.LastHealthy,
                    "An empty log queue prevented physical-exit cleanup.");
            }
            scope.WaitStopped(); scope.CheckFinished(true);
            Native.Check(scope.ProcessStopped == 1 && scope.HealthyCalls == 1, "Delayed EOF repeated stopped callbacks.");
            Console.WriteLine("PASS native launch-process quiet exit: physical exit with an empty real log handoff completes once before delayed EOF.");
        }
        catch (Exception error) { scope.RecordPrimary(error); throw; }
    }

    private static void RunClosingNotice(FixtureEnvironment environment)
    {
        using LaunchProcessChecksScope scope = new(environment, "closing-notice-before-process-exit", 0);
        try
        {
            scope.PrepareClosingNotice(); scope.Start();
            scope.Wait(() => ModLaunch.McLaunchWatcher is not null, "closing-notice watcher construction");
            scope.Child.StandardInput.WriteLine("begin"); scope.Child.StandardInput.Flush();
            scope.Wait(() => scope.Plan.State == ModBase.LoadState.Finished && ModLaunch.McLaunchWatcher.State == ModWatcher.Watcher.MinecraftState.Running,
                "closing-notice Running");
            scope.Child.StandardInput.WriteLine("closing"); scope.Child.StandardInput.Flush();
            scope.Wait(() => ModLaunch.McLaunchWatcher.LatestLog.Contains("Someone is closing me!"), "real early closing notice");
            Native.Check(!scope.Child.HasExited && ModWatcher.HasRunningMinecraft && scope.ProcessStopped == 0 && scope.HasSessionFiles(),
                "A closing notice released a still-live process or completed its sessions early.");
            scope.Child.StandardInput.WriteLine("finish"); scope.Child.StandardInput.Flush(); scope.Child.StandardInput.Close();
            scope.WaitStopped(); scope.CheckFinished(true);
            Native.Check(!ModWatcher.HasRunningMinecraft && scope.ProcessStopped == 1 && scope.PersonalFinished == 1 && scope.QuickFinished == 1,
                "Early closing notice lost the later physical-exit cleanup.");
            Console.WriteLine("PASS native launch-process early closing notice: ownership remains until actual process exit and callbacks complete once.");
        }
        catch (Exception error) { scope.RecordPrimary(error); throw; }
    }

    private static void RunExit(FixtureEnvironment environment, int code)
    {
        using LaunchProcessChecksScope scope = new(environment, code == 0 ? "normal" : "abnormal", code);
        try
        {
            if (code == 0) scope.CheckOrdinaryArguments();
            scope.Prepare();
            scope.Start();
            scope.Wait(() => ModLaunch.McLaunchWatcher is not null, "real Main watcher construction");
            Process child = scope.Child;
            Native.Check(!child.HasExited && ReferenceEquals(ModLaunch.McLaunchProcess, child) &&
                ReferenceEquals(ModLaunch.McLaunchWatcher.GameProcess, child), "Run/Wait did not pass the same owned process into the genuine Main watcher.");
            scope.CheckTracked();
            child.StandardInput.WriteLine("begin"); child.StandardInput.Flush();
            scope.Wait(() => scope.Plan.State == ModBase.LoadState.Finished && ModLaunch.McLaunchWatcher.State == ModWatcher.Watcher.MinecraftState.Running && scope.Hidden == 1 &&
                ModLaunch.McLaunchWatcher.LatestLog.Contains(scope.OutputMarker) && ModLaunch.McLaunchWatcher.LatestLog.Contains(scope.ErrorMarker),
                "real log-progress Running state and launch completion");
            string streamed = scope.LiveLog.ReadBatch();
            Native.Check(streamed.Contains("[启动性能][普通] 启动进程") && streamed.Contains("等待游戏窗口出现") &&
                streamed.Contains("累计"), "Launch timing did not reach the ordinary live log.");
            Native.Check(streamed.Contains(scope.OutputMarker) && streamed.Contains(scope.ErrorMarker),
                "The launch log did not receive both watcher pipes.");
            Native.Check(scope.LiveLog.ExitedGameDirectory is null, "Running game exposed an exit-only log directory.");
            if (code != 0) scope.LiveLog.Close();
            else {
                string logs = Directory.CreateDirectory(Path.Combine(scope.ExpectedGameDirectory, "logs")).FullName;
                using var file = new StreamWriter(Path.Combine(logs, "debug.log"));
                file.WriteLine("first-file-line --accessToken file-secret");
                file.WriteLine("\"accessToken\":");
                file.WriteLine("    \"split-secret\"");
                file.WriteLine("[Render thread/ERROR]: AuthorizationException: denied");
                file.WriteLine("    at example.Game.enter(Game.java:42)");
                string line = new('x', 1024);
                for (int i = 0; i < 8300; i++) {
                    file.WriteLine(line);
                    scope.LiveLog.Write(line);
                }
                file.WriteLine("last-file-line");
                scope.LiveLog.Write("Caused by: " + new string('y', 10000) + " last-console-line");
                scope.LiveLog.Write("Authorization: Bearer private-value");
                scope.LiveLog.Write("    private-continuation");
            }
            Native.Check(ModWatcher.HasRunningMinecraft && scope.Hidden == 1 && scope.Restored == 0,
                "Actual launch End/group visibility behavior changed before process exit.");
            Native.Check(Settings.Get<int>("SystemLaunchCount") == scope.InitialLaunchCount + 1, "Actual End did not persist exactly one launch-count increment.");
            scope.CheckLaunchCountPersisted(true);
            Native.Check(ModLaunch.McLaunchWatcher.LatestLog.Any(line => line == scope.OutputMarker) &&
                ModLaunch.McLaunchWatcher.LatestLog.Any(line => line == scope.ErrorMarker), "Actual Watcher did not receive both controlled stdout and stderr.");
            child.StandardInput.WriteLine("finish"); child.StandardInput.Flush(); child.StandardInput.Close();
            scope.WaitStopped();
            Native.Check(child.HasExited && child.ExitCode == code, "Owned process did not return its required real exit code.");
            if (code == 0) {
                scope.Wait(() => scope.LiveLog.ExitedGameDirectory == scope.ExpectedGameDirectory, "log directory after normal exit");
                string path = Path.Combine(scope.ExpectedGameDirectory, "export.zip");
                var result = scope.LiveLog.ExportStackAsync(path).GetAwaiter().GetResult();
                Native.Check(result.Success, result.Message);
                using (var zip = System.IO.Compression.ZipFile.OpenRead(path)) {
                    string Read(string name) {
                        var entry = zip.GetEntry(name);
                        Native.Check(entry is { Length: > 8 * 1024 * 1024 }, "Missing or truncated stack entry: " + name);
                        using var input = new StreamReader(entry!.Open());
                        return input.ReadToEnd();
                    }
                    string console = Read("运行输出.log");
                    string debug = Read("logs/debug.log");
                    Native.Check(console.Contains(scope.OutputMarker) && console.Contains(scope.ErrorMarker) &&
                        console.Contains("last-console-line") && !console.Contains("private-value") && !console.Contains("private-continuation") &&
                        debug.Contains("first-file-line") && debug.Contains("last-file-line") && debug.Contains("example.Game.enter") &&
                        !debug.Contains("file-secret") && !debug.Contains("split-secret"),
                        "The archive lost a stack frame or leaked a secret.");
                }
                Console.WriteLine("PASS full stack archive: both game pipes and debug.log beyond 8 MiB, long lines, folded header redaction.");
                scope.LiveLog.Close();
            }
            Native.Check(ModLaunch.McLaunchWatcher.State == (code == 0 ? ModWatcher.Watcher.MinecraftState.Ended : ModWatcher.Watcher.MinecraftState.Crashed),
                "Actual Watcher exit classification changed.");
            Native.Check(!ModWatcher.HasRunningMinecraft && scope.Restored == 1 && scope.ProcessStopped == 1 &&
                scope.PersonalFinished == 1 && scope.QuickFinished == 1 && scope.HealthyCalls == 1 && scope.LastHealthy == (code == 0),
                "Actual exactly-once stopped/local-session/healthy callbacks or global restore did not complete.");
            scope.CheckFinished(code == 0);
            if (code != 0)
                Native.Check(scope.CrashHints == 1 && scope.Analyzers == 1 && scope.AnalysisCompleted == 1 && scope.AnalysisDialogs == 1,
                    "The real delayed crash analyzer did not collect/prepare/analyze/output under owned roots.");
            else Native.Check(scope.CrashHints == 0 && scope.Analyzers == 0, "Successful controlled exit unexpectedly entered crash analysis.");
            Dictionary<string, string> profileBefore = scope.ProfileSnapshot();
            int callbacks = scope.ProcessStopped + scope.PersonalFinished + scope.QuickFinished + scope.HealthyCalls;
            Native.Static("PCL.PersonalGameSettings", "RecoverExitedSessions");
            Native.Static("PCL.QuickPlayWorlds", "RecoverExitedSessions");
            Native.Check(callbacks == scope.ProcessStopped + scope.PersonalFinished + scope.QuickFinished + scope.HealthyCalls &&
                !scope.HasSessionFiles() && scope.SameProfile(profileBefore), "Cold recovery rewrote completed profile data or left a stale process journal.");
            Console.WriteLine("PASS native launch-process " + (code == 0 ? "normal0" : "abnormal23") +
                ": genuine Main adapters/combo/process/Watcher, both redirected channels, actual local-session cleanup and " +
                (code == 0 ? "healthy checkpoint; controlled cmd fixture, not Minecraft." : "unhealthy checkpoint plus real delayed crash analysis; controlled cmd fixture, not Minecraft."));
        }
        catch (Exception error) { scope.RecordPrimary(error); throw; }
    }

    private static void RunCancel(FixtureEnvironment environment)
    {
        using LaunchProcessChecksScope scope = new(environment, "cancel-after-start", 0);
        try
        {
            scope.Prepare(); scope.CancelAfterStart = true; scope.Start();
            scope.Wait(() => scope.Plan.State is ModBase.LoadState.Canceled or ModBase.LoadState.Failed, "actual launch cancellation");
            scope.Wait(() => scope.Child.HasExited, "original Run cancellation kill before fixture cleanup");
            scope.WaitStopped();
            Native.Check(scope.Plan.State == ModBase.LoadState.Canceled && scope.Child.HasExited &&
                scope.ProcessStarts == 1 && ModLaunch.McLaunchProcess is null && ModLaunch.McLaunchWatcher is null,
                "Canceled real process step stored its output, started Wait, or left the owned process alive.");
            Native.Check(scope.ProcessStopped == 0 && scope.PersonalFinished == 0 && scope.QuickFinished == 0 &&
                scope.Analyzers == 0 && Settings.Get<int>("SystemLaunchCount") == scope.InitialLaunchCount && !scope.HasSessionFiles(), "Canceled pre-Watcher launch manufactured stopped/finish/crash callbacks or tracked journals.");
            scope.CheckLaunchCountPersisted(false);
            Console.WriteLine("PASS native launch-process cancel-after-start: real Loader.Cancel and original Run post-start cancellation kill/discard; no real game/authorization claim.");
        }
        catch (Exception error) { scope.RecordPrimary(error); throw; }
    }
}

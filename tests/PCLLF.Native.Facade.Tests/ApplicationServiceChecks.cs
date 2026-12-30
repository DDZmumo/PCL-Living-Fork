// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System.Reflection;
using PCL;
using PCLCS.Applications;

namespace PCLLF.Native.Facade.Tests;

internal static class ApplicationServiceChecks {
    private static void CheckRetryAdmission(string folder) {
        object pack = Native.Call(typeof(ModModpack), "CreateHost", null)!;
        var names = (Func<string, IEnumerable<string>>)Native.Get(pack, "TaskbarNamesForFolder")!;
        var factory = typeof(ModDownloadLib).GetNestedType("InstallLoaderFactory", Native.Flags)!;
        object downloads = Activator.CreateInstance(factory, nonPublic: true)!;
        bool DownloadBlocked(string name) => ((IEnumerable<string>)Native.Call(factory, "TaskbarNames", downloads)!).Contains(name);
        string target = Path.Combine(folder, "versions", "retry");
        string other = Path.Combine(folder, "other", "versions", "retry");
        var active = new ModLoader.LoaderCombo<string>("other running task", []) { State = ModBase.LoadState.Loading };
        var item = new ModLoader.LoaderCombo<string>("retry fixture", []) { TaskTargetPath = target };
        ModLoader.LoaderTaskbar.Add(active);
        ModLoader.LoaderTaskbar.Add(item);
        try {
            foreach (var state in new[] { ModBase.LoadState.Waiting, ModBase.LoadState.Loading,
                ModBase.LoadState.Failed, ModBase.LoadState.Finished, ModBase.LoadState.Canceled }) {
                item.State = state;
                bool blocked = state is ModBase.LoadState.Waiting or ModBase.LoadState.Loading;
                Native.Check(names(target.ToUpperInvariant() + Path.DirectorySeparatorChar).Contains(item.Name) == blocked &&
                    !names(other).Contains(item.Name) && DownloadBlocked(item.Name) == blocked &&
                    ModLoader.LoaderTaskbar.Contains(item), $"Wrong retry decision or task history mutation for {state}.");
            }
        } finally {
            ModLoader.LoaderTaskbar.Remove(item);
            ModLoader.LoaderTaskbar.Remove(active);
        }
    }

    private static void CheckLoaderPresentation() {
        var host = ModLoader.Desktop;
        var dispatch = host.RunInUi;
        var capture = host.RunInUiWait;
        var pending = new Queue<Action>();
        int reads = 0, completed = 0, events = 0;
        var task = new ModLoader.LoaderTask<int, int>("desktop snapshot", _ => { }, () => 41);
        try {
            host.RunInUiWait = read => {
                Native.Check(!Monitor.IsEntered(task.LockState), "Desktop input captured under the scheduling lock.");
                reads++;
                read();
            };
            int input = 0;
            Native.Check(task.ShouldStart(ref input) && input == 41 && reads == 1, "Value-type input lost its original delegate.");
            Native.Check(task.StartGetInput(42) == 42 && reads == 1, "Explicit input reread the page.");
            var login = new ModLoader.LoaderTask<string, string>("prepared snapshot", _ => { },
                () => throw new InvalidOperationException("Prepared input must not read live controls.")) { PreparedInput = () => "admitted" };
            Native.Check(login.StartGetInput() == "admitted" && reads == 1, "Prepared input lost precedence.");
            task.OnStateChangedUi += (_, next, _) => { if (next == ModBase.LoadState.Finished) events++; };
            task.OnTaskbarCompletion(_ => completed++);
            task.State = ModBase.LoadState.Loading;
            host.RunInUi = pending.Enqueue;
            task.State = ModBase.LoadState.Finished;
            host.RunInUi = dispatch;
            task.State = ModBase.LoadState.Loading;
            while (pending.TryDequeue(out var notify)) notify();
            Native.Check(task.LoadingState == LauncherLoadingState.Run && events == 1 && completed == 1 &&
                !task.HasPendingTaskbarWork, "A queued desktop notification replaced a new run or lost terminal work.");
        } finally {
            host.RunInUi = dispatch;
            host.RunInUiWait = capture;
        }
    }

    private static void CheckFontWarmup() {
        var missing = new FileNotFoundException("missing font");
        var invalidUri = new UriFormatException();
        var malformed = new FileFormatException("malformed font");
        var denied = new UnauthorizedAccessException("unreadable font");
        Check(null, null, null, "load");
        Check(missing, null, missing, "load");
        Check(malformed, null, malformed, "load");
        Check(denied, null, denied, "load");
        Check(invalidUri, null, null, "load", "repair", "load");
        Check(invalidUri, missing, missing, "load", "repair", "load");
        Check(invalidUri, invalidUri, invalidUri, "load", "repair", "load");

        static void Check(Exception? first, Exception? retry, Exception? expectedWarning, params string[] expectedSteps) {
            var steps = new List<string>();
            var warnings = new List<Exception>();
            StartupFontWarmup.TryWarmUp(() => {
                var error = steps.Count == 0 ? first : retry;
                steps.Add("load");
                if (error is not null) throw error;
            }, () => steps.Add("repair"), warnings.Add);
            Native.Check(steps.SequenceEqual(expectedSteps) &&
                (expectedWarning is null ? warnings.Count == 0 : warnings.Count == 1 && warnings[0] == expectedWarning),
                "Font warmup did not preserve the one-time URI repair or report the final failure.");
        }
    }

    internal static void Run(FixtureEnvironment environment) {
        CheckFontWarmup();
        using FileTaskScope scope = new(environment);
        string folder = Path.Combine(scope.Root, "application-selection");
        Directory.CreateDirectory(folder);
        scope.SelectMinecraft(folder);
        ApplicationThreadChecks.Commands(scope.Root);
        CheckRetryAdmission(folder);
        CheckLoaderPresentation();
        CrashPresentationChecks.Run(scope.Root);
        var instances = LauncherApplicationServices.Instances;
        var launches = LauncherApplicationServices.Launch;
        _ = LauncherApplicationServices.Accounts;
        object launchOwner = Native.Field(typeof(LauncherApplicationServices), "LaunchOwner").GetValue(null)!;
        object launchState = Native.Property(launchOwner.GetType(), "Runtime").GetValue(launchOwner)!;
        object accountOwner = Native.Field(typeof(LauncherApplicationServices), "AccountOwner").GetValue(null)!;
        object accountState = Native.Property(accountOwner.GetType(), "Runtime").GetValue(accountOwner)!;
        Native.Check(launchOwner.GetType().Assembly == typeof(PCLCS.Java).Assembly && accountOwner.GetType().Assembly == typeof(PCLCS.Java).Assembly,
            "Application state owners must be actual Core services.");
        Native.Check(typeof(ModLaunch).GetField("McLoginMsLoader", Native.Flags) is null &&
            ReferenceEquals(ModLaunch.McLoginMsLoader, Native.Get(accountState, "Microsoft")), "Legacy login state was copied instead of forwarded.");
        Native.Check(typeof(ModMinecraft).GetField("_McInstanceSelected", Native.Flags) is null &&
            typeof(ModLoader).GetField("LoaderTaskbar", Native.Flags) is null, "An obsolete module state field remains authoritative.");

        string firstPath = Path.Combine(folder, "versions", "owned-first");
        string secondPath = Path.Combine(folder, "versions", "owned-second");
        Directory.CreateDirectory(firstPath);
        Directory.CreateDirectory(secondPath);
        var first = new ModMinecraft.McInstance(firstPath);
        var second = new ModMinecraft.McInstance(secondPath);
        int changes = 0;
        Action changed = () => { Native.Check(ReferenceEquals(instances.ReadSnapshot().Instance, ModMinecraft.McInstanceSelected), "Selection notification preceded its actual state."); changes++; };
        instances.Changed += changed;
        ModLoader.LoaderTask<ModLaunch.McLaunchOptions, object> originalTask = ModLaunch.McLaunchLoader;
        object? originalTarget = Native.Get(launchState, "Target");
        int animationControl = ModAnimation.AniControlEnabled;
        using ManualResetEventSlim entered = new(), release = new();
        Thread? thread = null;
        var task = new ModLoader.LoaderTask<ModLaunch.McLaunchOptions, object>("Owned application workload", _ => {
            entered.Set();
            if (!release.Wait(10000)) throw new TimeoutException("Owned application workload was not released.");
        });
        Native.Property(task.GetType(), "InterruptOnCancel").SetValue(task, false);
        try {
            // Use the existing animation-suspended selection path: server account switching is covered by its own guarded family.
            ModAnimation.AniControlEnabled = 1;
            Native.Check(instances.Select(first) && instances.Select(first) && changes == 1 &&
                ReferenceEquals(ModMinecraft.McInstanceSelected, first), "Application and compatibility selection paths diverged.");
            string otherRoot = Path.Combine(scope.Root, "other-catalog");
            string other = Directory.CreateDirectory(Path.Combine(otherRoot, "versions", "independent")).FullName;
            File.WriteAllText(Path.Combine(other, "independent.json"),
                """{"id":"independent","clientVersion":"1.20.1","mainClass":"example.Game","type":"release","libraries":[]}""");
            var original = instances.ReadSnapshot();
            var queried = Task.Run(() => InstanceCatalogService.Scan(otherRoot)).GetAwaiter().GetResult();
            Native.Check(queried.SelectedId == other && !File.Exists(Path.Combine(otherRoot, "PCL.ini")) &&
                instances.ReadSnapshot().Folder == original.Folder && ReferenceEquals(instances.ReadSnapshot().Instance, first) &&
                changes == 1, "A background catalog read changed the live selection, fired Changed or saved a preference.");
            ModLaunch.McLaunchLoader = task;
            Native.Set(launchState, "Target", first);
            Native.Check(ReferenceEquals(Native.Get(launchState, "Task"), task), "Legacy task replacement did not reach the real launch owner.");
            ModLoader.LoaderTaskbar.Add(task);
            ApplicationTaskHandle handle = LauncherApplicationServices.Tasks.GetTasks().Single(value => value.ReadSnapshot().Id == task.Uuid);
            task.Start(new ModLaunch.McLaunchOptions { Instance = first }); thread = task.LastRunningThread;
            Native.Check(entered.Wait(5000), "Real application loader did not start.");
            Native.Check(!instances.Select(second) && ReferenceEquals(instances.ReadSnapshot().Instance, first), "New UI selection bypassed an active launch.");
            // An existing engine may refresh selection independently. Its change must not retarget the running operation.
            ModMinecraft.McInstanceSelected = second;
            object engine = Native.Field(typeof(ModLaunch), "Service").GetValue(null)!;
            object host = engine.GetType().GetFields(Native.Flags).Single(field => field.FieldType.Name.StartsWith("LegacyLaunchHost`", StringComparison.Ordinal)).GetValue(engine)!;
            var selectedForWork = (Func<ModMinecraft.McInstance>)Native.Get(host, "SelectedInstance")!;
            Native.Check(ReferenceEquals(instances.ReadSnapshot().Instance, second) && ReferenceEquals(selectedForWork(), first) &&
                launches.ReadSnapshot().InstancePath == first.PathVersion, "Changing selection retargeted the actual launch host.");
            var secondView = LauncherApplicationServices.TaskOwner.Track(task);
            Native.Check(secondView.OperationId == handle.OperationId, "Tracking the same running loader created another operation.");
            Native.Check(handle.RequestCancellation(), "Application task handle did not cancel its actual loader.");
            Native.Check(!secondView.RequestCancellation(), "Duplicate cancellation reached the same loader generation.");
            ModLoader.LoaderTaskbar.Remove(task);
            ApplicationTaskSnapshot canceling = handle.ReadSnapshot();
            Native.Check(canceling.State == ApplicationTaskState.CancellationRequested && canceling.WorkloadActive == true && !canceling.IsSettled &&
                ReferenceEquals(selectedForWork(), first) && !instances.Select(first), "Cancellation discarded a real cleanup tail or its pinned launch target.");
            release.Set();
            Native.Check(thread.Join(5000), "Actual canceled loader cleanup did not finish.");
            Native.Check(handle.ReadSnapshot().IsSettled && ReferenceEquals(selectedForWork(), second) && instances.Select(second),
                "Application state did not observe genuine worker completion.");
            Native.Check(ReferenceEquals(instances.ReadSnapshot().Instance, ModMinecraft.McInstanceSelected), "Compatibility state acquired a second owner.");
        } finally {
            release.Set();
            if (thread is not null && !thread.Join(5000)) throw new TimeoutException("Owned application task escaped its fixture.");
            ModLoader.LoaderTaskbar.Remove(task);
            ModLaunch.McLaunchLoader = originalTask;
            Native.Set(launchState, "Target", originalTarget);
            ModAnimation.AniControlEnabled = animationControl;
            instances.Changed -= changed;
        }
        ApplicationThreadChecks.Publication();
        TaskHandoverChecks.Run(scope.Root);
        scope.FinishActualTasks();
        environment.AssertNoForbiddenIo();
        Console.WriteLine("PASS application services: actual shared Core owners, compatibility forwarders, committed selection, pinned launch target, taskbar-independent observers and real cancellation cleanup; no account/network/game activity.");
    }
}

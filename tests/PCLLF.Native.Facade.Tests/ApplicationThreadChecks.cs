// SPDX-License-Identifier: MPL-2.0
extern alias classic;
using PCL;
using PCLCS.Applications;
using PCLLF.Wpf.Shared;
using Classic = classic::PCL;
using LaunchService = PCLCS.Applications.LaunchApplicationService<object, object, object, object, object>;

namespace PCLLF.Native.Facade.Tests;

internal static class ApplicationThreadChecks {
    internal static void Commands(string fixture) {
        // The original wrong-thread assertion now exercises the actual desktop
        // boundary, with no synthetic access hook installed on the business owner.
        int mutations = 0;
        var service = new LaunchService(new() {
            IsActive = () => false, ReportBusy = () => { },
            ResolveTarget = _ => { mutations++; return new(); },
            Start = _ => true, Cancel = () => mutations++
        });
        var desktop = WpfApplicationCommands.Launch(service);
        OnWorker(() => {
            Reject(() => desktop.Start());
            Reject(desktop.RequestCancellation);
        });
        Native.Check(mutations == 0 && service.Runtime.Target is null, "Wrong-thread command mutated application state.");

        CheckFrontend(LauncherApplicationServices.Launch, LauncherApplicationServices.Accounts,
            LauncherApplicationServices.Instances, new ModLaunch.McLoginLegacy(), LauncherApplicationServices.LaunchOwner,
            LauncherApplicationServices.AccountOwner, LauncherApplicationServices.SelectionOwner);
        InstanceCatalogParityChecks.WithClassicGuards(fixture, () =>
            CheckFrontend(Classic.LauncherApplicationServices.Launch, Classic.LauncherApplicationServices.Accounts,
                Classic.LauncherApplicationServices.Instances, new Classic.ModLaunch.McLoginLegacy(), Classic.LauncherApplicationServices.LaunchOwner,
                Classic.LauncherApplicationServices.AccountOwner, Classic.LauncherApplicationServices.SelectionOwner));
    }

    private static void CheckFrontend<TOptions, TInput, TInstance>(ILaunchApplicationService<TOptions> launch,
        IAccountApplicationService<TInput> accounts, IInstanceSelectionApplicationService<TInstance> instances,
        TInput input, object launchOwner, object accountOwner, object selectionOwner)
        where TOptions : class where TInput : class where TInstance : class {
        var game = (LaunchApplicationCommands<TOptions, TInstance>)Native.Get(launchOwner, "commands")!;
        var account = (AccountApplicationCommands<TInput>)Native.Get(accountOwner, "commands")!;
        var selection = (InstanceSelectionApplicationCommands<TInstance>)Native.Get(selectionOwner, "commands")!;
        var savedGame = (game.IsActive, game.CanStart, game.CurrentLaunch, game.Cancel, game.Read);
        var savedAccount = (account.Validate, account.CanSignIn, account.Cancel, account.SignOut, account.Read);
        var savedSelection = selection.CanSelect;
        int mutations = 0;
        void Unexpected() => Interlocked.Increment(ref mutations);
        try {
            // Keep a regression from reaching the game, a real account or a filesystem write.
            var task = new ApplicationTaskSnapshot(1, "fixture", ApplicationTaskState.Running, .1, true);
            game.Read = () => new(task, null, null, false);
            account.Read = () => new(AccountProvider.Offline, null, task, false);
            game.IsActive = () => { Unexpected(); return false; };
            game.CanStart = () => false;
            game.CurrentLaunch = null;
            game.Cancel = Unexpected;
            account.Validate = _ => { Unexpected(); return "invalid"; };
            account.CanSignIn = () => { Unexpected(); return false; };
            account.Cancel = Unexpected;
            account.SignOut = new() { CancelMicrosoft = Unexpected, Save = _ => Unexpected() };
            selection.CanSelect = _ => { Unexpected(); return false; };
            OnWorker(() => {
                Native.Check(ReferenceEquals(launch.ReadSnapshot().Task, task) && ReferenceEquals(accounts.ReadSnapshot().Task, task),
                    "Reading snapshots required the UI thread or copied the running task.");
                Reject(() => launch.Start());
                Reject(launch.RequestCancellation);
                Reject(() => accounts.Validate(input));
                Reject(() => accounts.SignIn(input));
                Reject(accounts.RequestCancellation);
                Reject(() => accounts.SignOut(AccountProvider.Microsoft));
                Reject(() => instances.Select(null));
                Reject(() => instances.SelectFolder("rejected"));
            });
            Native.Check(mutations == 0, "A background desktop command reached a business port.");
        } finally {
            (game.IsActive, game.CanStart, game.CurrentLaunch, game.Cancel, game.Read) = savedGame;
            (account.Validate, account.CanSignIn, account.Cancel, account.SignOut, account.Read) = savedAccount;
            selection.CanSelect = savedSelection;
        }
    }

    internal static void Publication() {
        var service = LauncherApplicationServices.Instances;
        var owner = LauncherApplicationServices.SelectionOwner;
        var original = owner.Runtime.Instance;
        Native.Check(original != null, "Missing selected model for worker publication.");
        int ui = Environment.CurrentManagedThreadId;
        int received = 0, retired = 0;
        void Observe() {
            if (Environment.CurrentManagedThreadId == ui && !LauncherApplicationServices.Session.Selection.IsPublishing &&
                service.ReadSnapshot().Instance == null) received++;
            else received = -1;
        }
        void Retired() => retired++;
        service.Changed += Observe;
        service.Changed += Retired;
        try {
            using (System.Windows.Application.Current.Dispatcher.DisableProcessing()) {
                OnWorker(() => {
                    owner.Runtime.Instance = null;
                    Native.Check(service.ReadSnapshot().Instance == null, "A worker could not observe the committed selection.");
                });
                Native.Check(received == 0 && retired == 0, "Selection observers ran on the worker.");
                service.Changed -= Retired;
            }
            VisualAssetChecks.Pump(() => received != 0, "Committed worker selection did not reach the dispatcher.");
            VisualAssetChecks.Drain();
            Native.Check(received == 1 && retired == 0, "Wrong-thread, repeated or retired selection notification.");
        } finally {
            service.Changed -= Observe;
            service.Changed -= Retired;
            owner.Runtime.Instance = original;
        }
    }

    private static void Reject(Action command) {
        try { command(); }
        catch (InvalidOperationException error) when (error.Message == "应用命令必须在 UI 线程调用。") { return; }
        throw new InvalidOperationException("A background command bypassed its desktop boundary.");
    }

    private static void OnWorker(Action action) {
        var worker = Task.Factory.StartNew(action, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Native.Check(worker.Wait(TimeSpan.FromSeconds(5)), "A business command blocked on the UI dispatcher.");
    }
}

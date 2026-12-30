// SPDX-License-Identifier: MPL-2.0
extern alias classic;
extern alias classicPresentation;
using System.Collections;
using System.Windows;
using System.Windows.Controls;
using MeloongCore;
using PCL;
using PCLCS.Applications;
using Classic = classic::PCL;
using ClassicLoader = classic::PCL.ModLoader;
using ClassicServices = classic::PCL.LauncherApplicationServices;
using ClassicWindow = classicPresentation::PCLLF.Presentation.Windowing;
using ModernWindow = PCLLF.Presentation.Windowing;

namespace PCLLF.Native.Facade.Tests;

/// <summary>Run both real adapters and offscreen controls in the guarded application-services fixture.</summary>
internal static class TaskHandoverChecks {
    internal static void Run(string root) {
        ClassicServices.BindSession(LauncherApplicationServices.Session);
        InstanceCatalogParityChecks.WithClassicGuards(root, () => {
            var restore = new Stack<Action>();
            try {
                foreach (var entry in Classic.Settings.Entries.Values) {
                    var cache = entry.ValueCache;
                    if (cache.TryAdd("", entry.DefaultValue!)) restore.Push(() => cache.TryRemove("", out _));
                }
                Classic.ModBase.RunInUi();
                CheckBothDirections();
                CheckCommitHandoff();
                CheckExitDrain(false);
                CheckExitDrain(true);
                VisualAssetChecks.Drain();
            } finally {
                while (restore.TryPop(out var undo)) undo();
            }
        });
    }

    private sealed class ExitObserver(BaseLogger original) : BaseLogger {
        internal int Receipts;
        public override void Log(Exception? error, string? message, LogLevel level, LogBehavior behavior, string filePath) {
            if (message == "收到关闭指令") Interlocked.Increment(ref Receipts);
            original.Log(error, message, level, behavior, filePath);
        }
    }

    private static void CheckExitDrain(bool fromClassic) {
        var registry = LauncherApplicationServices.Session.Tasks;
        var owner = new System.Windows.Window { ShowInTaskbar = false };
        using ManualResetEventSlim entered = new(), release = new();
        var worker = new ModLoader.LoaderTask<string, int>("file rollback", _ => {
            entered.Set();
            if (!release.Wait(15000)) throw new TimeoutException("Exit blocked its own dispatcher.");
        }) { InterruptOnCancel = false };
        var file = new ModLoader.LoaderCombo<string>("file task", [worker]);
        int prompts = 0, exits = 0, refusals = 0, hiddenCancels = 0;
        bool watching = true;
        var hidden = new TaskApplicationService<object>(_ => new ApplicationTaskSnapshot(1, "game",
            watching ? ApplicationTaskState.Running : ApplicationTaskState.Succeeded, .5, watching, show: false),
            _ => Interlocked.Increment(ref hiddenCancels), () => registry);
        hidden.Track(new object());
        int Confirm() => ++prompts == 1 ? 2 : 1;
        bool Busy() => registry.HasVisibleWork();
        var original = Logger.Instance;
        var observer = new ExitObserver(original);
        int receiptsAtExit = -1;
        void Exit() { receiptsAtExit = observer.Receipts; exits++; }
        void Hint() => refusals++;
        int timeout = 750;
        Action close;
        if (fromClassic) {
            var view = new ClassicWindow.LegacyMainWindowView {
                Window = owner, PanBack = () => new Grid { RenderTransform = null }, PlayClose = done => { done(); return true; }
            };
            var controller = new ClassicWindow.LegacyMainWindowController<Classic.FormMain.PageStackData, object, int>(view, new() {
                HasDownloadingTask = Busy, Message = _ => Confirm(), UiWait = action => owner.Dispatcher.Invoke(action),
                CancelDownloadsForExit = () => ClassicLoader.CancelDownloadsForExitAsync(timeout),
                ForceExit = Exit, Hint = (_, _) => Hint()
            });
            close = () => controller.EndProgram(true);
        } else {
            var view = new ModernWindow.LegacyMainWindowView { Window = owner, PlayClose = done => { done(); return true; } };
            var controller = new ModernWindow.LegacyMainWindowController<FormMain.PageStackData, object, int>(view, new() {
                HasDownloadingTask = Busy, Message = _ => Confirm(), UiWait = action => owner.Dispatcher.Invoke(action),
                CancelDownloadsForExit = () => ModLoader.CancelDownloadsForExitAsync(timeout),
                ForceExit = Exit, Hint = (_, _) => Hint()
            });
            close = () => controller.EndProgram(true);
        }
        try {
            Logger.Instance = observer;
            file.Start("fixture");
            var handle = LauncherApplicationServices.TaskOwner.Track(file);
            VisualAssetChecks.Pump(() => entered.IsSet, "begin a file operation without a native taskbar row");
            close();
            Native.Check(prompts == 1 && file.State == ModBase.LoadState.Loading && exits == 0, "Declining exit canceled a live task.");
            close();
            close();
            VisualAssetChecks.Pump(() => refusals == 1, "reject a timed-out exit while rollback is still active");
            Native.Check(prompts == 2 && exits == 0 && observer.Receipts == 0 && owner.IsHitTestVisible && hiddenCancels == 0 &&
                handle.ReadSnapshot() is { State: ApplicationTaskState.CancellationRequested, IsSettled: false },
                "An exit request closed too early, canceled a hidden launch, or prevented retry.");
            timeout = 5000;
            close();
            close();
            Native.Check(prompts == 3 && exits == 0, "Duplicate exit bypassed cleanup or reopened the confirmation.");
            release.Set();
            VisualAssetChecks.Pump(() => exits == 1, "finish one normal exit after the file producer settles");
            close();
            Native.Check(receiptsAtExit == 1 && observer.Receipts == 1, "The close receipt must precede synchronous termination exactly once.");
            Native.Check(handle.ReadSnapshot().IsSettled && exits == 1 && hiddenCancels == 0 && registry.HasActiveWork,
                "Exit did not isolate file cleanup from an independently running game.");
        } finally {
            Logger.Instance = original;
            watching = false;
            release.Set();
            file.Cancel();
            VisualAssetChecks.Pump(() => file.HasActiveWorkload == false, "drain the exit fixture");
            registry.Refresh();
            owner.Close();
        }
    }

    private static void CheckCommitHandoff() {
        using ManualResetEventSlim entered = new(), release = new();
        int released = 0;
        var fence = new MmcOperationCancellationFence(() => Interlocked.Increment(ref released));
        var worker = new MmcOperationWorker<string, int>(fence, "write decision", _ => {
            fence.EnterDecision(fence.Token);
            entered.Set();
            if (!release.Wait(10000)) throw new TimeoutException("The commit fixture was not released.");
        }) { InterruptOnCancel = false };
        var combo = new MmcOperationCombo<string>(fence, "commit across handoff", [worker]);
        var handle = LauncherApplicationServices.TaskOwner.Track(combo);
        try {
            combo.Start("fixture");
            VisualAssetChecks.Pump(() => entered.IsSet, "reach the original producer's commit decision");
            var row = ClassicServices.TaskManager.ReadItems().Single(item => item.OperationId == handle.OperationId);
            var remote = ClassicServices.Tasks.GetTasks().Single(task => task.OperationId == handle.OperationId);
            Native.Check(Classic.MmcOperationLoaders.HasBlockingCommit && MmcOperationLoaders.HasBlockingCommit &&
                row.Finishing && !row.CanClose && !remote.RequestCancellation() && !combo.TryCancel(combo.RunGeneration) &&
                !fence.Token.IsCancellationRequested && !row.Cancelling,
                "A commit in the retired producer allowed exit or accepted a cancellation in the other shell.");
        } finally {
            release.Set();
            VisualAssetChecks.Pump(() => handle.ReadSnapshot().IsSettled, "settle the real committed producer");
            LauncherApplicationServices.Session.Tasks.Refresh();
        }
        Native.Check(combo.State == ModBase.LoadState.Finished && released == 1 &&
            !Classic.MmcOperationLoaders.HasBlockingCommit && !MmcOperationLoaders.HasBlockingCommit,
            "The producer did not release exactly one shared exit block.");
    }

    private static void CheckBothDirections() {
        var registry = LauncherApplicationServices.Session.Tasks;
        Native.Check(ReferenceEquals(registry, ClassicServices.Session.Tasks), "The task managers use separate registries.");
        var page = new GlassTaskManagerPage(LauncherApplicationServices.TaskManager);
        page.Open();
        var app = System.Windows.Application.Current;
        var resources = app.Resources;
        var panel = new StackPanel();
        var classicResources = new Classic.ClassicApplicationResources();
        Classic.PageSpeedLeft left;
        try {
            app.Resources = classicResources;
            left = new Classic.PageSpeedLeft();
        } finally { app.Resources = resources; }

        using ManualResetEventSlim release = new();
        using CountdownEvent entered = new(2);
        void Hold() {
            entered.Signal();
            if (!release.Wait(10000)) throw new TimeoutException("The task handover fixture did not release both real workers.");
        }
        var modernWork = new ModLoader.LoaderTask<string, int>("modern work", job => { job.Progress = .25; Hold(); })
            { InterruptOnCancel = false };
        var classicWork = new ClassicLoader.LoaderTask<string, int>("classic work", job => { job.Progress = .75; Hold(); })
            { InterruptOnCancel = false };
        var modern = new ModLoader.LoaderCombo<string>("same title", [modernWork]);
        var legacy = new ClassicLoader.LoaderCombo<string>("same title", [classicWork]) { Uuid = modern.Uuid };
        Thread? modernThread = null, classicThread = null;
        try {
            ModLoader.LoaderTaskbarAdd(modern);
            var first = LauncherApplicationServices.TaskOwner.Observe(modern);
            modern.Start("first");
            legacy.Start("second");
            ClassicLoader.LoaderTaskbarAdd(legacy);
            var second = ClassicServices.TaskOwner.Observe(legacy);
            VisualAssetChecks.Pump(() => entered.IsSet, "start both real task producers");
            modernThread = modernWork.LastRunningThread;
            classicThread = classicWork.LastRunningThread;
            Native.Check(first.OperationId != second.OperationId &&
                first.OperationId == LauncherApplicationServices.TaskOwner.Observe(modern).OperationId,
                "Registration before Start or equal module-local IDs broke operation identity.");

            // Remove compatibility rows just as the retiring windows do. The old
            // loaders must remain reachable and cancellable through the session.
            LauncherApplicationServices.TaskOwner.Retire(modern);
            ClassicServices.TaskOwner.Retire(legacy);
            ModLoader.LoaderTaskbar.Remove(modern);
            ClassicLoader.LoaderTaskbar.Remove(legacy);
            page.Refresh();
            var cards = (IDictionary)Native.Get(page, "_cards")!;
            Native.Check(cards.Count == 2 && cards.Contains(first.OperationId) && cards.Contains(second.OperationId) &&
                page.Metrics.HasActiveTasks && Math.Abs(page.Metrics.Progress - .5) < .001 &&
                ModLoader.HasTaskCards && ClassicLoader.HasTaskCards && ModNet.HasDownloadingTask() && Classic.ModNet.HasDownloadingTask(),
                "Retired cross-shell work was missing, duplicated or at the wrong progress.");
            var remoteCard = cards[second.OperationId]!;
            Native.Check(((TextBlock)Native.Get(remoteCard, "_percent")!).Text == "75%", "Modern task card missed classic progress.");

            app.Resources = classicResources;
            var rows = ClassicServices.TaskManager.ReadItems();
            left.ReconcileCards(panel, rows);
            int index = rows.ToList().FindIndex(row => row.OperationId == first.OperationId);
            Native.Check(panel.Children.Count == 2 && index >= 0 && rows[index].Stages.Single() is { Name: "modern work", Progress: .25 },
                "The classic task manager did not project a real modern child.");
            var card = (Classic.MyCard)panel.Children[index];
            var stageGrid = (Grid)card.Children[3];
            Native.Check(stageGrid.Children.OfType<TextBlock>().Any(label => label.Text == "25%"),
                "The visible classic card did not render its remote progress.");
            var button = card.Children.OfType<Classic.MyIconButton>().Single();
            button.PerformClick();
            VisualAssetChecks.Pump(() => modern.State == ModBase.LoadState.Canceled, "cancel modern work from the classic card");
            left.ReconcileCards(panel, ClassicServices.TaskManager.ReadItems());
            Native.Check(!button.IsEnabled && modernThread.IsAlive && legacy.State == Classic.ModBase.LoadState.Loading &&
                !first.RequestCancellation(), "Classic cancellation hid active cleanup or reached the same-ID classic task.");

            app.Resources = resources;
            page.Refresh();
            var cancel = (Button)Native.Get(remoteCard, "_cancel")!;
            cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, cancel));
            VisualAssetChecks.Pump(() => legacy.State == Classic.ModBase.LoadState.Canceled, "cancel classic work from the modern card");
            page.Refresh();
            Native.Check(ReferenceEquals(cards[second.OperationId], remoteCard) && !cancel.IsEnabled && classicThread.IsAlive &&
                !second.RequestCancellation() && !registry.GetUpdates().Any(row =>
                    (row.OperationId == first.OperationId || row.OperationId == second.OperationId) && row.Snapshot.IsSettled),
                "Modern cancellation removed a live operation or a repeated command was forwarded.");
            release.Set();
            VisualAssetChecks.Pump(() => first.ReadSnapshot().IsSettled && second.ReadSnapshot().IsSettled,
                "observe both real producers leaving their cleanup tails");
            page.Refresh();
            Native.Check(!cards.Contains(first.OperationId) && !cards.Contains(second.OperationId) &&
                ClassicServices.TaskManager.ReadItems().All(row => row.OperationId != first.OperationId && row.OperationId != second.OperationId),
                "A settled remote task survived in a task manager.");
        } finally {
            app.Resources = resources;
            release.Set();
            modern.Cancel();
            legacy.Cancel();
            ModLoader.LoaderTaskbar.Remove(modern);
            ClassicLoader.LoaderTaskbar.Remove(legacy);
            foreach (var worker in new[] { modernThread ?? modernWork.LastRunningThread, classicThread ?? classicWork.LastRunningThread }) {
                if (worker != null && !worker.Join(5000)) throw new TimeoutException("A task handover worker leaked.");
            }
            registry.Refresh();
        }
        Console.WriteLine("PASS cross-shell task cards: identical names and local IDs, opposite progress, real cancel controls and deferred cleanup.");
    }
}

// SPDX-License-Identifier: MPL-2.0
extern alias classic;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MeloongCore;
using PCL;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Wpf.Shared;
using Classic = classic::PCL;
using Application = System.Windows.Application;

namespace PCLLF.Native.Facade.Tests;

/// <summary>Run the production transaction against both compiled windows in a dedicated offline facade child.</summary>
internal static partial class ShellRoundtripChecks {
    internal static void Run(FixtureEnvironment environment) => RunCore(environment, false);
    internal static void CheckPreview(FixtureEnvironment environment) => RunCore(environment, true);

    private static void RunCore(FixtureEnvironment environment, bool preview) {
        VisualAssetChecks.VerifyChild(environment);
        var app = Application.Current;
        Native.Check(OperatingSystem.IsWindows() && Thread.CurrentThread.GetApartmentState() == ApartmentState.STA &&
            app.Dispatcher.CheckAccess() && app.Windows.Count == 0, "The round-trip fixture requires an idle Windows STA.");
        using var scope = new VisualAssetChecks.Scope(environment, "shell-roundtrip");
        InstanceCatalogParityChecks.WithClassicGuards(scope.Root, () => {
            using var ports = new OfflinePorts(scope.Root);
            var replay = new Replay(ports);
            try {
                // SwitchAsync must capture the same DispatcherSynchronizationContext as a real settings click.
                app.Dispatcher.Invoke(() => {
                    if (preview) replay.CheckPreview();
                    else replay.Run(environment);
                });
            } finally {
                replay.Close();
                VisualAssetChecks.Drain();
                environment.AssertNoForbiddenIo();
            }
        });
    }

    private sealed class Replay {
        private const int Rounds = 20;
        private readonly Application app = Application.Current;
        private readonly LauncherSession session = Program.ShellHost.Session;
        private readonly ResourceDictionary modernResources = Application.Current.Resources;
        private readonly int initialSubscribers;
        private readonly Dictionary<Window, IWpfShell> live = [];
        private readonly List<WeakReference> retired = [];
        private readonly List<ShellKind> changes = [];
        private readonly List<(ShellKind Kind, string Text)> delivered = [];
        private readonly OfflinePorts ports;
        private int restores, closes, openings, errors, starts;
        private bool expectPreviewExit, previewExitRequested;
        private long revision;
        private ApplicationTaskHandle job = null!;
        private readonly WpfShellHost host;
        private readonly ModLoader.LoaderTask<string, int> worker;
        private readonly ManualResetEventSlim entered = new(), finish = new();

        internal Replay(OfflinePorts ports) {
            this.ports = ports;
            initialSubscribers = session.Tasks.SubscriberCount;
            host = new WpfShellHost(session, [new Factory(this, new ModernShellFactory()),
                new Factory(this, new Classic.ClassicShellFactory())]);
            worker = new("offline shell progress", task => {
                Interlocked.Increment(ref starts);
                task.Progress = .125;
                entered.Set();
                if (!finish.Wait(55000)) throw new TimeoutException("The shell fixture did not release its loader.");
            }) { InterruptOnCancel = false };
        }

        private sealed class Commands : System.IO.TextReader {
            private readonly System.Collections.Concurrent.BlockingCollection<string> lines = new();
            public override string? ReadLine() => lines.TryTake(out var command, Timeout.Infinite) ? command : null;
            public void Send(string command) => lines.Add(command);
            public void End() => lines.CompleteAdding();
        }

        internal void CheckPreview() {
            using var commands = new Commands();
            using var replies = new System.IO.StringWriter();
            host.ConnectPreview(ShellKind.Modern, commands, replies);
            try {
                Native.Check(host.Open(app), "Preview failed to open.");
                Window? savedWindow = null;
                FrameworkElement? savedTile = null;
                foreach (var (kind, next) in new (ShellKind, string?)[] {
                    (ShellKind.Modern, "modern"), (ShellKind.Modern, "classic"),
                    (ShellKind.Classic, "classic"), (ShellKind.Classic, null)
                }) {
                    VisualAssetChecks.Pump(() => replies.ToString().Contains("pcllf-preview:active") &&
                        !session.IsSwitching && live[app.MainWindow].IsPageMounted, "activate " + kind);
                    VisualAssetChecks.Drain();
                    var source = app.MainWindow;
                    Native.Check(live[source].Kind == kind && source.IsVisible, "Wrong preview window");
                    // The offline fixture disables input to all its off-screen HWNDs by default.
                    source.IsEnabled = true;
                    source.UpdateLayout();
                    var tile = GlassFeedbackChecks.Visuals(source).OfType<FrameworkElement>()
                        .Single(item => item.IsVisible && System.Windows.Automation.AutomationProperties.GetName(item) == "Avalonia");
                    if (savedWindow != null)
                        Native.Check(source == savedWindow && tile == savedTile, "Resuming the same shell rebuilt its window or page");
                    if (tile is Button button) button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    else ((System.Windows.Automation.Provider.IInvokeProvider)
                        System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(tile)!).Invoke();
                    VisualAssetChecks.Pump(() => !source.IsVisible && replies.ToString().Contains("pcllf-preview:parked"),
                        "return to Avalonia from " + kind);
                    replies.GetStringBuilder().Clear();
                    if (next == null) break;
                    var resume = savedWindow == null;
                    savedWindow = resume ? source : null;
                    savedTile = resume ? tile : null;
                    commands.Send(next);
                }
                Native.Check(errors == 0 && live.Count == 1, "Failed to complete a preview handoff");
                expectPreviewExit = true;
            } finally {
                commands.End();
                VisualAssetChecks.Pump(() => !host.HasPreview, "disconnect the preview host");
            }
            Native.Check(previewExitRequested, "The parked WPF companion did not request a clean exit.");
            Console.WriteLine("PASS both WPF personalization pages preserved the same windows and tiles, then requested exit.");
        }

        internal void Run(FixtureEnvironment environment) {
            Native.Check(SynchronizationContext.Current is DispatcherSynchronizationContext && host.CanSwitch &&
                !session.IsSwitching && !session.HasRunningGames && session.Accounts.ReadSnapshot() == null &&
                !session.Accounts.HasPresenter && !session.Tasks.HasActiveWork, "Unexpected state entering the offline handoff.");
            session.ActiveShellChanged += changes.Add;
            worker.Start("fixture");
            VisualAssetChecks.Pump(() => entered.IsSet, "start the one local loader");
            job = LauncherApplicationServices.TaskOwner.Track(worker);
            Native.Check(host.Open(app), "The production coordinator refused the initial workbench.");
            VisualAssetChecks.Pump(() => live[app.MainWindow].IsReady && live[app.MainWindow].IsPageMounted,
                "load the first workbench");
            VisualAssetChecks.Drain();
            var agent = session.Agent;
            var accounts = session.Accounts;
            long accountGeneration = accounts.Generation;
            var multiplayer = session.Multiplayer;
            var selection = session.Selection.ReadSnapshot();
            Native.Check(agent != null && selection.InstancePath == ports.InstancePath, "Missing fixture session or selection.");

            ShellSwitchMemoryChecks.Sample("handoff before warmup", handoff: true);
            // Fail after both windows are mounted and the real preference writer has written.
            // The previous window, its observer and exactly one deferred toast must survive.
            ports.Preference.FailOnce = true;
            Transfer(ShellKind.Classic, expectRollback: true);
            for (int round = 0; round < Rounds; round++) {
                Transfer(ShellKind.Classic);
                Transfer(ShellKind.Modern);
                ShellSwitchMemoryChecks.Sample($"handoff round {round + 1} observers={session.Tasks.SubscriberCount}", handoff: true);
                Native.Check(ReferenceEquals(agent, session.Agent) && ReferenceEquals(accounts, session.Accounts) &&
                    ReferenceEquals(multiplayer, session.Multiplayer) && selection.Generation == session.Selection.ReadSnapshot().Generation &&
                    ReferenceEquals(session, LauncherApplicationServices.Session) &&
                    ReferenceEquals(session, Classic.LauncherApplicationServices.Session) &&
                    session.Accounts.Generation == accountGeneration && session.Accounts.ReadSnapshot() == null &&
                    session.Accounts.HasPresenter && !session.HasRunningGames,
                    "A window recreated session state, reselected the instance, logged in or launched a game.");
                environment.AssertNoForbiddenIo();
            }
            Native.Check(starts == 1 && LifetimesMatch() && errors == 1 && !ports.Preference.FailOnce &&
                ports.Preference.Writes == 2 * Rounds + 2 && delivered.Count == restores &&
                changes.SequenceEqual(new[] { ShellKind.Modern }.Concat(Enumerable.Range(0, Rounds)
                    .SelectMany(_ => new[] { ShellKind.Classic, ShellKind.Modern }))),
                "An operation, notification, save, rollback or lifecycle transition was lost or replayed.");

            VisualAssetChecks.Drain();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
            VisualAssetChecks.Drain();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
            var retained = retired.Select((weak, index) => weak.IsAlive ? index.ToString() : null).OfType<string>().ToArray();
            ShellSwitchMemoryChecks.Sample("handoff collected", handoff: true);
            Native.Check(retained.Length == 0, "Retired launcher windows survived collection: " + string.Join(", ", retained));
            Console.WriteLine($"PASS real shell coordinator: {Rounds} round trips, one persisted-write rollback, " +
                $"{retired.Count} collected windows, {delivered.Count} single-owner notifications, one continuous loader.");

            bool LifetimesMatch() => openings == 1 + 2 * Rounds && restores == 1 + 2 * Rounds && closes == restores &&
                retired.Count == closes && live.Count == 1 && live[app.MainWindow].Kind == ShellKind.Modern;
        }

        // Keep retired windows and completed async state machines out of the stack used for the reachability check.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private void Transfer(ShellKind target, bool expectRollback = false) {
            var original = app.MainWindow;
            var before = live[original];
            var originalResources = app.Resources;
            int attempt = restores + 1;
            double position = .25 + .125 * (attempt % 4);
            ScrollViewer Scroll(Window window) => window switch {
                FormMain modern => modern.ShellPageScroll!,
                Classic.FormMain classicWindow => classicWindow.ShellPageScroll!,
                _ => throw new InvalidOperationException("The coordinator created a substitute window.")
            };
            // On the first successful return, force a destination other than the constructor's
            // preloaded appearance page. About only uses bundled artwork and local content.
            bool about = attempt == 3;
            if (about) {
                var classicWindow = (Classic.FormMain)original;
                classicWindow.RestoreShellPage(Classic.FormMain.PageType.Other, Classic.FormMain.PageSubType.OtherAbout);
                VisualAssetChecks.Pump(() => classicWindow.PageRight is Classic.PageOtherAbout { IsLoaded: true },
                    "open the actual classic About view");
            } else {
                var scroll = Scroll(original);
                Native.Check(scroll is { IsLoaded: true, ScrollableHeight: > 0 }, "Source appearance page has no scroll range.");
                scroll.ScrollToVerticalOffset(scroll.ScrollableHeight * position);
                VisualAssetChecks.Pump(() => Math.Abs(scroll.VerticalOffset - position * scroll.ScrollableHeight) < 2,
                    "position the actual outgoing page");
            }
            var prior = before.Capture();
            Native.Check(prior.InstancePath == ports.InstancePath && (about
                ? prior is { RouteId: "more", SubPage: "about" }
                : prior is { RouteId: "settings", SubPage: "appearance", ScrollAnchor: not null }),
                "Source snapshot is incomplete.");
            var switching = host.SwitchAsync(target);
            var duplicate = host.SwitchAsync(target);
            Native.Check(duplicate.IsCompletedSuccessfully && !duplicate.Result, "Second click entered an in-flight handoff.");
            VisualAssetChecks.Pump(() => switching.IsCompleted, "production shell transition " + attempt, 9000);
            Native.Check(switching.GetAwaiter().GetResult() != expectRollback, "Unexpected handoff result " + attempt);
            VisualAssetChecks.Drain();

            var current = app.MainWindow;
            var active = live[current];
            var expected = expectRollback ? before.Kind : target;
            Native.Check((current == original) == expectRollback && (app.Resources == originalResources) == expectRollback &&
                app.Resources == host.Resources(expected) && current.IsLoaded && current.IsVisible && current.IsHitTestVisible &&
                !current.ShowInTaskbar && current.Left < -10000 && active.IsPageMounted && active.IsReady && app.Windows.Count == 1 &&
                live.Count == 1 && session.Tasks.SubscriberCount == initialSubscribers + 1 && !session.IsSwitching &&
                session.ActiveShell == expected && host.Current == expected && ports.Preference.Value == ((int)expected).ToString() &&
                (expected == ShellKind.Modern ? current is FormMain && ReferenceEquals(app.Resources, modernResources) &&
                    Classic.ModMain.FrmMain == null : current is Classic.FormMain && app.Resources is Classic.ClassicApplicationResources &&
                    ModMain.FrmMain == null), "Window, dictionary, task subscription or preference drift at handoff " + attempt);
            var restored = active.Capture();
            Native.Check(restored.Kind == expected && restored.RouteId == prior.RouteId && restored.SubPage == prior.SubPage &&
                restored.InstancePath == prior.InstancePath &&
                (about ? current is FormMain { ShellPage: GlassAboutPage } :
                    restored.ScrollAnchor is double anchor && Math.Abs(anchor - prior.ScrollAnchor!.Value) < .015) &&
                Math.Abs(restored.Width - prior.Width) <= 1.1 &&
                Math.Abs(restored.Height - prior.Height) <= 1.1, "Navigation, scroll, frame or selection drift at handoff " + attempt);

            var update = session.Tasks.GetUpdates().Single(row => row.OperationId == job.OperationId);
            Native.Check(update.Revision > revision && update.Snapshot.State == ApplicationTaskState.Running &&
                update.Snapshot.Progress == worker.Progress && ReferenceEquals(job, LauncherApplicationServices.Tasks.GetTasks().Single()) &&
                ReferenceEquals(job, Classic.LauncherApplicationServices.Tasks.GetTasks().Single()) &&
                ModLoader.VisibleProgress() == worker.Progress && Classic.ModLoader.VisibleProgress() == worker.Progress,
                "Both taskbars must observe the same live loader and the latest progress.");
            revision = update.Revision;
            string marker = Message(attempt);
            int Pending() => LauncherHints.Pending.Count(item => item.Text == marker);
            Native.Check(delivered.Count == attempt && delivered[^1] == (expected, marker) && Pending() == 1,
                "A preparing or retired shell consumed the deferred toast.");
            Tick(expected == ShellKind.Modern ? ShellKind.Classic : ShellKind.Modern);
            Native.Check(Pending() == 1, "The inactive timer consumed a notification.");
            Tick(expected);
            Tick(expected);
            Native.Check(Pending() == 0, "The active timer failed to consume the handoff notification.");
            current.UpdateLayout();
            VisualAssetChecks.Drain();
            Native.Check(GlassFeedbackChecks.Visuals(current).OfType<TextBlock>().Count(item => item.Text == marker) == 1,
                "The active window did not render exactly one copy of the notification.");
            if (about) {
                var modern = (FormMain)current;
                modern.OpenShellPersonalization();
                modern.RefreshGlassShell();
                VisualAssetChecks.Pump(() => modern.ShellPage is GlassPersonalizationPage { IsLoaded: true },
                    "return to workbench appearance");
            }
        }

        private static string Message(int attempt) => $"offline handoff {attempt}";
        private static void Tick(ShellKind kind) =>
            Native.Call(kind == ShellKind.Classic ? typeof(Classic.ModMain) : typeof(ModMain), "HintTick", null);

        internal void Close() {
            session.ActiveShellChanged -= changes.Add;
            finish.Set();
            try {
                if (job != null) {
                    VisualAssetChecks.Pump(() => job.ReadSnapshot().IsSettled && worker.LastRunningThread?.IsAlive != true,
                        "drain the handoff loader");
                    session.Tasks.Refresh();
                    Native.Check(worker.State == ModBase.LoadState.Finished, "Switching terminated or restarted the loader.");
                }
            } finally {
                foreach (var shell in live.Values.ToArray()) {
                    try { shell.SetActive(false); }
                    finally { shell.DisposeAsync().GetAwaiter().GetResult(); }
                }
                app.Resources = modernResources;
                VisualAssetChecks.Drain();
                Native.Check(session.Tasks.SubscriberCount == initialSubscribers && !session.Tasks.HasActiveWork &&
                    !session.Accounts.HasPresenter && app.Windows.Count == 0, "Final close retained an observer, a task or a window.");
                entered.Dispose();
                finish.Dispose();
            }
        }

        private sealed class Factory(Replay replay, IWpfShellFactory module) : IWpfShellFactory {
            public ShellKind Kind => module.Kind;
            public void Bind(WpfShellHost host) => module.Bind(host);
            public Application CreateApplication() => throw new InvalidOperationException("The real fixture Application already exists.");
            public ShellKind? ChooseInitialShell() => ShellKind.Modern;
            public bool RecordOpening(ShellKind kind, ShellKind? previous) { replay.openings++; return false; }
            public void SavePreference(ShellKind kind) => module.SavePreference(kind);
            public Task PrepareAsync(CancellationToken token) => module.PrepareAsync(token);
            public ResourceDictionary LoadResources() => Kind == ShellKind.Modern ? replay.modernResources : module.LoadResources();
            public void Notify(string message, bool error) {
                Native.Check(error, "Unexpected switch block: " + message);
                replay.errors++;
            }
            public void PresentLog(LogBehavior behavior, string brief, string detail, bool firstCrash) {
                Native.Check(!replay.session.IsSwitching && behavior == LogBehavior.Toast &&
                    replay.session.ActiveShell == Kind, "A non-active module attempted to present a log.");
                replay.delivered.Add((Kind, brief));
                module.PresentLog(behavior, brief, detail, firstCrash);
            }

            public IWpfShell Create(ShellSnapshot? previous) {
                // Public Create starts disk enumeration before it returns. Use each existing
                // guarded constructor, then wrap that window in its actual product adapter.
                try {
                    var window = replay.ports.Create(Kind, previous);
                    var type = module.GetType().GetNestedType(Kind == ShellKind.Modern ? "ModernWindow" : "ClassicWindow", Native.Flags)!;
                    var inner = (IWpfShell)Activator.CreateInstance(type, Native.Flags, null, [window], null)!;
                    var adapter = new ObservedShell(replay, inner);
                    replay.live.Add(window, adapter);
                    return adapter;
                } catch {
                    if (Kind == ShellKind.Classic && Classic.ModMain.FrmMain is { } legacy) {
                        try { legacy.CloseForShellSwitch(); }
                        finally { Classic.ShellNavigation.Release(legacy); }
                    } else if (Kind == ShellKind.Modern && ModMain.FrmMain is { } modern) {
                        try { modern.CloseForShellSwitch(); }
                        finally { ShellNavigation.Release(modern); }
                    }
                    throw;
                }
            }
        }

        private sealed class ObservedShell(Replay replay, IWpfShell product) : IWpfShell {
            public Window Window => product.Window;
            public ShellKind Kind => product.Kind;
            public bool IsReady => product.IsReady;
            public bool IsPageMounted => product.IsPageMounted;
            public ShellSnapshot Capture() {
                var state = product.Capture();
                Native.Check(!string.IsNullOrEmpty(state.MonitorId), "The real window had no monitor identity.");
                // Do not clamp the intentionally off-screen test HWND onto the user's desktop.
                return state with { MonitorId = null };
            }

            public void Restore(ShellSnapshot state) {
                Native.Check(replay.session.IsSwitching && replay.app.MainWindow != Window &&
                    replay.app.MainWindow.IsLoaded && Window.IsLoaded && IsReady && !Window.IsHitTestVisible &&
                    replay.session.Tasks.SubscriberCount == replay.initialSubscribers + 2,
                    "The two real task subscriptions did not overlap until the destination mounted.");
                product.Restore(state);
                if (replay.job == null) return;
                int attempt = ++replay.restores;
                replay.worker.Progress = .2 + attempt / 100d;
                replay.session.Tasks.Refresh();
                var marker = Message(attempt);
                replay.host.PresentLog(LogBehavior.Toast, marker, marker, firstCrash: false);
                Native.Check(replay.delivered.Count == attempt - 1, "Notification escaped before the switch decision.");
            }

            public string? SwitchBlockReason() => product.SwitchBlockReason();
            private bool active;
            public void SetActive(bool value) { product.SetActive(value); active = value; }
            public void PrepareEnter() => product.PrepareEnter();
            public Task AnimateAsync(bool entering) => product.AnimateAsync(entering);
            public void ResetAnimation() => product.ResetAnimation();
            public void RefreshStyle() => product.RefreshStyle();
            public void Commit(bool introduction) => product.Commit(introduction);
            public bool HandleException(DispatcherUnhandledExceptionEventArgs args) => product.HandleException(args);
            public void EndSession(bool confirm) {
                Native.Check(replay.expectPreviewExit && active && !Window.IsVisible && !replay.previewExitRequested &&
                    !confirm, "Unexpected exit request or inactive exit timer.");
                replay.previewExitRequested = true;
            }
            public ShellMusicSnapshot? CaptureAudio() => product.CaptureAudio();
            public void RestoreAudio(ShellMusicSnapshot audio) => product.RestoreAudio(audio);
            public async ValueTask DisposeAsync() {
                var window = Window;
                await product.DisposeAsync();
                Native.Check(!window.IsVisible && replay.live.Remove(window), "A shell was retired more than once.");
                replay.retired.Add(new WeakReference(window));
                replay.closes++;
            }
        }
    }
}

// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Wpf.Shared;

namespace PCLLF.WpfHost.Tests;

// Drive the product coordinator with real hidden HWNDs and deliberately failing
// factories. The native facade suite separately exercises both product views.
internal static partial class Program {
    [STAThread]
    public static int Main() {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) => {
            int code = 1;
            try {
                if (Console.IsInputRedirected && Console.IsOutputRedirected &&
                    Environment.GetEnvironmentVariable("PCLLF_PREVIEW_SHELL") is "classic" or "modern")
                    await CheckPreview(app);
                else { await CheckUpdates(app); await Check(app); }
                code = 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); }
            finally { app.Shutdown(code); }
        };
        return app.Run();
    }

    private static void Require(bool ok, string reason) {
        if (!ok) throw new InvalidOperationException(reason);
    }

    private static async Task Check(Application app) {
        foreach (var kind in new[] { ShellKind.Classic, ShellKind.Modern }) {
            var only = new TestFactory(kind);
            var isolated = new WpfShellHost(new(), [only]);
            Require(isolated.Open(app) && !isolated.CanSwitch && isolated.Current == kind &&
                only.Prompts == 0 && !await isolated.SwitchAsync(kind == ShellKind.Classic ? ShellKind.Modern : ShellKind.Classic),
                "Single-module fallback attempted to prompt or load a missing module.");
            app.MainWindow.Close();
        }

        await CheckDecisionDuringLoad(app);

        var first = new TestFactory(ShellKind.Modern);
        var second = new TestFactory(ShellKind.Classic);
        var session = new LauncherSession();
        var host = new WpfShellHost(session, [first, second], TimeSpan.FromMilliseconds(1500));
        app.DispatcherUnhandledException += (_, args) => host.HandleException(args);
        int notices = 0;
        session.ActiveShellChanged += _ => notices++;
        Require(host.Open(app) && first.Prompts == 1, "The application did not select exactly once.");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var source = app.MainWindow;
        var originalResources = app.Resources;
        bool Original() => source.IsLoaded && source.IsVisible && source.IsHitTestVisible &&
            app.Resources == originalResources && app.MainWindow == source && host.Current == first.Kind &&
            first.Preference == first.Kind && app.Windows.Count == 1 && !session.IsSwitching && session.ActiveShell == first.Kind;

        first.Blocked = true;
        Require(!await host.SwitchAsync(second.Kind) && Original() && second.Constructions == 0, "A modal decision was bypassed.");
        first.Blocked = false;
        foreach (var fault in new[] { Fault.Prepare, Fault.Dictionary, Fault.Construct, Fault.Restore, Fault.Dispatcher, Fault.NotReady,
                    Fault.Unmounted, Fault.EarlyClose, Fault.Save }) {
            first.Problem = fault == Fault.Save ? fault : Fault.None;
            second.Problem = fault;
            Require(!await host.SwitchAsync(second.Kind) && Original(), "Rollback failed at " + fault);
            Console.WriteLine($"PASS rollback {fault}");
        }
        Require(first.Alerts == 1 && second.Alerts == 0, "A failed handoff lost a queued alert.");
        first.Problem = second.Problem = Fault.None;
        source = null!;
        first.Retired.Clear(); second.Retired.Clear();
        int before = notices;
        var process = Process.GetCurrentProcess();
        long initial = process.PrivateMemorySize64;
        for (int n = 0; n < 20; n++) {
            var task = host.SwitchAsync(ShellKind.Classic);
            Require(!await host.SwitchAsync(ShellKind.Classic), "A second click started a second transaction.");
            Require(await task && host.Current == second.Kind && app.Windows.Count == 1, "Failed to enter classic.");
            Require(await host.SwitchAsync(ShellKind.Modern) && host.Current == first.Kind && app.Windows.Count == 1,
                "Failed to return to the workbench.");
            Require(session.ActiveShell == ShellKind.Modern && app.Resources == originalResources, "Resource or selection drift.");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        }
        await Dispatcher.Yield(DispatcherPriority.SystemIdle);
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        process.Refresh();
        int retained = first.Retired.Concat(second.Retired).Count(w => w.IsAlive);
        Console.WriteLine($"ROUNDTRIPS=20 events={notices-before} retired={first.Retired.Count+second.Retired.Count} retained={retained} initial={initial} final={process.PrivateMemorySize64} handles={process.HandleCount}");
        Require(notices - before == 40 && retained == 0, "Retired windows or duplicate events after repeated handoff.");

        Require(first.Alerts == 21 && second.Alerts == 20, "A committed handoff duplicated or misrouted an alert.");
        second.Problem = Fault.EndDuringRestore;
        Require(!await host.SwitchAsync(second.Kind) && first.Exits == 1 && second.Exits == 0 &&
            app.Windows.Count == 1 && !session.IsSwitching, "Exit entered an uncommitted target.");
        app.MainWindow.Close();
        Console.WriteLine("PASS shell startup, readiness, memory and exit");
    }

    private static async Task CheckDecisionDuringLoad(Application app) {
        var first = new TestFactory(ShellKind.Modern);
        var second = new TestFactory(ShellKind.Classic);
        var session = new LauncherSession();
        var host = new WpfShellHost(session, [first, second]);
        Require(host.Open(app), "Could not open the source window.");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var source = app.MainWindow;
        var resources = app.Resources;
        second.OnLoaded = () => first.Blocked = true;
        bool switched = await host.SwitchAsync(second.Kind);
        Require(first.Blocked && !switched && !session.IsSwitching && session.ActiveShell == first.Kind &&
            host.Current == first.Kind && app.MainWindow == source && app.Resources == resources &&
            source.IsVisible && source.IsHitTestVisible && app.Windows.Count == 1 && second.Retired.Count == 1 &&
            first.Preference == first.Kind && first.PreferenceWrites == 0 && first.Notices.SequenceEqual(["pending decision"]) &&
            first.Alerts == 1 && second.Alerts == 0, "A decision arriving on target Loaded did not roll back to the source.");
        first.Blocked = false;
        second.OnLoaded = null;
        Require(await host.SwitchAsync(second.Kind) && first.PreferenceWrites == 1 && first.Preference == second.Kind &&
            first.Alerts == 1 && second.Alerts == 1 && app.Windows.Count == 1, "Retry after the decision lost or repeated effects.");
        app.MainWindow.Close();
        Console.WriteLine("PASS rollback for a decision arriving on target Loaded, then retry");
    }

    private enum Fault { None, Prepare, Dictionary, Construct, Restore, Dispatcher, NotReady, Unmounted, EarlyClose, Save, EndDuringRestore }

    private sealed class TestFactory(ShellKind kind) : IWpfShellFactory {
        internal WpfShellHost Host = null!;
        internal readonly List<WeakReference> Retired = [];
        internal int Exits, Prompts, Constructions, Alerts, PreferenceWrites;
        internal Action? OnLoaded;
        internal readonly List<string> Notices = [];
        internal ShellKind Preference = ShellKind.Modern;
        internal Fault Problem;
        internal bool Blocked;
        public ShellKind Kind => kind;
        public void Bind(WpfShellHost host) => Host = host;
        public Application CreateApplication() => throw new InvalidOperationException("Duplicate Application");
        public ShellKind? ChooseInitialShell() { Prompts++; return Preference; }
        public void SavePreference(ShellKind next) {
            PreferenceWrites++;
            Fail(Fault.Save);
            Preference = next;
        }
        public bool RecordOpening(ShellKind next, ShellKind? source) => false;
        public ResourceDictionary LoadResources() {
            Fail(Fault.Dictionary);
            return new() { ["TemplateOwner"] = kind.ToString() };
        }
        public Task PrepareAsync(CancellationToken token) {
            token.ThrowIfCancellationRequested();
            Fail(Fault.Prepare);
            return Task.CompletedTask;
        }
        public IWpfShell Create(ShellSnapshot? previous) {
            Constructions++;
            Fail(Fault.Construct);
            var shell = new TestShell(this);
            if (OnLoaded is { } loaded) shell.Window.Loaded += (_, _) => loaded();
            return shell;
        }
        internal void Fail(Fault match) {
            if (match == Problem) throw new InvalidOperationException("Synthetic " + match);
        }
        public void Notify(string message, bool error) => Notices.Add(message);
        public void PresentLog(MeloongCore.LogBehavior behavior, string brief, string detail, bool firstCrash) {
            Require(Host.Current == Kind && !Host.Session.IsSwitching && detail == "detail", "Incorrect alert owner.");
            Alerts++;
        }
    }

    private sealed class TestShell(TestFactory factory) : IWpfShell {
        public Window Window { get; } = new() {
            Width = 420, Height = 300, WindowStyle = WindowStyle.None, ShowInTaskbar = false,
            ShowActivated = false, Top = -30000, Left = -30000, Content = new Border()
        };
        public ShellKind Kind => factory.Kind;
        public ShellSnapshot Capture() => new() { Kind = Kind, RouteId = "tasks", Width = Window.Width,
            Height = Window.Height, Top = Window.Top, Left = Window.Left, InstancePath = "test" };
        public void Restore(ShellSnapshot prior) {
            Require(Window.IsLoaded && prior.InstancePath == "test" && prior.RouteId == "tasks" && prior.Kind != Kind, "Snapshot not delivered after load");
            factory.Fail(Fault.Restore);
            if (factory.Problem == Fault.Dispatcher)
                Window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => factory.Fail(Fault.Dispatcher)));
            if (factory.Problem is Fault.EarlyClose or Fault.None)
                factory.Host.PresentLog(MeloongCore.LogBehavior.Alert, "brief", "detail", false);
            if (factory.Problem == Fault.EarlyClose) Window.Close();
            if (factory.Problem == Fault.EndDuringRestore) factory.Host.EndSession(true);
        }
        public bool IsReady => factory.Problem != Fault.NotReady;
        public bool IsPageMounted => factory.Problem != Fault.Unmounted && Window.Content is FrameworkElement { IsLoaded: true };
        public string? SwitchBlockReason() => factory.Blocked ? "pending decision" : null;
        public void SetActive(bool active) { }
        public void PrepareEnter() { }
        public Task AnimateAsync(bool entering) => Task.CompletedTask;
        public void ResetAnimation() { }
        public void RefreshStyle() { }
        public void Commit(bool introduction) { }
        public bool HandleException(DispatcherUnhandledExceptionEventArgs args) => false;
        public void EndSession(bool confirm) => factory.Exits++;
        public ShellMusicSnapshot? CaptureAudio() => null;
        public void RestoreAudio(ShellMusicSnapshot audio) { }
        public ValueTask DisposeAsync() {
            if (Window.IsLoaded) Window.Close();
            factory.Retired.Add(new(Window));
            return ValueTask.CompletedTask;
        }
    }
}

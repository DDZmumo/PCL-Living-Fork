// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using MeloongCore;
using PCLCS;
using PCLCS.Applications;

namespace PCLLF.Wpf.Shared;

/// <summary>One application, dispatcher and product session. A module need not know which other modules were packaged.</summary>
public sealed partial class WpfShellHost {
    private readonly Dictionary<ShellKind, IWpfShellFactory> modules;
    private readonly Dictionary<ShellKind, ResourceDictionary> resources = [];
    private readonly Dictionary<ShellKind, Task> preparing = [];
    private readonly HashSet<ShellKind> opened = [];
    private readonly CancellationTokenSource shutdown = new();
    private readonly IWpfShellFactory bootstrap;
    private readonly TimeSpan timeout;
    private Application? application;
    private IWpfShell? active;
    private bool endPending, confirmEnd;
    private CancellationTokenSource? switching;
    private bool mounting;
    private Exception? renderError;
    private readonly Queue<(LogBehavior Behavior, string Brief, string Detail, bool FirstCrash)> pendingLogs = new();

    public WpfShellHost(LauncherSession session, IEnumerable<IWpfShellFactory> factories, TimeSpan? timeout = null) {
        Session = session;
        UpdateCancellation = shutdown.Token;
        modules = factories.ToDictionary(item => item.Kind);
        if (modules.Count == 0) throw new ArgumentException("至少需要一个界面模块。", nameof(factories));
        this.timeout = timeout ?? TimeSpan.FromSeconds(8);
        bootstrap = modules.GetValueOrDefault(ShellKind.Modern) ?? modules.Values.First();
        Session.InitializeShell(bootstrap.Kind);
        foreach (var factory in modules.Values) factory.Bind(this);
    }

    public LauncherSession Session { get; }
    public bool CanSwitch => modules.Count > 1;
    public bool Installed(ShellKind kind) => modules.ContainsKey(kind);
    public ShellKind? Current => active?.Kind;

    public int Run() {
        var app = bootstrap.CreateApplication();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Startup += Start;
        app.Exit += OnExit;
        try { return app.Run(); }
        finally {
            app.Startup -= Start;
            app.Exit -= OnExit;
            shutdown.Cancel();
            shutdown.Dispose();
        }
        void Start(object? sender, StartupEventArgs e) {
            if (!Open(app)) app.Shutdown(4);
        }
        void OnExit(object? sender, ExitEventArgs e) => shutdown.Cancel();
    }

    // Also used by the Windows tests with an isolated, explicitly initialized WPF application.
    public bool Open(Application app) {
        app.Dispatcher.VerifyAccess();
        if (application != null) throw new InvalidOperationException("宿主已启动。");
        if (preview?.CanOpen() == false) return false;
        application = app;
        resources.Add(bootstrap.Kind, app.Resources);
        var selected = preview?.Initial ?? (CanSwitch ? bootstrap.ChooseInitialShell() : bootstrap.Kind);
        if (!selected.HasValue) return false;
        var kind = modules.ContainsKey(selected.Value) ? selected.Value : bootstrap.Kind;
        Session.InitializeShell(kind);
        app.Resources = Resources(kind);
        var first = modules[kind].Create(null);
        active = first;
        app.MainWindow = first.Window;
        first.Window.Show();
        opened.Add(kind);
        bootstrap.RecordOpening(kind, null);
        first.Commit(false);
        preview?.Start(app.Dispatcher);
        Logger.Info($"[Shell] Opened {first.Kind}");
        return true;
    }

    public ResourceDictionary Resources(ShellKind kind) {
        if (!resources.TryGetValue(kind, out var dictionary)) resources[kind] = dictionary = modules[kind].LoadResources();
        return dictionary;
    }

    public Task PrepareAsync(ShellKind kind) {
        if (opened.Contains(kind) || !modules.TryGetValue(kind, out var factory)) return Task.CompletedTask;
        if (!preparing.TryGetValue(kind, out var task) || task.IsFaulted || task.IsCanceled)
            preparing[kind] = task = factory.PrepareAsync(shutdown.Token);
        return task;
    }
    public bool IsPrepared(ShellKind kind) => opened.Contains(kind) ||
        (preparing.TryGetValue(kind, out var task) && task.IsCompletedSuccessfully);

    private LauncherSession.ShellSwitch? BeginSwitch(ShellKind kind) {
        var change = Session.TrySwitch(kind, out var blocked);
        if (blocked != null) modules[Session.ActiveShell].Notify(LauncherText.Get(blocked), false);
        return change;
    }

    public void RequestSwitch(ShellKind kind) {
        if (application is not { } app || shutdown.IsCancellationRequested || app.Dispatcher.HasShutdownStarted) return;
        if (!app.Dispatcher.CheckAccess()) {
            app.Dispatcher.InvokeAsync(() => RequestSwitch(kind), DispatcherPriority.Input);
            return;
        }
        if (preview?.Parked == true || !modules.ContainsKey(kind) || PackGuard.ProtectsSetting("UiShellStyle")) return;
        var transition = BeginSwitch(kind);
        if (transition == null) return;
        var queued = app.Dispatcher.InvokeAsync(() => SwitchAsync(transition), DispatcherPriority.Input);
        queued.Aborted += (_, _) => transition.Dispose();
        if (queued.Status == DispatcherOperationStatus.Aborted) transition.Dispose();
    }

    public Task<bool> SwitchAsync(ShellKind kind) {
        application?.Dispatcher.VerifyAccess();
        if (application is null || shutdown.IsCancellationRequested || preview?.Parked == true || !modules.ContainsKey(kind) ||
            PackGuard.ProtectsSetting("UiShellStyle") || BeginSwitch(kind) is not { } change)
            return Task.FromResult(false);
        return SwitchAsync(change);
    }

    public bool DeferExit(bool confirm) {
        if (!Session.IsSwitching) return false;
        endPending = true;
        confirmEnd |= confirm;
        switching?.Cancel();
        return true;
    }
    public void EndSession(bool confirm) {
        if (!DeferExit(confirm)) active?.EndSession(confirm);
    }

    public bool HandleException(DispatcherUnhandledExceptionEventArgs args) {
        // Loaded, layout and rendering can throw on separate dispatcher operations.
        // Delegate normal errors to the active shell, but never crash the old
        // window for a failure that belongs to an uncommitted replacement.
        if (!mounting || switching == null) return active?.HandleException(args) == true;
        renderError ??= args.Exception;
        args.Handled = true;
        switching.Cancel();
        return true;
    }

    public void PresentLog(LogBehavior behavior, string brief, string detail, bool firstCrash) {
        // The file logger remains attached to the bootstrap module for the
        // process lifetime. Its display actions belong to the selected module.
        if (behavior != LogBehavior.AlertThenCrash && application is { } app) {
            if (!app.Dispatcher.CheckAccess()) {
                if (!app.Dispatcher.HasShutdownStarted)
                    app.Dispatcher.InvokeAsync(() => PresentLog(behavior, brief, detail, firstCrash));
                return;
            }
            if (Session.IsSwitching) {
                pendingLogs.Enqueue((behavior, brief, detail, firstCrash));
                return;
            }
        }
        modules[Session.ActiveShell].PresentLog(behavior, brief, detail, firstCrash);
    }

    private void FlushLogs() {
        while (!Session.IsSwitching && pendingLogs.TryDequeue(out var item)) {
            try { PresentLog(item.Behavior, item.Brief, item.Detail, item.FirstCrash); }
            catch (Exception error) { Logger.Warn(error, "显示切换期间的日志提示失败"); }
        }
    }

    private async Task<bool> SwitchAsync(LauncherSession.ShellSwitch change) {
        var app = application!;
        var source = active!;
        var original = source.Window;
        var originalResources = app.Resources;
        var currentFocus = Keyboard.FocusedElement;
        bool clickable = original.IsHitTestVisible, pinned = false, paused = false, committed = false;
        ShellMusicSnapshot? audio = null;
        IWpfShell? target = null;
        string? deferredReason = null;
        var memory = new PageMemoryScope();
        using var cancellation = switching = CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token);
        var token = cancellation.Token;
        try {
            if (endPending || original != app.MainWindow || change.Source != source.Kind) return false;
            string? BlockReason() => Session.Selection.IsPublishing
                ? "正在保存实例选择，请稍后再切换界面。" : source.SwitchBlockReason();
            var blocked = BlockReason();
            if (blocked != null) {
                modules[source.Kind].Notify(blocked, false);
                return false;
            }

            var snapshot = source.Capture();
            try { audio = source.CaptureAudio(); }
            catch (Exception error) { Logger.Warn(error, "无法读取切换前的音乐状态"); }
            memory.Enter(preview: true);
            original.IsHitTestVisible = false;
            await PrepareAsync(change.Target).WaitAsync(timeout, token);
            token.ThrowIfCancellationRequested();
            // Recheck decisions opened during asynchronous preparation. Never accept
            // a pending file picker or business decision on the user's behalf.
            if (BlockReason() is { } reason) {
                modules[source.Kind].Notify(reason, false);
                return false;
            }
            mounting = true;
            var dictionary = Resources(change.Target);
            original.Resources.MergedDictionaries.Add(originalResources);
            pinned = true;
            paused = true;
            source.SetActive(false);
            app.Resources = dictionary;
            target = modules[change.Target].Create(snapshot);
            if (target.Kind != change.Target) throw new InvalidOperationException("界面工厂返回了错误的类型。");
            var next = target.Window;
            next.IsHitTestVisible = false;
            target.PrepareEnter();
            ShellWindowPlacement.Position(original, next, snapshot);
            target.SetActive(true);
            await ShowReplacement(next, () => target.IsReady, () => {
                if (snapshot.Maximized) next.WindowState = WindowState.Maximized;
                target.Restore(snapshot);
            }, timeout, token, () => target.IsPageMounted);
            // Drain the Loaded/render work enqueued by restoring the page.
            await app.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.Loaded, token).Task.WaitAsync(timeout, token);
            token.ThrowIfCancellationRequested();
            if (!next.IsVisible || !next.IsLoaded || !target.IsReady || !target.IsPageMounted)
                throw new InvalidOperationException("新窗口在交接前已关闭或页面已卸载。");
            mounting = false;
            if (!original.IsLoaded || original != app.MainWindow || PackGuard.ProtectsSetting("UiShellStyle"))
                throw new OperationCanceledException();

            // A decision can arrive while the target is loading or restoring its page.
            // Roll back the mounted window before telling the source why it must wait.
            deferredReason = BlockReason();
            if (deferredReason != null) throw new OperationCanceledException(deferredReason);
            app.MainWindow = next;
            next.IsHitTestVisible = true;
            active = target;
            bootstrap.SavePreference(target.Kind);
            change.Commit();
            committed = true;
            opened.Add(target.Kind);
            bool intro = false;
            try { intro = bootstrap.RecordOpening(target.Kind, source.Kind); }
            catch (Exception error) { Logger.Warn(error, "记录首次使用界面失败"); }
            RestoreAudio(target, audio);
            try {
                await PlayHandoff(source.AnimateAsync, target.AnimateAsync, source.Kind == ShellKind.Classic).WaitAsync(timeout, token);
            } catch (Exception error) {
                Logger.Warn(error, "切换动画未完成");
                target.ResetAnimation();
            }
            finally {
                await Close(source);
                target.RefreshStyle();
                next.Activate();
                target.Commit(intro);
                ShellWindowPlacement.RestoreFocus(next, snapshot.FocusName);
            }
            return true;
        } catch (Exception error) {
            mounting = false;
            if (deferredReason == null) Logger.Warn(renderError ?? error, "切换启动器界面失败");
            if (committed) return true;
            if (target != null) {
                try { target.SetActive(false); }
                catch (Exception stopError) { Logger.Warn(stopError, "停止目标窗口失败"); }
                await Close(target);
            }
            resources.Remove(change.Target);
            app.Resources = originalResources;
            app.MainWindow = original;
            active = source;
            if (paused) {
                source.ResetAnimation();
                source.SetActive(true);
                RestoreAudio(source, audio);
            }
            original.IsHitTestVisible = clickable;
            original.Activate();
            ShellWindowPlacement.RestoreFocus(original, null, currentFocus as UIElement);
            if (!endPending && !shutdown.IsCancellationRequested)
                modules[source.Kind].Notify(deferredReason ?? "切换界面失败，请查看启动器日志。", deferredReason == null);
            return false;
        } finally {
            try {
                if (pinned) original.Resources.MergedDictionaries.Remove(originalResources);
                if (!committed) {
                    original.IsHitTestVisible = clickable;
                    source.RefreshStyle();
                }
            } finally {
                mounting = false;
                renderError = null;
                switching = null;
                change.Dispose();
                FlushLogs();
                memory.Leave(shellChange: true);
                if (endPending && !shutdown.IsCancellationRequested) {
                    endPending = false;
                    bool confirm = confirmEnd;
                    confirmEnd = false;
                    active?.EndSession(confirm);
                }
            }
        }
    }

    private static async Task Close(IWpfShell shell) {
        try { await shell.DisposeAsync(); }
        catch (Exception error) { Logger.Warn(error, "释放界面资源失败"); }
    }

    private static void RestoreAudio(IWpfShell shell, ShellMusicSnapshot? audio) {
        if (audio == null) return;
        try { shell.RestoreAudio(audio); }
        catch (Exception error) { Logger.Warn(error, "恢复播放状态失败"); }
    }

    public static async Task ShowReplacement(Window window, Func<bool> ready, Action restore,
        TimeSpan? timeout = null, CancellationToken cancellationToken = default, Func<bool>? mounted = null) {
        var frame = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout ?? TimeSpan.FromSeconds(5));
        void Rendered(object? sender, EventArgs args) => frame.TrySetResult(true);
        void Closed(object? sender, EventArgs args) => frame.TrySetResult(false);
        window.ContentRendered += Rendered;
        window.Closed += Closed;
        try {
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.Loaded);
            if (!window.IsLoaded || !window.IsVisible || !ready()) throw new InvalidOperationException("界面在挂载前已关闭。");
            restore();
            if (!await frame.Task.WaitAsync(limit.Token)) throw new InvalidOperationException("界面在呈现前已关闭。");
            while (window.IsVisible && window.IsLoaded && mounted?.Invoke() == false) await Task.Delay(16, limit.Token);
            if (!window.IsVisible || !window.IsLoaded) throw new InvalidOperationException("界面未能显示首帧。");
        } catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) {
            throw new TimeoutException("切换后的主窗口未能及时呈现。");
        } finally {
            window.ContentRendered -= Rendered;
            window.Closed -= Closed;
        }
    }

    public static async Task PlayHandoff(Func<bool, Task> source, Func<bool, Task> target, bool wasClassic) {
        var leaving = source(false);
        if (!leaving.IsCompleted) await Task.WhenAny(leaving, Task.Delay(wasClassic ? 280 : 240));
        await Task.WhenAll(leaving, target(true));
    }
}

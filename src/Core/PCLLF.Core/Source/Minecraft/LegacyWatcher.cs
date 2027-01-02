using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using MeloongCore;
using MeloongCore.Extensions;

namespace PCLCS;

public sealed class LegacyWatcherGroup<TWatcher, TInstance, TLoader, TState>
    where TWatcher : ILegacyWatcherData<TInstance, TLoader, TState> {
    private readonly LegacyWatcherHost<TWatcher, TInstance, TLoader, TState> host;
    private bool isWatcherRunning;
    private readonly object gate = new();
    private bool clean = true;
    internal void Add(TWatcher owner) {
        lock (gate) {
            if (!isWatcherRunning) clean = true;
            host.WriteWatchers([.. host.ReadWatchers().Where(ProcessAlive), owner]);
            StateChanged();
        }
    }
    internal void Remove(TWatcher owner, bool normal) {
        lock (gate) {
            clean &= normal;
            host.WriteWatchers(host.ReadWatchers().Where(item => !ReferenceEquals(item, owner)).ToList());
            StateChanged();
        }
    }
    public LegacyWatcherGroup(LegacyWatcherHost<TWatcher, TInstance, TLoader, TState> host) => this.host = host;
    internal bool Is(TState state, TState expected) => EqualityComparer<TState>.Default.Equals(state, expected);
    internal bool ProcessAlive(TWatcher watcher) {
        if (watcher.CoreGameProcess is null) return Is(watcher.CoreState, host.Loading) || Is(watcher.CoreState, host.Running);
        // MMC can retain Loading/Running until the owned group and pipes drain;
        // ordinary stop callbacks also finish before publishing the terminal state.
        try { return !watcher.CoreGameProcess.HasExited || Is(watcher.CoreState, host.Loading) || Is(watcher.CoreState, host.Running); }
        catch { return true; } // An uncertain process handle never authorizes session cleanup.
    }
    public void StateChanged() {
        bool running = false, shutdown = true;
        foreach (TWatcher watcher in host.ReadWatchers()) {
            if (ProcessAlive(watcher)) { running = true; break; }
            else if (Is(watcher.CoreState, host.Crashed) || Is(watcher.CoreState, host.Canceled)) shutdown = false;
        }
        if (isWatcherRunning == running) return;
        isWatcherRunning = running;
        host.LaunchLog(running ? "[全局] 出现运行中的 Minecraft" : "[全局] 已无运行中的 Minecraft", LogLevel.Info);
        host.WriteHasRunningMinecraft(running);
        host.ActivityChanged?.Invoke(running, shutdown && clean);
    }
}

public sealed class LegacyWatcher<TWatcher, TInstance, TLoader, TState>
    where TWatcher : ILegacyWatcherData<TInstance, TLoader, TState> {
    private readonly TWatcher owner;
    private readonly LegacyWatcherHost<TWatcher, TInstance, TLoader, TState> host;
    private readonly LegacyWatcherGroup<TWatcher, TInstance, TLoader, TState> group;
    private string? windowTitle = "";
    private bool dynamicWindowTitle;
    private StringBuilder? windowTitleBuffer;
    private int pid, gameExitVerified, stopCallbackCompleted, logProgress;
    private int monitorStarted, terminateStarted, readingOutput, readingError, crashReported;
    private bool registered, normalExit;
    private bool HasSession => Lifetime is not null && host.SharedActivity;
    private readonly LogExportBackend.LineSanitizer stdout = new(), stderr = new();
    private Action? afterStopped;
    private Func<string, string>? logRedactor;
    public MinecraftLaunchLog? LiveLog { get; init; }
    private int? windowTypeOverride;
    private Action? monitoringFinished;
    private Action<Action<string?>, Action<string?>>? attachPipeOutput;
    private Func<bool>? arePipesDrained;
    private Action? customTerminate;
    private Func<bool>? hasGroupExited;
    private Process entryProcess = null!;
    public Applications.LaunchLifetime? Lifetime { get; init; }
    private LegacyJavaProcessGroup? legacyJavaGroup;
    private bool entryReachedGame, restartRequested, waitingForRelaunch;
    private int deferredCancellation;
    private string? environmentPoint;
    private Guid? journalRunId;
    private bool journalOutputDirty;
    private bool reachedRunning, isWindowAppeared, isWindowFinished, reportedLoaderWindow;
    private const int FastWindowProbeMs = 48;
    private const int BackoffWindowProbeMs = 96;
    private const int FastWindowProbeDurationMs = 12000;
    private const int SettledWatchIntervalMs = 192;
    private IntPtr windowHandle;
    private readonly object waitingLogLock = new();
    private readonly object stateGate = new();
    private List<string> spareLogBuffer = new();
    private TState state;
    public LegacyWatcher(TWatcher owner, LegacyWatcherHost<TWatcher, TInstance, TLoader, TState> host,
        LegacyWatcherGroup<TWatcher, TInstance, TLoader, TState> group) { this.owner = owner; this.host = host; this.group = group; state = host.Loading; }
    private bool Is(TState value, TState expected) => group.Is(value, expected);
    public bool IsGameActive => Volatile.Read(ref gameExitVerified) == 0;
    private bool LegacyRelaunchPending() =>
        legacyJavaGroup is not null && ReferenceEquals(entryProcess, owner.CoreGameProcess) &&
        entryProcess.HasExited && entryProcess.ExitCode == 0 && (!entryReachedGame || restartRequested) &&
        legacyJavaGroup.HasActiveJava();

    private bool GameProcessesExited() {
        if (!entryProcess.HasExited || !owner.CoreGameProcess.HasExited ||
            !(hasGroupExited?.Invoke() ?? true)) return false;
        return Volatile.Read(ref deferredCancellation) != 0
            ? legacyJavaGroup?.HasActiveJava() != true
            : !LegacyRelaunchPending();
    }

    private bool ReadToEnd() {
        if (Volatile.Read(ref readingOutput) != 0 || Volatile.Read(ref readingError) != 0) return false;
        lock (waitingLogLock) return owner.CoreWaitingLog.Count == 0;
    }
    private bool AllProcessesAndPipesFinished() {
        if (!GameProcessesExited() || !(arePipesDrained?.Invoke() ?? true)) return false;
        // EOF callbacks run after the last line. Drain that line (including a possible
        // relaunch or crash marker) before finalizing the last process.
        return ReadToEnd();
    }

    private void ReportVerifiedGameExit() {
        if (Interlocked.Exchange(ref gameExitVerified, 1) != 0) return;
        Lifetime?.ProcessesExited();
        try { if (!HasSession) host.VerifiedGameExit?.Invoke(); }
        catch (Exception error) { Logger.Warn(error, "通知游戏退出状态失败"); }
    }

    public TState State {
        get { lock (stateGate) return state; }
        set {
            if ((Is(value, host.Ended) || Is(value, host.Canceled)) &&
                owner.CoreGameProcess is Process && !AllProcessesAndPipesFinished()) {
                if (Is(value, host.Canceled)) Volatile.Write(ref deferredCancellation, 1);
                return;
            }
            lock (stateGate) {
                if (Is(state, value)) return;
                if (Is(value, host.Running) && (Volatile.Read(ref deferredCancellation) != 0 || !Is(state, host.Loading))) return;
                state = value;
                if (Is(value, host.Running)) reachedRunning = true;
                Monitor.PulseAll(stateGate);
            }
            if (Is(value, host.Running)) Lifetime?.Ready();
        }
    }

    public TState WaitForStartupState(int timeoutMilliseconds) {
        lock (stateGate) {
            if (Is(state, host.Loading)) Monitor.Wait(stateGate, timeoutMilliseconds);
            return state;
        }
    }

    private bool CanPublishStartup() => Is(State, host.Loading) && Volatile.Read(ref deferredCancellation) == 0 &&
        !host.LoaderCanceled(owner.CoreLoader) && !owner.CoreGameProcess.HasExited;

    public void Initialize(TLoader Loader, TInstance Instance, string? WindowTitle, Action<Process>? BeforeMonitoring = null, Action? OnStopped = null, string? EnvironmentPoint = null, Func<string, string>? LogRedactor = null, int? WindowTypeOverride = null, Action? OnMonitoringFinished = null, bool RequireVerifiedExit = false, Action<Action<string?>, Action<string?>>? AttachPipeOutput = null, Func<bool>? ArePipesDrained = null, Action? CustomTerminate = null, Func<bool>? HasGroupExited = null) {
        logRedactor = LogRedactor;
        windowTypeOverride = WindowTypeOverride;
        monitoringFinished = OnMonitoringFinished;
        attachPipeOutput = AttachPipeOutput;
        arePipesDrained = ArePipesDrained;
        customTerminate = CustomTerminate;
        hasGroupExited = HasGroupExited;
        owner.CoreLoader = Loader; owner.CoreInstance = Instance; windowTitle = WindowTitle;
        dynamicWindowTitle = WindowTitle?.Contains("{date}", StringComparison.Ordinal) == true ||
            WindowTitle?.Contains("{time}", StringComparison.Ordinal) == true;
        entryProcess = owner.CoreGameProcess = host.LoaderInput(Loader);
        pid = entryProcess.Id;
        Lifetime?.Created(pid);
        afterStopped = OnStopped;
        environmentPoint = EnvironmentPoint;
        try {
            if (!RequireVerifiedExit) legacyJavaGroup = Lifetime?.TakeJavaGroup() ?? LegacyJavaProcessGroup.TryAttach(entryProcess);
            WatcherLog("开始 Minecraft 日志监控");
            if (!string.IsNullOrEmpty(windowTitle)) WatcherLog("要求窗口标题：" + WindowTitle);
            if (!HasSession) {
                registered = true;
                group.Add(owner);
            }
            journalRunId = GameRunJournal.AttachWatcher(entryProcess);
            BeforeMonitoring?.Invoke(entryProcess);
            if (attachPipeOutput is not null) {
                attachPipeOutput(text => LogLine(text, stdout), text => LogLine(text, stderr));
            } else {
                entryProcess.OutputDataReceived += OutputReceived;
                entryProcess.ErrorDataReceived += ErrorReceived;
                Volatile.Write(ref readingOutput, 1);
                try { entryProcess.BeginOutputReadLine(); }
                catch { Volatile.Write(ref readingOutput, 0); throw; }
                Volatile.Write(ref readingError, 1);
                try { entryProcess.BeginErrorReadLine(); }
                catch { Volatile.Write(ref readingError, 0); throw; }
            }
            if (LiveLog is { } log) {
                log.RunId = journalRunId;
                string? directory = null;
                try { directory = host.IndiePath(Instance); }
                catch (Exception error) { Logger.Warn(error, "读取本次游戏日志目录失败"); }
                log.WatchStarted(directory);
                log.AttachGame(() => owner.CoreGameProcess, Kill, () => legacyJavaGroup?.JavaProcessIds() ?? []);
            }
            Lifetime?.WatchProcessGroup(Kill, entryProcess);
            if (Lifetime?.CancellationRequested == true) Kill();
            host.RunInNewThread(MonitorGame, "Minecraft Watcher PID " + pid);
        } catch {
            // A failure attaching a pipe or scheduling a thread still owns this child.
            // The launch worker performs the same verified cleanup before propagating it.
            Kill();
            MonitorGame();
            throw;
        }
    }

    private void MonitorGame() {
        if (Interlocked.Exchange(ref monitorStarted, 1) != 0) return;
        try {
            var startup = Stopwatch.StartNew();
            while (Volatile.Read(ref stopCallbackCompleted) != 2) {
                TimerLog();
                if (Volatile.Read(ref stopCallbackCompleted) == 2) break;
                TimerWindow();
                if (!isWindowFinished && (Is(State, host.Loading) || Is(State, host.Running))) {
                    Thread.Sleep(startup.ElapsedMilliseconds < FastWindowProbeDurationMs ? FastWindowProbeMs : BackoffWindowProbeMs);
                    continue;
                }
                try { UpdateWindowTitle(); }
                catch (Exception error) {
                    // Losing access to a title must not orphan the process or release its lease.
                    windowTitle = null;
                    Logger.Warn(error, "无法更新 Minecraft 窗口标题，继续监视游戏退出");
                }
                Thread.Sleep(SettledWatchIntervalMs);
            }
            WatcherLog("Minecraft 日志监控已退出");
        } finally {
            entryProcess.OutputDataReceived -= OutputReceived;
            entryProcess.ErrorDataReceived -= ErrorReceived;
            try { LiveLog?.WatchFinished(); }
            catch (Exception error) { Logger.Warn(error, "结束 Minecraft 实时日志失败"); }
            GameRunJournal.DetachWatcher(journalRunId);
            legacyJavaGroup?.Dispose();
            try {
                if (registered) group.Remove(owner, normalExit);
                if (Volatile.Read(ref stopCallbackCompleted) == 2) Lifetime?.Exited(owner.CoreGameProcess.ExitCode, normalExit);
            } finally { monitoringFinished?.Invoke(); }
        }
    }

    private void UpdateWindowTitle() {
        if (!isWindowFinished || !isWindowAppeared || string.IsNullOrEmpty(windowTitle) || !Is(State, host.Running)) return;
        Process process = owner.CoreGameProcess;
        if (process.HasExited || host.GetWindowProcessId(windowHandle) != process.Id) return;

        string title = windowTitle;
        if (dynamicWindowTitle) {
            DateTime now = DateTime.Now;
            title = title.Replace("{date}", now.ToString("yyyy'/'M'/'d")).Replace("{time}", now.ToString("HH':'mm':'ss"));
        }
        StringBuilder currentTitle = windowTitleBuffer ??= new StringBuilder(512);
        currentTitle.Clear();
        currentTitle.EnsureCapacity(title.Length + 2);
        host.GetWindowText(windowHandle, currentTitle, currentTitle.Capacity);
        if (!currentTitle.Equals(title.AsSpan())) host.SetWindowText(windowHandle, title);
    }

    private void OutputReceived(object sender, DataReceivedEventArgs e) {
        if (e.Data is null) Volatile.Write(ref readingOutput, 0);
        else LogLine(e.Data, stdout);
    }
    private void ErrorReceived(object sender, DataReceivedEventArgs e) {
        if (e.Data is null) Volatile.Write(ref readingError, 0);
        else LogLine(e.Data, stderr);
    }
    private void LogLine(string? text, LogExportBackend.LineSanitizer sanitizer) {
        if (text is null) return;
        try { text = sanitizer.Clean(logRedactor is null ? text : logRedactor(text)); }
        catch { return; } // A redaction failure can never forward the unfiltered line.
        lock (waitingLogLock) owner.CoreWaitingLog.Add(text);
    }
    private bool IsNormalExit() => reachedRunning && Volatile.Read(ref deferredCancellation) == 0 && owner.CoreGameProcess.ExitCode == 0 && !Is(State, host.Crashed) && !Is(State, host.Canceled);
    private bool CompleteStopCallbacks() {
        if (!AllProcessesAndPipesFinished()) return false;
        if (Interlocked.CompareExchange(ref stopCallbackCompleted, 1, 0) != 0) return false;
        Lifetime?.BeginStopCallbacks();
        ReportVerifiedGameExit();
        // Freeze the outcome before backup callbacks or concurrent kill UI, and finish
        // callbacks before changing the terminal state can close the launcher.
        bool normal = normalExit = IsNormalExit();
        WatcherLog("Minecraft 已退出，返回值：" + owner.CoreGameProcess.ExitCode);
        // Backup and settings sessions were recorded against the original launch.
        // Use the successor's exit result, but close the original session record.
        if (LegacyJavaLaunchIdentity.ForProcess(entryProcess) is { } identity) identity.WatcherCompleted = true;
        try { host.ProcessStopped(owner.CoreInstance, entryProcess, normal); }
        catch (Exception error) { Logger.Warn(error, "游戏退出后的存档自动备份失败"); }
        try { host.MarkHealthy(host.InstancePath(owner.CoreInstance), environmentPoint, normal); }
        catch (Exception error) { Logger.Warn(error, "标记正常运行的环境还原点失败"); }
        try { afterStopped?.Invoke(); }
        catch (Exception error) { Logger.Warn(error, "处理游戏退出后的本机资料失败"); }
        return true;
    }
    private void TimerLog() {
        try {
            if (Volatile.Read(ref stopCallbackCompleted) != 0) return;
            if (Is(State, host.Loading) && (host.LoaderCanceled(owner.CoreLoader) || Lifetime?.CancellationRequested == true)) Kill();
            if (legacyJavaGroup is not null && Volatile.Read(ref deferredCancellation) != 0 && legacyJavaGroup.HasActiveJava())
                legacyJavaGroup.TerminateJava();
            List<string>? copied = null;
            lock (waitingLogLock) {
                if (owner.CoreWaitingLog.Count != 0) {
                    copied = owner.CoreWaitingLog;
                    owner.CoreWaitingLog = spareLogBuffer;
                    spareLogBuffer = copied;
                }
            }
            if (copied is not null) {
                try {
                    foreach (string text in copied) GameLog(text);
                    journalOutputDirty = true;
                    if (CanPublishStartup()) ProgressUpdate();
                }
                finally { copied.Clear(); }
            }
            if (journalOutputDirty && GameRunJournal.RecordOutput(journalRunId, owner.CoreLatestLog)) journalOutputDirty = false;
            // Publish process exit after consuming relaunch messages. Finalization still waits for the log pipes.
            bool processesExited = GameProcessesExited();
            if (processesExited && (legacyJavaGroup is null || ReadToEnd())) ReportVerifiedGameExit();
            if (processesExited && CompleteStopCallbacks()) {
                try {
                    if (Volatile.Read(ref deferredCancellation) == 0) {
                        if (Is(State, host.Loading)) { WatcherLog("Minecraft 尚未加载完成，可能已崩溃", LogLevel.Error); Crashed(); }
                        else if (owner.CoreGameProcess.ExitCode != 0 && Is(State, host.Running) && host.ReleaseTime(owner.CoreInstance).Year >= 2012) { WatcherLog("Minecraft 返回值异常，可能已崩溃", LogLevel.Error); Crashed(); }
                    }
                } catch (Exception error) { Logger.Warn(error, "判断游戏退出状态失败，继续完成退出收尾"); }
                GameRunJournal.RecordEnded(journalRunId, owner.CoreGameProcess, owner.CoreLatestLog);
                try {
                    if (Volatile.Read(ref deferredCancellation) != 0) State = host.Canceled;
                    else if (!Is(State, host.Crashed) && !Is(State, host.Canceled)) State = host.Ended;
                }
                catch (Exception error) { Logger.Warn(error, "刷新游戏退出状态失败，继续完成退出收尾"); }
                finally { Volatile.Write(ref stopCallbackCompleted, 2); }
            }
        } catch (Exception error) { Logger.Error(error, "输出 Minecraft 日志失败"); }
    }
    private void GameLog(string? Text) {
        if (Text is null) return;
        Text = Text.ReplaceLineEndings("\r\n");
        LiveLog?.Write(Text);
        owner.CoreLatestLog.Enqueue(Text);
        if (owner.CoreLatestLog.Count >= 501) owner.CoreLatestLog.TryDequeue(out _);
        Logger.Trace(Text);
        if (logProgress < 1) { WatcherLog("日志 1/5：已出现日志输出"); logProgress = 1; }
        if (logProgress < 2 && Text.Contains("Setting user:")) { WatcherLog("日志 2/5：游戏用户已设置"); logProgress = 2; }
        else if (logProgress < 3 && Text.ContainsIgnoreCase("lwjgl version")) { WatcherLog("日志 3/5：LWJGL 版本已确认"); logProgress = 3; }
        else if (logProgress < 4 && (Text.Contains("OpenAL initialized") || Text.Contains("Starting up SoundSystem"))) { WatcherLog("日志 4/5：OpenAL 已加载"); logProgress = 4; }
        else if (logProgress < 5 && Applications.GameProcessRunner.IsReadyLine(Text)) { WatcherLog("日志 5/5：材质已加载"); logProgress = 5; }
        if (logProgress == 5 && ReferenceEquals(entryProcess, owner.CoreGameProcess)) entryReachedGame = true;
        if (!Text.Contains("[CHAT]")) {
            if (legacyJavaGroup is not null && Text.Contains("Restarting Minecraft with command")) {
                restartRequested = true;
                WatcherLog("Minecraft 已请求重启");
            }
            else if (Text.Contains("Someone is closing me!") || Text.Contains("Restarting Minecraft with command")) { WatcherLog("识别为关闭的 Log：" + Text); }
            else if (Text.Contains("Crash report saved to") || Text.Contains("This crash report has been saved to:") || Text.Contains("Could not save crash report to") || Text.Contains("/ERROR]: Unable to launch") || Text.Contains("An exception was thrown, the game will display an error screen and halt.")) { WatcherLog("识别为崩溃的 Log：" + Text, LogLevel.Error); Crashed(); }
        }
    }
    private void WatcherLog(string text, LogLevel level = LogLevel.Info) {
        try { host.LaunchLog("[" + pid + "] " + text, level); }
        catch (Exception error) { Logger.Warn(error, "显示 Minecraft 监控日志失败"); }
    }
    private void ProgressUpdate() {
        double progress;
        if (isWindowAppeared || logProgress == 5) { progress = 0.95; WatcherLog("Minecraft 加载已完成"); State = host.Running; }
        else progress = Math.Min(logProgress, 3) / 3d * 0.9;
        host.LoaderProgress(owner.CoreLoader, progress);
    }
    private void TimerWindow() {
        try {
            if (owner.CoreGameProcess.HasExited) {
                if (!LegacyRelaunchPending()) return;
                if (!waitingForRelaunch) {
                    waitingForRelaunch = true;
                    isWindowAppeared = isWindowFinished = reachedRunning = false;
                    if (Is(State, host.Running)) State = host.Loading;
                    WatcherLog("启动入口已正常退出，正在等待同次启动的 Java 游戏窗口");
                }
            } else if (isWindowFinished) return;
            (IntPtr Handle, string Title, Process? Successor)? window = null;
            try { window = TryGetMinecraftWindow(); }
            catch (Win32Exception error) { Logger.Error(error, "由于反作弊或安全软件拦截，PCL 无法操作游戏窗口", LogBehavior.Toast); isWindowFinished = true; }
            if (window is null) return;
            var (handle, name, successor) = window.Value;
            if (successor is not null) {
                owner.CoreGameProcess = successor;
                Lifetime?.Follow(successor.Id);
                GameRunJournal.FollowProcess(journalRunId, successor);
                WatcherLog($"已接续监控同一启动会话中的 Java 进程（PID {successor.Id}）");
            } else entryReachedGame = true;

            windowHandle = handle;
            WatcherLog($"Minecraft 窗口已加载：{name}（{handle.ToInt64()}）");
            isWindowFinished = isWindowAppeared = true;
            waitingForRelaunch = false;
            if (CanPublishStartup()) ProgressUpdate();

            Process windowProcess = owner.CoreGameProcess;
            if ((windowTypeOverride ?? host.WindowType()) == 4) host.RunInNewThread(() => {
                try {
                    Thread.Sleep(2000);
                    if (!windowProcess.HasExited && host.GetWindowProcessId(handle) == windowProcess.Id) {
                        host.ShowWindow(handle, 3);
                        WatcherLog($"已最大化 Minecraft 窗口：{handle.ToInt64()}");
                    }
                }
                catch (Exception error) { Logger.Warn(error, "最大化 Minecraft 窗口时出现错误"); }
            }, "MinecraftWindowMaximize");
        } catch (Exception error) { Logger.Error(error, "检查 Minecraft 窗口失败"); }
    }
    private (IntPtr Handle, string Title, Process? Successor)? TryGetMinecraftWindow() {
        (IntPtr Handle, string Title, Process? Successor)? result = null;
        Process current = owner.CoreGameProcess;
        bool mayFollow = legacyJavaGroup is not null && ReferenceEquals(entryProcess, current) && (!entryReachedGame || restartRequested);
        int currentPid = current.Id;
        var text = new StringBuilder(512);
        host.EnumWindows((handle, _) => {
            if (result is not null) return;
            int windowPid = host.GetWindowProcessId(handle);
            bool own = windowPid == currentPid;
            if ((!own && !mayFollow) || !host.IsWindowVisible(handle)) return;

            text.Clear();
            if (host.GetClassName(handle, text, text.Capacity) <= 0) return;
            string name = text.ToString();
            bool awt = name == "SunAwtFrame";
            if (name is not ("GLFW30" or "SDL_app" or "LWJGL" or "SunAwtFrame") || (awt && !own)) return;
            text.Clear();
            if (host.GetWindowText(handle, text, text.Capacity) <= 0) return;
            string title = text.ToString();
            if (string.IsNullOrWhiteSpace(title) || title == "SDL_app" || title == "PopupMessageWindow" ||
                title.StartsWithF("GLFW") || title.EndsWithF("Hidden Utility Window")) return;
            // A loader splash or a relay console is not a game window. Keep scanning past it.
            if (title.StartsWithF("FML") || title.StartsWithF("Quilt Loader")) {
                if (own && !reportedLoaderWindow) {
                    reportedLoaderWindow = true;
                    WatcherLog("Mod Loader 窗口已加载：" + title + "（" + handle.ToInt64() + "）");
                }
                return;
            }
            // Old Minecraft uses AWT; unknown Java tool windows keep the log-based readiness path.
            if (awt && (!title.StartsWith("Minecraft", StringComparison.OrdinalIgnoreCase) ||
                title.ContainsIgnoreCase("console") || title.ContainsIgnoreCase("launcher"))) return;
            if (own) {
                if (!current.HasExited) result = (handle, title, null);
                return;
            }
            if (legacyJavaGroup?.OpenJava(windowPid) is { } successor) result = (handle, title, successor);
        }, 0);
        return result;
    }
    private void Crashed() {
        if (Is(State, host.Crashed) || Is(State, host.Ended) || Is(State, host.Canceled) || Volatile.Read(ref deferredCancellation) != 0) return;
        if (Interlocked.Exchange(ref crashReported, 1) != 0) return;
        GameRunJournal.MarkCrash(journalRunId);
        Lifetime?.Crashed();
        State = host.Crashed;
        WatcherLog("Minecraft 已崩溃，将在 2 秒后开始崩溃分析", LogLevel.Error);
        host.PublishGameNotice?.Invoke(Lifetime, owner.CoreInstance, new Applications.GameNotice.CrashReported());
        host.RunInNewThread(() => {
            try {
                Thread.Sleep(2000);
                WatcherLog("崩溃分析开始");
                string launcherFolder = host.BasePath();
                string instance = Lifetime?.Target.Version ?? host.InstancePath(owner.CoreInstance);
                string directory = Lifetime?.Target.Game ?? host.IndiePath(owner.CoreInstance);
                var logs = owner.CoreLatestLog.ToList();
                var files = new List<string> { Path.Combine(instance, host.InstanceName(owner.CoreInstance) + ".json"),
                    LauncherRuntimePaths.LogFile(launcherFolder) };
                // Only an ordinary launch writes a script. Another game can replace
                // that shared file before the delayed crash report is prepared.
                if (journalRunId is { } id && GameRunJournal.Read(reconcile: false) is { } run && run.Id == id &&
                    GameRunJournal.GetRunFile(run, run.LaunchScriptPath, GameRunJournal.ScriptKind) is { } script)
                    files.Add(script.FullPath);
                host.PublishGameNotice?.Invoke(Lifetime, owner.CoreInstance,
                    new Applications.GameNotice.Analyze(instance, directory, entryProcess, logs, files));
            } catch (Exception error) { Logger.Error(error, "崩溃分析失败"); }
        }, "Crash Analyzer");
    }
    public void Kill() {
        if (Volatile.Read(ref gameExitVerified) != 0 || Volatile.Read(ref stopCallbackCompleted) != 0 ||
            Interlocked.CompareExchange(ref terminateStarted, 1, 0) != 0) return;
        Lifetime?.Stopping();
        Volatile.Write(ref deferredCancellation, 1);
        GameRunJournal.MarkManualStop(journalRunId, owner.CoreGameProcess);
        WatcherLog("尝试强制结束 Minecraft 进程");
        try {
            if (customTerminate is not null) customTerminate();
            else if (legacyJavaGroup?.TerminateJava() != true && !owner.CoreGameProcess.HasExited)
                Applications.GameProcessRunner.Stop(owner.CoreGameProcess);
            WatcherLog("已请求强制结束 Minecraft 进程");
        } catch (Exception error) {
            Lifetime?.StopFailed();
            Volatile.Write(ref terminateStarted, 0);
            Logger.Error(error, "强制结束 Minecraft 进程失败", LogBehavior.Toast);
        }
    }
}

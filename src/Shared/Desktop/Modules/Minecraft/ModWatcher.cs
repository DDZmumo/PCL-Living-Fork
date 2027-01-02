using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using PCLCS.Applications;
using MeloongCore;
using PCLCS;

namespace PCL
{
#nullable enable
    public interface ILegacyCrashAnalyzer {
        void Collect(string VersionPathIndie, IList<string>? LatestLog = null);
        bool Prepare();
        void Analyze();
        void Output(bool IsManualAnalyze, List<string>? ExtraFiles = null);
    }
#nullable restore

    public static partial class ModWatcher
    {
        // Compatibility for standalone watcher adapters. Admitted launches live in Session.
        public static List<Watcher> McWatcherList = new();
        public static bool HasRunningMinecraft;
        internal static event Action GameActivityChanged;
        private static LauncherSession Session => LauncherApplicationServices.Session;
        internal static bool IsGameActive => Session.HasActiveGame ||
            Volatile.Read(ref McWatcherList).Any(watcher => watcher.IsGameActive);
        internal static bool CanPresent => !Session.IsSwitching && Session.ActiveShell == Kind;

        static ModWatcher() {
            // No window capture. Both modules can read the current fact during preparation,
            // before their first Loaded event. Only the active window consumes notifications.
            Session.GameChanged += _ => Volatile.Write(ref HasRunningMinecraft, Session.HasRunningGames);
            HasRunningMinecraft = Session.HasRunningGames;
        }

        internal static IEnumerable<Action> StopActions() {
            var session = Session;
            var games = session.Games;
            return games.Where(game => !game.ProcessesExited)
                .Select(game => (Action)(() => session.StopGame(game.SessionId)))
                .Concat(Volatile.Read(ref McWatcherList).Select(watcher => (Action)watcher.Kill));
        }

        internal static void BindWindow(FormMain window) {
            var session = Session;
            var notices = session.GameNotifications;
            var dispatcher = window.Dispatcher;
            int queued = 0;
            bool closed = false;
            window.Loaded += Mounted;
            window.Closed += Closed;

            void Mounted(object sender, System.Windows.RoutedEventArgs args) {
                window.Loaded -= Mounted;
                session.ActiveShellChanged += Activated;
                notices.Available += Wake;
                Activated(session.ActiveShell);
            }
            void Closed(object sender, EventArgs args) {
                Volatile.Write(ref closed, true);
                window.Loaded -= Mounted;
                window.Closed -= Closed;
                session.ActiveShellChanged -= Activated;
                notices.Available -= Wake;
            }
            void Activated(ShellKind kind) {
                if (kind != Kind || closed) return;
                Wake();
            }
            void Wake() {
                if (Volatile.Read(ref closed) || dispatcher.HasShutdownStarted || Interlocked.Exchange(ref queued, 1) != 0) return;
                dispatcher.BeginInvoke(new Action(Drain));
            }
            void Drain() {
                Interlocked.Exchange(ref queued, 0);
                if (!Current()) return;
                // Hydrate controls without replaying start/exit, music or visibility effects.
                try { Host.RefreshShutdownButton(); ModLaunch.ResumeLaunchControls(); }
                catch (Exception error) { Logger.Warn(error, "更新游戏停止按钮失败"); }
                while (Current() && session.TryTakeGameNotice(Kind, out var notice)) {
                    try { Present(notice); }
                    catch (Exception error) { Logger.Warn(error, "更新游戏运行状态失败"); }
                }
            }
            bool Current() => !closed && CanPresent && ReferenceEquals(window, ModMain.FrmMain);
        }

        private static void NotifyActivity() {
            if (GameActivityChanged is not { } subscribers) return;
            foreach (Action handler in subscribers.GetInvocationList()) {
                try { handler(); }
                catch (Exception error) { Logger.Warn(error, "更新游戏活动订阅失败"); }
            }
        }

        private static void Present(GameNotice notice) {
            switch (notice) {
                case GameNotice.Activity:
                    NotifyActivity();
                    Host.UpdateRecentWorldVisibility();
                    break;
                case GameNotice.Ready ready:
                    if (Session.Games.Any(game => game.SessionId == ready.SessionId && !game.ProcessesExited && !game.Crashed))
                        ModLaunch.PresentGameReady(ready.Visibility);
                    break;
                case GameNotice.Ended ended:
                    NotifyActivity();
                    try {
                        Host.RefreshRecentWorlds();
                        PersonalGameSettings.RefreshAfterGame();
                        ModLaunch.RefreshGameKeybindings();
                    } finally {
                        if (ended.Last && !Session.HasRunningGames) Host.AfterLastExit(ended.AllNormal);
                    }
                    break;
                case GameNotice.CrashReported:
                    Host.CrashHint();
                    break;
                case GameNotice.Hint hint:
                    ModLaunch.PresentLaunchHint(hint.Text, hint.Kind);
                    break;
                case GameNotice.Focus:
                    ModMain.FrmMain.ShowWindowToTop();
                    break;
                case GameNotice.Close:
                    Host.EndProgram();
                    break;
                case GameNotice.Analyze crash:
                    Analyze(crash);
                    break;
            }
        }

        private static void Analyze(GameNotice.Analyze crash) {
            // The report owns a blocking decision (including its save/restore choices).
            // Acquire it on the dispatcher before starting the target shell's analyzer.
            var decision = Session.GameNotifications.BeginDecision();
            try {
                Host.RunInNewThread(() => {
                    try {
                        Host.FeedbackInfo();
                        var instance = new ModMinecraft.McInstance(crash.InstancePath);
                        Host.ReportCrash(instance, crash);
                    } catch (Exception error) { Logger.Error(error, "崩溃分析失败"); }
                    finally { decision.Dispose(); }
                }, "Crash Analyzer");
            } catch { decision.Dispose(); throw; }
        }

        internal sealed class DesktopWatcherHost : LegacyWatcherHost<Watcher, ModMinecraft.McInstance,
            ModLoader.LoaderTask<Process, int>, Watcher.MinecraftState> {
            public Action<Action> RunInUi;
            public Action CrashHint, FeedbackInfo;
            public Func<ModMinecraft.McInstance, ILegacyCrashAnalyzer> CreateCrashAnalyzer;
            public Func<ModMinecraft.McInstance, Process, ILegacyCrashAnalyzer> CreateProcessAnalyzer;
            public void ReportCrash(ModMinecraft.McInstance instance, GameNotice.Analyze crash) {
                var analyzer = CreateProcessAnalyzer?.Invoke(instance, crash.Entry) ?? CreateCrashAnalyzer(instance);
                analyzer.Collect(crash.GamePath, crash.LatestLog.ToList());
                analyzer.Prepare();
                analyzer.Analyze();
                analyzer.Output(false, crash.ExtraFiles.ToList());
            }

            public void OnGameNotice(LaunchLifetime lifetime, ModMinecraft.McInstance instance, GameNotice notice) {
                if (lifetime is not null) Session.GameNotifications.Post(notice);
                else if (notice is GameNotice.CrashReported) { CrashHint(); FeedbackInfo(); }
                else if (notice is GameNotice.Analyze crash) ReportCrash(instance, crash);
            }
            public Action UpdateRecentWorldVisibility, RefreshRecentWorlds, RefreshShutdownButton, EndProgram, RestoreLauncher;
            public Func<bool> MusicStop, MusicStart, MusicResume, MusicPause;
            public Func<int> LauncherVisibility;

            public void OnActivityChanged(bool running, bool normal) {
                RunInUi(running ? UpdateRecentWorldVisibility : RefreshRecentWorlds);
                RefreshShutdownButton();
                if (!running) AfterLastExit(normal);
            }

            public void AfterLastExit(bool normal) {
                try {
                    if (MusicStop()) RunInUi(() => { if (MusicResume()) Logger.Info("已根据设置，在结束后开始音乐播放"); });
                    else if (MusicStart()) RunInUi(() => { if (MusicPause()) Logger.Info("已根据设置，在结束后暂停音乐播放"); });
                } catch (Exception error) { Logger.Warn(error, "游戏退出后更新音乐播放状态失败"); }
                switch (LauncherVisibility()) {
                    case 2: RunInUi(normal ? EndProgram : RestoreLauncher); break;
                    case 3: RunInUi(RestoreLauncher); break;
                }
            }
        }

        private static readonly DesktopWatcherHost Host = CreateWatcherHost();
        private static DesktopWatcherHost CreateWatcherHost()
        {
            var host = new DesktopWatcherHost
            {
                Loading = Watcher.MinecraftState.Loading,
                Running = Watcher.MinecraftState.Running,
                Crashed = Watcher.MinecraftState.Crashed,
                Ended = Watcher.MinecraftState.Ended,
                Canceled = Watcher.MinecraftState.Canceled,
                ReadWatchers = () => Volatile.Read(ref McWatcherList),
                WriteWatchers = value => Volatile.Write(ref McWatcherList, value),
                WriteHasRunningMinecraft = value => {
                    HasRunningMinecraft = value;
                    NotifyActivity();
                },
                VerifiedGameExit = () => NotifyActivity(),
                SharedActivity = true,
                LaunchLog = new Action<string, LogLevel>((Text, Level) => PCL.ModLaunch.McLaunchLog(Text, Level)),
                RunInUi = new Action<Action>(Work => PCL.ModBase.RunInUi(Work)),
                RunInNewThread = new Action<Action, string>((Work, Name) => PCL.ModBase.RunInNewThread(Work, Name)),
                EndProgram = new Action(() => PCL.ModMain.FrmMain.EndProgram(false)),
                RestoreLauncher = new Action(() => PCL.ModMain.FrmMain.Hidden = false),
                MusicStop = new Func<bool>(() => PCL.Settings.Get<bool>("UiMusicStop")),
                MusicStart = new Func<bool>(() => PCL.Settings.Get<bool>("UiMusicStart")),
                MusicResume = new Func<bool>(() => PCL.ModMusic.MusicResume()),
                MusicPause = new Func<bool>(() => PCL.ModMusic.MusicPause()),
                LauncherVisibility = new Func<int>(() => PCL.Settings.Get<int>("LaunchArgumentVisible")),
                WindowType = new Func<int>(() => PCL.Settings.Get<int>("LaunchArgumentWindowType")),
                LoaderInput = new Func<PCL.ModLoader.LoaderTask<Process, int>, Process>(Loader => Loader.Input),
                LoaderCanceled = new Func<PCL.ModLoader.LoaderTask<Process, int>, bool>(Loader => Loader.State == PCL.ModBase.LoadState.Canceled),
                LoaderProgress = new Action<PCL.ModLoader.LoaderTask<Process, int>, double>((Loader, Value) => Loader.Progress = Value),
                ProcessStopped = new Action<PCL.ModMinecraft.McInstance, Process, bool>((Instance, GameProcess, NormalExit) => PCL.WorldBackups.OnProcessStopped(Instance, GameProcess, NormalExit)),
                MarkHealthy = new Action<string, string, bool>((VersionPath, Point, NormalExit) => PCL.EnvironmentHistory.MarkHealthy(VersionPath, Point, NormalExit)),
                ReleaseTime = new Func<PCL.ModMinecraft.McInstance, DateTime>(Instance => Instance.ReleaseTime),
                InstancePath = new Func<PCL.ModMinecraft.McInstance, string>(Instance => Instance.PathVersion),
                IndiePath = new Func<PCL.ModMinecraft.McInstance, string>(Instance => Instance.PathIndie),
                InstanceName = new Func<PCL.ModMinecraft.McInstance, string>(Instance => Instance.Name),
                BasePath = new Func<string>(() => Paths.Base),
                CrashHint = new Action(() => PCL.ModMain.Hint("检测到 Minecraft 出现错误，错误分析已开始……", PCL.ModMain.HintType.Red)),
                FeedbackInfo = new Action(() => PCL.ModMain.FeedbackInfo()),
                CreateCrashAnalyzer = new Func<PCL.ModMinecraft.McInstance, ILegacyCrashAnalyzer>(Instance => new PCL.CrashAnalyzer(Instance)),
                CreateProcessAnalyzer = (instance, process) => new CrashAnalyzer(instance, process),
                EnumWindows = NativeEnumWindows,
                GetClassName = new Func<IntPtr, StringBuilder, int, int>((Handle, Buffer, Count) => GetClassName(Handle, Buffer, Count)),
                GetWindowText = new Func<IntPtr, StringBuilder, int, int>((Handle, Buffer, Count) => GetWindowText(Handle, Buffer, Count)),
                SetWindowText = new Action<IntPtr, string>((Handle, Text) => SetWindowText(Handle, Text)),
                ShowWindow = new Action<IntPtr, uint>((Handle, Command) => ShowWindow(Handle, Command)),
                IsWindowVisible = new Func<IntPtr, bool>(Handle => IsWindowVisible(Handle)),
                GetWindowProcessId = NativeWindowProcessId
            };
            BindActivity(host);
            host.ActivityChanged = host.OnActivityChanged;
            host.PublishGameNotice = host.OnGameNotice;
            return host;
        }

        private readonly static LegacyWatcherGroup<Watcher, PCL.ModMinecraft.McInstance, PCL.ModLoader.LoaderTask<Process, int>, Watcher.MinecraftState> Group = new LegacyWatcherGroup<Watcher, PCL.ModMinecraft.McInstance, PCL.ModLoader.LoaderTask<Process, int>, Watcher.MinecraftState>(Host);
        private static void NativeEnumWindows(Action<IntPtr, int> Callback, int Parameter)
        {
            EnumWindows((Handle, _) =>
            {
                Callback(Handle, Parameter);
                return true;
            }, Parameter);
        }

        private static int NativeWindowProcessId(IntPtr Handle)
        {
            var ProcessId = default(int);
            GetWindowThreadProcessId(Handle, ref ProcessId);
            return ProcessId;
        }

        [return: MarshalAs(UnmanagedType.Bool)]
        private delegate bool EnumWindowsSub(IntPtr hwnd, IntPtr lParam);
        [DllImport("user32", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.Winapi, ExactSpelling = true, SetLastError = true, BestFitMapping = false, ThrowOnUnmappableChar = false)]
        private static extern bool EnumWindows(EnumWindowsSub hWnd, IntPtr lParam);
        [DllImport("user32", EntryPoint = "GetClassNameA", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.Winapi, ExactSpelling = true, SetLastError = true, BestFitMapping = false, ThrowOnUnmappableChar = false)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder str, int maxCount);
        [DllImport("user32", EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder str, int maxCount);
        [DllImport("user32", EntryPoint = "SetWindowTextW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowText(IntPtr hWnd, string str);
        [DllImport("user32", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.Winapi, ExactSpelling = true, SetLastError = true, BestFitMapping = false, ThrowOnUnmappableChar = false)]
        private static extern bool ShowWindow(IntPtr hWnd, uint cmdWindow);
        [DllImport("user32", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.Winapi, ExactSpelling = true, SetLastError = true, BestFitMapping = false, ThrowOnUnmappableChar = false)]
        private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.Winapi, ExactSpelling = true, SetLastError = true, BestFitMapping = false, ThrowOnUnmappableChar = false)]
        private static extern int GetWindowThreadProcessId(IntPtr hWnd, ref int lpdwProcessId);
        public class Watcher : ILegacyWatcherData<PCL.ModMinecraft.McInstance, PCL.ModLoader.LoaderTask<Process, int>, Watcher.MinecraftState>
        {
            public Process GameProcess;
            public PCL.ModMinecraft.McInstance Instance;
            public PCL.ModLoader.LoaderTask<Process, int> Loader;
            public List<string> WaitingLog = new List<string>(1000);
            public ConcurrentQueue<string> LatestLog = new ConcurrentQueue<string>();
            private readonly LegacyWatcher<Watcher, PCL.ModMinecraft.McInstance, PCL.ModLoader.LoaderTask<Process, int>, MinecraftState> Native;
            internal bool IsGameActive => Native.IsGameActive;
            public Watcher(PCL.ModLoader.LoaderTask<Process, int> Loader, PCL.ModMinecraft.McInstance Instance, string WindowTitle, Action<Process> BeforeMonitoring = null, Action OnStopped = null, string EnvironmentPoint = null, Func<string, string> LogRedactor = null, int? WindowTypeOverride = null, Action OnMonitoringFinished = null, bool RequireVerifiedExit = false, Action<Action<string>, Action<string>> AttachPipeOutput = null, Func<bool> ArePipesDrained = null, Action CustomTerminate = null, Func<bool> HasGroupExited = null)
            {
                Native = new LegacyWatcher<Watcher, PCL.ModMinecraft.McInstance, PCL.ModLoader.LoaderTask<Process, int>, MinecraftState>(this, Host, Group) {
                    Lifetime = ReferenceEquals(Loader.Input, ModLaunch.McLaunchProcess)
                        ? ModLaunch.CurrentLifetime : null,
                    LiveLog = ModLaunch.CurrentLaunchLog
                };
                if (RequireVerifiedExit) GameRunJournal.RecordStarted(Loader.Input, Instance);
                Native.Initialize(Loader, Instance, WindowTitle, BeforeMonitoring, OnStopped, EnvironmentPoint, LogRedactor, WindowTypeOverride, OnMonitoringFinished, RequireVerifiedExit, AttachPipeOutput, ArePipesDrained, CustomTerminate, HasGroupExited);
            }

            public MinecraftState State
            {
                get
                {
                    return Native.State;
                }

                set
                {
                    Native.State = value;
                }
            }

            public enum MinecraftState
            {
                Loading,
                Running,
                Crashed,
                Ended,
                Canceled
            }

            internal MinecraftState WaitForStartupState(int milliseconds) => Native.WaitForStartupState(milliseconds);

            public void Kill()
            {
                Native.Kill();
            }

            private Process CoreGameProcess
            {
                get
                {
                    return GameProcess;
                }

                set
                {
                    GameProcess = value;
                }
            }

            Process ILegacyWatcherData<PCL.ModMinecraft.McInstance, PCL.ModLoader.LoaderTask<Process, int>, MinecraftState>.CoreGameProcess { get => CoreGameProcess; set => CoreGameProcess = value; }

            private PCL.ModMinecraft.McInstance CoreInstance
            {
                get
                {
                    return Instance;
                }

                set
                {
                    Instance = value;
                }
            }

            PCL.ModMinecraft.McInstance ILegacyWatcherData<PCL.ModMinecraft.McInstance, PCL.ModLoader.LoaderTask<Process, int>, MinecraftState>.CoreInstance { get => CoreInstance; set => CoreInstance = value; }

            private PCL.ModLoader.LoaderTask<Process, int> CoreLoader
            {
                get
                {
                    return Loader;
                }

                set
                {
                    Loader = value;
                }
            }

            PCL.ModLoader.LoaderTask<Process, int> ILegacyWatcherData<PCL.ModMinecraft.McInstance, PCL.ModLoader.LoaderTask<Process, int>, MinecraftState>.CoreLoader { get => CoreLoader; set => CoreLoader = value; }

            private MinecraftState CoreState
            {
                get
                {
                    return State;
                }

                set
                {
                    State = value;
                }
            }

            MinecraftState ILegacyWatcherData<PCL.ModMinecraft.McInstance, PCL.ModLoader.LoaderTask<Process, int>, MinecraftState>.CoreState { get => CoreState; set => CoreState = value; }

            private List<string> CoreWaitingLog
            {
                get
                {
                    return WaitingLog;
                }

                set
                {
                    WaitingLog = value;
                }
            }

            List<string> ILegacyWatcherData<PCL.ModMinecraft.McInstance, PCL.ModLoader.LoaderTask<Process, int>, MinecraftState>.CoreWaitingLog { get => CoreWaitingLog; set => CoreWaitingLog = value; }

            private ConcurrentQueue<string> CoreLatestLog
            {
                get
                {
                    return LatestLog;
                }

                set
                {
                    LatestLog = value;
                }
            }

            ConcurrentQueue<string> ILegacyWatcherData<PCL.ModMinecraft.McInstance, PCL.ModLoader.LoaderTask<Process, int>, MinecraftState>.CoreLatestLog { get => CoreLatestLog; set => CoreLatestLog = value; }
        }
    }
}

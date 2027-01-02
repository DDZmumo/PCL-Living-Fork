using Avalonia;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;

namespace PCLLF.Modern;

public partial class Workbench
{
    [RelayCommand] Task PlayAsync() => StartAsync();

    private bool awaitingAccess;
    private bool requestedExitWithGame;
    private CancellationTokenRegistration stopOnShutdown;
    internal bool MayExitWithGame => requestedExitWithGame && Running && ProcessActive && !Launching && !Working &&
        !LogVisible && !ShowLog && launch is { IsCancellationRequested: false } && runtime.CanExitForGame;

    public async Task StartAsync(string? world = null, string? server = null)
    {
        if (awaitingAccess) return;
        if (Running || Working) { Notify("请等待当前任务结束。"); return; }
        if (Scanning) return;
        if (Selected == null && NeedsBundle) { await PrepareBundleAsync(); return; }
        if (Selected == null && PCLCS.PackGuard.Locked(PCLCS.PackFeature.Create)) { Go(Route.System); return; }
        if (Selected == null) { Go(Route.Install); return; }
        if (Selected.Problem != null) { Instances(); return; }
        if (!Data.For(Selected).AllowsLogin(Account, External) || Account?.Expires <= DateTimeOffset.UtcNow ||
            External?.Expires <= DateTimeOffset.UtcNow)
        {
            Notify("请先登录或选择与此实例匹配的角色。");
            Go(Route.Accounts);
            return;
        }
        var game = Selected;
        var javaMode = Data.For(game).EffectiveJavaMode;
        if (string.IsNullOrWhiteSpace(runtime.JavaPath(JavaPath, Runtimes)) &&
            (javaMode is not (0 or 1) || !AutomaticJavaRuntime.Supported))
        {
            Go(javaMode == 0 ? Route.Java : Route.GameJava);
            return;
        }
        var access = PCLCS.LaunchAccess.Proceed;
        if (NeedsDemoChoice)
        {
            var sameTarget = runtime.CaptureSelection();
            var profile = Player;
            var external = External;
            awaitingAccess = true;
            try
            {
                if (!await ConfirmDemo() || Lifetime.IsCancellationRequested || !sameTarget() ||
                    Player != profile || Account != null || External != external || Running || Working || Scanning) return;
            }
            finally { awaitingAccess = false; }
            access = PCLCS.LaunchAccess.Demo;
            Notify("游戏将以试玩模式启动！");
        }
        var visibility = Data.Visibility ?? (Data.Minimize ? 3 : 4);
        if (visibility is < 0 or > 4 || visibility == 0 && !Services.Capabilities.CanExitForGame) visibility = 4;
        requestedExitWithGame = false;
        Living = false;
        Home();
        LaunchStep = 0;
        LaunchLevel = 0;
        Running = Launching = true;
        // Old pipe readers can drain after cancellation. Never let a late
        // callback from the previous process pollute the next launch.
        GameLogRetired?.Invoke();
        lines = new(game);
        LaunchInstanceName = game.Id;
        StartedGame = false;
        RunningSince = null;
        if (ShowLog) GameLogRequested?.Invoke(false);
        using var stop = new CancellationTokenSource();
        using var onShutdown = Lifetime.Token.Register(static state => ((CancellationTokenSource)state!).Cancel(), stop);
        stopOnShutdown = onShutdown;
        launch = stop;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        bool hiddenForGame = false, openMods = false, failed = false;
        Report("准备启动…");
        void Ready()
        {
            if (!Launching || launch != stop || stop.IsCancellationRequested) return;
            LaunchStep = 5;
            RunningSince = DateTimeOffset.UtcNow;
            Launching = false;
            Status = PCLCS.LauncherText.Get("游戏运行中");
            if (visibility != 4)
            {
                if (visibility == 0)
                {
                    requestedExitWithGame = true;
                    if (!MayExitWithGame)
                    {
                        requestedExitWithGame = false;
                        Notify("当前会话需要启动器继续管理，游戏退出后将自动关闭。");
                        visibility = 1;
                    }
                }
                hiddenForGame = visibility is 1 or 2;
                VisibilityRequested?.Invoke(true, visibility);
            }
        }
        using var readyTimeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        async Task AwaitUnrecognizedClient()
        {
            try { await Task.Delay(TimeSpan.FromSeconds(60), readyTimeout.Token); }
            catch (OperationCanceledException) { return; }
            if (!Launching || launch != stop || readyTimeout.IsCancellationRequested) return;
            if (lines.WaitingForOptiFabric)
            {
                Status = PCLCS.LauncherText.Get("正在等待 OptiFabric 重映射，可查看游戏日志。");
                Append(OptiFabricRemapping.Advice);
                Notify(OptiFabricRemapping.Advice);
            }
            else if (lines.WindowStartupHint(DesktopTarget.Current) is { } hint)
            {
                Status = PCLCS.LauncherText.Get("尚未确认游戏窗口，请查看游戏日志或 GLFW 弹窗。");
                Append(hint);
                Notify(hint);
            }
            else Status = PCLCS.LauncherText.Get("游戏进程已启动，尚未确认就绪。");
        }
        Save();
        try
        {
            bool automatic = javaMode is 0 or 1;
            var sameSelection = runtime.CaptureSelection();
            var identity = (Player, Account, External, Data.For(game).JavaRange);
            void CheckSelection()
            {
                stop.Token.ThrowIfCancellationRequested();
                if (!sameSelection() || !ReferenceEquals(game, Selected) ||
                    identity != (Player, Account, External, Data.For(game).JavaRange) ||
                    javaMode != Data.For(game).EffectiveJavaMode)
                    throw new IOException(PCLCS.LauncherText.Get("实例、账号或 Java 设置已更改，请重新启动。"));
            }
            var current = runtime.JavaPath(JavaPath, Runtimes);
            bool rediscovered = automatic && (string.IsNullOrWhiteSpace(current) || !File.Exists(current));
            if (rediscovered) await PrepareJavaAsync(game, javaMode, stop, CheckSelection);
            var stages = new Progress<LaunchProgress>(update => {
                if (launch != stop || !Launching || stop.IsCancellationRequested) return;
                if (update.Level < LaunchLevel) return;
                LaunchLevel = update.Level;
                switch (update.Phase)
                {
                    case LaunchPhase.Backups: Status = PCLCS.LauncherText.Get("正在创建启动前备份…"); break;
                    case LaunchPhase.Arguments: Status = PCLCS.LauncherText.Get("获取启动参数…"); break;
                    case LaunchPhase.Natives: Status = PCLCS.LauncherText.Get("正在解压原生库…"); break;
                    case LaunchPhase.Preparing: Status = PCLCS.LauncherText.Get("预启动处理…"); break;
                    case LaunchPhase.Starting: Status = PCLCS.LauncherText.Get("启动进程…"); break;
                    case LaunchPhase.Files when LaunchStep <= 1 && update.Transfer is { } files:
                        Status = files.Total > 0 ? $"{PCLCS.LauncherText.Get(files.Stage ?? files.Label)} · {files.Done}/{files.Total}" : PCLCS.LauncherText.Get(files.Label);
                        break;
                    case LaunchPhase.Dependencies when LaunchStep <= 1:
                        Status = update.Transfer is { } p ? $"补全依赖 · {p.Done}/{p.Total}" : "检查模组依赖…";
                        break;
                    case LaunchPhase.Checking:
                        LaunchStep = 1;
                        Status = PCLCS.LauncherText.Get("检查 Java 和游戏文件…");
                        break;
                    case LaunchPhase.Created:
                        if (Data.Timing) Append($"创建游戏进程用时 {timer.Elapsed.TotalSeconds:F2} 秒");
                        ProcessActive = true;
                        LaunchStep = 2;
                        Status = PCLCS.LauncherText.Get("正在启动游戏…");
                        _ = AwaitUnrecognizedClient();
                        break;
                    case LaunchPhase.Window when LaunchStep < 3:
                        LaunchStep = 3;
                        Status = PCLCS.LauncherText.Get("正在初始化游戏窗口…");
                        break;
                    case LaunchPhase.Resources:
                        LaunchStep = 4;
                        Status = PCLCS.LauncherText.Get("正在加载游戏资源…");
                        break;
                    case LaunchPhase.Ready:
                        readyTimeout.Cancel();
                        Ready();
                        break;
                }
            });
            Task<int> Launch() => runtime.LaunchAsync(JavaPath, Player, Account, world, server, LauncherSize(),
                lines, stages, stop.Token, access, External, javaCandidates: Runtimes, reviewMods: ReviewLaunchMods,
                reviewManaged: ReviewManagedLaunch);
            int code;
            try { code = await Launch(); }
            catch (JavaReselectionRequiredException stale) when (automatic && !rediscovered)
            {
                CheckSelection();
                Append(stale.Message);
                await PrepareJavaAsync(game, javaMode, stop, CheckSelection);
                code = await Launch();
            }
            Report(code == 0 ? "游戏已退出。" : PCLCS.LauncherText.Format("游戏异常退出（{0}），可在「更多 → 日志」分析原因。", code), code != 0);
            failed = code != 0;
        }
        catch (OpenModManagementException e)
        {
            Report(e.Message, false);
            openMods = true;
        }
        catch (OperationCanceledException) { Report("已停止游戏。", false); Notify(Launching ? "已取消启动。" : "已停止游戏。"); }
        catch (Exception e) { Report(e.Message); failed = true; }
        finally
        {
            readyTimeout.Cancel();
            requestedExitWithGame = false;
            stopOnShutdown = default;
            StartedGame = ProcessActive || RunningSince != null;
            Running = Launching = ProcessActive = false; launch = null; UpdateRecent();
            if (hiddenForGame || failed && visibility == 3)
                VisibilityRequested?.Invoke(false, failed || LogVisible ? 2 : visibility);
            if (failed && !Lifetime.IsCancellationRequested) GameLogRequested?.Invoke(true);
            if (openMods && !Lifetime.IsCancellationRequested && ReferenceEquals(game, Selected))
                Go(game.ManagedId == null ? Route.Mods : Route.Overview);
        }
    }

    [RelayCommand]
    public async Task StopAsync()
    {
        var active = launch;
        if (active == null || active.IsCancellationRequested) return;
        // A client can enter a world without ever printing the known readiness markers.
        if (Data.ConfirmStop && ProcessActive && !await Confirm("停止游戏", "强制结束游戏可能丢失未保存的进度。建议使用游戏内菜单退出。")) return;
        if (active == launch) active.Cancel();
    }
}

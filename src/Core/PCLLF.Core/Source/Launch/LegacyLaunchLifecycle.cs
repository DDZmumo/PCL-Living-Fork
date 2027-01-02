using System;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using System.Threading;
using MeloongCore;
using MeloongCore.Extensions;

namespace PCLCS;

public sealed partial class LegacyLaunchEngine<TInstance, TState, TCard, TOptions, TData, TServer, TMicrosoft, TOffline, TWatcher>
    where TInstance : LegacyMcInstance<TInstance, TState, TCard>
    where TState : struct, Enum where TCard : struct, Enum where TOptions : class, ILegacyLaunchOptions<TInstance>, new()
    where TData : class, ILegacyLaunchLoginData where TServer : TData, ILegacyLaunchServerData
    where TMicrosoft : TData, ILegacyLaunchMicrosoftData where TOffline : TData, ILegacyLaunchOfflineData where TWatcher : class {
    public bool McLaunchStart(TOptions? options = null) {
        CurrentLaunchOptions = options ?? new TOptions();
        if (CurrentLaunchOptions.QuickPlayWorld is not null && !string.IsNullOrEmpty(CurrentLaunchOptions.ServerIp)) {
            Hint(LauncherText.Get("不能同时指定存档和服务器。"), LegacyLaunchHint.Red);
            return false;
        }
        if (host.PackEnabled() && !host.PackAllowsInstance((CurrentLaunchOptions.Instance ?? McInstanceSelected)?.PathVersion!)) {
            Hint(LauncherText.Get("请在版本选择中选择当前整合包目录里的游戏版本。"), LegacyLaunchHint.Red); return false;
        }
        if (host.CleaningFiles()) { Hint(LauncherText.Get("正在清理游戏文件，请等待清理结束后再启动。"), LegacyLaunchHint.Red); return false; }
        if (McLaunchLoader.State == LegacyLaunchState.Loading) { Hint(LauncherText.Get("已有游戏正在启动中！"), LegacyLaunchHint.Red); return false; }
        var lifetime = host.LaunchLifetime?.Invoke();
        if (host.LaunchLifetime != null && lifetime == null) return false;
        if (CurrentLaunchOptions.Instance != null && (McInstanceSelected == null || !PathUtils.IsSame(McInstanceSelected.PathVersion, CurrentLaunchOptions.Instance.PathVersion))) {
            McLaunchLog("在启动前切换到版本 " + CurrentLaunchOptions.Instance.Name);
            bool managedSelection = !MmcInstanceInspector.Read(CurrentLaunchOptions.Instance.PathVersion).IsLegacy;
            try { if (!managedSelection) CurrentLaunchOptions.Instance.GetJsonPath(); }
            catch { Hint(LauncherText.Format("无法启动 {0}：当前 Minecraft 文件夹中尚未安装该版本！", CurrentLaunchOptions.Instance.Name), LegacyLaunchHint.Red); return false; }
            CurrentLaunchOptions.Instance.Load();
            if (!managedSelection && Convert.ToInt32(CurrentLaunchOptions.Instance.State) == 0) {
                Hint(LauncherText.Format("无法启动 {0}：{1}", CurrentLaunchOptions.Instance.Name, CurrentLaunchOptions.Instance.Info), LegacyLaunchHint.Red); return false;
            }
            McInstanceSelected = CurrentLaunchOptions.Instance;
            // A retiring shell or a concurrent selection writer can refuse the
            // compatibility setter. Never prepare another instance's login.
            if (McInstanceSelected is not { } applied ||
                !PathUtils.IsSame(applied.PathVersion, CurrentLaunchOptions.Instance.PathVersion)) return false;
            host.Notify?.Invoke(LaunchNotice.TargetSelected);
        }
        string? blocked = GetLaunchBlockReason();
        if (blocked is not null) {
            McLaunchLog("启动被阻止：" + blocked);
            Hint(blocked, LegacyLaunchHint.Red); return false;
        }
        if (McInstanceSelected != null && host.PendingChanges(McInstanceSelected.PathVersion) > 0) {
            Hint(LauncherText.Get("环境修改曾被中断，请在版本设置的还原点或修改页中恢复后再启动。"), LegacyLaunchHint.Red); return false;
        }
        if (lifetime != null) {
            var selected = McInstanceSelected;
            if (selected == null || !Applications.LauncherSelection.ContainsVersion(host.SelectedFolder(), lifetime.Target.Version) ||
                !PathUtils.IsSame(selected.PathVersion, lifetime.Target.Version) ||
                !PathUtils.IsSame(selected.PathIndie, lifetime.Target.Game)) return false;
            host.PrepareInputs?.Invoke(selected, CurrentLaunchOptions, lifetime);
        }
        host.Notify?.Invoke(LaunchNotice.Admitted);
        McLaunchLoader.Start(CurrentLaunchOptions, isForceRestart: true);
        return true;
    }

    public string? GetLaunchBlockReason() {
        if (host.WorldBackupsBusy()) return LauncherText.Get("正在备份或恢复存档，请等待存档任务结束后再启动。");
        if (host.ModpackUpdating()) return LauncherText.Get("整合包正在更新，请等待更新任务结束后再启动。");
        return McInstanceSelected is not null && host.InstanceLocked(McInstanceSelected)
            ? LauncherText.Format("版本 {0} 正在被文件任务修改，请等待任务结束后再启动！", McInstanceSelected.Name) : null;
    }

    public void McLaunchStart(LegacyLaunchTask<TOptions, object> loader, MinecraftLaunchLog? logSink = null) {
        launchLog = logSink;
        string status = "启动已取消。";
        try {
            if (RunLaunch()) status = "Minecraft 启动成功。";
        } catch (Exception error) {
            if (!error.IsCanceled()) status = "启动失败：" + error.GetDisplay(false);
            throw;
        } finally {
            var log = launchLog;
            launchLog = null;
            log?.LaunchFinished(status);
        }
    }

    private void MeasureLaunchSteps(List<LegacyLaunchStep> steps, bool managed, long started) {
        string prefix = managed ? "[启动性能][MMC]" : "[启动性能][普通]";
        McLaunchLog($"{prefix} 预检和任务准备 {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms");
        Action<LegacyLaunchTask<TIn, TOut>> Measure<TIn, TOut>(string name, Action<LegacyLaunchTask<TIn, TOut>> work) =>
            task => {
                long begin = Stopwatch.GetTimestamp();
                bool completed = false;
                try { work(task); completed = true; }
                finally {
                    var end = Stopwatch.GetTimestamp();
                    McLaunchLog($"{prefix} {name}{(completed ? "" : "（未完成）")} {Stopwatch.GetElapsedTime(begin, end).TotalMilliseconds:F0} ms，累计 {Stopwatch.GetElapsedTime(started, end).TotalMilliseconds:F0} ms");
                }
            };
        foreach (var step in steps) {
            switch (step) {
                case LegacyLaunchIntStep i: i.Work = Measure(i.Name, i.Work); break;
                case LegacyLaunchStringStep s: s.Work = Measure(s.Name, s.Work); break;
                case LegacyLaunchProcessStep p: p.Work = Measure(p.Name, p.Work); break;
                case LegacyLaunchWaitStep w: w.Work = Measure(w.Name, w.Work); break;
            }
        }
    }

    private List<LegacyLaunchStep> BuildClientLaunchSteps(LegacyLaunchStep repair, LegacyLaunchIntStep? memory) {
        // CreateLaunchCombo normally leaves a wrapped loader untouched (e.g. login).
        // For repair, both shells must instead copy this step's blocking flag to the loader.
        if (repair is LegacyLaunchExistingStep existing) existing.PreserveMetadata = false;
        repair.Block = true;
        repair.ProgressWeight = 15;
        repair.Show = false;
        if (memory != null) memory.Block = false;
        LegacyLaunchStep[] preparation = memory == null ? [repair] : [memory, repair];
        // Resolve only after Java selection and file repair have finished. The
        // classpath, agent detection and native extraction use this launch's list.
        LegacyMinecraftLibrary[]? natives = null;
        return [
            new LegacyLaunchIntStep { Name = "获取 Java", Work = McLaunchJava, ProgressWeight = 4, Block = false },
            new LegacyLaunchExistingStep { Task = McLoginLoader },
            .. preparation,
            new LegacyLaunchIntStep { Name = "恢复未完成的存档操作", Work = task => {
                host.LaunchLifetime?.Invoke()?.Request?.Validate(new(McInstanceSelected.PathVersion, McInstanceSelected.PathIndie));
                host.RecoverWorlds(McInstanceSelected.PathIndie, task.CreateCancellationToken());
            }, ProgressWeight = 1 },
            new LegacyLaunchIntStep { Name = "检查模组依赖", Work = McLaunchDependencyCheck, ProgressWeight = 1, InterruptOnCancel = false },
            new LegacyLaunchStringStep { Name = "获取启动参数", Work = _ => {
                var libraries = SelectedJavaLibraries(true).ToArray();
                BuildLaunchArguments(libraries);
                natives = libraries.Where(library => library.IsNatives).ToArray();
            }, ProgressWeight = 2 },
            new LegacyLaunchIntStep { Name = "解压文件", Work = task =>
                ExtractNatives(task, natives ?? throw new InvalidOperationException("尚未生成启动参数。")), ProgressWeight = 2 },
            new LegacyLaunchIntStep { Name = "预启动处理", Work = _ => McLaunchPrerun(), ProgressWeight = 1 },
            new LegacyLaunchIntStep { Name = "执行自定义命令", Work = McLaunchCustom, ProgressWeight = 1 },
            new LegacyLaunchProcessStep { Name = "启动进程", Work = McLaunchRun, ProgressWeight = 2 },
            new LegacyLaunchWaitStep { Name = "等待游戏窗口出现", Work = McLaunchWait, ProgressWeight = 1 },
            new LegacyLaunchIntStep { Name = "结束处理", Work = _ => McLaunchEnd(), ProgressWeight = 1 }
        ];
    }

    private bool RunLaunch() {
        var lifetime = host.LaunchLifetime?.Invoke();
        if (lifetime?.CancellationRequested == true) throw new OperationCanceledException();
        long started = Stopwatch.GetTimestamp();
        bool managed;
        try { managed = PrecheckLaunch(); McLaunchLog("预检测已通过"); }
        catch (Exception ex) { if (!ex.IsCanceled()) Hint(ex.Message, LegacyLaunchHint.Red); throw; }
        bool isSavingBatch = BatchDestination != null;
        try {
            LegacyLaunchStep? clientFix = managed ? null : host.ClientFix(McInstanceSelected);
            LegacyLaunchIntStep? memory = host.MemoryOptimize != null &&
                (lifetime?.Request?.Ordinary?.OptimizeMemory ?? OptimizeMemory(McInstanceSelected))
                ? new LegacyLaunchIntStep { Name = "内存优化", Work = McLaunchMemoryOptimize, ProgressWeight = 30 }
                : null;
            List<LegacyLaunchStep> loaders = managed
                ? [new LegacyLaunchExistingStep { Task = McLoginLoader }]
                : BuildClientLaunchSteps(clientFix!, memory);
            if (managed) {
                var steps = host.ManagedMmcSteps?.Invoke(McInstanceSelected, CurrentLaunchOptions ?? throw new IOException("MMC 启动选项尚未建立。"))
                    ?? throw new IOException("MMC 受管理实例缺少启动适配器，不能回退普通补全或启动流程。");
                loaders.AddRange(steps);
                loaders.Add(new LegacyLaunchIntStep { Name = "结束处理", Work = _ => McLaunchEnd() });
            }
            if (managed && memory != null) loaders.Insert(1, memory);
            bool fast = !isSavingBatch && Setting<bool>("LaunchFastPrepare");
            if (!isSavingBatch && Setting<bool>("LaunchTiming"))
                MeasureLaunchSteps(loaders, managed, started);
            LegacyLaunchOperation launch = host.CreateCombo("Minecraft 启动", loaders);
            if (McLoginLoader.State == LegacyLaunchState.Finished) McLoginLoader.State = LegacyLaunchState.Waiting;
            if (lifetime?.CancellationRequested == true) throw new OperationCanceledException();
            host.StoreLaunchOperation(launch);
            CanceledHint = null!;
            launch.Start();
            lifetime?.ArmCancellation(host.CancelLaunch ?? launch.Cancel);
            host.AddTaskbar(launch);
            while (launch.State == LegacyLaunchState.Loading) {
                host.Notify?.Invoke(LaunchNotice.Progress);
                if (fast && launch.WaitForProgressTick is { } wait) wait(100);
                else Thread.Sleep(100);
            }
            host.Notify?.Invoke(LaunchNotice.Progress);
            switch (launch.State) {
                case LegacyLaunchState.Finished: lifetime?.Ready(); Hint(LauncherText.Format("{0} 启动成功！", McInstanceSelected.Name), LegacyLaunchHint.Green); return true;
                case LegacyLaunchState.Canceled:
                    if (CanceledHint == null) Hint(isSavingBatch ? LauncherText.Get("已取消导出启动脚本！") : LauncherText.Get("已取消启动！"), LegacyLaunchHint.Blue);
                    else Hint(CanceledHint, LegacyLaunchHint.Green);
                    return false;
                case LegacyLaunchState.Failed: throw launch.Error;
                default: throw new Exception("错误的状态改变：" + launch.State);
            }
        } catch (Exception ex) {
            ex.ThrowIfCanceled();
            if (MicrosoftLoginFailure.Find(ex) is { } login) {
                McLaunchLog(login.Details);
                throw;
            }
            Exception current = ex;
            while (true) {
                if (current.Message.StartsWithF("$")) {
                    MyMsgBox(LauncherText.Get(current.Message.TrimStart('$')), isSavingBatch ? LauncherText.Get("导出启动脚本失败") : LauncherText.Get("启动失败")); throw;
                }
                if (current.InnerException != null) { current = current.InnerException; continue; }
                McLaunchLog("错误：" + ex.GetDisplay(true));
                Logger.Error(ex, isSavingBatch ? "导出启动脚本失败" : "Minecraft 启动失败", LogBehavior.Alert); throw;
            }
        }
    }

    public void McLaunchMemoryOptimize(LegacyLaunchTask<int, int> loader) {
        if (host.MemoryOptimize == null) { McLaunchLog("当前平台不支持内存优化。"); return; }
        McLaunchLog("内存优化开始"); bool finished = false;
        host.NewThread(() => { try { host.MemoryOptimize(); } finally { Volatile.Write(ref finished, true); } }, "Launch Memory Optimize");
        while (!Volatile.Read(ref finished) && !loader.IsCanceled) {
            if (loader.Progress < 0.7) loader.Progress += 0.007; else loader.Progress += (0.95 - loader.Progress) * 0.02;
            Thread.Sleep(100);
        }
    }

    public void McLaunchPrecheck() => PrecheckLaunch();

    private bool PrecheckLaunch() {
        if (Setting<bool>("SystemDebugDelay")) Thread.Sleep(host.RandomInteger(100, 2000));
        if (McInstanceSelected == null) throw new Exception("未选择 Minecraft 版本！");
        string gameRoot = McInstanceSelected.PathIndie;
        if (gameRoot.Contains('!') || gameRoot.Contains(';')) throw new Exception("游戏路径中不可包含 ! 或 ;（" + gameRoot + "）");
        if (McInstanceSelected.PathVersion.Contains('!') || McInstanceSelected.PathVersion.Contains(';')) throw new Exception("游戏路径中不可包含 ! 或 ;（" + McInstanceSelected.PathVersion + "）");
        McInstanceSelected.Load();
        bool managed = !MmcInstanceInspector.Read(McInstanceSelected.PathVersion).IsLegacy;
        if (!managed && Convert.ToInt32(McInstanceSelected.State) == 0)
            throw new Exception("Minecraft 存在问题：" + McInstanceSelected.Info);
        var request = host.LaunchLifetime?.Invoke()?.Request;
        request?.Validate(new(McInstanceSelected.PathVersion, McInstanceSelected.PathIndie));
        string result = host.PreparedLoginError?.Invoke() ?? McLoginAble(McLoginInput());
        if (!string.IsNullOrEmpty(result)) throw new ArgumentException(result);
        if (BatchDestination == null) {
            var login = request is null ? Setting<LegacyLaunchLoginType>("LoginType") : (LegacyLaunchLoginType)request.Account.Provider;
            switch (host.ResolveAccess?.Invoke(login)) {
                case LaunchAccess.Proceed: break;
                case LaunchAccess.Demo:
                    if (!CurrentLaunchOptions!.ExtraGameArgs.Contains("--demo")) CurrentLaunchOptions.ExtraGameArgs.Add("--demo");
                    break;
                case LaunchAccess.Cancel: throw new OperationCanceledException();
                default: throw new InvalidOperationException("启动前尚未确认游戏访问方式。");
            }
        }
        return managed;
    }
}

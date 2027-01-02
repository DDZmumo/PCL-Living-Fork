using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using MeloongCore;
using MeloongCore.Extensions;

namespace PCLCS;

public sealed partial class LegacyLaunchEngine<TInstance, TState, TCard, TOptions, TData, TServer, TMicrosoft, TOffline, TWatcher>
    where TInstance : LegacyMcInstance<TInstance, TState, TCard>
    where TState : struct, Enum where TCard : struct, Enum where TOptions : class, ILegacyLaunchOptions<TInstance>, new()
    where TData : class, ILegacyLaunchLoginData where TServer : TData, ILegacyLaunchServerData
    where TMicrosoft : TData, ILegacyLaunchMicrosoftData where TOffline : TData, ILegacyLaunchOfflineData where TWatcher : class {
    private string? latestLaunchScriptPath;

    public void McLaunchCustom(LegacyLaunchTask<int, int> loader) {
        latestLaunchScriptPath = null;
        var request = ActiveRequest;
        string gameRoot = McInstanceSelected.PathIndie;
        request?.Validate(new(McInstanceSelected.PathVersion, gameRoot));
        var preferences = request?.Ordinary;
        string? script = BatchDestination;
        string global = preferences?.GlobalCommand.Text ?? Setting<string>("LaunchAdvanceRun");
        if (!string.IsNullOrEmpty(global)) global = ArgumentReplace(global);
        string version = preferences?.InstanceCommand.Text ?? Setting<string>("VersionAdvanceRun", McInstanceSelected);
        if (!string.IsNullOrEmpty(version)) version = ArgumentReplace(version);
        try {
            string command = $"chcp {(McLaunchEncoding.CodePage == 54936 && host.IsGbkEncoding() ? 936 : McLaunchEncoding.CodePage)}>nul\r\n" +
                "@echo off\r\n" + $"title 启动 - {McInstanceSelected.Name}\r\n" + "echo 游戏正在启动，请稍候。\r\n" +
                $"cd /D \"{PathUtils.ToShortPath(gameRoot)}\"\r\n" + global + "\r\n" + version + "\r\n" +
                $"\"{McLaunchJavaSelected.JavaExePath}\" {McLaunchArgument}\r\n" + "echo 游戏已退出。\r\n" + "pause";
            string scriptPath = script ?? LauncherRuntimePaths.LatestLaunchScript(Paths.Base);
            FileUtils.Write(scriptPath,
                host.FilterAccessToken(command, 'F').Replace("%", "%%"), encoding: McLaunchEncoding);
            if (script != null) {
                McLaunchLog("导出启动脚本完成，强制结束启动过程"); CanceledHint = "导出启动脚本成功！";
                host.OpenExplorer(script); loader.CancelParent(); return;
            }
            latestLaunchScriptPath = scriptPath;
        } catch (Exception ex) { Logger.Warn(ex, "输出启动脚本失败"); if (script != null) throw; }
        if (!string.IsNullOrEmpty(global))
            RunCustom(global, false, preferences?.GlobalCommand.Wait ?? Setting<bool>("LaunchAdvanceRunWait"), loader);
        if (!string.IsNullOrEmpty(version))
            RunCustom(version, true, preferences?.InstanceCommand.Wait ?? Setting<bool>("VersionAdvanceRunWait", McInstanceSelected), loader);
    }
    private void RunCustom(string command, bool version, bool wait, LegacyLaunchTask<int, int> loader) {
        McLaunchLog((version ? "正在执行版本自定义命令：" : "正在执行全局自定义命令：") + command);
        Process? process = null;
        try {
            process = host.StartProcess(new ProcessStartInfo {
                FileName = "cmd.exe", Arguments = $"/c \"{command}\"", WorkingDirectory = host.SelectedFolder(),
                UseShellExecute = false, CreateNoWindow = true
            });
            if (wait) while (!process.HasExited && !loader.IsCanceled) Thread.Sleep(10);
        } catch (Exception ex) { Logger.Error(ex, version ? "执行版本自定义命令失败" : "执行全局自定义命令失败", LogBehavior.Toast); }
        finally {
            if (process != null && !process.HasExited && loader.IsCanceled) {
                McLaunchLog("由于取消启动，已强制结束自定义命令 CMD 进程"); process.Kill();
            }
        }
    }

    public void McLaunchRun(LegacyLaunchTask<int, Process> loader) {
        var lifetime = host.LaunchLifetime?.Invoke();
        var request = lifetime?.Request;
        request?.Validate(new(McInstanceSelected.PathVersion, McInstanceSelected.PathIndie));
        CurrentLaunchOptions.EnvironmentPoint = null!;
        if (!host.HasRunningMinecraft()) {
            try { CurrentLaunchOptions.EnvironmentPoint = host.CaptureEnvironment(McInstanceSelected, EnvironmentHistoryRules.BeforeLaunchLabel, loader.CreateCancellationToken()); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { Logger.Warn(ex, "创建环境还原点失败，本次启动不标记为可恢复环境"); }
        }
        ProcessStartInfo start = new(McLaunchJavaSelected.JavaExePath);
        string? pathEnv = start.EnvironmentVariables["Path"];
        List<string> paths = [];
        if (!string.IsNullOrEmpty(pathEnv)) paths.AddRange(pathEnv!.Split(';'));
        paths.Add(PathUtils.ToShortPath(McLaunchJavaSelected.Folder));
        start.EnvironmentVariables["Path"] = paths.Distinct().Join(';');
        start.EnvironmentVariables["appdata"] = PathUtils.ToShortPath(host.SelectedFolder());
        start.WorkingDirectory = McInstanceSelected.PathIndie; start.UseShellExecute = false;
        start.StandardOutputEncoding = McLaunchEncoding; start.StandardErrorEncoding = McLaunchEncoding;
        start.RedirectStandardOutput = true; start.RedirectStandardError = true; start.CreateNoWindow = true; start.Arguments = McLaunchArgument;
        if (host.WorldBackupsBusy() || host.InstanceLocked(McInstanceSelected)) throw new OperationCanceledException("正在备份或修改游戏环境，请稍后再启动。");
        CancellationToken token = loader.CreateCancellationToken();
        host.RecoverWorlds(start.WorkingDirectory, token);
        using var localSkin = host.PrepareLocalSkin?.Invoke(McLoginLoader.Output, McLaunchJavaSelected, start, token);
        LegacyJavaLaunchIdentity? sessionIdentity = LegacyJavaLaunchIdentity.Prepare(start);
        if (launchFreeTypeLibraries.Length > 0)
            LegacyFreeTypeSecurityPatch.VerifyBeforeLaunch(launchFreeTypeLibraries, GetNativesFolder());
        token.ThrowIfCancellationRequested();
        request?.Validate(new(McInstanceSelected.PathVersion, start.WorkingDirectory));
        Process game = Applications.GameProcessRunner.Start(start, host.StartProcess, token);
        try {
            sessionIdentity?.Bind(game);
            lifetime?.AttachEntry(game);
            McLaunchLog("已启动游戏进程：" + McLaunchJavaSelected.JavaExePath);
            var runId = GameRunJournal.RecordStarted(game, McInstanceSelected, start.FileName, start.WorkingDirectory, latestLaunchScriptPath);
            if (loader.IsCanceled || token.IsCancellationRequested) {
                GameRunJournal.MarkManualStop(runId, game);
                McLaunchLog("由于取消启动，已强制结束游戏进程");
                Applications.GameProcessRunner.Stop(game);
                game.WaitForExit();
                return;
            }
            localSkin?.Attach(game, token);
            token.ThrowIfCancellationRequested();
            loader.Output = game;
            host.StoreProcess(game);
        } catch {
            try {
                Applications.GameProcessRunner.Stop(game);
                game.WaitForExit();
            } finally {
                // An admitted lifetime retains the handle through group settlement.
                if (lifetime is null) game.Dispose();
            }
            throw;
        }
        try {
            game.PriorityBoostEnabled = true;
            switch (request?.Ordinary?.Priority ?? Setting<int>("LaunchArgumentPriority")) {
                case 0: game.PriorityClass = ProcessPriorityClass.AboveNormal; break;
                case 2: game.PriorityClass = ProcessPriorityClass.BelowNormal; break;
            }
        } catch (Exception ex) { Logger.Error(ex, "设置进程优先级失败"); }
    }

    public void McLaunchWait(LegacyLaunchTask<Process, int> loader) {
        var lifetime = host.LaunchLifetime?.Invoke();
        string title = lifetime?.Request?.Ordinary?.Title ?? PreferredText(McInstanceSelected, "VersionArgumentTitle", "LaunchArgumentTitle");
        title = ArgumentReplace(title, ReplaceTime: false);
        PersonalOptionsSessionData personal = CurrentLaunchOptions.PersonalOptions;
        QuickPlaySessionData quick = CurrentLaunchOptions.QuickPlay; TInstance launchInstance = McInstanceSelected;
        TWatcher watcher = host.CreateWatcher(loader, McInstanceSelected, title, game => {
            try { host.TrackWorlds(launchInstance, game); } catch (Exception ex) { Logger.Warn(ex, "记录存档备份会话失败"); }
            try { host.TrackPersonal(personal, game); } catch (Exception ex) { Logger.Warn(ex, "记录个人设置同步会话失败"); }
            try { host.TrackQuickPlay(quick, game); } catch (Exception ex) { Logger.Warn(ex, "记录 Quick Play 会话失败"); }
        }, () => {
            try { host.FinishPersonal(personal); } catch (Exception ex) { Logger.Warn(ex, "保存个人游戏设置失败"); }
            try { host.FinishQuickPlay(quick); } catch (Exception ex) { Logger.Warn(ex, "保存最近存档记录失败"); }
            if (lifetime is null) host.Notify?.Invoke(LaunchNotice.GameStopped);
        }, CurrentLaunchOptions.EnvironmentPoint);
        host.StoreWatcher(watcher);
        // Attach stdout and begin probing before gathering the diagnostic header.
        McLaunchLog(""); McLaunchLog("~ 基础参数 ~");
        McLaunchLog("PCL 版本：" + host.VersionDisplay() + " (" + host.VersionCode() + ")");
        McLaunchLog($"游戏版本：{McInstanceSelected.VersionDisplayName()}（{McInstanceSelected.Version.Vanilla}，Drop {McInstanceSelected.Version.Drop}{(McInstanceSelected.Version.Reliable ? "" : "，无法完全确定")}）");
        McLaunchLog("资源版本：" + host.AssetsIndexName(McInstanceSelected));
        McLaunchLog("版本继承：" + (McInstanceSelected.InheritName == "" ? "无" : McInstanceSelected.InheritName));
        double ramMiB = launchRamMiB ?? Math.Round(host.RamGb(McInstanceSelected) * 1024);
        McLaunchLog($"分配的内存：{ramMiB / 1024:0.##} GB（{ramMiB:0} MB）");
        McLaunchLog("MC 文件夹：" + host.SelectedFolder()); McLaunchLog("版本文件夹：" + McInstanceSelected.PathVersion);
        McLaunchLog("版本隔离：" + (McInstanceSelected.PathIndie == McInstanceSelected.PathVersion)); McLaunchLog("HMCL 格式：" + McInstanceSelected.IsHmclFormatJson);
        McLaunchLog("Java 信息：" + (McLaunchJavaSelected != null ? McLaunchJavaSelected.ToString() : "无可用 Java"));
        McLaunchLog("Natives 文件夹：" + GetNativesFolder()); McLaunchLog(""); McLaunchLog("~ 登录参数 ~");
        McLaunchLog("登录方式：" + McLoginLoader.Output.Type); McLaunchLog("");
        int state = host.WatcherState(watcher);
        while (state == 0) {
            if (host.WaitForWatcherStartup is { } wait) state = wait(watcher, 100);
            else {
                Thread.Sleep(100);
                state = host.WatcherState(watcher);
            }
        }
        if (state is 2 or 4) throw new OperationCanceledException();
    }

    public void McLaunchEnd() {
        if (host.LaunchLifetime?.Invoke() is { } lifetime) {
            // The loader can wake from the window probe before the watcher publishes
            // its first Ready snapshot. Both paths converge on the same one-shot fact.
            lifetime.Ready();
            if (!lifetime.TryAnnounceStartup()) return;
        }
        McLaunchLog("开始启动结束处理");
        host.Notify?.Invoke(LaunchNotice.GameReady);
        host.WriteSetting("SystemLaunchCount", checked(Setting<int>("SystemLaunchCount") + 1));
    }
}

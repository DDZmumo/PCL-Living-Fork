using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using MeloongCore;
using PCLCS.Applications;

namespace PCLCS;

public sealed partial class LegacyLaunchEngine<TInstance, TState, TCard, TOptions, TData, TServer, TMicrosoft, TOffline, TWatcher>
    where TInstance : LegacyMcInstance<TInstance, TState, TCard>
    where TState : struct, Enum where TCard : struct, Enum where TOptions : class, ILegacyLaunchOptions<TInstance>, new()
    where TData : class, ILegacyLaunchLoginData where TServer : TData, ILegacyLaunchServerData
    where TMicrosoft : TData, ILegacyLaunchMicrosoftData where TOffline : TData, ILegacyLaunchOfflineData where TWatcher : class {
    public void McLaunchDependencyCheck(LegacyLaunchTask<int, int> loader) {
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        try { CheckLaunchDependencies(loader); }
        catch (OperationCanceledException) { DependencyLog("检查已取消。"); throw; }
        catch (Exception ex) { DependencyLog("检查或修复失败：" + ex.GetType().Name); throw; }
        finally { DependencyLog($"检查结束，用时 {elapsed.ElapsedMilliseconds} ms。"); }
    }
    private void DependencyLog(string message) {
        string line = message.Replace('\r', ' ').Replace('\n', ' ');
        if (line.Contains("://", StringComparison.Ordinal) || line.Contains('\\') || line.Contains('/'))
            line = "检查详情包含路径或网址，已省略。";
        McLaunchLog("[模组依赖] " + (line.Length > 320 ? line[..320] + "…" : line));
    }
    private void CheckLaunchDependencies(LegacyLaunchTask<int, int> loader) {
        if (!(ActiveRequest?.Ordinary?.CheckDependencies ?? Setting<bool>("LaunchModDependencyCheck"))) { DependencyLog("启动前检查已关闭，跳过。"); return; }
        if (BatchDestination != null) { DependencyLog("导出启动脚本，跳过。"); return; }
        if (McInstanceSelected == null || !McInstanceSelected.Modable) { DependencyLog("当前实例不加载模组，跳过。"); return; }
        bool automatic = ActiveRequest?.Ordinary?.AutoFill ?? Setting<bool>("LaunchModDependencyAutoFill");
        DependencyLog("开始检查，自动补全" + (automatic ? "已开启。" : "已关闭。"));
        TInstance target = McInstanceSelected;
        string modsFolder = Path.Combine(target.PathIndie, "mods");
        LegacyLaunchDependencyContext context = host.DependencyContext(target, McLaunchJavaSelected?.Version?.ToString()!, modsFolder);
        CancellationToken token = loader.CreateCancellationToken();
        var original = Directory.Exists(modsFolder) ? DirectoryBinding.Capture(modsFolder) : null;
        LegacyLaunchDependencyReport report = context.Inspect(token);
        if (loader.IsCanceled || token.IsCancellationRequested) return;
        if (report.WasAccepted()) { DependencyLog("已确认过相同的检查结果，沿用上次选择。"); return; }
        var attempted = new HashSet<string>(StringComparer.Ordinal);
        bool recheck = false;
        while (true) {
            if (report.ReadDetails != null) foreach (string line in report.ReadDetails()) DependencyLog(line);
            LegacyLaunchDependencyPlan plan = automatic ? report.BuildAutoFill(token) : report.BuildActivation(token);
            plan.Caption = target.Name;
            if (loader.IsCanceled || token.IsCancellationRequested) return;
            bool canRepair = plan.ItemsCount > 0 || plan.EnablesCount > 0 || plan.HasDisableOptions;
            if (!canRepair && !report.NeedsAttention) { DependencyLog("检查通过。"); return; }
            if (plan.ReadDetails != null) foreach (string line in plan.ReadDetails().Take(64)) DependencyLog(line);
            // A newly installed dependency can expose another repairable prerequisite.
            // Ask for that new plan separately, but never offer the same operation twice.
            bool repeated = recheck && canRepair && (plan.RepairIds.Length == 0 || plan.RepairIds.Any(attempted.Contains));
            DependencyLog(repeated ? "同一方案已尝试，停止重复修复。" : canRepair ? "等待确认：" + plan.ActionText :
                "无法确认唯一兼容的前置或安全的禁用方案，等待手动处理。");
            var decision = host.DecideDependencies?.Invoke(report, repeated ? null : plan, repeated, token)
                ?? DependencyDecision.Required;
            if (loader.IsCanceled || token.IsCancellationRequested) throw new OperationCanceledException();
            if (decision.Action == DependencyAction.NeedsInput) throw new DependencyInputRequiredException();
            if (decision.Action == DependencyAction.Cancel) throw new OperationCanceledException();
            original?.Validate(Path.Combine(target.PathIndie, "mods"));
            if (decision.Action == DependencyAction.Continue) {
                DependencyLog("用户选择仍然启动。");
                report.Accept();
                return;
            }
            if (decision.Action != DependencyAction.Repair || !canRepair || repeated) break;
            if (!decision.Matches(plan) || decision.Selected.Any(attempted.Contains)) throw new DependencyInputRequiredException();
            attempted.UnionWith(decision.Selected);
            DependencyLog("用户已确认：" + plan.ActionText);
            if (plan.ReadDisableAction?.Invoke() is string action) DependencyLog(action);
            plan.ConfirmAuthorReplacement?.Invoke();
            InstallLaunchDependencies(target, plan, token);
            token.ThrowIfCancellationRequested();
            report = context.Inspect(token);
            if (!report.NeedsAttention) {
                if (report.ReadDetails != null) foreach (string line in report.ReadDetails()) DependencyLog(line);
                DependencyLog("修复后复查通过。");
                return;
            }
            DependencyLog("复查仍有问题，重新评估可用方案。");
            recheck = true;
        }
        DependencyLog("返回模组管理。");
        if (!loader.IsCanceled && !token.IsCancellationRequested) host.DependencyManagementRequested?.Invoke(target);
        throw new OperationCanceledException();
    }

    public void InstallLaunchDependencies(TInstance instance, LegacyLaunchDependencyPlan plan, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        if (!PathUtils.IsSame(plan.Root, Path.Combine(instance.PathIndie, "mods"))) throw new IOException("当前版本的游戏目录已变化，请重新检查依赖。");
        int added = 0; Exception? failure = null;
        RedoableWorker worker = new((CancellationToken? cancellation) => {
            try { added = plan.Install(cancellation.GetValueOrDefault()); }
            catch (Exception ex) { failure = ex; throw; }
        });
        if (!host.AcquireInstance(worker, instance.PathVersion)) throw new IOException("此版本正在被其他操作使用，请稍后重试。");
        using (ManualResetEventSlim finished = new(false)) {
            worker.Stopped += () => finished.Set();
            try { worker.Start(token); }
            catch { host.ReleaseInstance?.Invoke(worker, instance.PathVersion); throw; }
            finished.Wait();
        }
        token.ThrowIfCancellationRequested();
        if (failure != null) throw new IOException("模组依赖补全失败：" + failure.Message, failure);
        string text = plan.HasDisableOptions ? $"已禁用 {added} 个模组" : plan.EnablesCount > 0 ? "已启用 " + plan.EnablesCount + " 个前置" +
            (added > plan.EnablesCount ? "，已安装 " + (added - plan.EnablesCount) + " 个前置" : "") :
            added > 0 ? "已安装 " + added + " 个必需前置" : "所需前置已存在";
        DependencyLog(text + "，正在复查。");
        Hint(text + "，正在复查", LegacyLaunchHint.Green);
    }
}

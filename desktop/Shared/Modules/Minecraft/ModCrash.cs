// Shared LF ModCrash.cs adapters, original repository LICENCE.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using MeloongCore;
using MeloongCore.Extensions;
using PCLCS;
using PCLCS.Platform;
using Instance = PCL.ModMinecraft.McInstance;

namespace PCL;

public partial class CrashAnalyzer : ILegacyCrashAnalyzer
{
    private readonly LegacyCrashAnalyzer<Instance, RecentEnvironmentChangesReport> Native;
    private readonly Instance target;
    private readonly Process process;

    // Only the WPF shell knows about modal choices, restoration and the file picker.
    internal sealed class DesktopCrashHost
    {
        public Func<string> RequestTaskTempFolder = () => ModMain.RequestTaskTempFolder();
        public Func<string> TempPath = () => ModBase.PathTemp;
        public Action ShowWindowToTop = () => ModMain.FrmMain?.ShowWindowToTop();
        public Action FeedbackInfo = ModMain.FeedbackInfo;
        public Action<Instance, RecentEnvironmentChangesReport> OpenRestorePoint = CrashAnalyzer.OpenRestorePoint;
        public Func<string, string, string, string, string, Action, int> MessageBox =
            (detail, title, first, second, third, action) => ModMain.MyMsgBox(detail, title, first, second, third, Button2Action: action);
        public Func<string, string, string> SaveReportPath = (title, name) =>
            MeloongCore.Wpf.Dialogs.SaveFile(title, name, filter: new[] { ("zip", "Minecraft 错误报告") });
        public Action<string> StartProcess = path => ModBase.StartProcess(path)?.Dispose();
        public Action<string> OpenExplorer = ModBase.OpenExplorer;
        public Action<string> ExportedHint = text => ModMain.Hint(text, ModMain.HintType.Green);
    }

    private static readonly DesktopCrashHost Host = new();

    private readonly DesktopCrashHost desktop;

    public CrashAnalyzer(Instance TargetInstance = null) : this(Host, TargetInstance) { }

    internal CrashAnalyzer(DesktopCrashHost desktop, Instance instance)
    {
        this.desktop = desktop;
        target = instance;
        Native = new(new() {
            RequestTaskTempFolder = desktop.RequestTaskTempFolder,
            TempPath = desktop.TempPath,
            LauncherIssuesUrl = () => ModBase.LauncherIssuesUrl,
            NewUuid = ModBase.GetUuid,
            BuildRecentChanges = instance => RecentEnvironmentChanges.BuildInstance(instance, CancellationToken.None),
            AppendRecentAnalysis = RecentEnvironmentChanges.AppendAnalysis,
            HasBaseline = report => report.HasBaseline,
            ChangesText = (report, maximum) => report.ToAnalysisText(maximum),
            FilterUserName = ModMinecraft.FilterUserName,
            FilterAccessToken = ModMinecraft.FilterAccessToken
        }, target);
    }

    internal CrashAnalyzer(Instance instance, Process process) : this(instance) => this.process = process;
    public void Collect(string VersionPathIndie, IList<string> LatestLog = null) => Native.Collect(VersionPathIndie, LatestLog);
    public void Import(string FilePath) => Native.Import(FilePath);
    public bool Prepare() => Native.Prepare();
    public void Analyze() => Native.Analyze();
    internal string GetAnalysisSummary(bool IsManualAnalyze = true) => Native.GetAnalysisSummary(IsManualAnalyze);

    public void Output(bool IsManualAnalyze, List<string> ExtraFiles = null)
    {
        desktop.ShowWindowToTop();
        var report = Native.BuildReport(IsManualAnalyze);
        string detail = report.Summary;
        if (!IsManualAnalyze && process is not null)
        {
            try { detail = LauncherRepairService.BindReport(target, detail, process); }
            catch (Exception error) { Logger.Warn(error, "绑定本次启动实例失败，保留原有错误报告"); }
        }

        void OpenOutput()
        {
            try
            {
                if (report.ResolveOutputPath() is { } path)
                    WindowsShell.OpenFileOrReveal(path, desktop.StartProcess, desktop.OpenExplorer);
            }
            catch (Exception error)
            {
                error.ThrowIfCanceled();
                Logger.Error(error, "打开游戏输出失败，请尝试导出错误报告。", LogBehavior.Toast);
            }
        }

        bool direct = !report.HasRestorePoint && !IsManualAnalyze && report.HasOutput;
        int choice = desktop.MessageBox(detail, IsManualAnalyze ? "错误报告分析结果" : "Minecraft 出现错误", "确定",
            report.HasRestorePoint ? "最近变更" : direct ? "查看输出" : "",
            IsManualAnalyze ? "" : "导出错误报告", direct ? OpenOutput : null);
        if (choice == 2 && report.HasRestorePoint)
        {
            int recent = desktop.MessageBox(report.RecentText, "最近环境变更", "查看对应还原点", "关闭",
                report.HasOutput ? "查看输出" : "", null);
            // Finish navigation while the active shell still owns this decision.
            if (recent == 1) ModBase.RunInUiWait(() => desktop.OpenRestorePoint(target, report.RecentChanges));
            else if (recent == 3) OpenOutput();
        }
        else if (choice == 3 && !IsManualAnalyze)
        {
            try
            {
                string name = "错误报告-" + DateTime.Now.ToString("G").Replace("/", "-").Replace(":", ".").Replace(" ", "_") + ".zip";
                string address = ModBase.RunInUiWait(() => desktop.SaveReportPath("选择保存位置", name));
                if (string.IsNullOrEmpty(address)) return;
                desktop.FeedbackInfo();
                Logger.Instance.Flush();
                var result = report.ExportAsync(address, ExtraFiles).GetAwaiter().GetResult();
                if (!result.Success)
                {
                    ModMain.Hint(result.Message, ModMain.HintType.Red);
                    return;
                }
                desktop.ExportedHint(result.Message);
                desktop.OpenExplorer(result.FilePath);
            }
            catch (Exception error) { Logger.Error(error, "导出错误报告失败"); }
        }
    }
}

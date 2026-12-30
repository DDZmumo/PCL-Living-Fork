using System;
using System.IO;
using System.Threading;
using PCLCS;

namespace PCL;

// Original LF host integration; repository LICENCE applies.
internal static class MmcCloneUi {
    internal static bool HasActiveOperation => LauncherApplicationServices.Session.Backups.HasManagedClone;
    internal static Action<ModLoader.LoaderCombo<string>> RegisterTask { get; set; }
    internal static Action<MmcInstanceCloneResult> Published { get; set; }

    internal static ModLoader.LoaderCombo<string> Start(ModMinecraft.McInstance instance, string name, InstanceCloneOptions options) {
        ArgumentNullException.ThrowIfNull(instance);
        var source = MmcInstanceInspector.Read(instance.PathVersion);
        if (!source.IsConsistent || source.Definition is null || source.Paths is null || source.PrimarySha256 is null)
            throw new IOException(source.Error ?? "MMC 实例需要先修复，再创建副本。");
        string parent = Path.GetDirectoryName(source.Paths.InstanceRoot)!;
        string error = new ValidateFolderName(parent).Validate(name);
        if (!string.IsNullOrEmpty(error)) throw new IOException("副本名称无效：" + error);
        var operation = InstanceClonerUi.Service.BeginManagedClone(source, name,
            new(options?.CopySaves == true, options?.CopyScreenshots == true, options?.CopyServers == true));
        var fence = new MmcOperationCancellationFence(() => {
            operation.Dispose();
            ModBase.RunInUi(InstanceClonerUi.ManagedChanged);
        });
        try {
            var worker = new MmcOperationWorker<string, MmcInstanceCloneResult>(fence, "创建 MMC 独立副本", task => {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(task.CreateCancellationToken(), fence.Token);
                var result = operation.Execute(linked.Token, new Progress(task), () => fence.EnterDecision(linked.Token));
                task.Output = result;
                if (Published is not null) Published(result);
                else ModBase.RunInUi(() => {
                    ModMinecraft.McInstanceListForceRefresh = true;
                    ModMinecraft.McInstanceListLoader.Start(ModMinecraft.McFolderSelected, IsForceRestart: true);
                    ModMain.Hint("已创建独立副本：" + name, ModMain.HintType.Green);
                });
            }) { InterruptOnCancel = false };
            var combo = new MmcOperationCombo<string>(fence, "克隆 MMC 实例：" + name, [worker]);
            if (RegisterTask is not null) RegisterTask(combo);
            else { ModLoader.LoaderTaskbarAdd(combo); ModBase.RunInUi(() => ModMain.FrmMain?.BtnExtraDownload?.ShowRefresh()); }
            combo.Start(source.Paths.InstanceRoot);
            return combo;
        } catch { fence.AbandonUnstarted(); throw; }
    }
    private sealed class Progress(ModLoader.LoaderTask<string, MmcInstanceCloneResult> task) : IProgress<MmcInstanceCloneProgress> {
        public void Report(MmcInstanceCloneProgress value) {
            task.Name = value.Phase == "copying-clone-files" ? "复制实例文件" : "保存 MMC 副本";
            if (value.TotalFiles > 0) task.Progress = Math.Min(0.99, (double)value.CompletedFiles / value.TotalFiles);
        }
    }
}

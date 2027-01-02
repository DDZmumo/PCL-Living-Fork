// SPDX-License-Identifier: MPL-2.0
using Avalonia.Controls;
using Avalonia.Layout;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class DownloadPages : WorkspacePage
{
    private async Task RestoreManagedImport()
    {
        RequireIdle();
        var page = Token;
        var root = vm.Root;
        var owner = DirectoryBinding.Capture(root);
        var catalog = await Task.Run(() => MmcImportRecovery.Read(root), page);
        var records = catalog.Entries.Where(e => e.State != MmcImportRecoveryState.Completed).ToArray();
        if (records.Length == 0)
        {
            vm.Notify(catalog.Truncated ? "记录较多，本次检查范围内未找到待恢复的导入。" : "未找到待恢复的 MMC 导入。");
            return;
        }
        var picker = new ComboBox
        {
            ItemsSource = records.Select(item => item.Name + " · " + item.State).ToArray(),
            HorizontalAlignment = HorizontalAlignment.Stretch, SelectedIndex = 0
        };
        var description = Hint(records[0].Description);
        picker.SelectionChanged += (_, _) =>
        {
            if (picker.SelectedIndex >= 0) description.Text = records[picker.SelectedIndex].Description;
        };
        if (!await ResourceDialog("检查中断的 MMC 导入", Stack(picker, description,
            Hint("恢复前会核对原事务、文件及目标位置。不能安全恢复时会保留现场。")), "查看恢复操作", page) ||
            picker.SelectedIndex < 0) return;
        var entry = records[picker.SelectedIndex];
        void Check()
        {
            owner.Validate(vm.Root);
            PackGuard.ThrowIfLocked(PackFeature.Create);
            PackGuard.ThrowIfLocked(PackFeature.Import);
        }
        Check();
        if (entry.CanRecover && entry.FinalRoot != null && entry.TemporaryRoot != null)
        {
            if (!await vm.Confirm("恢复原导入", $"确认原启动器已退出后，核对并完成事务。\n目标目录 {entry.FinalRoot}\n恢复开始后需等待事务结束。")) return;
            page.ThrowIfCancellationRequested();
            RequireIdle();
            await vm.Job("恢复 MMC 导入", async (progress, ct) =>
            {
                Check();
                ct.ThrowIfCancellationRequested();
                progress.Report(new Transfer(0, 0, "正在核实原事务并恢复，请勿关闭启动器"));
                var result = await MmcImportRecovery.RecoverAsync(entry);
                if (result.Status != MmcInstanceBackendStatus.Succeeded)
                    throw new IOException(result.Diagnostic ?? "原导入无法安全恢复，已保留现场。");
            }, vm.AfterInstall(root, entry.Name), retryable: false,
                access: new JobAccess(InstanceOperation.Install, entry.TemporaryRoot, entry.FinalRoot));
        }
        else if (entry.CanRetry)
        {
            if (await Pick("选择原始 MMC / Prism ZIP", "*.zip") is not { } zip) return;
            var name = Edit("请输入新实例名称", entry.Name + "-retry");
            if (!await ResourceDialog("从同一原包重新导入", Stack(Hint("使用不同的名称，不覆盖旧实例或未完成的导入。"),
                Text(zip), name, Hint("将核对原包 SHA-256，整合包可能包含可执行的 Mod。")), "确认重新导入", page)) return;
            var id = LibraryFiles.Leaf(name.Text?.Trim() ?? "");
            _ = Downloads.NewTarget(root, id);
            RequireIdle();
            var java = vm.Runtimes.ToArray();
            int workers = Data.Parallelism;
            await vm.Job("重新导入 MMC · " + id, (progress, ct) =>
            {
                Check();
                return ManagedInstances.ImportAsync(zip, root, id, java, workers, progress, ct, entry);
            }, vm.AfterInstall(root, id), retryable: false, access: JobAccess.Install(root, id));
        }
        else vm.Notify(entry.Description);
    }
}

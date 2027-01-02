// SPDX-License-Identifier: MPL-2.0
using Avalonia.Controls;
using PCLLF.Desktop.Backend;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class InstancePages : WorkspacePage
{
    private async Task ReviewRepair(ManagedView view)
    {
        RequireIdle();
        var page = Token;
        var selected = vm.CaptureSelection();
        var repair = await Task.Run(() => ManagedInstances.PreviewRepair(view, page), page);
        var content = Stack(Hint("将核实实例身份、已采用的 Java 环境和文件摘要，下载缺少的运行文件。不会改变原包组件选择。"));
        if (repair.Difference is { } delta)
        {
            content.Children.Add(Text("兼容版本 JSON 已修改。原文件将保存在 " + delta.BackupRelativePath));
            content.Children.Add(Text("将重建的主类 · " + delta.ExpectedMainClass));
            content.Children.Add(Disclosure("查看当前 JSON", () => new TextBox
            {
                Text = delta.ObservedJson, IsReadOnly = true, MaxHeight = 240, AcceptsReturn = true
            }));
            content.Children.Add(Disclosure("查看组件定义中的启动参数和类路径", () =>
                Text(string.Join("\n", delta.ExpectedJvmArguments.Concat(delta.ExpectedGameArguments).Concat(delta.ExpectedClasspath)), 12)));
        }
        if (!await Pages.Downloads.ResourceDialog("修复 " + view.Owner.Id, content,
            repair.Difference == null ? "确认修复" : "保留副本并重建", page) || !selected()) return;
        RequireIdle();
        int workers = Data.Parallelism;
        await vm.Job("修复 MMC · " + view.Owner.Id, (progress, ct) =>
            repair.Apply(repair.Difference?.ObservedProjectionSha256, workers, progress, ct),
            async () => { if (vm.Root == view.Owner.Root) await vm.RefreshAsync(); }, retryable: false, access: repair.Access);
    }
}

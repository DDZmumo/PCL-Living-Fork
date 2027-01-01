// SPDX-License-Identifier: MPL-2.0
using Avalonia.Controls;
using Avalonia.Threading;
using PCLCS;
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

public partial class Workbench
{
    internal Func<Instance, MmcCommandReview, CancellationToken, Task<bool>>? ReviewManagedLaunch { get; set; }
}

public sealed partial class MainWindow
{
    private async Task<bool> ReviewManagedLaunch(Instance game, MmcCommandReview review, CancellationToken token)
    {
        if (!Dispatcher.UIThread.CheckAccess())
            return await Dispatcher.UIThread.InvokeAsync(() => ReviewManagedLaunch(game, review, token));
        token.ThrowIfCancellationRequested();
        if (DataContext is not Workbench { Launching: true } vm || !ReferenceEquals(vm.Selected, game) ||
            game.ManagedSelection == null || review.Entries.IsDefaultOrEmpty) return false;
        var current = vm.CaptureSelection();
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(WorkspaceHost.MessageText(LauncherText.Format(
            "「{0}」包含以下整合包命令，可使用你的系统权限运行程序。仅在信任来源并核对全部命令后允许。", game.Id)));
        foreach (var entry in review.Entries)
        {
            body.Children.Add(WorkspaceHost.MessageText(entry.Stage));
            // Keep untrusted templates out of translation, logs, saved settings and the task queue.
            body.Children.Add(WorkspaceHost.MessageText(entry.RedactedCommand));
        }
        var acknowledge = new CheckBox { Content = LauncherText.Get("我已核对这些命令，允许本次启动执行") };
        body.Children.Add(acknowledge);
        var allow = await ShowPanelAsync("确认执行整合包命令", body, "仅本次允许", preferredWidth: 660,
            focus: acknowledge, cancellation: token);
        token.ThrowIfCancellationRequested();
        return allow && acknowledge.IsChecked == true && current() && vm.Launching &&
            ReferenceEquals(DataContext, vm) && ReferenceEquals(vm.Selected, game);
    }
}

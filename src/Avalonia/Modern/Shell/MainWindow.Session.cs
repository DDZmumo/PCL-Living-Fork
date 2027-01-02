// SPDX-License-Identifier: MPL-2.0
using Avalonia.Controls;
using PCLLF.Desktop.Backend;
using PCLCS;

namespace PCLLF.Modern;

public sealed partial class MainWindow
{
    // Only installed while a separate comparison window owns the foreground.
    internal Action? ActivateCompanion { get; set; }

    internal void HandleRequest(Workbench vm, DesktopRequest request, string? pack)
    {
        if (ActivateCompanion is { } activate)
        {
            // The lease belongs to this process. Forward activation only, never a
            // page request, file path or arguments to the other launcher profile.
            activate();
            return;
        }
        ShowFromHost();
        // Reopening must not discard a modal choice, an edit, or a sign-in in progress.
        if (!IsVisible || !IsEnabled || closing || finishing || !IsHitTestVisible ||
            vm.Lifetime.IsCancellationRequested || dismissDialog != null || guide is { Modal: true } ||
            vm.CancelDeviceLogin != null || OwnedWindows.Any(w => w.IsVisible) ||
            Host.Pages.Layout.RestartBlocked || request == DesktopRequest.Restore) return;
        if (request == DesktopRequest.ReviewPack)
        {
            if (pack == null || vm.IsPageHidden(Route.Modpack)) return;
            if (!vm.ReadyForPackReview) { vm.Notify("请等待任务结束，再重新打开整合包。"); return; }
            vm.Go(Route.Modpack);
            var downloads = Host.Pages.Downloads;
            _ = downloads.Guard(() => downloads.ImportPack(vm.Root, Path.GetFileNameWithoutExtension(pack), pack,
                fromDesktop: true));
            return;
        }
        vm.Go(request switch
        {
            DesktopRequest.Home => Route.Home,
            DesktopRequest.Instances => Route.Instances,
            DesktopRequest.Java => Route.Java,
            DesktopRequest.Tasks => Route.Tasks,
            DesktopRequest.Settings => Route.System,
            DesktopRequest.Help => Route.Help,
            _ => vm.Page
        });
    }

    private bool HideToDock()
    {
        if (DataContext is not Workbench vm || !vm.Services.Capabilities.ReopenFromDock ||
            closing || finishing || dismissDialog != null || OwnedWindows.Any(w => w.IsVisible)) return false;
        Hide();
        return true;
    }

    internal void ShowFromHost()
    {
        if (closing || finishing || !IsEnabled || DataContext is not Workbench vm ||
            vm.Lifetime.IsCancellationRequested || (!IsVisible && !vm.Running && !vm.Services.Capabilities.ReopenFromDock)) return;
        RestoreWindow();
        OwnedWindows.LastOrDefault(w => w.IsVisible)?.Activate();
    }

    private bool restarting;
    internal async Task RestartIfIdleAsync(Workbench vm, Func<bool> stillRequested)
    {
        if (restarting || vm.RestartLauncher == null) return;
        restarting = true;
        try
        {
            // Match the WPF language picker. The confirmation can finish before
            // its exit animation releases the input layer.
            for (int i = 0; i < 20 && dismissDialog != null; i++) await Task.Delay(50);
            if (!stillRequested() || !IsVisible || closing || finishing || vm.Lifetime.IsCancellationRequested) return;
            if (dismissDialog != null || OwnedWindows.Any(w => w.IsVisible) || !IsHitTestVisible ||
                Host.Pages.Layout.RestartBlocked || !vm.ReadyForRestart)
            {
                vm.Notify(LauncherText.Get("当前有任务或窗口尚未关闭。请等待任务完成，关闭其他窗口后再重启启动器。", vm.Data.Language));
                return;
            }
            if (!vm.TrySave() || vm.RestartLauncher == null) return;
            // A new host waits for the profile lease. A failed process creation
            // leaves this one usable. Never allow a new operation mid-handoff.
            vm.RestartLauncher();
            finishing = true;
            Close();
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or
            System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            finishing = false;
            vm.Notify(LauncherText.Get("无法自动重启，请手动关闭并重新打开启动器。", vm.Data.Language));
        }
        finally { restarting = false; }
    }
}

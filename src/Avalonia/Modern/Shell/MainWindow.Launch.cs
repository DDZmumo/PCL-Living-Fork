// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using PCLCS;
using PCLCS.Applications;

namespace PCLLF.Modern;

public sealed partial class MainWindow
{
    private async Task<DependencyAction> ReviewLaunchMods(DependencyReport report, CancellationToken token)
    {
        if (!Dispatcher.UIThread.CheckAccess())
            return await Dispatcher.UIThread.InvokeAsync(() => ReviewLaunchMods(report, token));
        token.ThrowIfCancellationRequested();
        if (!IsVisible || closing || dismissDialog != null) return DependencyAction.Cancel;
        bool managed = DataContext is Workbench { Selected.ManagedId: not null };
        var content = new StackPanel { Spacing = 8 };
        var issues = report.Issues.Where(i => i.Error).ToArray();
        var message = issues.Length == 0 ? LauncherText.Get("部分模组的依赖信息不完整。") :
            LauncherText.Format("发现 {0} 个可能影响启动的依赖问题。", issues.Length);
        content.Children.Add(WorkspaceHost.MessageText(message));
        foreach (var issue in issues.Take(8))
        {
            var panel = new Border { CornerRadius = new CornerRadius(9), Padding = new Thickness(12, 9) };
            panel.Bind(Border.BackgroundProperty, new DynamicResourceExtension("Picked"));
            panel.Child = new TextBlock { Text = issue.Message, TextWrapping = TextWrapping.Wrap };
            content.Children.Add(panel);
        }
        if (issues.Length > 8) content.Children.Add(WorkspaceHost.MessageText(LauncherText.Format("另有 {0} 个问题，详见启动日志。", issues.Length - 8)));
        if (issues.Length > 0 && report.Incomplete)
            content.Children.Add(WorkspaceHost.MessageText(LauncherText.Get("部分模组的依赖信息不完整。")));
        content.Children.Add(WorkspaceHost.MessageText(LauncherText.Get("仍然启动只对本次生效，不会关闭后续检查。")));
        var proceed = new Button { Content = LauncherText.Get("仍然启动") };
        bool approved = false;
        proceed.Click += (_, _) => { approved = true; dismissDialog?.Invoke(); };
        var manage = await ShowPanelAsync("检查模组依赖", content, managed ? "查看实例" : "管理模组",
            cancellation: token, extra: proceed);
        token.ThrowIfCancellationRequested();
        return manage ? DependencyAction.Manage : approved ? DependencyAction.Continue : DependencyAction.Cancel;
    }
}

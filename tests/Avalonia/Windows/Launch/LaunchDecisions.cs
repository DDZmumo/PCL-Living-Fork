// SPDX-License-Identifier: MPL-2.0
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Modern;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    private static async Task CheckLaunchDecisions(Window window, Workbench vm)
    {
        var report = new DependencyReport([], [new("Missing", true, "example", "dependency",
            "示例模组需要前置 Example Library 2.0。")], false);
        foreach (var (label, expected) in new[] {
            ("管理模组", DependencyAction.Manage), ("取消", DependencyAction.Cancel), ("仍然启动", DependencyAction.Continue)
        })
        {
            var decision = Task.Run(() => vm.ReviewLaunchMods!(report, default));
            await Until(() => window.GetVisualDescendants().OfType<Border>().Any(x => x.Classes.Contains("messageCard")),
                "in-window dependency decision");
            await Task.Delay(300);
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            var card = window.GetVisualDescendants().OfType<Border>().Single(x => x.Classes.Contains("messageCard"));
            var button = card.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == LauncherText.Get(label));
            Check(button.Bounds.Width > 0 && button.IsEffectivelyEnabled, "dependency decision visible " + label);
            if (expected == DependencyAction.Manage) Snapshot(window, "windows-launch-dependencies");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(await decision.WaitAsync(TimeSpan.FromSeconds(5)) == expected, "dependency decision " + label);
        }
        using var cancelled = new CancellationTokenSource();
        var abandoned = vm.ReviewLaunchMods!(report, cancelled.Token);
        cancelled.Cancel();
        try { await abandoned; throw new Exception("cancelled dependency decision was accepted"); }
        catch (OperationCanceledException) { }
        await Until(() => !window.GetVisualDescendants().OfType<Border>().Any(x => x.Classes.Contains("messageCard")),
            "no stale dependency prompt");
        Console.WriteLine("PASS launch dependency dialog, manage, explicit continue, decline, cancellation");
    }
}

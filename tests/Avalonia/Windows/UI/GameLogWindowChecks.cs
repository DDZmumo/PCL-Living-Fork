// SPDX-License-Identifier: MPL-2.0
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PCLLF.Modern;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    private static async Task CheckGameLogWindow(MainWindow launcher, Workbench vm, Task process)
    {
        await Until(() => process.IsCompleted || launcher.OutputWindow is { IsVisible: true, RetainedCount: > 4 } &&
            !launcher.IsVisible && vm.ProcessActive && !vm.Launching, "automatic detached log when launcher hides");
        Check(!process.IsCompleted && launcher.OutputWindow is { Owner: null, ShowInTaskbar: true } &&
            vm.LogVisible && !launcher.IsVisible, "log hidden or owned by launcher");
        var log = launcher.OutputWindow!;
        T Part<T>(string name) where T : Control => log.GetVisualDescendants().OfType<T>()
            .Single(c => AutomationProperties.GetAutomationId(c) == "GameLog." + name);
        void Click(string name)
        {
            var button = Part<Button>(name);
            Check(button.IsEffectivelyEnabled, "log action disabled " + name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        var output = Part<ListBox>("Output");
        await Until(() => output.Items.Cast<object>().Any(x => x.ToString()!.Contains("Ready for logging")),
            "parse and display test JVM lines");
        await Until(() => log.GetVisualDescendants().OfType<TextBlock>().Any(x =>
            x.Text?.EndsWith(" MB") == true || x.Text?.EndsWith(" GB") == true), "live Java process memory sample");
        await Task.Delay(1080);
        Snapshot(log, "windows-log-detached");
        Click("Filter.Warn");
        Check(output.ItemCount == 1 && output.Items[0]!.ToString()!.Contains("Low memory"), "warn-only filter");
        Click("Filter.Error");
        Check(output.ItemCount == 3 && output.Items[2]!.ToString()!.Contains("fixture.Main.run"), "multi-filter with continuation");
        Click("Filter.All");
        Check(output.ItemCount == log.RetainedCount, "restore all log levels");
        Part<ToggleButton>("Wrap").IsChecked = true;
        Part<ToggleButton>("Follow").IsChecked = false;
        Click("Stop");
        Check(!process.IsCompleted && vm.Running && AutomationProperties.GetName(Part<Button>("Stop")) == PCLCS.LauncherText.Get("确认结束"),
            "the first press must only arm the stop button");
        log.Width = 720;
        log.Height = 408;
        await Task.Delay(320);
        Snapshot(log, "windows-log-compact");
        Click("Launcher");
        await Until(() => launcher.IsVisible && launcher.WindowState != WindowState.Minimized, "show launcher from log");
        vm.Go(Route.GameAccount);
        Check(log.IsVisible && !log.OwnedWindows.Any() && vm.Page == Route.GameAccount, "navigation closed or blocked by log");
        vm.Home();
        log.WindowState = WindowState.Minimized;
        await Task.Delay(260);
        vm.LogsCommand.Execute(null);
        await Until(() => log.WindowState != WindowState.Minimized, "reuse minimized log");
        await Task.Delay(350);
        Check(launcher.OutputWindow == log && log.IsVisible && log.WindowState == WindowState.Normal, "duplicate log or stale minimize");
        var motion = (vm.Data.Motion, vm.Data.SkipWindowAnimations, vm.Data.VisualMode);
        vm.Data.Motion = true;
        vm.Data.SkipWindowAnimations = false;
        vm.Data.VisualMode = 1;
        log.Close();
        Check(log.IsVisible && !log.IsHitTestVisible, $"log closes with a transition {log.WindowState} visible={log.IsVisible}, input={log.IsHitTestVisible}");
        vm.LogsCommand.Execute(null);
        await Task.Delay(550);
        Check(log.IsVisible && log.IsHitTestVisible && launcher.OutputWindow == log &&
            log.FindControl<Grid>("LogFrame")!.Opacity > .99, "reopening during exit should cancel closing");
        log.Close();
        await Until(() => !vm.LogVisible && launcher.OutputWindow == null, "animated log close");
        Check(!process.IsCompleted, "closing log ended game");
        vm.LogsCommand.Execute(null);
        await Until(() => launcher.OutputWindow is { IsVisible: true, RetainedCount: > 4 }, "reopen current launch tail");
        log = launcher.OutputWindow!;
        await Until(() => log.FindControl<Grid>("LogFrame")!.Opacity > .99, "animated log open");
        (vm.Data.Motion, vm.Data.SkipWindowAnimations, vm.Data.VisualMode) = motion;
        Check(log.GetVisualDescendants().OfType<SelectableTextBlock>().Any(t => t.FontFamily.Name.Contains("Mono")),
            "game output must retain a monospace typeface");
        Check(Part<ToggleButton>("Wrap").IsChecked == true && Part<ToggleButton>("Follow").IsChecked == false,
            "log preferences lost after reopen");
        Part<ToggleButton>("Wrap").IsChecked = false;
        Part<ToggleButton>("Follow").IsChecked = true;
        Check(Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime lifetime &&
            lifetime.Windows.OfType<GameLogWindow>().Count() == 1, "multiple live log windows");
        Console.WriteLine("PASS real JVM detached log, launch hide, level filters, stop confirmation, minimize, navigation and reopen");
    }
}

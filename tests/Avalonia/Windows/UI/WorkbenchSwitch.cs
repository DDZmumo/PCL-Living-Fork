// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PCLLF.Modern;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    private static async Task CheckWorkbenchSwitch(MainWindow window, Workbench vm, string profile)
    {
        Check(vm.OpenWindowsShell != null, "Windows preview hook was not installed");
        Check(vm.RestartLauncher != null && GameLogWindow.SampleResources != null,
            "comparison host lost WindowsSession or game log monitoring");
        vm.Data.Motion = false;
        Check(vm.Page == Route.Appearance, "preview shortcut did not open the style picker");
        Button? Tile(string kind) => window.GetVisualDescendants().OfType<Button>()
            .SingleOrDefault(b => b.IsEffectivelyVisible && AutomationProperties.GetAutomationId(b) == "Workbench." + kind);
        await Until(() => Tile("Classic") is { Bounds.Width: > 0 } && window.CanLeaveWorkbench, "open workbench picker");
        async Task WaitForReturn(Func<bool> ready, string step, Button? tile = null)
        {
            try { await Until(ready, step); }
            catch (TimeoutException)
            {
                var focused = window.FocusManager?.GetFocusedElement();
                Console.WriteLine($"Timeout {step}: state={window.WindowState}, " +
                    $"active={window.IsActive}, foreground={GetForegroundWindow() == window.TryGetPlatformHandle()?.Handle}, " +
                    $"visible={window.IsVisible}, enabled={window.IsEnabled}, peer={window.ActivateCompanion != null}, " +
                    $"focus={focused?.GetType().Name ?? "none"}, expected={focused == tile}, page={vm.Page}, " +
                    $"blocked={window.WorkbenchSwitchBlockReason}");
                Snapshot(window, "windows-workbench-focus-failure");
                throw;
            }
        }
        async Task CheckFocus(string kind, string step)
        {
            var tile = Tile(kind)!;
            await WaitForReturn(() => window.IsActive && tile.IsFocused, "restore focus after " + step, tile);
            Check(Tile(kind) == tile && window.FocusManager?.GetFocusedElement() == tile,
                "lost the focused tile after " + step);
        }
        void Choose(string name) => Tile(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(550);
        Snapshot(window, "windows-workbench-switch");
        Choose("Avalonia");
        vm.Working = true;
        Choose("Modern");
        Check(window.IsEnabled && window.IsVisible && vm.Toast.Contains("任务"), "busy switch should not leave Avalonia");
        vm.Working = false;
        var open = vm.OpenWindowsShell;
        new PCLLF.Host.Windows.WindowsWorkbenchLink(window, vm, Path.Combine(profile, "missing.exe")).Connect();
        Choose("Classic");
        Check(window.IsVisible && window.IsEnabled && vm.Toast.Contains("切换失败"), "missing companion did not recover");
        vm.OpenWindowsShell = open;
        await CheckPreviewSwitchGuards(window, vm);
        await CheckLateDialog(window, vm, profile, () => Choose("Classic"));
        var receipt = Path.Combine(profile, "workbench-test.txt");
        for (var i = 0; i <= 20; ++i)
        {
            var kind = i % 2 == 0 ? "Classic" : "Modern";
            Check(Tile(kind)!.Focus(NavigationMethod.Tab), "cannot focus the selected style");
            Choose(kind);
            Choose(kind);
            await Until(() => !window.IsVisible, "WPF activation " + i + " / " + vm.Toast);
            if (i == 0)
            {
                await Until(() => File.Exists(Path.Combine(profile, "minimized.txt")), "minimize the existing WPF companion");
                var exe = Path.Combine(AppContext.BaseDirectory, "PCLLF.Desktop.Windows.exe");
                using var second = Process.Start(new ProcessStartInfo(exe)
                {
                    UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory
                })!;
                try { await second.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20)); }
                finally { if (!second.HasExited) second.CloseMainWindow(); }
                Check(second.ExitCode == 2, "second apphost acquired the comparison profile");
                await Until(() => File.Exists(Path.Combine(profile, "activated.txt")), "secondary launch restores WPF");
                Console.WriteLine("PASS WindowsSession reactivation of the minimized companion and game log registration");
            }
            await WaitForReturn(() => window.IsVisible && window.IsEnabled && window.CanLeaveWorkbench, "Avalonia restoration " + i);
            Check(window.ActivateCompanion == null, "stale activation callback after return");
            await CheckFocus(kind, "return " + i);
            Check(!(vm.ToastVisible && vm.Toast.StartsWith("正在打开")), "kept the pending notice");
            Check(vm.Page == Route.Appearance && vm.Selected?.Id == "1.21.1", "preview state lost");
            var lines = File.ReadAllLines(receipt);
            Check(lines.Length == i + 1 && lines[^1].EndsWith(" " + kind) &&
                lines[0].Split(' ')[0] == File.ReadAllText(Path.Combine(profile, "recalled.txt")) &&
                lines.All(line => line.Split(' ')[0] == lines[0].Split(' ')[0]), "duplicate process or wrong target");
            if (i == 0)
            {
                var hidden = false;
                void CheckVisibility(object? sender, Avalonia.AvaloniaPropertyChangedEventArgs e)
                {
                    if (e.Property == Avalonia.Visual.IsVisibleProperty && !window.IsVisible) hidden = true;
                }
                window.PropertyChanged += CheckVisibility;
                try
                {
                    Check(Tile("Modern")!.Focus(NavigationMethod.Tab), "cannot focus WPF modern");
                    Choose("Modern");
                    await Until(() => hidden || window.IsEnabled, "refuse busy WPF handoff");
                    Check(!hidden && window.IsVisible && vm.Toast.Contains("待完成"), "busy WPF hid Avalonia");
                    Choose("Modern");
                    await Until(() => hidden || window.IsEnabled, "roll back a failed WPF handoff");
                    await CheckFocus("Modern", "rollback");
                    Check(!hidden && window.IsVisible && vm.Toast.Contains("切换失败") &&
                        vm.Page == Route.Appearance && vm.Selected?.Id == "1.21.1", "wrong fallback after WPF rollback");
                }
                finally
                {
                    window.PropertyChanged -= CheckVisibility;
                }
                Choose("Modern");
                await Until(() => !window.IsVisible, "defer to the pending WPF decision");
                await Until(() => window.IsVisible && window.IsEnabled && window.CanLeaveWorkbench,
                    "return from a WPF decision");
                Check(File.ReadAllLines(receipt).Length == 1, "a pending decision changed the shell");
                await CheckFocus("Modern", "pending decision");
            }
        }
        Console.WriteLine("PASS 20 returns, one companion, busy and duplicate clicks, missing and exited peer, rollback, decision, focus and retry");
        // Unlike the active peer above, a parked peer may exit after the user
        // has already returned to Avalonia and minimized it.
        Choose("Modern");
        await Until(() => !window.IsVisible, "restart companion after exit");
        File.WriteAllText(Path.Combine(profile, "return-again.txt"), "");
        await WaitForReturn(() => window.IsVisible && window.IsEnabled && window.CanLeaveWorkbench, "second companion return");
        using var parked = Process.GetProcessById(int.Parse(File.ReadAllText(Path.Combine(profile, "parked-pid.txt"))));
        MinimizeWorkbench(window);
        File.WriteAllText(Path.Combine(profile, "exit-parked.txt"), "");
        await parked.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
        Check(parked.ExitCode == 0, "parked peer failed");
        await Task.Delay(400);
        Check(window.WindowState == WindowState.Minimized, "exiting parked peer restored Avalonia");
        window.ShowFromHost();
        await Until(() => window.IsActive, "restore after parked peer exit");
        Console.WriteLine("PASS user minimize after manual return and parked peer exit");
    }

    private static void MinimizeWorkbench(MainWindow window)
    {
        var minimize = window.GetVisualDescendants().OfType<Button>().Single(b =>
            b.IsEffectivelyVisible && AutomationProperties.GetName(b) == PCLCS.LauncherText.Get("最小化"));
        minimize.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(window.WindowState == WindowState.Minimized, "minimize after return");
    }

    private static async Task CheckPreviewSwitchGuards(MainWindow window, Workbench vm)
    {
        var host = window.GetVisualDescendants().OfType<WorkspaceHost>().Single().Pages.Worlds;
        using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await host.ShowPreview("Save", "世界地图", token =>
            {
                started.TrySetResult();
                if (!release.Wait(TimeSpan.FromSeconds(20))) throw new TimeoutException("test preview worker");
                token.ThrowIfCancellationRequested();
                throw new InvalidOperationException("preview was not cancelled");
            });
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            vm.OpenWindowsShell!(PCLCS.Applications.ShellKind.Classic);
            Check(window.IsVisible && window.IsEnabled && vm.Toast.Contains("预览") && !window.CanLeaveWorkbench,
                "switch accepted a live preview");
            Check(host.BackFromWorldPreview() && !host.InWorldPreview, "could not leave test preview");
            vm.OpenWindowsShell!(PCLCS.Applications.ShellKind.Classic);
            Check(window.IsVisible && window.IsEnabled && vm.Toast.Contains("释放") && !window.CanLeaveWorkbench,
                "switch accepted a draining preview");
        }
        finally { release.Set(); }
        await Until(() => window.CanLeaveWorkbench, "release cancelled preview worker");
    }

    private static async Task CheckLateDialog(MainWindow window, Workbench vm, string profile, Action choose)
    {
        bool hidden = false;
        void Watch(object? sender, Avalonia.AvaloniaPropertyChangedEventArgs args)
        {
            if (args.Property == Avalonia.Visual.IsVisibleProperty && !window.IsVisible) hidden = true;
        }
        window.PropertyChanged += Watch;
        try
        {
            foreach (var scenario in new[] { "before", "recalled", "both" })
            {
                using var cancel = new CancellationTokenSource();
                var editor = new TextBox { Text = "未提交的名称" };
                if (scenario != "before") choose();
                var dialog = window.ShowPanelAsync("重命名", editor, "确定", focus: editor, cancellation: cancel.Token);
                Check(!dialog.IsCompleted && !window.CanLeaveWorkbench, "in-shell dialog did not block a switch");
                if (scenario == "before")
                {
                    vm.OpenWindowsShell!(PCLCS.Applications.ShellKind.Classic);
                    Check(window.IsEnabled && vm.Toast.Contains("对话"), "opened WPF with a pending dialog");
                }
                else
                {
                    await Until(() => File.Exists(Path.Combine(profile, scenario + ".txt")) && window.IsEnabled,
                        "late decision " + scenario);
                    await Until(() => editor.IsFocused, "return focus to pending dialog");
                }
                Check(!hidden && !dialog.IsCompleted && editor.Text == "未提交的名称", "lost the pending edit");
                cancel.Cancel();
                Check(!await dialog.WaitAsync(TimeSpan.FromSeconds(5)), "accepted a cancelled dialog");
                if (scenario == "both")
                {
                    choose();
                    Check(vm.Toast.Contains("WPF 窗口") && window.IsEnabled, "duplicate request with two pending decisions");
                    window.WindowState = WindowState.Minimized;
                    File.WriteAllText(Path.Combine(profile, "resolved.txt"), "");
                    await Until(() => window.WindowState == WindowState.Normal, "restore minimized source on manual return");
                    MinimizeWorkbench(window);
                    await Task.Delay(400);
                    Check(window.WindowState == WindowState.Minimized, "a stale workbench restore undid the new minimize");
                    await Until(() => File.Exists(Path.Combine(profile, "returned.txt")), "return after both decisions");
                    window.ShowFromHost();
                }
                await Until(() => window.CanLeaveWorkbench && window.IsActive, "dialog dismissal " + scenario);
            }
        }
        finally { window.PropertyChanged -= Watch; }
        Console.WriteLine("PASS inline and late dialogs, simultaneous decisions, active and draining previews");
    }
}

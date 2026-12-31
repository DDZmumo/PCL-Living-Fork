// SPDX-License-Identifier: MPL-2.0
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PCLLF.Modern;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    private static async Task CheckWorkbenchSwitch(MainWindow window, Workbench vm, string profile)
    {
        Check(vm.OpenWindowsShell != null, "Windows preview hook was not installed");
        vm.Data.Motion = false;
        Check(vm.Page == Route.Appearance, "preview shortcut did not open the style picker");
        Button? Tile(string kind) => window.GetVisualDescendants().OfType<Button>()
            .SingleOrDefault(b => b.IsEffectivelyVisible && AutomationProperties.GetAutomationId(b) == "Workbench." + kind);
        await Until(() => Tile("Classic") is { Bounds.Width: > 0 } && window.CanLeaveWorkbench, "open workbench picker");
        async Task CheckFocus(string kind, string step)
        {
            var tile = Tile(kind)!;
            await Until(() => window.IsActive && tile.IsFocused, "restore focus after " + step);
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
        var receipt = Path.Combine(profile, "workbench-test.txt");
        for (var i = 0; i <= 20; ++i)
        {
            var kind = i % 2 == 0 ? "Classic" : "Modern";
            Check(Tile(kind)!.Focus(NavigationMethod.Tab), "cannot focus the selected style");
            Choose(kind);
            Choose(kind);
            await Until(() => !window.IsVisible, "WPF activation " + i + " / " + vm.Toast);
            await Until(() => window.IsVisible && window.IsEnabled && window.CanLeaveWorkbench, "Avalonia restoration " + i);
            await CheckFocus(kind, "return " + i);
            Check(!(vm.ToastVisible && vm.Toast.StartsWith("正在打开")), "kept the pending notice");
            Check(vm.Page == Route.Appearance && vm.Selected?.Id == "1.21.1", "preview state lost");
            var lines = File.ReadAllLines(receipt);
            Check(lines.Length == i + 1 && lines[^1].EndsWith(" " + kind) &&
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
    }
}

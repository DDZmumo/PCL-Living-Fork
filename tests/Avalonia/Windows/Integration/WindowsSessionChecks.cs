// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PCLCS;
using PCLCS.Startup;
using PCLLF.Modern;
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    private static async Task CheckProfileSessionAsync(MainWindow window, Workbench vm)
    {
        if (!OperatingSystem.IsWindows()) return;
        const string scriptHost = @"C:\LF 测试\PCLLF.Desktop.Windows.exe";
        var ticket = "LF1-D-" + new string('A', 64);
        var script = new PCLLF.Host.Windows.WindowsLaunchScript().Render(scriptHost, ticket);
        Check(script.Contains($"\"{scriptHost}\" --launch-script {ticket}\r\n") &&
            script.Contains("DisableDelayedExpansion") && !script.Contains("%*") &&
            !script.Contains("accessToken") && !script.Contains("java.exe"), "batch contains only apphost and ticket");
        var config = PCLLF.Desktop.Platform.DesktopPaths.Config;
        var vault = vm.Services.Credentials ?? throw new InvalidOperationException("missing DPAPI");
        const string sample = "fixture-private-value";
        await vault.SaveAsync(CredentialKind.Microsoft, "fixture", sample, default);
        var file = Directory.EnumerateFiles(Path.Combine(config, "credentials"), "*.bin").Single();
        Check(!System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(file)).Contains(sample) &&
            await vault.ReadAsync(CredentialKind.Microsoft, "fixture", default) == sample &&
            await vault.ReadAsync(CredentialKind.Agent, "fixture", default) == null, "DPAPI roundtrip, no plaintext, purpose isolation");
        await vault.RemoveAsync(CredentialKind.Microsoft, "fixture", default);
        Check(!File.Exists(file), "removed protected fixture");
        var start = LauncherRestartCommand.Create(Environment.ProcessPath, typeof(Program).Assembly.Location);
        Check(!start.UseShellExecute && start.ArgumentList[^1] == "--wait" &&
            start.ArgumentList.Count is 1 or 2, "restart does not replay arbitrary command arguments");
        var original = (vm.Page, vm.Data.Language, vm.Data.Motion, vm.RestartLauncher);
        var exe = Path.Combine(AppContext.BaseDirectory, "PCLLF.Desktop.Windows.exe");
        Check(File.Exists(exe) && vm.RestartLauncher != null, "actual Windows session integration");
        using var scope = new PCLLF.Host.Windows.WindowsSession(config + "-unrelated", false);
        Check(!scope.Secondary, "a distinct preview profile still owns its own session");
        Check(PCLLF.Host.Windows.WindowsSession.Enter([PCLLF.Host.Windows.MediaVideoWorker.Command]) == null,
            "the wallpaper worker must not claim the desktop lease");
        try
        {
            vm.Data.Motion = false;
            var before = vm.Page;
            window.WindowState = WindowState.Minimized;
            await Until(() => window.WindowState == WindowState.Minimized, "minimize primary preview");
            var other = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory };
            // The secondary request is activation only and cannot apply an arbitrary command.
            other.ArgumentList.Add("--ignored-option");
            using (var child = Process.Start(other)!)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                try { await child.WaitForExitAsync(timeout.Token); }
                finally { if (!child.HasExited) child.CloseMainWindow(); }
                Check(child.ExitCode == 2, "secondary activation owns no launcher session");
            }
            await Until(() => window.WindowState != WindowState.Minimized && window.IsVisible, "activation restores existing window");
            Check(vm.Page == before, "activation keeps current selection and editor");
            int started = 0;
            vm.RestartLauncher = () => { started++; throw new InvalidOperationException("fixture start failure"); };
            vm.Go(Route.Language);
            T? Part<T>(string id) where T : Control => window.GetVisualDescendants().OfType<T>()
                .FirstOrDefault(c => AutomationProperties.GetAutomationId(c) == id);
            await Until(() => Part<ComboBox>("Language.Picker")?.IsLoaded == true, "language selector loaded");
            var picker = Part<ComboBox>("Language.Picker")!;
            int index = picker.SelectedIndex;
            picker.SelectedIndex = 1 - index;
            await Until(() => window.GetVisualDescendants().OfType<Border>().Any(b =>
                b.IsEffectivelyVisible && b.Classes.Contains("messageCard")), "show single language decision");
            var message = window.GetVisualDescendants().OfType<Border>().Single(b => b.IsEffectivelyVisible && b.Classes.Contains("messageCard"));
            var later = message.GetVisualDescendants().OfType<Button>()
                .Single(b => Equals(b.Content, LauncherText.Get("稍后重启", vm.Data.Language)));
            later.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => Part<Button>("Language.Restart") is { IsEffectivelyVisible: true } &&
                TopLevel.GetTopLevel(message) == null &&
                !window.GetVisualDescendants().OfType<Border>().Any(b => b.IsEffectivelyVisible && b.Classes.Contains("messageCard")),
                "postpone restart and retain the inline action");
            Check(started == 0 && vm.Data.Language != original.Language, "dismissal does not start another process");
            var active = vm.Working;
            vm.Working = true;
            await window.RestartIfIdleAsync(vm, () => true);
            vm.Working = active;
            Check(started == 0, "active work vetoes restart");
            await window.RestartIfIdleAsync(vm, () => false);
            Check(started == 0, "obsolete language request vetoes restart");
            await window.RestartIfIdleAsync(vm, () => true);
            Check(started == 1 && window.IsVisible && window.IsHitTestVisible, "failed restart leaves the window usable");
            picker.SelectedIndex = index;
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            Check(!Part<Button>("Language.Restart")!.IsVisible && vm.Data.Language == original.Language, "revert language selection");
            Console.WriteLine("PASS Windows process activation, separate profile, worker, defer language, busy veto and restart rollback");
        }
        finally
        {
            (vm.Data.Language, vm.Data.Motion, vm.RestartLauncher) =
                (original.Language, original.Motion, original.RestartLauncher);
            LauncherText.Select(original.Language);
            vm.Go(original.Page);
        }
    }
}

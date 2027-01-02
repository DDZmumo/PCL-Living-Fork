// SPDX-License-Identifier: MPL-2.0
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PCLCS;
using PCLLF.Host.Windows;
using PCLLF.Modern;
using WindowsHost = PCLLF.Host.Windows.Program;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    private static EventWaitHandle? replacementReady;
    private const string Probe = "PCLLF_AVA_RESTART_PROBE";
    private sealed record ExpectedRestart(Guid Token, int Parent, string Language, string Root, string Id, bool Dark, bool Log);

    private static async Task CheckTray(MainWindow window, Workbench vm, WindowsSession session)
    {
        await Until(() => vm.ReadyForRestart, "workspace idle before game handoff");
        var selection = vm.Selected;
        vm.Running = vm.Launching = vm.ProcessActive = true;
        try
        {
            window.Hide();
            Check(session.Tray?.IsVisible != true, "starting game has no tray");
            vm.Launching = false;
            await Until(() => session.Tray?.IsVisible == true, "game ready after hiding owner");
            var tray = session.Tray!;
            var show = (NativeMenuItem)tray.Menu!.Items.Single();
            show.Command!.Execute(null);
            await Until(() => window.IsVisible && !tray.IsVisible, "show from tray menu");
            window.Hide();
            Check(tray.IsVisible, "reuse tray");
            tray.Command!.Execute(null);
            await Until(() => window.IsVisible && !tray.IsVisible, "show from icon");
            window.Hide();
            window.Close();
            await Until(() => window.IsVisible && window.IsHitTestVisible && !tray.IsVisible, "close during game vetoed");
            Check(vm.Selected == selection && !vm.Lifetime.IsCancellationRequested, "veto preserves active instance");
        }
        finally { vm.ProcessActive = vm.Launching = vm.Running = false; }
        Console.WriteLine("PASS Windows tray icon and menu commands, delayed game readiness, hidden close veto");
    }

    private static async Task BeginLanguageRestart(MainWindow window, Workbench vm)
    {
        vm.Go(Route.Language);
        ComboBox? Picker() => window.GetVisualDescendants().OfType<ComboBox>()
            .FirstOrDefault(c => AutomationProperties.GetAutomationId(c) == "Language.Picker" && c.IsLoaded);
        await Until(() => Picker() != null && vm.ReadyForRestart, "restart language picker");
        var picker = Picker()!;
        picker.SelectedIndex = 1 - picker.SelectedIndex;
        Button? Restart() => window.GetVisualDescendants().OfType<Border>()
            .FirstOrDefault(b => b.IsEffectivelyVisible && b.Classes.Contains("messageCard"))?
            .GetVisualDescendants().OfType<Button>().FirstOrDefault(b => Equals(b.Content, LauncherText.Get("立即重启", vm.Data.Language)));
        await Until(() => Restart() != null, "choose immediate restart");
        var expected = new ExpectedRestart(Guid.NewGuid(), Environment.ProcessId, vm.Data.Language, vm.Root, vm.Selected!.Id,
            vm.Dark, vm.ShowLog);
        Check(expected.Language != LauncherText.Active, "language still pending");
        replacementReady = new EventWaitHandle(false, EventResetMode.ManualReset, Probe + expected.Token.ToString("N"),
            new NamedWaitHandleOptions { CurrentSessionOnly = true, CurrentUserOnly = true });
        Environment.SetEnvironmentVariable(Probe, JsonSerializer.Serialize(expected));
        var start = vm.RestartLauncher!;
        vm.RestartLauncher = () => { start(); result = 0; };
        Restart()!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        // Closing the last window can stop the dispatcher before the continuation runs.
        await Until(() => result == 0, "host launched replacement");
    }

    private static int RunReplacement(string[] args)
    {
        var expected = JsonSerializer.Deserialize<ExpectedRestart>(Environment.GetEnvironmentVariable(Probe)!)!;
        using var ready = EventWaitHandle.OpenExisting(Probe + expected.Token.ToString("N"),
            new NamedWaitHandleOptions { CurrentSessionOnly = true, CurrentUserOnly = true });
        Check(expected.Parent != Environment.ProcessId, "new launcher process");
        using (var lease = WindowsSession.Enter(args))
        {
            Check(lease is { Secondary: false }, "replacement acquired profile");
            WindowsHost.Build(lease).AfterSetup(_ => Dispatcher.UIThread.Post(Verify, DispatcherPriority.Background))
                .StartWithClassicDesktopLifetime(args);
        }
        if (result == 0) ready.Set();
        return result;

        async void Verify()
        {
            var lifetime = (IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!;
            try
            {
                await Until(() => lifetime.MainWindow is MainWindow { IsVisible: true, Starting: false,
                    DataContext: Workbench { Scanning: false, Selected: not null } }, "replacement window ready");
                var window = lifetime.MainWindow!;
                var vm = (Workbench)window.DataContext!;
                Check(vm.Selected!.Id == expected.Id && vm.Root == expected.Root && vm.Dark == expected.Dark &&
                    vm.ShowLog == expected.Log, "new process kept root, instance, theme and log setting");
                Check(LauncherText.Active == expected.Language && vm.Data.Language == expected.Language, "active language");
                vm.Go(Route.Language);
                await Until(() => window.GetVisualDescendants().OfType<ComboBox>().Any(c =>
                    AutomationProperties.GetAutomationId(c) == "Language.Picker" && c.IsLoaded &&
                    c.SelectedIndex == (expected.Language == LauncherText.English ? 1 : 0)), "responsive localized picker");
                Snapshot(window, "windows-language-restart");
                result = 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); }
            finally { lifetime.Shutdown(result); }
        }
    }
}

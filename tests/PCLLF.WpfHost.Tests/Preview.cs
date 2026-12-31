// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.IO;
using System.Windows;
using PCLCS.Applications;
using PCLLF.Wpf.Shared;

namespace PCLLF.WpfHost.Tests;

internal static partial class Program {
    // Child of the actual Windows Avalonia tests. Use real WPF windows and
    // the production coordinator with the same offline factories as Check().
    private static async Task CheckPreview(Application app) {
        var root = Environment.GetEnvironmentVariable("PCLLF_PREVIEW_HOME")!;
        Require(Path.IsPathFullyQualified(root) && Directory.Exists(root), "Missing isolated profile");
        var log = Path.Combine(root, "workbench-test.txt");
        var modern = new TestFactory(ShellKind.Modern);
        var classic = new TestFactory(ShellKind.Classic);
        var session = new LauncherSession();
        var host = new WpfShellHost(session, [modern, classic]);
        var initial = Environment.GetEnvironmentVariable("PCLLF_PREVIEW_SHELL") == "classic"
            ? ShellKind.Classic : ShellKind.Modern;
        host.ConnectPreview(initial, Console.In, Console.Out);
        Require(host.Open(app) && host.Current == initial && modern.Prompts == 0, "Wrong first shell");
        for (var i = 0; i <= 20; ++i) {
            var limit = Stopwatch.StartNew();
            while (host.HasPreview && (!app.MainWindow.IsVisible || session.IsSwitching)) {
                if (limit.Elapsed.TotalSeconds > 20) throw new TimeoutException("Missing resume");
                await Task.Delay(20);
            }
            Require(host.HasPreview, "Lost parent");
            await Task.Delay(220);
            var expected = i % 2 == 0 ? ShellKind.Classic : ShellKind.Modern;
            Require(host.Current == expected && app.Windows.Count == 1, "Wrong window after resume");
            var factory = expected == ShellKind.Classic ? classic : modern;
            factory.Blocked = true;
            host.ReturnToPreview();
            Require(app.MainWindow.IsVisible, "Blocked return hid the source");
            factory.Blocked = false;
            File.AppendAllText(log, $"{Environment.ProcessId} {expected}\n");
            if (i == 20) return; // End the peer instead of acknowledging a return.
            host.ReturnToPreview();
            host.ReturnToPreview();
            Require(!app.MainWindow.IsVisible && !await host.SwitchAsync(
                expected == ShellKind.Classic ? ShellKind.Modern : ShellKind.Classic), "Hidden WPF window accepted a switch");
        }
    }
}

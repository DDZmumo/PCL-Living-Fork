// SPDX-License-Identifier: MPL-2.0
using System.IO;
using System.Threading.Channels;
using System.Windows;
using PCLCS.Applications;
using PCLLF.Wpf.Shared;

namespace PCLLF.WpfHost.Tests;

internal static partial class Program {
    private sealed class Replies(TextWriter output) : TextWriter {
        private readonly Channel<string> sent = Channel.CreateUnbounded<string>();
        public override System.Text.Encoding Encoding => output.Encoding;
        public override void WriteLine(string? line) {
            output.WriteLine(line);
            sent.Writer.TryWrite(line ?? "");
        }
        public override void Flush() => output.Flush();
        public async Task Expect(string status) {
            var response = await sent.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(20));
            Require(response == "pcllf-preview:" + status, $"Expected {status}, received {response}");
        }
    }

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
        using var replies = new Replies(Console.Out);
        host.ConnectPreview(initial, Console.In, replies);
        Require(host.Open(app) && host.Current == initial && modern.Prompts == 0, "Wrong first shell");
        await replies.Expect("active");
        if (File.Exists(log)) {
            // The first companion exited while active. Exit this one while parked.
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while (!File.Exists(Path.Combine(root, "return-again.txt"))) await Task.Delay(30, limit.Token);
            File.WriteAllText(Path.Combine(root, "parked-pid.txt"), Environment.ProcessId.ToString());
            host.ReturnToPreview();
            await replies.Expect("parked");
            while (!File.Exists(Path.Combine(root, "exit-parked.txt"))) await Task.Delay(30, limit.Token);
            return;
        }
        var first = app.MainWindow;
        await replies.Expect("parked");
        Require(!first.IsVisible, "A late Avalonia dialog did not recall the idle companion");
        classic.Blocked = true;
        File.WriteAllText(Path.Combine(root, "recalled.txt"), Environment.ProcessId.ToString());
        await replies.Expect("active");
        await replies.Expect("attention");
        Require(first.IsVisible && app.MainWindow == first, "Recall hid a pending WPF decision");
        File.WriteAllText(Path.Combine(root, "both.txt"), "");
        using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20))) {
            while (!File.Exists(Path.Combine(root, "resolved.txt"))) await Task.Delay(30, limit.Token);
        }
        classic.Blocked = false;
        host.ReturnToPreview();
        await replies.Expect("parked");
        File.WriteAllText(Path.Combine(root, "returned.txt"), "");
        for (var i = 0; i <= 20; ++i) {
            await replies.Expect("active");
            Require(host.HasPreview && app.MainWindow.IsVisible && !session.IsSwitching, "Window not ready");
            if (i == 0) {
                app.MainWindow.WindowState = WindowState.Minimized;
                File.WriteAllText(Path.Combine(root, "minimized.txt"), "");
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                while (app.MainWindow.WindowState == WindowState.Minimized) await Task.Delay(30, limit.Token);
                Require(first.IsVisible && app.MainWindow == first, "Secondary activation replaced the WPF window");
                File.WriteAllText(Path.Combine(root, "activated.txt"), "");
            }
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
            await replies.Expect("parked");
            Require(!app.MainWindow.IsVisible && !await host.SwitchAsync(
                expected == ShellKind.Classic ? ShellKind.Modern : ShellKind.Classic), "Hidden WPF window accepted a switch");
            if (i == 0) {
                var original = app.MainWindow;
                classic.Blocked = true;
                await replies.Expect("busy");
                Require(!original.IsVisible && modern.Constructions == 0, "Busy window started a switch");
                classic.Blocked = false;
                // Check after the host has acknowledged the rollback. The native
                // transaction ends before the original window is parked again.
                modern.Problem = Fault.Restore;
                await replies.Expect("rejected");
                Require(host.Current == ShellKind.Classic && app.MainWindow == original &&
                    !original.IsVisible && app.Windows.Count == 1 && modern.PreferenceWrites == 0 && modern.Constructions == 1,
                    "Failed handoff lost the parked window or persisted a preference");
                modern.Problem = Fault.None;
                // A decision arriving on Loaded must not be hidden by rollback.
                modern.OnLoaded = () => classic.Blocked = true;
                await replies.Expect("attention");
                Require(app.MainWindow == original && original.IsVisible && classic.Blocked &&
                    modern.PreferenceWrites == 0, "Lost a decision during WPF activation");
                host.ReturnToPreview();
                Require(original.IsVisible, "Pending decision was hidden");
                await Task.Delay(220);
                modern.OnLoaded = null;
                classic.Blocked = false;
                host.ReturnToPreview();
                await replies.Expect("parked");
            }
        }
    }
}

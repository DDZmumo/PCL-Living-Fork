// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Threading;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;
using PCLCS.Platform;
using PCLLF.Wpf.Shared;

namespace PCLLF.WpfHost.Tests;

internal static partial class Program {
    private static async Task CheckUpdates(Application app) {
        var first = new TestFactory(ShellKind.Modern);
        var second = new TestFactory(ShellKind.Classic);
        var session = new LauncherSession();
        var host = new WpfShellHost(session, [first, second]);
        var timeout = TimeSpan.FromSeconds(5);
        int notes = 0, failures = 0, refreshes = 0, reservations = 0;
        var refreshed = new TaskCompletionSource<ShellKind>(TaskCreationOptions.RunContinuationsAsynchronously);
        foreach (var factory in new[] { first, second }) {
            void CheckOwner() => Require(!session.IsSwitching && session.ActiveShell == factory.Kind && host.Current == factory.Kind,
                "Update notification reached a suspended or retired window.");
            host.RegisterUpdates(factory.Kind, new() {
                Prompt = (_, source, _, _) => { CheckOwner(); return new(LauncherUpdateChoice.Cancel, source); },
                NoUpdate = _ => CheckOwner(),
                Failure = _ => {
                    CheckOwner();
                    Require(session.Updates.BlocksShellSwitch, "Failure dialog had no owner.");
                    Interlocked.Increment(ref failures);
                },
                ReleaseNotes = (_, _, reuse) => {
                    CheckOwner();
                    Require(reuse == (factory.Kind == ShellKind.Modern), "The other module received the old splash view.");
                    Interlocked.Increment(ref notes);
                },
                RefreshIndicator = () => {
                    app.Dispatcher.VerifyAccess();
                    CheckOwner();
                    refreshes++;
                    refreshed.TrySetResult(factory.Kind);
                },
                DeletionActive = () => false,
                DownloadsActive = () => { CheckOwner(); return false; },
                ReserveShutdown = () => {
                    Interlocked.Increment(ref reservations);
                    return new UpdateReservation(() => Interlocked.Decrement(ref reservations));
                }
            });
        }

        Require(host.Open(app), "Update handoff fixture could not open its first window.");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        using var check = session.Updates.TryBeginCheck();
        Require(check != null && !session.Updates.BlocksShellSwitch, "Background check blocked handoff.");
        using (var decision = await session.Updates.BeginDecisionAsync()) {
            host.RequestSwitch(ShellKind.Classic);
            Require(!await host.SwitchAsync(ShellKind.Classic) && first.Notices.Count == 2 &&
                first.Notices.All(text => text == LauncherText.Get(session.Updates.SwitchBlockReason!)) && second.Constructions == 0,
                "Direct and queued switch commands must both explain a pending update decision.");
        }

        foreach (bool commit in new[] { false, true }) {
            first.Problem = commit ? Fault.None : Fault.Save;
            var moving = host.SwitchAsync(ShellKind.Classic);
            Require(session.IsSwitching, "No pending transition for update notices.");
            refreshed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            host.RefreshUpdateIndicator();
            host.RefreshUpdateIndicator();
            var failure = host.ShowUpdateFailureAsync("controlled");
            var showNotes = host.ShowReleaseNotesAsync(new("1.0.0", "local", "fixture", false), true, ShellKind.Modern);
            Require(!failure.IsCompleted && !showNotes.IsCompleted, "Notices escaped the pending transition.");
            Require(await moving == commit, "Unexpected handoff result.");
            await Task.WhenAll(failure, showNotes).WaitAsync(timeout);
            Require(await refreshed.Task.WaitAsync(timeout) == (commit ? ShellKind.Classic : ShellKind.Modern),
                "A deferred update indicator reached the wrong shell.");
            int expected = commit ? 2 : 1;
            Require(failures == expected && notes == expected && refreshes == expected && !session.Updates.BlocksShellSwitch,
                "Duplicate update effects on commit or rollback.");
        }

        // The transfer originates in Classic, but Modern owns the final replacement and receives the only exit.
        var transfer = new LocalUpdateTransfer(() => {
            Require(session.ActiveShell == ShellKind.Modern && session.Updates.IsReplacing && reservations == 2,
                "The helper started before both deletion gates and the new shell were ready.");
            app.Dispatcher.Invoke(() => {
                host.RequestSwitch(ShellKind.Classic);
                Require(first.Notices.Last() == LauncherText.Get(session.Updates.SwitchBlockReason!) && !session.IsSwitching,
                    "The replacement command was not protected.");
            });
        });
        string root = DirectoryBinding.Capture(Directory.CreateTempSubdirectory("pcl-update-switch-").FullName).PhysicalPath;
        try {
            var work = Task.Run(() => session.Updates.DownloadAndUpdate(transfer.Selection(), root, LocalUpdateTransfer.Name,
                transfer, transfer, host.UpdateInstallActions()));
            await transfer.Started.Task.WaitAsync(timeout);
            var moving = host.SwitchAsync(ShellKind.Modern);
            transfer.Continue.TrySetResult();
            Require(await moving, "The transfer blocked a switch.");
            await work.WaitAsync(timeout);
            Require(first.Exits == 1 && second.Exits == 0 && reservations == 0 && !session.Updates.BlocksShellSwitch,
                "Update exit was duplicated, misrouted or leaked the shutdown guard.");
        } finally {
            transfer.Continue.TrySetResult();
            File.Delete(Path.Combine(LauncherRuntimePaths.UpdateFolder(root), LocalUpdateTransfer.Name));
            Directory.Delete(LauncherRuntimePaths.UpdateFolder(root));
            Directory.Delete(LauncherRuntimePaths.DataFolder(root));
            Directory.Delete(root);
        }
        app.MainWindow.Close();
        Console.WriteLine("PASS update handoff during probe and transfer, modal ownership, indicator, rollback and one exit");
    }

    private sealed class UpdateReservation(Action release) : IDisposable {
        public void Dispose() => release();
    }

    // Only the transport and helper are simulated. No network or child process is used.
    private sealed class LocalUpdateTransfer(Action replacing) : ILauncherUpdateTransport, ILauncherUpdateInstaller {
        internal const string Name = "PCL-Living-Fork-2.0.0.exe";
        private const string Prefix = "https://cnb.cool/ddzmumo/PCL-Living-Fork/-/releases/download/v2.0.0/";
        private static readonly byte[] Bytes = "fixture"u8.ToArray();
        private static readonly string Hash = Convert.ToHexStringLower(SHA256.HashData(Bytes));
        internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Continue = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal LauncherUpdateSelection Selection() => new(new JObject {
            ["tag_name"] = "v2.0.0", ["draft"] = false, ["prerelease"] = false,
            ["assets"] = new JArray(
                new JObject { ["name"] = Name, ["size"] = Bytes.Length, ["browser_download_url"] = Prefix + Name },
                new JObject { ["name"] = "SHA256SUMS.txt", ["browser_download_url"] = Prefix + "SHA256SUMS.txt" })
        }, LauncherUpdateSource.Cnb, LauncherUpdateChannel.Stable);
        public JObject ReadJson(string url, CancellationToken token) => throw new IOException("Unexpected metadata.");
        public JArray ReadReleaseList(string url, CancellationToken token) => throw new IOException("Unexpected catalogue.");
        public string ReadText(string url, CancellationToken token) => Hash + "  " + Name;
        public void Log(string message) => Console.WriteLine(message);
        public void Download(LauncherUpdateDownload item, CancellationToken token) {
            Started.TrySetResult();
            Continue.Task.WaitAsync(TimeSpan.FromSeconds(5), token).GetAwaiter().GetResult();
            File.WriteAllBytes(item.Target, Bytes);
        }
        public void ValidateExecutable(string staged, string hash) =>
            Require(hash == Hash && File.ReadAllBytes(staged).SequenceEqual(Bytes), "Unexpected fixture bytes.");
        public void BeginReplacement(string staged, string hash) { ValidateExecutable(staged, hash); replacing(); }
    }
}

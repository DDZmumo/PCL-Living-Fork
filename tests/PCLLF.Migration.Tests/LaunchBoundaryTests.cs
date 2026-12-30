// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.IO.Compression;
using PCLCS;
using PCLCS.Applications;

internal static class LaunchBoundaryTests {
    internal static IEnumerable<(string Name, Action Run)> Cases() {
        yield return ("launch dependency decisions preserve actual choices, cancellation, explicit bypass and retry bounds", Decisions);
        yield return ("read-only dependency service checks real Fabric archives and leaves the selected instance untouched", Dependencies);
        yield return ("owned process runner observes creation, argument boundaries, crash, normal exit and cleanup", ProcessRun);
        foreach (var check in GameHandoffTests.Cases()) yield return check;
    }

    private static void Check(bool result) { if (!result) throw new InvalidOperationException("Launch boundary invariant failed."); }
    private static void Decisions() {
        string? selected = "disable:b";
        var plan = new LegacyLaunchDependencyPlan {
            ReadItemsCount = () => 0, ReadEnablesCount = () => 0, HasDisableOptions = true,
            ReadDisableId = () => selected, RepairIds = ["disable:a", "disable:b"]
        };
        Check(DependencyDecision.FromDialog(0, plan).Action == DependencyAction.Manage);
        Check(DependencyDecision.FromDialog(2, plan).Action == DependencyAction.Cancel);
        Check(DependencyDecision.FromDialog(3, plan).Action == DependencyAction.Continue);
        Check(DependencyDecision.FromDialog(1, null).Action == DependencyAction.Manage);
        var confirmed = DependencyDecision.FromDialog(1, plan);
        Check(confirmed.Action == DependencyAction.Repair && confirmed.Selected.SequenceEqual(["disable:b"]));
        selected = "disable:a";
        Check(!confirmed.Matches(plan));
        selected = null;
        Check(DependencyDecision.FromDialog(1, plan).Action == DependencyAction.NeedsInput);
        selected = "unknown";
        Check(DependencyDecision.FromDialog(1, plan).Action == DependencyAction.NeedsInput);
        Check(DependencyDecision.Required.Action == DependencyAction.NeedsInput);
    }

    private static void Dependencies() {
        var temp = Directory.CreateTempSubdirectory("lf-dependency-");
        try {
            var mods = temp.CreateSubdirectory("mods");
            void Fabric(string id, string depends) {
                using var zip = ZipFile.Open(Path.Combine(mods.FullName, id + ".jar"), ZipArchiveMode.Create);
                using var writer = new StreamWriter(zip.CreateEntry("fabric.mod.json").Open());
                writer.Write(new JObject { ["schemaVersion"] = 1, ["id"] = id, ["version"] = "1.0.0",
                    ["depends"] = JObject.Parse(depends) }.ToString());
            }
            Fabric("example", """{"provider":"*"}""");
            var first = DependencyReview.Inspect(mods.FullName, "fabricloader", "0.16.2", "1.20.1", "17");
            Check(first.NeedsDecision && first.Issues.Any(i => i.Kind == "MissingRequired" && i.Error));
            Fabric("provider", "{}");
            var fixedReport = DependencyReview.Inspect(mods.FullName, "fabricloader", "0.16.2", "1.20.1", "17");
            Check(!fixedReport.NeedsDecision && fixedReport.Mods.Count == 2);
            Check(temp.EnumerateFiles("*", SearchOption.AllDirectories).Count() == 2);
        } finally { temp.Delete(true); }
    }

    private static void ProcessRun() {
        var root = Directory.CreateTempSubdirectory("lf-process-");
        try {
            var dir = root.CreateSubdirectory("game 测试");
            ProcessStartInfo Start(int code, string arg) {
                var start = new ProcessStartInfo(Environment.ProcessPath!) { WorkingDirectory = dir.FullName, UseShellExecute = false };
                if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                    start.ArgumentList.Add(typeof(LaunchBoundaryTests).Assembly.Location);
                start.ArgumentList.Add("--launch-boundary-child");
                start.ArgumentList.Add(code.ToString());
                start.ArgumentList.Add(arg);
                return start;
            }
            var session = new LauncherSession();
            var events = new List<GameProcessSnapshot>();
            session.GameChanged += events.Add;
            foreach (int code in new[] { 0, 25 }) {
                var lifetime = session.TryBeginLaunch(new(root.FullName, dir.FullName))!;
                var result = GameProcessRunner.RunAsync(lifetime, Start(code, "参数 有空格"), default).GetAwaiter().GetResult();
                Check(result.ExitCode == code && !result.Ready && result.ProcessId > 0);
                Check(File.ReadAllText(Path.Combine(dir.FullName, "args")) == "参数 有空格");
                Check(lifetime.Settled.IsCompleted && !session.Instances.IsAnyLocked);
            }
            Check(events.Count == 4 && events[0].ExitCode == null && events[3].ExitCode == 25);
            var cancel = session.TryBeginLaunch(new(root.FullName, dir.FullName))!;
            using var source = new CancellationTokenSource();
            session.GameChanged += value => { if (value.ExitCode == null) source.Cancel(); };
            try {
                GameProcessRunner.RunAsync(cancel, Start(-1, "cancel"), source.Token).GetAwaiter().GetResult();
                throw new Exception("Cancellation not propagated");
            } catch (OperationCanceledException) { Check(cancel.Settled.IsCompleted && session.Games.Count == 0); }
            try {
                var failure = session.TryBeginLaunch(new(root.FullName, dir.FullName))!;
                GameProcessRunner.RunAsync(failure, new ProcessStartInfo(Path.Combine(root.FullName, "missing")) {
                    WorkingDirectory = dir.FullName, UseShellExecute = false
                }, default).GetAwaiter().GetResult();
                throw new Exception("Missing executable accepted.");
            } catch (System.ComponentModel.Win32Exception) { Check(!session.Instances.IsAnyLocked); }
        } finally { root.Delete(true); }
    }
    internal static int Child(int code, string arg) {
        if (arg == GameHandoffTests.ChildMode) return GameHandoffTests.Child(code);
        File.WriteAllText("args", arg);
        if (code < 0) Thread.Sleep(10000);
        return code;
    }
}

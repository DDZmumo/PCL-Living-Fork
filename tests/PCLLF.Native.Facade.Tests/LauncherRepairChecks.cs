// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Text;
using Newtonsoft.Json.Linq;
using PCL;
using PCLCS;
using PCLLF.Agent.Core.Bridges;
using Service = PCL.LauncherRepairService;

namespace PCLLF.Native.Facade.Tests;

internal static class LauncherRepairChecks
{
    private static readonly CancellationToken None = CancellationToken.None;
    internal static void Run(FixtureEnvironment env) {
        using var scope = new EnvironmentHistoryChecks.Scope(env);
        var selected = LauncherApplicationServices.SelectionOwner.Runtime.Instance;
        var priorTemp = ModBase.PathTemp;
        try {
            ModBase.PathTemp = Directory.CreateDirectory(Path.Combine(scope.Root, "temp")).FullName + Path.DirectorySeparatorChar;
            var a = NewInstance(scope.Root, "alpha");
            var b = NewInstance(scope.Root, "beta");
            string mods = Path.Combine(a.PathIndie, "mods");
            string consumer = Path.Combine(mods, "consumer.jar");
            string lib = Path.Combine(mods, "library.jar");
            string off = lib + ".disabled";
            MakeJar(consumer, "consumer", "1.0", ">=2.0");
            MakeJar(off, "mylib", "2.0");
            const string detail = "Same crash in two isolated instances";
            string first = Service.BindReport(a, detail);
            string second = Service.BindReport(b, detail);
            using var session = (Service.Session)Service.ForReport(first)!;
            using var other = (Service.Session)Service.ForReport(second)!;
            Native.Check(session.Snapshot.InstanceName == a.Name && other.Snapshot.InstanceName == b.Name &&
                Service.ForReport(detail) == null && Service.ForReport(new string(first.AsSpan())) == null,
                "Repair authorization leaked across reports with identical text.");
            LauncherApplicationServices.SelectionOwner.Runtime.Instance = a;
            Preview(session);
            Native.Check(session.Snapshot.Changes!.Single().Contains("library.jar.disabled") && File.Exists(off) &&
                !File.Exists(lib) && EnvironmentHistoryChecks.Points(a.PathVersion).Count == 0,
                "The activation proposal changed files or made a restore point before approval.");
            string id = session.Snapshot.PlanId!;
            Wait(session.ApplyAsync("wrong", None));
            Native.Check(session.Snapshot.Stage == RepairStage.Preview && File.Exists(off), "Wrong plan ID was accepted.");
            LauncherApplicationServices.SelectionOwner.Runtime.Instance = b;
            Wait(session.ApplyAsync(id, None));
            Native.Check(session.Snapshot.Stage == RepairStage.Failed && File.Exists(off) &&
                !Directory.EnumerateFiles(Path.Combine(b.PathIndie, "mods")).Any(), "Changed instance was modified.");
            LauncherApplicationServices.SelectionOwner.Runtime.Instance = a;
            // Simulate a live session recorded before this launcher window opened.
            // The fixture process supplies a stable PID and never starts a real game.
            const string journalName = "quickplay-sessions/test-jvm.json";
            using var fixture = System.Diagnostics.Process.GetCurrentProcess();
            void RecordRunningGame() => LocalGameData.WriteJson(journalName, new JObject {
                ["gameFolder"] = a.PathIndie, ["pid"] = fixture.Id, ["started"] = fixture.StartTime.ToUniversalTime().Ticks
            });
            Preview(session);
            RecordRunningGame();
            try {
                Wait(session.ApplyAsync(session.Snapshot.PlanId!, None));
                Native.Check(session.Snapshot.Stage == RepairStage.Failed && File.Exists(off) &&
                    EnvironmentHistoryChecks.Points(a.PathVersion).Count == 0, "A surviving game allowed a repair.");
            } finally { File.Delete(LocalGameData.Address(journalName)); }
            Preview(session);
            ResourceUpdateLocks.SetLocked([off], true);
            try {
                Wait(session.ApplyAsync(session.Snapshot.PlanId!, None));
                Native.Check(session.Snapshot.Stage == RepairStage.Failed && File.Exists(off), "Locked file was enabled.");
            } finally { ResourceUpdateLocks.SetLocked([off], false); }
            Preview(session);
            id = session.Snapshot.PlanId!;
            File.SetLastWriteTimeUtc(consumer, File.GetLastWriteTimeUtc(consumer).AddSeconds(4));
            Wait(session.ApplyAsync(id, None));
            Native.Check(session.Snapshot.Stage == RepairStage.Failed && File.Exists(off), "Stale inventory was approved.");
            Preview(session);
            id = session.Snapshot.PlanId!;
            Wait(session.ApplyAsync(id, None));
            Native.Check(session.Snapshot is { Stage: RepairStage.Verified, CanRetry: true, CanUndo: true } &&
                File.Exists(lib) && !File.Exists(off) && EnvironmentHistoryChecks.Points(a.PathVersion).Count == 1,
                "Activation did not commit once with a restore point: " + session.Snapshot.Message);
            Native.Check((bool?)EnvironmentHistoryChecks.Points(a.PathVersion).Single()["manual"] == false,
                "LivingAgent safety points must count toward automatic retention.");
            string config = Path.Combine(a.PathIndie, "options.txt");
            File.WriteAllText(config, "personal-after");
            RecordRunningGame();
            try {
                Wait(session.UndoAsync(id, None));
                Native.Check(session.Snapshot.CanUndo && File.Exists(lib) && !File.Exists(off),
                    "The repair was undone while its game was running.");
            } finally { File.Delete(LocalGameData.Address(journalName)); }
            var bytes = File.ReadAllBytes(lib);
            File.AppendAllText(lib, "later edit");
            Wait(session.UndoAsync(id, None));
            Native.Check(session.Snapshot.CanUndo && File.Exists(lib) && File.ReadAllText(config) == "personal-after",
                "Undo overwrote a changed mod or personal data.");
            File.WriteAllBytes(lib, bytes);
            Wait(session.UndoAsync(id, None));
            Native.Check(session.Snapshot.Stage == RepairStage.Undone && File.Exists(off) && !File.Exists(lib) &&
                File.ReadAllText(config) == "personal-after", "Exact activation undo failed: " + session.Snapshot.Message);

            // An incompatible active library with exactly one proven local replacement.
            string older = Path.Combine(mods, "old-version.jar");
            MakeJar(older, "mylib", "1.0");
            Preview(session);
            id = session.Snapshot.PlanId!;
            Native.Check(session.Snapshot.Changes!.Any(label => label.Contains("old-version.jar")), "Missing replacement evidence.");
            Wait(session.ApplyAsync(id, None));
            Native.Check(session.Snapshot.Stage == RepairStage.Verified && File.Exists(lib) && !File.Exists(older),
                "Validated local replacement failed: " + session.Snapshot.Message);
            Wait(session.UndoAsync(id, None));
            Native.Check(session.Snapshot.Stage == RepairStage.Undone && File.Exists(off) && File.Exists(older) &&
                !File.Exists(lib), "Replacement undo did not restore both originals.");
            string amb = Path.Combine(mods, "other.jar.disabled");
            MakeJar(amb, "mylib", "2.1");
            Wait(session.PreviewAsync(None));
            Native.Check(session.Snapshot.Stage == RepairStage.Unresolved && !session.Snapshot.CanRetry &&
                session.Snapshot.PlanId == null, "Multiple candidates were treated as certain.");
            CheckStates();
            Console.WriteLine("PASS paired report identity, activation first, surviving JVM, changed instance, stale files, resource lock, verified restore point, swap, selective undo and ambiguous replacement.");
        } finally {
            LauncherApplicationServices.SelectionOwner.Runtime.Instance = selected;
            ModBase.PathTemp = priorTemp;
        }
        env.AssertNoForbiddenIo();
    }

    private static ModMinecraft.McInstance NewInstance(string root, string name) {
        var folder = Path.Combine(root, ".minecraft", "versions", name);
        Directory.CreateDirectory(Path.Combine(folder, "mods"));
        var instance = EnvironmentHistoryChecks.Instance(folder, "1.20.1");
        instance.IsLoaded = true;
        instance.Version.ModLoaderVersions[ModLoaders.Fabric] = "0.16.1";
        return instance;
    }

    private static void Wait(Task work) {
        VisualAssetChecks.Pump(() => work.IsCompleted, "repair task", 10000);
        work.GetAwaiter().GetResult();
    }
    private static void Preview(Service.Session session) {
        Wait(session.PreviewAsync(None));
        Native.Check(session.Snapshot is { Stage: RepairStage.Preview, PlanId.Length: > 0, CanRetry: false },
            $"Expected a local repair preview: {session.Snapshot.Stage}: {session.Snapshot.Message} ({session.Snapshot.Evidence}).");
    }
    private static void MakeJar(string file, string id, string version, string? required = null) {
        using var archive = ZipFile.Open(file, ZipArchiveMode.Create);
        using var writer = new StreamWriter(archive.CreateEntry("fabric.mod.json").Open(), new UTF8Encoding(false));
        var data = new JObject { ["schemaVersion"] = 1, ["id"] = id, ["name"] = id, ["version"] = version };
        if (required != null) data["depends"] = new JObject { ["mylib"] = required };
        writer.Write(data.ToString());
    }
    private sealed class TestJournal : IDisposable {
        public bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }

    private static void CheckStates() {
        var completed = new TaskCompletionSource<Service.Receipt>(TaskCreationOptions.RunContinuationsAsynchronously);
        int runs = 0, launches = 0, undos = 0;
        var journal = new TestJournal();
        using var session = new Service.Session("A", "bound-instance", "bound-game", _ => Task.FromResult(
            new Service.Offer("metadata", "preview", ["lib.jar"], _ => { runs++; return completed.Task; })));
        Preview(session);
        string old = session.Snapshot.PlanId!;
        Preview(session);
        string id = session.Snapshot.PlanId!;
        Wait(session.ApplyAsync(old, None));
        var first = session.ApplyAsync(id, None);
        Wait(session.ApplyAsync(id, None));
        Native.Check(runs == 1 && session.Snapshot.Stage == RepairStage.Applying, "Repeated approval re-entered the plan.");
        completed.SetResult(new(true, "verified", _ => { undos++; return Task.CompletedTask; },
            (_, _) => { launches++; return Task.FromResult(true); }, journal));
        Wait(first);
        session.ConfirmInGame(id);
        Native.Check(launches == 0 && session.Snapshot.Stage == RepairStage.Verified, "A check started or confirmed the game.");
        Wait(session.RelaunchAsync(id, None));
        Wait(session.RelaunchAsync(id, None));
        Native.Check(launches == 1 && session.Snapshot.Stage == RepairStage.ProcessStarted, "Process acceptance retried or claimed success.");
        session.ConfirmInGame(id);
        Native.Check(session.Snapshot.Stage == RepairStage.InGame, "Explicit in-game confirmation was lost.");
        session.ReportFailure(old);
        Native.Check(session.Snapshot.Stage == RepairStage.InGame, "An older process overrode a later plan.");
        session.ReportFailure(id);
        Wait(session.RelaunchAsync(id, None));
        Native.Check(launches == 1 && session.Snapshot is { Stage: RepairStage.Failed, CanRetry: false, CanUndo: true },
            "A new crash triggered another launch.");
        Wait(session.UndoAsync(id, None));
        Wait(session.UndoAsync(id, None));
        Native.Check(undos == 1 && journal.Disposed, "Undo was lost or replayed.");
    }
}

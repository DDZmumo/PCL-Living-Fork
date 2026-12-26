// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using System.Text;
using PCLCS;
using Transaction = PCLCS.PackUpdateEngine<PackDependencyPolicyTests.PackFile, PackDependencyPolicyTests.Pack,
    PackDependencyPolicyTests.PackChange, PackDependencyPolicyTests.PackPlan, object>;

internal static class DependencyRepairJournalTests {
    internal static IEnumerable<(string Name, Action Run)> Cases() {
        yield return ("repair undo restores only approved activation, install and replacement paths", RoundTrip);
        yield return ("repair undo refuses stale previews, altered backups and subsequent edits", StaleFiles);
        yield return ("repair undo retries a failed real transaction and serializes concurrent requests", Retry);
        yield return ("repair undo respects cancellation, disposal and private staging ownership", Lifetime);
        yield return ("repair journal rejects untrusted names, invalid digests and redirected directories", Boundaries);
    }

    private static void RoundTrip() {
        using var f = new Fixture();
        f.Write("lib.jar.disabled", "lib");
        f.Write("old.jar", "v1");
        f.Write("same.jar", "first");
        var changes = new DependencyRepairChange[] {
            new("lib.jar.disabled", Hash("lib"), null), new("lib.jar", null, Hash("lib")),
            new("api.jar", null, Hash("api")), new("old.jar", Hash("v1"), null),
            new("new.jar", null, Hash("v2")), new("same.jar", Hash("first"), Hash("last"))
        };
        using var journal = f.Prepare(changes);
        changes[0] = new("other.jar", null, Hash("unrelated"));
        Throws<InvalidOperationException>(() => journal.Undo(f.Apply, default));
        journal.VerifyBefore(default);
        File.Move(f.Mod("lib.jar.disabled"), f.Mod("lib.jar"));
        f.Write("api.jar", "api");
        File.Delete(f.Mod("old.jar"));
        f.Write("new.jar", "v2");
        f.Write("same.jar", "last");
        journal.Seal(default);
        var config = Path.Combine(f.Game, "config", "my-options.json");
        Directory.CreateDirectory(Path.GetDirectoryName(config)!);
        File.WriteAllText(config, "user settings");
        f.Write("other.jar", "unrelated");
        journal.Undo((operations, token) => {
            Require(operations.Count == 6 && operations.All(op => Path.GetDirectoryName(op.Item1) == f.Mods &&
                op.Item3 == FileTaskProgress.Digest(op.Item1, token, null)), "Unexpected undo target or expected digest.");
            f.Apply(operations, token);
        }, default);
        Require(f.Calls == 1 && f.Read("lib.jar.disabled") == "lib" && !File.Exists(f.Mod("lib.jar")) &&
            !File.Exists(f.Mod("api.jar")) && !File.Exists(f.Mod("new.jar")) && f.Read("old.jar") == "v1" &&
            f.Read("same.jar") == "first" && f.Read("other.jar") == "unrelated" && File.ReadAllText(config) == "user settings",
            "Undo did not restore exactly the approved file set.");
        Throws<InvalidOperationException>(() => journal.Undo(f.Apply, default));
    }

    private static void StaleFiles() {
        using var f = new Fixture();
        f.Write("prior.jar", "before");
        using var journal = f.Prepare(new("prior.jar", Hash("before"), null), new("api.jar", null, Hash("after")));
        f.Write("prior.jar", "edited");
        Throws<IOException>(() => journal.VerifyBefore(default));
        File.Delete(f.Mod("prior.jar"));
        f.Write("api.jar", "other");
        Throws<IOException>(() => journal.Seal(default));
        Throws<InvalidOperationException>(() => journal.Undo(f.Apply, default));
        f.Write("api.jar", "after");
        journal.Seal(default);
        var stamp = File.GetLastWriteTimeUtc(f.Mod("api.jar"));
        f.Write("api.jar", "later");
        File.SetLastWriteTimeUtc(f.Mod("api.jar"), stamp);
        Throws<IOException>(() => journal.Undo(f.Apply, default));
        Require(f.Read("api.jar") == "later", "A subsequent edit was overwritten.");
        f.Write("api.jar", "after");
        f.Write("prior.jar", "personal");
        Throws<IOException>(() => journal.Undo(f.Apply, default));
        Require(f.Read("prior.jar") == "personal", "A recreated file was replaced.");
        File.Delete(f.Mod("prior.jar"));
        var backup = Directory.GetFiles(f.Storage, "*.bak", SearchOption.AllDirectories).Single();
        File.WriteAllText(backup, "tampered");
        Throws<IOException>(() => journal.Undo(f.Apply, default));
        Require(f.Calls == 0, "A stale or untrusted repair reached the transaction.");
    }

    private static void Retry() {
        using var f = new Fixture();
        f.Write("a.jar.old", "A");
        using var journal = f.Prepare(new("a.jar.old", Hash("A"), null), new("a.jar", null, Hash("A")));
        File.Move(f.Mod("a.jar.old"), f.Mod("a.jar"));
        journal.Seal(default);
        f.BeforeApply = index => { if (index == 1) throw new IOException("Injected transaction failure."); };
        Throws<IOException>(() => journal.Undo(f.Apply, default));
        Require(!File.Exists(f.Mod("a.jar.old")) && f.Read("a.jar") == "A" && f.Calls == 1, "Failed transaction was not rolled back.");
        f.BeforeApply = null;
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var task = Task.Run(() => journal.Undo((operations, token) => {
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            f.Apply(operations, token);
        }, default));
        try {
            Require(entered.Wait(TimeSpan.FromSeconds(10)), "The retry never entered the transaction.");
            Throws<InvalidOperationException>(() => journal.Undo(f.Apply, default));
        } finally {
            release.Set();
            task.GetAwaiter().GetResult();
        }
        Require(f.Calls == 2 && f.Read("a.jar.old") == "A" && !File.Exists(f.Mod("a.jar")), "Concurrent undo ran twice or lost the backup.");
    }

    private static void Lifetime() {
        using var f = new Fixture();
        f.Write("api.jar", "old");
        var change = new DependencyRepairChange("api.jar", Hash("old"), Hash("new"));
        var canceled = new CancellationToken(true);
        Throws<OperationCanceledException>(() => DependencyRepairJournal.Prepare(f.Mods, f.Storage, [change], canceled));
        using var journal = f.Prepare(change);
        Throws<OperationCanceledException>(() => journal.VerifyBefore(canceled));
        f.Write("api.jar", "new");
        Throws<OperationCanceledException>(() => journal.Seal(canceled));
        journal.Seal(default);
        Throws<OperationCanceledException>(() => journal.Undo(f.Apply, canceled));
        Throws<IOException>(() => journal.Undo((ops, _) => {
            File.Delete(ops.Single().Item2!);
            throw new IOException("Simulated consumed restore file.");
        }, default));
        var unrelated = Path.Combine(f.Storage, "keep.txt");
        File.WriteAllText(unrelated, "not owned");
        journal.Undo((ops, token) => {
            journal.Dispose();
            f.Apply(ops, token);
        }, default);
        journal.Dispose();
        Throws<ObjectDisposedException>(() => journal.Undo(f.Apply, default));
        Require(f.Calls == 1 && f.Read("api.jar") == "old" && Directory.GetFileSystemEntries(f.Storage).Single() == unrelated,
            "Cancellation or disposal consumed the backup or deleted another owner's file.");
    }

    private static void Boundaries() {
        using var f = new Fixture();
        var addition = new DependencyRepairChange("api.jar", null, Hash("api"));
        foreach (var leaf in new[] { "../outside.jar", @"..\outside.jar", "nested/file.jar", @"nested\file.jar",
            "options.txt", "name.jar:stream.jar", "foo.disabled", "foo.jar.disabled.old", "NUL.jar", ".jar", f.Mod("other.jar") })
            Throws<IOException>(() => f.Prepare(addition with { FileName = leaf }));
        Throws<IOException>(() => f.Prepare(addition, addition with { FileName = "API.JAR" }));
        Throws<IOException>(() => f.Prepare(addition with { AfterSha1 = null }));
        Throws<IOException>(() => f.Prepare(addition with { AfterSha1 = new string('x', 40) }));
        Throws<IOException>(() => f.Prepare(addition with { AfterSha1 = "sha1:" + Hash("api") }));
        Throws<IOException>(() => DependencyRepairJournal.Prepare(f.Mods, f.Mod("scratch"), [addition], default));
        Throws<IOException>(() => DependencyRepairJournal.Prepare(f.Game, f.Storage, [addition], default));
        Directory.CreateDirectory(f.Mod("api.jar"));
        Throws<IOException>(() => f.Prepare(addition));
        Directory.Delete(f.Mod("api.jar"));
        using var journal = f.Prepare(addition);
        f.Write("api.jar", "api");
        journal.Seal(default);
        var original = Path.Combine(f.Game, "original");
        Directory.Move(f.Mods, original);
        MmcInstancePathsTests.CreateDirectoryLink(f.Mods, original);
        try {
            Throws<IOException>(() => journal.Undo(f.Apply, default));
            Throws<IOException>(() => f.Prepare(addition with { BeforeSha1 = Hash("api"), AfterSha1 = null }));
            Require(f.Calls == 0 && f.Read("api.jar") == "api", "A linked destination was modified.");
        } finally { Directory.Delete(f.Mods); }
    }

    private static string Hash(string text) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(text)));
    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static void Throws<T>(Action action) where T : Exception {
        try { action(); } catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }
    private sealed class Fixture : IDisposable {
        private readonly string root = Directory.CreateTempSubdirectory("PCLLF-Repair-").FullName;
        internal string Game => Path.Combine(root, "game");
        internal string Mods => Path.Combine(Game, "mods");
        internal string Storage => Path.Combine(root, "private");
        internal Action<int>? BeforeApply;
        internal int Calls;
        internal Fixture() => Directory.CreateDirectory(Mods);
        internal string Mod(string file) => Path.Combine(Mods, file);
        internal string Read(string name) => File.ReadAllText(Mod(name));
        internal void Write(string name, string value) => File.WriteAllText(Mod(name), value);
        internal DependencyRepairJournal Prepare(params DependencyRepairChange[] changes) =>
            DependencyRepairJournal.Prepare(Mods, Storage, changes, default);
        internal void Apply(List<Tuple<string, string?, string?>> operations, CancellationToken token) {
            Calls++;
            var engine = new Transaction(new() {
                CreateFile = () => new(), CreatePackage = () => new(), CreateChange = () => new(), CreatePlan = () => new(),
                EnsureWithin = (parent, path) => Require(Path.GetFullPath(path).StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
                    "Fixture path escaped the test root."),
                AtomicWrite = File.WriteAllBytes
            });
            engine.ApplyTransaction(Game, Game, operations, token, BeforeApply);
        }
        public void Dispose() => Directory.Delete(root, true);
    }
}

// SPDX-License-Identifier: MPL-2.0
using PCLCS;
using PCLCS.Applications;

internal static class WorkspaceBackupTests {
    internal static IEnumerable<(string Name, Action Run)> Cases() {
        yield return ("headless shared saves use one history and lease while an isolated instance remains independent", Shared);
        yield return ("headless backup commands reject switches of isolation and newly managed versions", ChangedSelection);
        foreach (var folder in new[] { "versions/测试 A", "versions/测试 A/saves", "backup-store", "backup-store/world-backups" })
            yield return ("headless backup commands reject a rebuilt " + folder, () => Rebuilt(folder));
        yield return ("world restore refuses a replacement even with identical level bytes", ReplacedWorld);
        yield return ("world restore rolls back if isolation changes after moving the old directory", SwitchDuringRestore);
        yield return ("backup workers hold exact reservations through cancellation and a failing taskbar callback", WorkerFailure);
        if (OperatingSystem.IsLinux())
            yield return ("distinct Linux version directories differing only in case own separate operations and histories", CaseSensitive);
    }

    private static void Shared() {
        using var f = new Fixture();
        var a = f.Instance("甲", false);
        var b = f.Instance("乙", false);
        var other = f.Instance("测试 A", true);
        string shared = f.Put("saves/世界 一/level.dat", "shared");
        f.Put("versions/测试 A/saves/世界 一/level.dat", "private");
        var first = a.Capture("世界 一");
        Equal(first.Id, b.History().Single().Id);
        Equal(0, other.History().Count);
        using (var launch = f.Session.Instances.TryReserve(InstanceOperation.Launch, f.PathOf("versions/乙"), f.Root)) {
            Check(launch != null);
            Throws<IOException>(() => a.Capture("世界 一"));
            Throws<IOException>(() => a.Restore(first.Id));
            Check(!f.Session.Instances.IsLocked(f.PathOf("versions/甲")));
            Equal("世界 一", other.Capture("世界 一").World);
            Equal(first.Id, a.History().Single().Id);
        }
        File.WriteAllText(shared, "new");
        var restored = b.Restore(first.Id);
        Equal("shared", File.ReadAllText(shared));
        Check(restored.Undo != null);
        a.Restore(restored.Undo!);
        Equal("new", File.ReadAllText(shared));
        Throws<IOException>(() => other.Restore(first.Id));
        Throws<OperationCanceledException>(() => a.Restore(first.Id, new CancellationToken(true)));
        Check(!f.Session.Instances.IsAnyLocked);
        Equal("private", File.ReadAllText(f.PathOf("versions/测试 A/saves/世界 一/level.dat")));
    }

    private static void ChangedSelection() {
        using var f = new Fixture();
        var service = f.Instance("测试 A", true);
        string old = f.Put("versions/测试 A/saves/世界 一/level.dat", "private");
        string shared = f.Put("saves/世界 一/level.dat", "shared");
        var point = service.Capture("世界 一");
        File.WriteAllText(old, "current");
        var next = f.Instance("测试 A", false);
        RejectCommands(f, service, point.Id);
        Equal(0, next.History().Count);
        Equal("current", File.ReadAllText(old));
        Equal("shared", File.ReadAllText(shared));
        f.Put("versions/测试 A/PCL/Setup.ini", "VersionArgumentIndie:2");
        RejectCommands(f, next, point.Id);
        var legacy = new WorkspaceBackups(f.Session, f.Workspace, "测试 A");
        Equal(new WorkspaceBackups(f.Session, f.Workspace).Capture("世界 一").Id, legacy.History().Single().Id);
        f.Put("versions/测试 A/PCL/Setup.ini", "VersionArgumentIndieV2:Broken");
        Throws<IOException>(() => new WorkspaceBackups(f.Session, f.Workspace, "测试 A"));
        f.Put("versions/测试 A/PCL/Setup.ini", "VersionArgumentIndieV2:True");
        Directory.CreateDirectory(f.PathOf("versions/测试 A/PCL/MmcSource"));
        Throws<InvalidOperationException>(() => service.Capture("世界 一"));
        Check(!f.Session.Instances.IsAnyLocked);
    }

    private static void Rebuilt(string folder) {
        using var f = new Fixture();
        var service = f.Instance("测试 A", true);
        f.Put("versions/测试 A/saves/世界 一/level.dat", "original");
        var point = service.Capture("世界 一");
        string path = f.PathOf(folder);
        Directory.Move(path, path + ".retired");
        Directory.CreateDirectory(path);
        if (folder.StartsWith("versions/", StringComparison.Ordinal)) {
            f.Put("versions/测试 A/PCL/Setup.ini", "VersionArgumentIndieV2:True");
            f.Put("versions/测试 A/saves/世界 一/level.dat", "replacement");
        }
        RejectCommands(f, service, point.Id);
        if (folder.StartsWith("versions/", StringComparison.Ordinal))
            Equal("replacement", File.ReadAllText(f.PathOf("versions/测试 A/saves/世界 一/level.dat")));
        else Check(!Directory.EnumerateFileSystemEntries(path).Any());
    }

    private static void RejectCommands(Fixture f, WorkspaceBackups service, string point) {
        Throws<IOException>(() => service.History());
        Throws<IOException>(() => service.Capture("世界 一"));
        Throws<IOException>(() => service.Restore(point));
        Check(!f.Session.Instances.IsAnyLocked);
    }

    private static void ReplacedWorld() {
        using var f = new Fixture();
        var service = f.Instance("测试 A", true);
        string file = f.Put("versions/测试 A/saves/世界 一/level.dat", "original");
        var point = service.Capture("世界 一");
        File.WriteAllText(file, "new");
        string directory = Path.GetDirectoryName(file)!;
        var engine = f.Engine();
        string game = f.PathOf("versions/测试 A");
        Throws<IOException>(() => engine.Restore(game, point.Id, 0, default, phase => {
            if (phase != 0) return;
            Directory.Move(directory, directory + ".original");
            Directory.CreateDirectory(directory);
            File.WriteAllText(file, "new");
        }));
        Equal("new", File.ReadAllText(file));
        Equal("new", File.ReadAllText(Path.Combine(directory + ".original", "level.dat")));
        Check(!engine.HasPendingRecovery(game) && engine.BusyCount == 0);
    }

    private static void SwitchDuringRestore() {
        using var f = new Fixture();
        var service = f.Instance("测试 A", true);
        string file = f.Put("versions/测试 A/saves/世界 一/level.dat", "original");
        var point = service.Capture("世界 一");
        File.WriteAllText(file, "new");
        var engine = f.Engine();
        string game = f.PathOf("versions/测试 A");
        bool moved = false;
        Throws<IOException>(() => engine.RestoreWithProgress(game, point.Id, 0, default, null, phase => {
            if (phase != 1) return;
            moved = !File.Exists(file);
            f.Put("versions/测试 A/PCL/Setup.ini", "VersionArgumentIndieV2:False");
        }, validateRequest: () => service.History()));
        Check(moved && !engine.HasPendingRecovery(game) && engine.BusyCount == 0);
        Equal("new", File.ReadAllText(file));
        Check(!Directory.EnumerateDirectories(Path.Combine(game, "saves"), ".pcl-world-*").Any());
    }

    private static void WorkerFailure() {
        using var f = new Fixture();
        using ManualResetEventSlim entered = new(), release = new(), finished = new();
        var work = new EnvironmentHistoryWork { Execute = (_, _) => {
            try { throw new IOException("commit"); }
            finally { entered.Set(); Check(release.Wait(5000)); }
        } };
        var worker = new RedoableWorker(() => work.Execute(default, _ => { }));
        int acquired = 0, released = 0, changed = 0;
        try {
            Throws<IOException>(() => f.Session.Backups.Start(work, InstanceOperation.Restore, [f.Root],
                () => acquired++, () => released++, () => { changed++; finished.Set(); }, () => {
                    Check(work.TryStart(worker));
                    Check(!work.TryStart(worker));
                    throw new IOException("taskbar publication");
                }));
            Check(entered.Wait(5000));
            worker.Cancel();
            worker.Cancel();
            Check(f.Session.Instances.ActiveWorkers.Contains(worker));
            Check(f.Session.Instances.BlocksNavigation(f.Root));
            Check(f.Session.Backups.TryBeginChange() == null);
        } finally { release.Set(); }
        Check(finished.Wait(5000));
        Equal(1, acquired);
        Equal(1, released);
        Check(!f.Session.Instances.IsAnyLocked);
        using var next = f.Session.Instances.TryReserve(InstanceOperation.Install, f.Root);
        work.Stopped();
        Throws<InvalidOperationException>(() => work.Execute(default, _ => { }));
        Equal(1, changed);
        Check(next != null && f.Session.Instances.IsLocked(f.Root));
    }

    private static void CaseSensitive() {
        using var f = new Fixture();
        var a = f.Instance("abc", true);
        var b = f.Instance("ABC", true);
        f.Put("versions/ABC/saves/世界 一/level.dat", "A");
        using var held = f.Session.Instances.TryReserve(InstanceOperation.Install, f.PathOf("versions/abc"));
        Check(held != null);
        b.Capture("世界 一");
        Equal(0, a.History().Count);
        var history = new EnvironmentHistoryEngine<string>(new(), new() { DataRoot = () => f.Root, Hash = LocalGameDataStore.Hash });
        Check(history.Store(f.PathOf("versions/abc")) != history.Store(f.PathOf("versions/ABC")));
    }

    private static void Check(bool condition) { if (!condition) throw new InvalidOperationException("Backup contract violated."); }
    private static void Equal<T>(T expected, T actual) {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"Expected {expected}, got {actual}.");
    }
    private static void Throws<T>(Action work) where T : Exception {
        try { work(); } catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    private sealed class Fixture : IDisposable {
        private readonly DirectoryInfo temporary = Directory.CreateTempSubdirectory("PCLLF-WorkspaceBackups-");
        internal string Root => Workspace.Root;
        internal readonly LauncherWorkspace Workspace;
        internal readonly LauncherSession Session = new();
        internal Fixture() => Workspace = LauncherWorkspace.Create(temporary.FullName);
        internal string PathOf(string relative) => Workspace.Resolve(relative.Split('/'));
        internal string Put(string relative, string value) {
            var file = PathOf(relative);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, value);
            return file;
        }
        internal WorkspaceBackups Instance(string name, bool isolated) {
            Put($"versions/{name}/{name}.json", "{}");
            Put($"versions/{name}/PCL/Setup.ini", $"VersionArgumentIndieV2:{isolated}");
            return new(Session, Workspace, name);
        }
        internal WorldBackupEngine<string> Engine() => new(new() {
            CaseSensitivePaths = !OperatingSystem.IsWindows(),
            RemoveExtendedPrefix = PathUtils.RemoveExtendedPrefix,
            ProfileAddress = name => PathOf("backup-store/" + name),
            GameFolder = path => path, VersionPath = path => path,
            Retention = _ => 0, AutoEnabled = _ => false,
            Watchers = () => [], UiBusy = () => false, Dispatch = work => work(), NotifyChanged = () => { },
            WorldLabel = Path.GetFileName, FormatSize = length => length.ToString(), Warn = (_, _) => { }
        });
        public void Dispose() {
            Workspace.Validate();
            temporary.Delete(true);
        }
    }
}

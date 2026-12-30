// SPDX-License-Identifier: MPL-2.0
using PCLCS;
using PCLCS.Applications;

internal static class SessionSelectionTests {
    internal static IEnumerable<(string Name, Action Run)> Cases() {
        yield return ("live catalog preserves local model identity and ignores a late scan after selection", SessionCatalogTests.Publication);
        yield return ("selection crosses shells without replaying commands, or accepting a retiring shell's writes", Handoff);
        yield return ("a completed edit refreshes just the matching version across a handoff and preserves the pinned launch", Refresh);
        yield return ("an in-progress selection commit blocks handoff but keeps readers and rollback live", InFlight);
        yield return ("superseded scans cannot publish cards, clear a new choice or retarget a launch", Supersession);
        yield return ("a rejected, failed or reentrant selection never replaces the last committed snapshot", Admission);
    }

    private sealed record Classic(string Path);
    private sealed record Modern(string Path);

    private static InstanceSelectionApplicationService<T> Bind<T>(LauncherSession session, ShellKind kind,
        Func<T, string> path, Func<string, T> create, Action<T?> persist) where T : class {
        InstanceSelectionApplicationService<T> adapter = null!;
        adapter = new(new() {
            Session = () => session,
            Shell = () => kind,
            Capture = model => new(path(model)),
            Restore = row => create(row.Path),
            CanSelect = _ => true,
            ReadFolder = () => adapter.Runtime.FolderCache!,
            SetFolder = value => adapter.Runtime.FolderCache = value,
            ApplySelection = model => {
                adapter.Runtime.Instance = model;
                persist(model);
            }
        });
        return adapter;
    }

    private static void Check(bool accepted, string message) {
        if (!accepted) throw new InvalidOperationException(message);
    }

    private static void Handoff() {
        using var root = new TemporaryRoot();
        var session = new LauncherSession();
        int writes = 0, events = 0;
        var modern = Bind<Modern>(session, ShellKind.Modern, value => value.Path, path => new(path), _ => ++writes);
        var classic = Bind<Classic>(session, ShellKind.Classic, value => value.Path, path => new(path), _ => ++writes);
        string a = root.Version("甲 一"), b = root.Version("乙 二");
        var first = new Modern(a);
        Check(modern.SelectFolder(root.Game), "initial folder rejected");
        Action observe = () => {
            var snapshot = session.Selection.ReadSnapshot();
            Check(snapshot.InstancePath == classic.ReadSnapshot().Instance?.Path &&
                snapshot.InstancePath == modern.ReadSnapshot().Instance?.Path, "event preceded publication");
            ++events;
        };
        classic.Changed += observe;
        Check(Task.Run(() => modern.Select(first)).GetAwaiter().GetResult(), "selection required a dispatcher");
        Check(modern.Select(first) && ReferenceEquals(modern.Runtime.Instance, first) && writes == 1 && events == 1,
            "same reference repeated side effects");
        var before = session.Selection.ReadSnapshot();
        using (session.TrySwitch(ShellKind.Classic)!) {
            Check(!modern.Select(new(b)) && !classic.Select(null) && !classic.SelectFolder("elsewhere"), "staging admitted a command");
        }
        Check(!classic.Select(new(b)) && session.Selection.ReadSnapshot() == before, "rollback altered the selection");
        Check(modern.CanLaunchFromCurrentFolder(a) && modern.CanLaunchFromCurrentFolder(b) &&
            !classic.CanLaunchFromCurrentFolder(a), "an inactive shell could reserve a launch");
        using (var transition = session.TrySwitch(ShellKind.Classic)!) transition.Commit();
        Check(classic.ReadSnapshot().Folder == root.Game && classic.Runtime.Instance?.Path == a &&
            !modern.SelectFolder("retired") && !modern.Select(null) && writes == 1 && events == 1, "handoff replayed a command");
        Check(classic.Select(new(b)) && modern.Runtime.Instance?.Path == b && writes == 2 && events == 2, "reverse projection missed a selection");
        classic.Changed -= observe;
        for (int i = 0; i < 20; ++i) {
            using (var next = session.TrySwitch(ShellKind.Modern)!) next.Commit();
            Check(modern.ReadSnapshot().Instance?.Path == b, "modern projection lost its choice");
            using (var next = session.TrySwitch(ShellKind.Classic)!) next.Commit();
            Check(classic.ReadSnapshot().Instance?.Path == b, "classic projection lost its choice");
        }
        Check(classic.SelectFolder(root.Other) && !classic.CanLaunchFromCurrentFolder(a) && modern.Runtime.Instance is null &&
            modern.Runtime.FolderCache == root.Other && writes == 2 && events == 2, "folder kept a stale choice or detached subscriber");
        Check(new LauncherSession().Selection.ReadSnapshot().Folder is null, "selection leaked into another session");
    }

    private static void Supersession() {
        using var root = new TemporaryRoot();
        var session = new LauncherSession();
        var adapter = Bind<Modern>(session, ShellKind.Modern, value => value.Path, path => new(path), _ => { });
        string a = root.Version("current"), b = root.Version("new");
        Check(adapter.SelectFolder(root.Game) && adapter.Select(new(a)), "initial selection failed");
        int publications = 0;
        var stale = adapter.BeginScan(root.Game)!;
        var active = adapter.BeginScan(root.Game)!;
        Check(!stale.Publish(() => ++publications), "earlier scan published");
        Check(adapter.Select(new(b)) && !active.Publish(() => ++publications), "new choice was replaced by delayed rows");
        var changing = adapter.BeginScan(root.Game)!;
        Check(adapter.SelectFolder(root.Other) && !changing.Publish(() => ++publications) &&
            adapter.BeginScan(root.Game) is null && !adapter.Select(new(a)) && !adapter.ApplyLegacySelection(new(a)) &&
            publications == 0, "wrong root published a scan");
        Check(adapter.SelectFolder(root.Game) && adapter.Select(new(a)), "could not restore root");
        var launch = session.TryBeginLaunch(new(a, root.Game))!;
        try {
            Check(!adapter.Select(new(b)) && !adapter.SelectFolder(root.Other), "command bypassed a launch");
            var scan = adapter.BeginScan(root.Game)!;
            Check(scan.Publish(() => adapter.Runtime.Instance = new(b)) && !scan.Publish(() => ++publications),
                "scan did not publish exactly once");
            Check(session.Selection.ReadSnapshot().InstancePath == b && launch.Target.Version == a, "scan retargeted a launch");
        } finally { launch.EndLaunch(); }
        using var reservation = session.Instances.TryReserve(InstanceOperation.Restore, a)!;
        Check(!adapter.Select(new(a)), "a locked target accepted a new selection");
        var superseded = adapter.BeginScan(root.Game)!;
        session.Selection.ForceRefresh = true;
        Check(!superseded.Publish(() => ++publications), "stale scan cleared a later force refresh");
        var refreshing = adapter.BeginScan(root.Game)!;
        Check(refreshing.Publish(() => {
            session.Selection.ForceRefresh = false;
            session.Selection.FirstLoad = false;
            session.Selection.ForceRefresh = true;
        }) && session.Selection.ForceRefresh && !session.Selection.FirstLoad, "refresh requested during publication was dropped");
        var folders = adapter.BeginFolderScan()!;
        var latestFolders = adapter.BeginFolderScan()!;
        folders.Publish(() => ++publications);
        Check(latestFolders.IsCurrent && publications == 0, "superseded folder list still published");
        var delayed = adapter.BeginScan(root.Game)!;
        using (var next = session.TrySwitch(ShellKind.Classic)!) next.Commit();
        latestFolders.Publish(() => ++publications);
        Check(!delayed.Publish(() => ++publications) && publications == 0, "retired shell published late results");
    }

    private static void Refresh() {
        using var root = new TemporaryRoot();
        var session = new LauncherSession();
        var source = Bind<Modern>(session, ShellKind.Modern, value => value.Path, path => new(path), _ => { });
        var peer = Bind<Classic>(session, ShellKind.Classic, value => value.Path, path => new(path), _ => { });
        string old = root.Version("original"), renamed = root.Version("renamed");
        Check(source.SelectFolder(root.Game) && source.Select(new(old)), "initial selection rejected");
        var before = session.Selection.ReadSnapshot();
        var prior = source.Runtime.Instance;
        Check(!session.Selection.TryRefresh(renamed, new(old)) &&
            !session.Selection.TryRefresh(old, new(root.Other)) &&
            ReferenceEquals(session.Selection.ReadSnapshot(), before), "unrelated edit changed selection");
        var scan = source.BeginScan(root.Game)!;
        var launch = session.TryBeginLaunch(new(old, root.Game))!;
        try {
            Check(session.Selection.TryRefresh(old, new(old)) && !ReferenceEquals(prior, source.Runtime.Instance) &&
                !scan.Publish(() => throw new Exception("late scan ran")), "same-name update left the old model live");
            using (var handoff = session.TrySwitch(ShellKind.Classic)!) {
                Check(peer.PrepareHandoff()?.Path == old && session.Selection.TryRefresh(old, new(renamed)),
                    "a committed edit was lost while the target loaded");
                handoff.Commit();
            }
            Check(launch.Target.Version == old && peer.Runtime.Instance?.Path == renamed &&
                !session.Selection.TryRefresh(old, new(old)), "a stale edit or the launch replaced the new selection");
        } finally { launch.EndLaunch(); }
        Check(peer.Select(null) && !session.Selection.TryRefresh(renamed, new(old)), "an edit reselected a cleared instance");
    }

    private static void InFlight() {
        using var root = new TemporaryRoot();
        using ManualResetEventSlim entered = new(), resume = new();
        var session = new LauncherSession();
        var source = Bind<Modern>(session, ShellKind.Modern, value => value.Path, path => new(path), _ => {
            entered.Set();
            if (!resume.Wait(5000)) throw new TimeoutException();
        });
        var peer = Bind<Classic>(session, ShellKind.Classic, value => value.Path, path => new(path), _ => { });
        string target = root.Version("held");
        Check(source.SelectFolder(root.Game), "initial folder rejected");
        var write = Task.Run(() => source.Select(new(target)));
        try {
            Check(entered.Wait(5000) && session.Selection.IsPublishing, "missing pending publication");
            Check(!source.CanLaunchFromCurrentFolder(target), "launch raced a pending account/selection write");
            using (session.TrySwitch(ShellKind.Classic)!) {
                Check(peer.ReadSnapshot().Instance == null, "uncommitted selection visible in new shell");
                try { peer.PrepareHandoff(); throw new Exception("transferred a partial commit"); }
                catch (InvalidOperationException) { }
            }
            Check(!source.Select(null), "overlapping selection entered");
        } finally { resume.Set(); }
        Check(write.GetAwaiter().GetResult() && !session.Selection.IsPublishing &&
            peer.ReadSnapshot().Instance?.Path == target, "rollback lost the original publication");
    }

    private static void Admission() {
        using var root = new TemporaryRoot();
        var session = new LauncherSession();
        string a = root.Version("current"), b = root.Version("changed");
        int reports = 0, effects = 0;
        InstanceSelectionApplicationService<Modern> adapter = null!;
        adapter = Bind<Modern>(session, ShellKind.Modern, value => value.Path, path => new(path), value => {
            adapter.AfterCommit(() => ++effects);
            if (value?.Path != b) return;
            Check(!adapter.Select(null), "reentrant change reached persistence");
            Check(Task.Run(() => session.Selection.ReadSnapshot().InstancePath).GetAwaiter().GetResult() == a,
                "uncommitted value leaked to another reader");
            throw new IOException("synthetic persistence failure");
        });
        Check(adapter.SelectFolder(root.Game) && adapter.Select(new(a)), "initial selection failed");
        var before = session.Selection.ReadSnapshot();
        adapter.Changed += () => ++reports;
        try { adapter.Select(new(b)); throw new Exception("persistence error swallowed"); }
        catch (IOException) { }
        Check(session.Selection.ReadSnapshot() == before && adapter.Runtime.Instance?.Path == a &&
            reports == 0 && effects == 1, "failed write advanced state or ran login callbacks");
        Check(adapter.Select(null) && reports == 1 && effects == 2, "fault blocked the next writer");
    }

    private sealed class TemporaryRoot : IDisposable {
        private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("lf-selection-");
        internal string Game => root.FullName;
        internal string Other => root.CreateSubdirectory("other").FullName;
        internal string Version(string name) => root.CreateSubdirectory(Path.Combine("versions", name)).FullName;
        public void Dispose() => root.Delete(true);
    }
}

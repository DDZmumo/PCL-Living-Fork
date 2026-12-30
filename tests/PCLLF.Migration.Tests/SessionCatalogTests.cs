// SPDX-License-Identifier: MPL-2.0
using PCLCS;
using PCLCS.Applications;

internal static class SessionCatalogTests {
    private enum State { }
    private enum Card { }
    private enum FolderKind { Custom = 2 }
    private sealed class Folder : LegacyMinecraftFolder<FolderKind> { }
    private sealed class OtherFolder : LegacyMinecraftFolder<FolderKind> { }
    private sealed class First(string path, LegacyMinecraftInstanceHost<First> host)
        : LegacyMcInstance<First, State, Card>(path, host);
    private sealed class Second(string path, LegacyMinecraftInstanceHost<Second> host)
        : LegacyMcInstance<Second, State, Card>(path, host);

    private static void Check(bool condition, string failure) {
        if (!condition) throw new InvalidOperationException(failure);
    }

    // Exercise the production desktop catalog reader and publisher. Only the model CLR types,
    // setting defaults and optional display effects differ from the two Windows adapters.
    internal static void Publication() {
        var root = Directory.CreateTempSubdirectory("lf-catalog-session-");
        string folder = PathUtils.AddSlashSuffix(root.FullName);
        string preferences = Path.Combine(folder, "PCL.ini");
        var session = new LauncherSession();
        var cache = session.Settings.IniCache;
        string Create(string name) {
            var path = root.CreateSubdirectory(Path.Combine("versions", name)).FullName;
            File.WriteAllText(Path.Combine(path, name + ".json"),
                $$"""{"id":"{{name}}","clientVersion":"1.21.4","mainClass":"demo.Game","type":"release","libraries":[]}""");
            return PathUtils.AddSlashSuffix(path);
        }
        try {
            string one = Create("一 号"), two = Create("二 号");
            File.WriteAllText(preferences, "Version:一 号\n");
            var host = new LegacyMinecraftInstanceHost<First> {
                SelectedFolder = () => folder, ReadInteger = (_, _) => 0, ReadBoolean = (_, _) => false,
                ReadString = (_, _) => "", ImagePath = () => "", NormalizeResourceUri = value => value,
                LogoForStorage = value => value, WriteInstanceCache = (_, _) => { },
                ReadIni = (file, key, fallback) => LegacyBaseOperations.ReadIni(file, key, fallback, cache),
                WriteIni = (file, key, value) => LegacyBaseOperations.WriteIni(file, key, value, cache)
            };
            host.CreateInstance = path => new(path, host);
            var otherHost = new LegacyMinecraftInstanceHost<Second> {
                SelectedFolder = () => folder, NormalizeResourceUri = value => value
            };
            LegacyMinecraftService<First, Folder, LegacyMinecraftLibrary, object, State, Card, FolderKind> service = null!;
            var source = new InstanceSelectionApplicationService<First>(new() {
                Session = () => session, Shell = () => ShellKind.Modern,
                Capture = model => model.CaptureSelection(), Restore = row => new First(row.Path, host).RestoreSelection(row),
                CanSelect = _ => true, ReadFolder = () => folder, ApplySelection = model => service.SelectInstance(model)
            });
            var peer = new InstanceSelectionApplicationService<Second>(new() {
                Session = () => session, Shell = () => ShellKind.Classic,
                Capture = model => model.CaptureSelection(), Restore = row => new Second(row.Path, otherHost).RestoreSelection(row),
                ReadFolder = () => folder, ApplySelection = _ => throw new InvalidOperationException("replayed selection")
            });
            var cards = new LauncherCatalogView<First, State, Card, Folder, FolderKind>(source);
            var otherCards = new LauncherCatalogView<Second, State, Card, OtherFolder, FolderKind>(peer);
            source.Runtime.FolderCache = folder;
            cards.Folders = [new() { Location = folder, Name = "样例目录", Type = FolderKind.Custom }];
            bool force = true;
            int changes = 0;
            var ports = new LegacyMinecraftHost<First, Folder, LegacyMinecraftLibrary, object, Card> {
                Selection = source, Instance = host, ModpackEnabled = () => false,
                FolderCache = () => source.Runtime.FolderCache, SelectedInstance = () => source.Runtime.Instance,
                StoreSelectedInstance = value => source.Runtime.Instance = value,
                Instances = () => cards.Cards, StoreInstances = value => cards.Cards = value,
                StoreFirstLoad = _ => { }, ForceRefresh = () => force, StoreForceRefresh = value => force = value,
                RefreshRecentWorlds = () => ++changes, ClearDownloadFolderCache = () => { }, AnimationControlEnabled = () => 1
            };
            service = new(ports);
            service.InitMcInstanceList(folder, () => false);
            var peerModel = peer.Runtime.Instance;
            cards.Cards = cards.Cards.ToDictionary(group => group.Key, group => group.Value.ToList());
            Check(ReferenceEquals(peerModel, otherCards.Cards.Values.SelectMany(items => items).Single(value => value.PathVersion == one)),
                "republishing existing rows detached the selected model in the other adapter");
            var original = session.Selection.ReadSnapshot();
            Check(changes == 1 && original.InstancePath == one && original.Cards.Sum(card => card.Instances.Count) == 2,
                "first desktop publication lost the persisted selection");
            var first = source.Runtime.Instance!;
            var second = cards.Cards.Values.SelectMany(items => items).Single(value => value.PathVersion == two);
            first.Version.VanillaName = "in-memory-only";
            cards.Folders.Single().Name = "changed locally";
            Check(otherCards.Folders.Single() is { Name: "样例目录", Type: FolderKind.Custom } &&
                peer.Runtime.Instance?.Version.VanillaName == "1.21.4" &&
                ReferenceEquals(peer.Runtime.Instance, otherCards.Cards.Values.SelectMany(items => items).Single(value => value.PathVersion == one)),
                "local metadata leaked across model types or the peer lost row identity");
            Check(session.Selection.ResolveEditor(two)?.Path == two && session.Selection.ResolveEditor(root.FullName) == null &&
                session.Selection.ResolveEditor(Path.Combine(folder, "versions", "..", "versions", "二 号")) == null &&
                session.Selection.ResolveEditor(root.CreateSubdirectory("outside").FullName) == null &&
                session.Selection.ReadSnapshot() == original, "editor route accepted an escape or changed launch selection");
            var marker = Path.Combine(two, ".pclignore");
            File.WriteAllText(marker, "pending");
            Check(session.Selection.ResolveEditor(two) == null, "editor bypassed an install marker");
            File.Delete(marker);

            // Stop after the old persisted name was read, before any publication or cache stamp.
            using ManualResetEventSlim read = new(), resume = new();
            var readIni = host.ReadIni;
            host.ReadIni = (file, key, fallback) => {
                var value = readIni(file, key, fallback);
                if (key != "Version") return value;
                read.Set();
                if (!resume.Wait(5000)) throw new TimeoutException();
                return value;
            };
            force = true;
            var pending = Task.Run(() => service.InitMcInstanceList(folder, () => false));
            try {
                Check(read.Wait(5000), "scan never reached selection");
                Check(source.Select(second), "concurrent selection refused");
            } finally { resume.Set(); }
            pending.GetAwaiter().GetResult();
            Check(changes == 2 && force && ReferenceEquals(original.Cards, session.Selection.ReadSnapshot().Cards) &&
                ReferenceEquals(source.Runtime.Instance, second) && peer.Runtime.Instance?.PathVersion == two &&
                LegacyBaseOperations.ReadIniFromDisk(preferences, "Version") == "二 号", "stale scan overwrote a newer choice");
            using (var transfer = session.TrySwitch(ShellKind.Classic)!) {
                Check(peer.PrepareHandoff()?.PathVersion == two, "handoff failed to resolve the selected row");
                transfer.Commit();
            }
            service.InitMcInstanceList(folder, () => false);
            Check(changes == 2 && force, "retired scan could still publish");
            var replacement = new First(two, host).Load();
            replacement.Info = "updated";
            Check(session.Selection.TryRefresh(two, replacement.CaptureSelection()) &&
                peer.Runtime.Instance?.Info == "updated" &&
                ReferenceEquals(peer.Runtime.Instance, otherCards.Cards.Values.SelectMany(items => items).Single(value => value.PathVersion == two)) &&
                changes == 2, "completed edit did not update the matching row without replaying UI effects");
        } finally { root.Delete(true); }
    }
}

// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using PCLCS;
using PCLCS.Applications;

internal static partial class ResourceFavoriteTests {
    private static void SharedCommands() {
        using Scope scope = new();
        var session = new LauncherSession();
        var modern = session.OpenResourceFavorites(scope.File);
        var classic = session.OpenResourceFavorites(Path.Combine(scope.Root, ".", "favorites.json"));
        Check(ReferenceEquals(modern, classic), "The two frontends acquired separate favorite stores.");
        try {
            session.OpenResourceFavorites(Path.Combine(scope.Root, "unexpected.json"));
            throw new Exception("A running session changed favorite roots.");
        } catch (InvalidOperationException) { }

        var project = new ResourceProjectModel(Project().ProjectJson, TestProjectServices());
        var copy = new ResourceProjectModel(project.ToJson(), TestProjectServices());
        Check(ResourceFavorite.TryIdentify(copy, out var id), "Missing favorite identity.");
        Directory.CreateDirectory(scope.Root);
        Task<bool?> pending;
        int events = 0;
        void Changed(object? sender, EventArgs args) => Interlocked.Increment(ref events);
        modern.Changed += Changed;
        using (File.Open(scope.File + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)) {
            pending = modern.ToggleAsync(project);
            Check(!pending.IsCompleted && classic.IsBusy(copy) && classic.PendingToggleCount == 1, "Pending favorite did not transfer.");
            Check(classic.ToggleAsync(copy).GetAwaiter().GetResult() is null, "Duplicate toggle admitted.");
            Check(!classic.SetProjectAsync(copy, "new", true, true).GetAwaiter().GetResult(), "Concurrent folder assignment admitted.");
            modern.Changed -= Changed;
        }
        Check(pending.GetAwaiter().GetResult() == true && classic.IsFavorite(copy) && events == 1 &&
            classic.PendingToggleCount == 0 && classic.Groups.Count == 0, "A detached view lost or repeated a save.");
        Check(classic.SetProjectAsync(copy, "Tools", true, true).GetAwaiter().GetResult() && modern.InGroup("Tools", id),
            "The new folder was not committed with its project.");
        var original = modern.Catalog;
        Check(original.UngroupedCount == 0 && original.ResolveGroup("TOOLS") == "Tools" &&
            ReferenceEquals(original.Entries, original.SelectGroup(null)) && original.SelectGroup("").Count == 0,
            "Default, named and all-project views came from different publications.");
        byte[] prior = File.ReadAllBytes(scope.File);
        using (File.Open(scope.File + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)) {
            using var stop = new CancellationTokenSource();
            var canceled = classic.ToggleAsync(copy, cancellation: stop.Token);
            stop.Cancel();
            try {
                canceled.GetAwaiter().GetResult();
                throw new Exception("Canceled favorite change committed.");
            } catch (OperationCanceledException) { }
        }
        Check(File.ReadAllBytes(scope.File).SequenceEqual(prior) && modern.PendingToggleCount == 0 &&
            modern.IsFavorite(project) && modern.LastOperationError is null, "Cancellation damaged a saved favorite.");

        var external = new ResourceFavoriteStore(scope.File);
        external.DeleteGroup("Tools");
        prior = File.ReadAllBytes(scope.File);
        try {
            modern.SetProjectAsync(project, "Tools", true, false).GetAwaiter().GetResult();
            throw new Exception("A stale action recreated a removed folder.");
        } catch (InvalidOperationException) { }
        Check(File.ReadAllBytes(scope.File).SequenceEqual(prior) && classic.PendingToggleCount == 0,
            "Failed folder operation damaged the on-disk snapshot.");
        Check(classic.Reload() && modern.Groups.Count == 0 && modern.IsFavorite(project), "External change remained invisible.");
        Check(original.SelectGroup("tools").Single().Identity == id && classic.Catalog.ResolveGroup("Tools") is null &&
            classic.Catalog.UngroupedCount == 1 && classic.Catalog.SelectGroup("").Single().Identity == id,
            "A new publication mutated an older folder snapshot.");
        Check(classic.SetProjectAsync(copy, null, false, false).GetAwaiter().GetResult() &&
            !modern.IsFavorite(project) && new ResourceFavoriteStore(scope.File).Snapshot.Count == 0, "Explicit removal failed.");
    }

    private static void CaptureCompatibility() {
        var data = Project().ProjectJson;
        data["KnownGameVersions"] = new JArray("1.20.1", "AHash");
        data["ModLoaders"] = (int)ModLoaders.Forge;
        var project = new ResourceProjectModel(data, TestProjectServices());
        var local = new ResourceVersionModel(new()) {
            ResourceType = ResourceTypes.Mod, GameVersions = ["1.21"], ExactGameVersions = ["1.21.1"], ModLoaders = ModLoaders.Fabric
        };
        var cached = new ResourceVersionModel(new()) {
            ResourceType = ResourceTypes.Mod, GameVersions = ["1.21.1"], ModLoaders = ModLoaders.NeoForge,
            FileName = "fixture.jar", DownloadUrls = ["https://example.invalid/fixture.jar"]
        };
        var unknown = ResourceFavorite.Capture(project, local: local);
        Check(unknown.KnownVersionLoadersPartial && unknown.KnownVersionLoaders["1.21.1"] == ModLoaders.Fabric &&
            unknown.KnownGameVersions.SequenceEqual(["1.20.1", "1.21.1"]), "Project tags became verified file-level pairs.");
        var complete = ResourceFavorite.Capture(project, [cached], local);
        Check(!complete.KnownVersionLoadersPartial &&
            complete.KnownVersionLoaders["1.21.1"] == (ModLoaders.Fabric | ModLoaders.NeoForge), "Cached/local compatibility was lost.");
        var query = new ResourceFavoriteFilter { Category = ResourceTypes.Mod, GameVersion = "1.21.1", Loader = ModLoaders.NeoForge };
        var versions = new ResourceVersionListCache<ResourceVersionModel>();
        var catalog = new[] { unknown, complete, Project("Mismatch", ResourceTypes.Map) };
        var rows = query.Query(catalog, versions, out long revision);
        Check(rows.Length == 2 && rows[0] == (complete, ResourceFavoriteCompatibilityState.Exact) &&
            rows[1] == (unknown, ResourceFavoriteCompatibilityState.Unverified), "The favorite list did not prioritize verified compatibility.");
        versions.Store(unknown.Identity.ToString(), [cached]);
        rows = query.Query(catalog, versions, out long next);
        Check(next > revision && rows[0].Entry == unknown && rows[1].Entry == complete &&
            rows.All(item => item.State == ResourceFavoriteCompatibilityState.Exact), "A cache refresh did not restore stable project order.");
        var restored = new ResourceProjectModel(complete.ProjectJson, TestProjectServices());
        Check(ResourceFavorite.Capture(restored).KnownVersionLoaders.Count == 1 &&
            ResourceFavorite.Capture(restored, []).KnownVersionLoaders.Count == 0,
            "A cache miss and authoritative empty cache became indistinguishable.");
    }

    private static void ShareResolution() {
        var ids = FavoriteShare.Parse("""["Local","123","Case","case","Case"]""");
        Check(ids.Length == 4 && FavoriteShare.Parse(FavoriteShare.Encode(ids)).SequenceEqual(ids),
            "Cross-client sharing changed case, order or provider.");
        try {
            FavoriteShare.Encode([new(ResourcePlatforms.Modrinth, "123")]);
            throw new Exception("CE cannot distinguish a numeric Modrinth project ID.");
        } catch (InvalidDataException) { }
        var services = TestProjectServices();
        var local = Project("Local");
        int requests = 0, failures = 0;
        var resolved = FavoriteShare.Resolve(ids, [local], (missing, platform) => {
            requests++;
            Check(!missing.Contains("Local"), "Cached favorite was fetched again.");
            if (platform == ResourcePlatforms.CurseForge) throw new IOException("Injected lookup failure.");
            return [new ResourceProjectModel(Project("Case").ProjectJson, services),
                new ResourceProjectModel(Project("Unexpected").ProjectJson, services)];
        }, report: _ => failures++);
        Check(requests == 2 && failures == 1 && resolved.Length == 2 && ReferenceEquals(resolved[0], local) &&
            resolved[1].Identity == ids[2], "Partial import leaked an unrelated project or lost offline metadata.");
        using var stop = new CancellationTokenSource();
        try {
            FavoriteShare.Resolve(ids, [local], (_, _) => { stop.Cancel(); return []; }, cancellation: stop.Token);
            throw new Exception("Canceled share import returned a partial result.");
        } catch (OperationCanceledException) { }
    }
}

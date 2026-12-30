// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System.Security.Cryptography;
using PCLCS;
using PCLCS.Applications;
using PCLLF.MMCC.Core;

internal static class InstanceCatalogTests {
    internal static IEnumerable<(string Name, Action Run)> Cases() {
        yield return ("application instance scan distinguishes empty, missing and canceled roots without writing", EmptyAndCanceled);
        yield return ("application instance scan reads real versions, preserves selection and skips ignored folders", ColdScan);
        yield return ("application instance rescans refresh sorted rows without mutating earlier results or stored selection", Rescan);
        yield return ("application instance scans on independent workers need no synchronization context and keep roots separate", ConcurrentScans);
        yield return ("application instance scan isolates unpublished MMC imports and retains damaged managed identity", Managed);
        yield return ("application instance scan bounds inherited metadata and preserves neighboring releases", Inheritance);
        yield return ("application catalog selection respects saved names and excludes non-default groups from fallback", Selection);
        yield return ("ordinary install marker hides a complete JSON until its owner publishes the instance", Publication);
    }

    private static void Publication() {
        using var fixture = new Fixture();
        string id = Release(fixture.Root, "pending", "1.20.1");
        string marker = Path.Combine(id, ".pclignore");
        File.WriteAllText(Path.Combine(fixture.Root, "PCL.ini"), "Version:pending\n");
        File.WriteAllText(marker, $"PCLLF.OrdinaryInstall/v1\n{Guid.NewGuid():N}\n{id}");
        var before = Contents(fixture.Root);
        var pending = InstanceCatalogService.Scan(fixture.Root);
        Require(pending.Instances.Count == 0 && pending.SelectedId == null && before.SequenceEqual(Contents(fixture.Root)),
            "The catalog changed or selected an unpublished ordinary instance.");
        File.Delete(marker);
        var published = InstanceCatalogService.Scan(fixture.Root);
        Require(published.Instances.Single().Id == id && published.SelectedId == id, "A published instance stayed invisible.");
    }

    private static void Selection() {
        (string Item, string Name, bool Default)[] options = [("manual", "V2", false), ("first", "v2", true), ("last", "v3", true)];
        var saved = InstanceSelectionApplicationService<string>.ResolveCatalog("folder", "V2", options);
        var fallback = InstanceSelectionApplicationService<string>.ResolveCatalog("folder", "missing", options);
        var none = InstanceSelectionApplicationService<string>.ResolveCatalog("other", null, options.Take(1));
        Require(saved.Folder == "folder" && saved.Instance == "manual" && fallback.Instance == "first" &&
            none.Folder == "other" && none.Instance is null, "Saved and automatic choices were conflated.");
    }

    private static void EmptyAndCanceled() {
        using var fixture = new Fixture();
        string root = fixture.Root;
        var empty = InstanceCatalogService.Scan(root);
        Require(empty.Root == root && empty.Instances.Count == 0 && empty.SelectedId is null, "Unexpected empty catalog.");
        string missing = Path.Combine(root, "missing");
        try {
            InstanceCatalogService.Scan(missing);
            throw new InvalidOperationException("A missing Minecraft folder was accepted.");
        } catch (DirectoryNotFoundException) { }
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        try {
            InstanceCatalogService.Scan(root, canceled.Token);
            throw new InvalidOperationException("Cancellation produced a successful catalog.");
        } catch (OperationCanceledException ex) {
            Require(ex.CancellationToken == canceled.Token, "The scan lost the caller's cancellation token.");
        }
        Require(!Directory.EnumerateFileSystemEntries(root).Any(), "Scanning created files or directories.");
    }

    private static void ColdScan() {
        using var fixture = new Fixture();
        string root = fixture.Root;
        string chosen = Release(root, "我的 世界", "1.20.1");
        string favorite = Release(root, "收藏", "1.19.4");
        Directory.CreateDirectory(Path.Combine(favorite, "PCL"));
        File.WriteAllText(Path.Combine(favorite, "PCL", "Setup.ini"), "IsStar:True\nState:0\nVersionVanillaName:stale\n");
        string hidden = Release(root, "隐藏", "1.21.1");
        Directory.CreateDirectory(Path.Combine(hidden, "PCL"));
        File.WriteAllText(Path.Combine(hidden, "PCL", "Setup.ini"), "IsStar:True\nDisplayType:1\n");
        File.WriteAllText(Path.Combine(chosen, "mmc-pack.json"), "{}");
        string ignored = Release(root, "安装中", "1.18.2");
        File.WriteAllText(Path.Combine(ignored, ".pclignore"), "keep");
        string broken = Directory.CreateDirectory(Path.Combine(root, "versions", "broken")).FullName;
        File.WriteAllText(Path.Combine(broken, "broken.json"), "{");
        File.WriteAllText(Path.Combine(root, "PCL.ini"), "Version:我的 世界\nCardCount:1\nCardKey1:6\nCardValue1:broken:\n");
        var before = Contents(root);
        var result = InstanceCatalogService.Scan(root + Path.DirectorySeparatorChar);
        Require(result.Root == root && result.SelectedId == chosen, "The stored selection or normalized root changed.");
        Require(result.Instances.Select(row => row.Id).SequenceEqual(new[] { favorite, chosen, broken, hidden }),
            "Unexpected catalog IDs or card order.");
        Require(result.Instances[0] is { Card: -1, Starred: true, MinecraftVersion: "1.19.4", State: 1 },
            "A stale cache entry overrode the real favorite.");
        Require(result.Instances[1] is { Name: "我的 世界", Card: 3, Starred: false, MinecraftVersion: "1.20.1", State: 1 },
            "Ordinary release metadata was lost.");
        Require(result.Instances[2] is { Card: 6, State: 0, MinecraftVersion: null }, "Invalid JSON was not reported as a broken version.");
        Require(result.Instances[3] is { Card: 1, Starred: true }, "A hidden favorite escaped the hidden group.");
        Require(result.Instances.All(row => !row.Managed && row.ManagedId is null), "Loose metadata claimed MMC ownership.");
        Require(before.SequenceEqual(Contents(root)), "Cold scan modified the fixture.");
    }

    private static void Rescan() {
        using var fixture = new Fixture();
        string root = fixture.Root;
        string older = Release(root, "Z older", "1.19.4", "2023-03-14");
        string oldest = Release(root, "M oldest", "1.18.2", "2022-02-28");
        string newer = Release(root, "A newer", "1.20.1", "2023-06-12");
        File.WriteAllText(Path.Combine(root, "PCL.ini"), "Version:A newer\n");
        var first = InstanceCatalogService.Scan(root);
        Require(first.Instances.Select(row => row.Id).SequenceEqual(new[] { newer, older, oldest }) && first.SelectedId == newer,
            "Releases should be sorted by descending release time regardless of name.");
        File.WriteAllText(Path.Combine(newer, "A newer.json"), "{}");
        var before = Contents(root);
        var second = InstanceCatalogService.Scan(root);
        Require(second.SelectedId == older && second.Instances.Select(row => row.Id).SequenceEqual(new[] { older, oldest, newer }) &&
            second.Instances[2] is { State: 0, MinecraftVersion: null }, "A broken saved selection did not fall back to the newest usable release.");
        Require(first.SelectedId == newer && first.Instances[0] is { Id: var id, State: 1, MinecraftVersion: "1.20.1" } && id == newer,
            "A second scan changed the earlier snapshot.");
        Require(before.SequenceEqual(Contents(root)), "A fallback choice replaced the stored selection.");
    }

    private static void Inheritance() {
        using var fixture = new Fixture();
        var root = fixture.Root;
        string parent = Release(root, "base", "1.20.1");
        Directory.CreateDirectory(Path.Combine(parent, "PCL"));
        File.WriteAllText(Path.Combine(parent, "PCL", "Setup.ini"), "DisplayType:99\n");
        void Child(string name, string inherit) {
            var folder = Release(root, name, "1.20.1");
            string file = Path.Combine(folder, name + ".json");
            var json = JObject.Parse(File.ReadAllText(file));
            json["inheritsFrom"] = inherit;
            File.WriteAllText(file, json.ToString());
        }
        Child("a", "b");
        Child("b", "a");
        Child("self", "self");
        Child("unsafe", "../outside");
        Child("valid", "base");
        var before = Contents(root);
        var catalog = InstanceCatalogService.Scan(root);
        var rows = catalog.Instances.ToDictionary(row => row.Name);
        Require(rows.Count == 6 && rows["base"].State == 1 && rows["valid"].State == 1 && rows["self"].State == 0 &&
            rows["a"].State == 0 && rows["b"].State == 0 && rows["unsafe"].State == 0,
            "Inheritance errors should stay local and an unsupported display group should not discard an instance.");
        Require(before.SequenceEqual(Contents(root)), "Inheritance validation changed disk state.");
    }

    private static void ConcurrentScans() {
        using var fixture = new Fixture();
        string left = Path.Combine(fixture.Root, "目录 A"), right = Path.Combine(fixture.Root, "目录 B");
        string leftId = Release(left, "same", "1.19.4"), rightId = Release(right, "same", "1.20.1");
        var before = Contents(fixture.Root);
        using var start = new Barrier(2);
        Task Scan(string root, string id, string version) => Task.Factory.StartNew(() => {
            Require(start.SignalAndWait(TimeSpan.FromSeconds(10)), "Concurrent scan workers failed to start.");
            Require(SynchronizationContext.Current is null, "Worker unexpectedly acquired a synchronization context.");
            var snapshot = InstanceCatalogService.Scan(root);
            var row = snapshot.Instances.Single();
            Require(snapshot.Root == root && snapshot.SelectedId == id && row.Id == id && row.MinecraftVersion == version,
                "Another root supplied metadata or selection for this scan.");
            Require(SynchronizationContext.Current is null, "A scan installed a synchronization context.");
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Task.WaitAll(Scan(left, leftId, "1.19.4"), Scan(right, rightId, "1.20.1"));
        Require(before.SequenceEqual(Contents(fixture.Root)), "Concurrent scans wrote to one of the roots.");
    }

    private static void Managed() {
        using var fixture = new Fixture();
        string versions = Directory.CreateDirectory(Path.Combine(fixture.Root, "versions")).FullName;
        using (var pending = MmcOwnedImportReservation.Create(Path.Combine(versions, "unpublished"), Guid.NewGuid(), MmcDefinitionTests.Hash('a')))
            Require(MmcImportVisibility.IsPrivateReservation(pending.TemporaryRoot), "Invalid private import fixture.");

        string managed = Path.Combine(versions, "managed");
        string settings = Directory.CreateDirectory(Path.Combine(managed, "PCL")).FullName;
        var definition = MmcDefinitionTests.Published();
        JObject hint = new() {
            ["schemaVersion"] = 1, ["managementKind"] = "Mmc", ["instanceId"] = definition.InstanceId.ToString("D"),
            ["generation"] = definition.Generation
        };
        string projection = Path.Combine(managed, "managed.json");
        File.WriteAllText(projection, new JObject { ["mainClass"] = "example.Game", ["pcllfManagement"] = hint }.ToString());
        string digest = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(projection)));
        definition = definition with { InstalledProjection = definition.InstalledProjection! with { OutputJsonSha256 = digest } };
        definition = definition with { InstalledProjection = definition.InstalledProjection! with {
            BoundFingerprint = MmcDefinitionCodec.ComputeBoundFingerprint(definition)
        } };
        File.WriteAllText(Path.Combine(settings, "InstanceDefinition.json"), MmcDefinitionCodec.Serialize(definition));
        var manifest = JObject.FromObject(new McInstallManifest(1, new McComponents("1.7.10", []), DateTime.UnixEpoch, []));
        manifest["pcllfManagement"] = hint.DeepClone();
        File.WriteAllText(Path.Combine(settings, "config.json"), new JObject { ["MinecraftInstallManifest"] = manifest }.ToString());
        var inspection = MmcInstanceInspector.Read(managed);
        Require(inspection.IsConsistent, "Invalid managed catalog fixture: " + inspection.Error);
        var before = Contents(fixture.Root);
        var first = InstanceCatalogService.Scan(fixture.Root);
        var row = first.Instances.Single();
        Require(first.SelectedId == managed && row.Id == managed && row.Managed && row.ManagedId == definition.InstanceId &&
            row.MinecraftVersion == "1.7.10" && row.State == 1, "A consistent managed instance lost its identity or version.");
        Require(before.SequenceEqual(Contents(fixture.Root)), "A managed scan wrote to the Minecraft folder.");

        File.AppendAllText(projection, " ");
        File.WriteAllText(Path.Combine(managed, ".pclignore"), "keep");
        before = Contents(fixture.Root);
        var damaged = InstanceCatalogService.Scan(fixture.Root);
        row = damaged.Instances.Single();
        Require(damaged.SelectedId is null && row.Id == managed && row.Managed && row.ManagedId == definition.InstanceId &&
            row.State == 0 && row.MinecraftVersion is null, "A damaged MMC projection was hidden, selected or treated as an ordinary version.");
        Require(before.SequenceEqual(Contents(fixture.Root)), "A managed scan attempted a repair.");
    }

    private static string Release(string root, string name, string version, string date = "2023-06-12") {
        string directory = Directory.CreateDirectory(Path.Combine(root, "versions", name)).FullName;
        File.WriteAllText(Path.Combine(directory, name + ".json"),
            $$"""{"id":"{{name}}","clientVersion":"{{version}}","mainClass":"net.minecraft.client.main.Main","type":"release","releaseTime":"{{date}}T13:25:51Z","libraries":[]}""");
        return directory;
    }

    private static string[] Contents(string root) =>
        Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(path => Directory.Exists(path) ? path : $"{path}:{File.GetLastWriteTimeUtc(path).Ticks}:{Convert.ToBase64String(File.ReadAllBytes(path))}")
            .ToArray();

    private sealed class Fixture : IDisposable {
        private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("PclCatalog-");
        public string Root => folder.FullName;
        public void Dispose() => folder.Delete(true);
    }

    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}

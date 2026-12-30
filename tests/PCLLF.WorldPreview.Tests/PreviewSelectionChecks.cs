// SPDX-License-Identifier: MPL-2.0
using fNbt;
using PCLCS;
using PCLCS.Applications;
using System.Text.Json;

internal static class PreviewSelectionChecks {
    internal static void Run() {
        var folder = Directory.CreateTempSubdirectory("pcl-preview-");
        try {
            var session = new LauncherSession();
            var config = new PreviewConfiguration(folder.FullName, true);
            var owner = new WorldPreviewInstance("isolated", Path.Combine(folder.FullName, "versions", "isolated"),
                Path.Combine(folder.FullName, "isolated-game"));
            string save = Directory.CreateDirectory(Path.Combine(owner.PathIndie, "saves", "fixture")).FullName;
            new NbtFile(new NbtCompound("") { new NbtCompound("Data") {
                new NbtString("LevelName", "隔离存档"), new NbtLong("RandomSeed", -457),
                new NbtInt("SpawnX", 27), new NbtInt("SpawnZ", -18),
                new NbtCompound("Version") { new NbtString("Name", "1.21.4") }
            } }).SaveToFile(Path.Combine(save, "level.dat"), NbtCompression.GZip);
            var row = new InstanceResourceEntryData {
                Name = "fixture", FullPath = save, IsDirectory = true, CreatedUtc = Directory.GetCreationTimeUtc(save)
            };
            var selection = session.SelectPreview(config, owner, row);
            row.FullPath = folder.FullName;
            row.Name = "reused";
            selection.CopyEntry().FullPath = folder.FullName;
            var data = selection.ReadSave(default)!;
            Check(data is { Name: "隔离存档", Seed: -457 } && selection.Name == "fixture", "A refreshed list changed the selected save.");
            Reject<OperationCanceledException>(() => selection.ReadSave(new CancellationToken(true)));
            Reject<IOException>(() => session.SelectPreview(config, owner, row).ReadSave(default));
            Reject<InvalidDataException>(() => selection.ValidateSchematic(default));
            row.FullPath = save;
            row.CreatedUtc = DateTime.MinValue;
            Reject<IOException>(() => session.SelectPreview(config, owner, row).ReadSave(default));

            int closed = 0;
            void Close() => closed++;
            bool Unexpected(WorldSeedRequest request) => throw new InvalidOperationException("Unexpected route.");
            Check(!selection.TryExplore(new(), Unexpected, Close), "An absent seed opened an explorer.");
            Check(!selection.TryExplore(data, _ => false, Close), "A blocked route was accepted.");
            Reject<IOException>(() => selection.TryExplore(data, _ => throw new IOException(), Close));
            Check(closed == 0, "A failed route closed its source.");
            data!.SpawnDimension = "minecraft:the_nether";
            data.EnabledDataPacks = ["file/alpha", "file/beta"];
            WorldSeedRequest? captured = null;
            Check(selection.TryExplore(data, request => {
                Check(!selection.TryExplore(data, Unexpected, Close), "A second navigation interrupted the first.");
                captured = request;
                return true;
            }, Close), "A recovered route could not open.");
            Check(!selection.TryExplore(data, Unexpected, Close) && closed == 1, "The source did not close exactly once.");
            data.EnabledDataPacks[0] = "changed";
            var copy = JsonSerializer.Deserialize<WorldSeedRequest>(JsonSerializer.Serialize(captured))!;
            Check(copy is { Seed: -457, SpawnX: 27, SpawnZ: -18, Version: "1.21.4", Dimension: -1 } &&
                copy.Instance == owner && copy.Configuration == config && copy.SaveFolder == save &&
                copy.EnabledDataPacks!.Value.SequenceEqual(["file/alpha", "file/beta"]),
                "The route retained mutable metadata or lost the source instance, settings or seed.");

            var second = session.SelectPreview(config, owner, selection.CopyEntry());
            Reject<IOException>(() => second.TryExplore(data, _ => true, () => { closed++; throw new IOException(); }));
            Check(!second.TryExplore(data, Unexpected, Close) && closed == 2, "A close failure repeated a successful navigation.");

            string model = Path.Combine(Directory.CreateDirectory(Path.Combine(owner.PathIndie, "schematics")).FullName, "tiny.schem");
            File.WriteAllBytes(model, [1, 2]);
            var file = session.SelectPreview(config, owner, new() {
                FullPath = model, ModifiedUtc = File.GetLastWriteTimeUtc(model), Length = 2
            });
            file.ValidateSchematic(default);
            Reject<InvalidDataException>(() => file.ReadSave(default));
            Reject<OperationCanceledException>(() => file.ValidateSchematic(new CancellationToken(true)));
            File.WriteAllBytes(model, [1, 2, 3]);
            Reject<IOException>(() => file.ValidateSchematic(default));
            Console.WriteLine("PASS preview selection, immutable save route, failed opens, single handoff, cancellation and stale resources.");
        } finally { folder.Delete(true); }
    }

    private static void Check(bool ok, string message) {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static void Reject<T>(Action action) where T : Exception {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }
}

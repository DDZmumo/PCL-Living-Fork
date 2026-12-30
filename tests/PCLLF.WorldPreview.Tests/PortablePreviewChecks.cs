// SPDX-License-Identifier: MPL-2.0
using fNbt;
using SchematicKit;
using PCLLF.WorldPreview.Core;

internal static class PortablePreviewChecks {
    public static void Run() {
        var directory = Directory.CreateTempSubdirectory("pcl-schematic-");
        try {
            var test = Path.Combine(directory.FullName, "model.schem");
            new NbtFile(new NbtCompound("") {
                new NbtCompound("Schematic") {
                    new NbtInt("Version", 3), new NbtShort("Width", 2), new NbtShort("Height", 1), new NbtShort("Length", 1),
                    new NbtCompound("Blocks") {
                        new NbtCompound("Palette") { new NbtInt("minecraft:air", 0), new NbtInt("minecraft:stone", 130) },
                        new NbtByteArray("Data", [0, 130, 1])
                    }
                }
            }).SaveToFile(test, NbtCompression.GZip);
            var summary = SchematicReader.Summary(test);
            if (summary is not { Width: 1, Length: 1, Height: 1, Blocks: 1 } ||
                summary.Palette.Single() is not { Name: "minecraft:stone", Count: 1 })
                throw new InvalidOperationException("Sponge result differs from the shared reader fixture.");
            using var canceled = new CancellationTokenSource();
            canceled.Cancel();
            try { SchematicReader.Summary(test, canceled.Token); throw new Exception("Ignored schematic cancellation."); }
            catch (OperationCanceledException) { }
            File.WriteAllBytes(test, [0, 1, 2]);
            try { SchematicReader.Summary(test); throw new Exception("Read a damaged schematic."); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or NbtFormatException) { }
            using var source = new SaveWorldSource(directory.FullName, cacheFolder: Path.Combine(directory.FullName, "cache"));
            foreach (var point in new[] { new SavedPoint((WorldDimension)2, 0, 1, 0),
                new SavedPoint(WorldDimension.Nether, 0, 128, 0), new SavedPoint(WorldDimension.Overworld, -30000001, 100, 0) }) {
                try { source.Query(point); throw new Exception("Accepted invalid world coordinates."); }
                catch (ArgumentOutOfRangeException) { }
            }
            try { source.Query(new(WorldDimension.End, 0, 64, 0), canceled.Token); throw new Exception("Ignored map cancellation."); }
            catch (OperationCanceledException) { }
            if (Directory.Exists(source.CacheDirectory)) throw new Exception("Read-only query wrote a cache.");
            Console.WriteLine("PASS shared NBT reader, block counts, corruption, coordinate bounds, cancellation");
        } finally { directory.Delete(true); }
    }
}

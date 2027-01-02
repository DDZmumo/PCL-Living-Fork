// SPDX-License-Identifier: MPL-2.0
using System.Buffers.Binary;
using fNbt;
using PCLLF.Desktop.Backend;
using PCLLF.WorldPreview.Core;
using PCLLF.WorldPreview.Core.Worker;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class WorldPreviewTests : IDisposable
{
    private readonly DirectoryInfo scratch = Directory.CreateTempSubdirectory("pcllf-viewer-tests-");
    public void Dispose() => scratch.Delete(true);

    private sealed class Generator(bool wrong, bool repeat) : IExactChunkSource
    {
        public string Status => "";
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public async IAsyncEnumerable<ChunkColumnData> GenerateAsync(IReadOnlyList<ChunkKey> keys,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
        {
            await Task.Yield();
            Assert.Equal(9, keys.Distinct().Count());
            token.ThrowIfCancellationRequested();
            yield return new(wrong ? new(WorldDimension.Nether, 0, 0) : keys[0], 3465);
            if (repeat) yield return new(keys[0], 3465);
        }
    }

    [Fact]
    public async Task OnlyAnExplicitMatchingRequestCanRefineTheThreeDimensionalSeedView()
    {
        if (!WorldPreviewSession.CanPredictTerrain) return;
        using var map = WorldPreviewSession.OpenSeed("12345", "1.20.1", false, default);
        Assert.True(map.CanGenerate);
        var flat = map.Initial(64, 48);
        var camera = flat with { ThreeD = true, Scale = .115 };
        await Assert.ThrowsAsync<InvalidOperationException>(() => map.RefineAsync(flat, new Generator(false, false), default));
        await Assert.ThrowsAsync<InvalidDataException>(() => map.RefineAsync(camera, new Generator(true, false), default));
        await Assert.ThrowsAsync<InvalidDataException>(() => map.RefineAsync(camera, new Generator(false, true), default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => map.RefineAsync(camera, new Generator(false, false), new(true)));
        Assert.DoesNotContain("本机生成", (await map.RenderAsync(camera, default)).Detail);
        Assert.Equal(1, await map.RefineAsync(camera, new Generator(false, false), default));
        Assert.Contains("1 个为本机生成", (await map.RenderAsync(camera, default)).Detail);
        using var early = WorldPreviewSession.OpenSeed("0", "1.12", false, default);
        Assert.False(early.CanGenerate);
    }

    [Fact]
    public async Task PackagedSeedBridgeMatchesReferenceSpawnAndBiomeTiles()
    {
        if (System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier is not
            ("win-x64" or "linux-x64" or "osx-arm64")) return;
        Assert.Null(SeedWorldSource.PredictionUnavailableReason);
        using var map = WorldPreviewSession.OpenSeed("12345", "1.21.4", false, default);
        var view = map.Initial(96, 64);
        Assert.Equal((96d, -32d), (view.X, view.Z));
        Assert.False((await map.RenderAsync(view, default)).Empty);
        var sample = Assert.IsType<WorldSample>(map.Probe(view, .5, .5, default));
        Assert.True(sample.Predicted);
        Assert.NotEmpty(sample.Biome);
        using var seed = new SeedWorldSource(12345, "1.21.4");
        Assert.True(await seed.FindStructureAsync(0, -1408, -1264, 5, default) is { X: -1408, Z: -1264 });
        using var newer = new SeedWorldSource(-1234, "1.21.5");
        var chunk = await newer.LoadChunkAsync(new(WorldDimension.Overworld, -1, 0), default);
        Assert.Equal(ChunkFidelity.ApproximateHeightmap, chunk?.Fidelity);
    }

    [Fact]
    public async Task AnvilAndVoxelViewsUseOnlySavedChunks()
    {
        var level = Path.Combine(scratch.FullName, "level.dat");
        new NbtFile(new NbtCompound("") { new NbtCompound("Data")
        {
            new NbtString("LevelName", "Fixture"), new NbtInt("SpawnX", 8), new NbtInt("SpawnZ", 8),
            new NbtLong("RandomSeed", 7), new NbtInt("DataVersion", 3105)
        }}).SaveToFile(level, NbtCompression.GZip);
        var region = Path.Combine(scratch.CreateSubdirectory("region").FullName, "r.0.0.mca");
        var data = new NbtFile(new NbtCompound("")
        {
            new NbtInt("xPos", 0), new NbtInt("zPos", 0), new NbtInt("yPos", -4),
            new NbtList("sections", [new NbtCompound
            {
                new NbtByte("Y", 4),
                new NbtCompound("block_states") { new NbtList("palette", [
                    new NbtCompound { new NbtString("Name", "minecraft:stone") }]) },
                new NbtCompound("biomes") { new NbtList("palette", [new NbtString("minecraft:plains")]) }
            }]),
            new NbtInt("DataVersion", 3105), new NbtString("Status", "minecraft:full")
        }).SaveToBuffer(NbtCompression.ZLib);
        byte[] file = new byte[12288];
        file[2] = 2;
        file[3] = 1;
        BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(4096), 1);
        BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(8192), data.Length + 1);
        file[8196] = 2;
        data.CopyTo(file, 8197);
        File.WriteAllBytes(region, file);
        using (var source = WorldPreviewSession.OpenSave(scratch.FullName, default))
        {
            Assert.Equal("Fixture", source.Title);
            Assert.Equal(7L, source.Seed);
            var view = source.Initial(96, 64);
            Assert.Equal(8, view.X);
            Assert.Equal(8, view.Z);
            var plan = await source.RenderAsync(view, default);
            Assert.False(plan.Empty);
            Assert.Contains("stone", plan.Detail);
            Assert.Contains("plains", plan.Detail);
            var point = Assert.IsType<WorldSample>(source.Probe(view, .625, .375, default));
            Assert.Equal((12, 4), (point.X, point.Z));
            Assert.Equal(79, point.Y);
            Assert.Equal("minecraft:stone", point.Block);
            Assert.Equal("minecraft:plains", point.Biome);
            Assert.False(point.Predicted);
            Assert.True(point.Slime);
            var slime = await source.RenderAsync(view with { SlimeOverlay = true }, default);
            Assert.NotEqual(plan.Pixels[32 * 96 + 48], slime.Pixels[32 * 96 + 48]);
            Assert.Equal(0, slime.Pixels[0]);
            var highlighted = await source.RenderAsync(view with { HighlightBiome = "desert" }, default);
            Assert.NotEqual(plan.Pixels, highlighted.Pixels);
            Assert.Equal(plan.Pixels, (await source.RenderAsync(view, default)).Pixels);
            var nearby = await source.SurveyAsync(view, default);
            Assert.Contains(nearby.Places, place => place.Label.Contains("plains"));
            Assert.Equal(0, plan.Pixels[0]);
            Assert.NotEqual(0, plan.Pixels[32 * 96 + 48]);
            Assert.True((await source.RenderAsync(view with { Dimension = WorldDimension.End }, default)).Empty);
            Assert.True((await source.RenderAsync(view with { Slice = 32 }, default)).Empty);
            Assert.True((await source.RenderAsync(view with { X = -1_000 }, default)).Empty);
            var camera = view with { ThreeD = true, Scale = .15, Yaw = 25 };
            var orbit = await source.RenderAsync(camera, default);
            Assert.False(orbit.Empty);
            Assert.Contains("stone", orbit.Detail);
            Assert.Equal("minecraft:stone", source.Probe(camera, .5, .5, default)?.Block);
            var flight = camera with { FreeFlight = true };
            Assert.Null(source.Probe(flight, .5, .5, default));
            var perspective = await source.RenderAsync(flight, default);
            Assert.False(perspective.Empty);
            Assert.NotEqual(orbit.Pixels, perspective.Pixels);
            Assert.Equal(79, source.Probe(flight, .5, .5, default)?.Y);
            Assert.Equal(WorldPreviewSession.CanPredictTerrain, source.CanOverlaySeed);
            if (source.CanOverlaySeed)
            {
                var overlay = view with { SeedOverlay = true };
                var forecast = await source.RenderAsync(overlay, default);
                Assert.NotEqual(0, forecast.Pixels[0]);
                Assert.Equal(plan.Pixels[32 * 96 + 48], forecast.Pixels[32 * 96 + 48]);
                Assert.True(source.Probe(overlay, 0, 0, default)?.Predicted);
                Assert.False(source.Probe(overlay, .5, .5, default)?.Predicted);
                Assert.Equal(plan.Pixels, (await source.RenderAsync(overlay with { OverlayOpacity = 0 }, default)).Pixels);
                Assert.Equal(plan.Pixels, (await source.RenderAsync(view, default)).Pixels);
                var missing = camera with { X = -1000 };
                Assert.False((await source.RenderAsync(missing with { SeedOverlay = true }, default)).Empty);
                Assert.True((await source.RenderAsync(missing, default)).Empty);
            }
        }
        Assert.Equal(file, File.ReadAllBytes(region));
        Assert.Equal(2, scratch.GetFiles("*", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public async Task SpongePreviewNormalizesTheOccupiedBoundsAndSupportsSlices()
    {
        string path = Path.Combine(scratch.FullName, "sample.schem");
        new NbtFile(new NbtCompound("")
        {
            new NbtCompound("Schematic")
            {
                new NbtInt("Version", 3), new NbtShort("Width", 2), new NbtShort("Height", 2), new NbtShort("Length", 1),
                new NbtCompound("Blocks")
                {
                    new NbtCompound("Palette")
                    {
                        new NbtInt("minecraft:air", 0), new NbtInt("minecraft:stone", 1), new NbtInt("minecraft:sand", 2)
                    },
                    new NbtByteArray("Data", [0, 1, 0, 2])
                }
            }
        }).SaveToFile(path, NbtCompression.GZip);
        var original = File.ReadAllBytes(path);
        using var source = WorldPreviewSession.OpenSchematic(path, default);
        var view = source.Initial(120, 96);
        Assert.True(view.ThreeD);
        Assert.Equal(path, source.SchematicPath);
        Assert.Equal(original.LongLength, source.SchematicLength);
        Assert.Equal("1 × 2 × 1", source.SchematicSize);
        Assert.Equal("2 × 2 × 1", source.SchematicMetadata?.EnclosingSize);
        Assert.NotNull(source.MaterialColor(source.Palette[0].Name));
        Assert.Null(source.MaterialColor("minecraft:missing"));
        Assert.Equal(.5, view.X);
        Assert.Equal(2, source.Palette.Sum(item => item.Count));
        Assert.False((await source.RenderAsync(view, default)).Empty);
        var plan = await source.RenderAsync(view with { ThreeD = false }, default);
        var slice = await source.RenderAsync(view with { ThreeD = false, Slice = 0 }, default);
        Assert.Contains("sand", plan.Detail);
        Assert.Contains("stone", slice.Detail);
        Assert.NotEqual(plan.Pixels, slice.Pixels);
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task AmbientAndDirectionalLightingAffectDifferentPartsOfTheSameFace()
    {
        // A raised neighbour on the right casts a shadow over only part of the lower stone.
        string path = Path.Combine(scratch.FullName, "steps.schem");
        new NbtFile(new NbtCompound("")
        {
            new NbtCompound("Schematic")
            {
                new NbtInt("Version", 3), new NbtShort("Width", 2), new NbtShort("Height", 2), new NbtShort("Length", 1),
                new NbtCompound("Blocks")
                {
                    new NbtCompound("Palette") { new NbtInt("minecraft:air", 0), new NbtInt("minecraft:stone", 1) },
                    new NbtByteArray("Data", [1, 0, 0, 1])
                }
            }
        }).SaveToFile(path, NbtCompression.GZip);
        using var source = WorldPreviewSession.OpenSchematic(path, default);
        var view = new WorldView(1, .5, .025, 80, 40, ThreeD: true);
        Assert.True(view.SmoothLighting && view.DirectionalShadows);
        Assert.Equal(42, view.PitchDegrees);
        view = view with { PitchDegrees = 60, SmoothLighting = false, DirectionalShadows = false };
        var flat = await source.RenderAsync(view, default);
        Assert.Equal(0, source.Probe(view, .125, .5, default)?.Y);
        var ambient = await source.RenderAsync(view with { SmoothLighting = true }, default);
        var sun = await source.RenderAsync(view with { DirectionalShadows = true }, default);
        const int left = 20 * 80 + 10, right = 20 * 80 + 30;
        Assert.True(ambient.Pixels[left] < flat.Pixels[left] && ambient.Pixels[right] < flat.Pixels[right]);
        Assert.Equal(flat.Pixels[left], sun.Pixels[left]);
        Assert.True(sun.Pixels[right] < flat.Pixels[right]);
        Assert.NotEqual(flat.Pixels, (await source.RenderAsync(view.Look(0, -30), default)).Pixels);
    }

    [Theory]
    [InlineData(0, 0, 0, false)]
    [InlineData(0, 15, 0, true)]
    [InlineData(1234, -7, 354, true)]
    [InlineData(-993, -244434, 1543660, true)]
    [InlineData(-993, -244444, 1543660, false)]
    public void JavaSlimeGridIncludesSignedOverflow(long seed, int x, int z, bool expected) =>
        Assert.Equal(expected, WorldPreviewSession.IsSlimeChunk(seed, x, z));

    [Fact]
    public async Task SeedModesAndBudgetsAreExplicit()
    {
        using var map = WorldPreviewSession.OpenSeed("hello", "", true, default);
        Assert.Equal(99162322L, map.Seed);
        var view = map.Initial(120, 90);
        Assert.False((await map.RenderAsync(view, default)).Empty);
        var point = Assert.IsType<WorldSample>(map.Probe(view, .25, .5, default));
        Assert.Equal((-24, 0), (point.X, point.Z));
        Assert.Equal(WorldPreviewSession.IsSlimeChunk(99162322, -2, 0), point.Slime);
        Assert.Null(map.Probe(view, double.NaN, .5, default));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => map.RenderAsync(view with { PitchDegrees = 0 }, default));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => map.RenderAsync(view with { PitchDegrees = double.NaN }, default));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => map.RenderAsync(view with { OverlayOpacity = 1.01 }, default));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => map.RenderAsync(view with { SeedOverlay = true }, default));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => map.RenderAsync(view with { Width = 20000 }, default));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => map.RenderAsync(view with { Scale = double.NaN }, default));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => map.RenderAsync(view with { X = -30_000_001 }, default));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => map.RenderAsync(view with { ThreeD = true }, default));
        if (!WorldPreviewSession.CanPredictTerrain)
            Assert.Throws<PlatformNotSupportedException>(() => WorldPreviewSession.OpenSeed("0", "1.20", false, default));
        var cancelled = new CancellationToken(true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => map.RenderAsync(view, cancelled));
        Assert.ThrowsAny<OperationCanceledException>(() => WorldPreviewSession.OpenSave(scratch.FullName, cancelled));
        Assert.ThrowsAny<OperationCanceledException>(() => WorldPreviewSession.OpenSchematic("missing", cancelled));
        map.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => map.RenderAsync(view, default));
    }

    [Theory]
    [InlineData(false, 0, 42)]
    [InlineData(true, 75, 5)]
    [InlineData(true, -50, 89)]
    public void ZoomKeepsThePointerOnTheSameBlock(bool orbit, double yaw, double pitch)
    {
        var view = new WorldView(-152.25, 200, .3, 640, 350, ThreeD: orbit, Yaw: yaw) { PitchDegrees = pitch };
        var before = view.Pan(73, -37);
        var after = view.Zoom(.125, 73, -37).Pan(73, -37);
        Assert.Equal(before.X, after.X, 8);
        Assert.Equal(before.Z, after.Z, 8);
    }

    [Fact]
    public void FreeFlightMatchesTheSharedCameraAndKeepsTheEyeStillWhenLooking()
    {
        var view = new WorldView(12, 34, .13, 320, 200, ThreeD: true) { FreeFlight = true };
        var before = view.FlightCamera().Frame(0, 0, 63, 319, view.Width, view.Height, 1);
        var turned = view.Look(90, -100);
        var after = turned.FlightCamera().Frame(0, 0, 63, 319, view.Width, view.Height, 1);
        Assert.False(after.Orthographic);
        Assert.True(System.Numerics.Vector3.Distance(before.Eye, after.Eye) < .0001f);
        Assert.Equal(5, turned.PitchDegrees);
        var moved = turned.Fly(2, 3, 400);
        Assert.Equal(turned.X + 3, moved.X, 8);
        Assert.Equal(turned.Z + 2, moved.Z, 8);
        Assert.Equal(348, moved.ElevationOffset);
        Assert.Equal(89, moved.Look(0, 500).PitchDegrees);
    }
}

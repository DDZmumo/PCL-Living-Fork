// SPDX-License-Identifier: MPL-2.0
using System.Buffers.Binary;
using fNbt;
using PCLLF.Desktop.Backend;
using PCLLF.WorldPreview.Core;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class WorldPreviewTests : IDisposable
{
    private readonly DirectoryInfo scratch = Directory.CreateTempSubdirectory("pcllf-viewer-tests-");
    public void Dispose() => scratch.Delete(true);

    [Fact]
    public async Task AnvilAndVoxelViewsUseOnlySavedChunks()
    {
        var level = Path.Combine(scratch.FullName, "level.dat");
        new NbtFile(new NbtCompound("") { new NbtCompound("Data")
        {
            new NbtString("LevelName", "Fixture"), new NbtInt("SpawnX", 8), new NbtInt("SpawnZ", 8),
            new NbtLong("RandomSeed", 42), new NbtInt("DataVersion", 3105)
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
            Assert.Equal(42L, source.Seed);
            var view = source.Initial(96, 64);
            Assert.Equal(8, view.X);
            Assert.Equal(8, view.Z);
            var plan = await source.RenderAsync(view, default);
            Assert.False(plan.Empty);
            Assert.Contains("stone", plan.Detail);
            Assert.Contains("plains", plan.Detail);
            var nearby = await source.SurveyAsync(view, default);
            Assert.Contains(nearby.Places, place => place.Label.Contains("plains"));
            Assert.Equal(0, plan.Pixels[0]);
            Assert.NotEqual(0, plan.Pixels[32 * 96 + 48]);
            Assert.True((await source.RenderAsync(view with { Dimension = WorldDimension.End }, default)).Empty);
            Assert.True((await source.RenderAsync(view with { Slice = 32 }, default)).Empty);
            Assert.True((await source.RenderAsync(view with { X = -1_000 }, default)).Empty);
            var orbit = await source.RenderAsync(view with { ThreeD = true, Scale = .15, Yaw = 25 }, default);
            Assert.False(orbit.Empty);
            Assert.Contains("stone", orbit.Detail);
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
    [InlineData(false, 0)]
    [InlineData(true, 75)]
    public void ZoomKeepsThePointerOnTheSameBlock(bool orbit, double yaw)
    {
        var view = new WorldView(-152.25, 200, .3, 640, 350, ThreeD: orbit, Yaw: yaw);
        var before = view.Pan(73, -37);
        var after = view.Zoom(.125, 73, -37).Pan(73, -37);
        Assert.Equal(before.X, after.X, 8);
        Assert.Equal(before.Z, after.Z, 8);
    }
}

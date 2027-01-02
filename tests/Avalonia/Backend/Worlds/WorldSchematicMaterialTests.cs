// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Text;
using fNbt;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class WorldSchematicMaterialTests : IDisposable
{
    private readonly DirectoryInfo scratch = Directory.CreateTempSubdirectory("pcllf-schematic-material-");
    public void Dispose() => scratch.Delete(true);

    // Synthetic solid 1×1 RGBA PNGs. No game files are needed by these tests.
    private const string Red = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAAEElEQVR4AQEFAPr/AMZQNP8FdAJKHz64xwAAAABJRU5ErkJggg==";
    private const string Green = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAAEElEQVR4AQEFAPr/ACimZv8EYgI02CbNFwAAAABJRU5ErkJggg==";
    private const string Blue = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAAEElEQVR4AQEFAPr/ADNmzP8EmgJlKtYOYwAAAABJRU5ErkJggg==";
    private const string Translucent = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAAEElEQVR4AQEFAPr/AERVZqADgAGgW0k4VAAAAABJRU5ErkJggg==";

    private string Archive(string name, params (string Path, string Content)[] entries)
    {
        string file = Path.Combine(scratch.FullName, name);
        using var zip = ZipFile.Open(file, ZipArchiveMode.Create);
        foreach (var entry in entries)
        {
            using var stream = zip.CreateEntry("assets/" + entry.Path).Open();
            stream.Write(entry.Path.EndsWith(".png", StringComparison.Ordinal)
                ? Convert.FromBase64String(entry.Content) : Encoding.UTF8.GetBytes(entry.Content));
        }
        return file;
    }

    private string Schematic(params string[] states)
    {
        var palette = new NbtCompound("Palette");
        for (int i = 0; i < states.Length; i++) palette.Add(new NbtInt(states[i], i));
        string file = Path.Combine(scratch.FullName, "blocks.schem");
        new NbtFile(new NbtCompound("")
        {
            new NbtCompound("Schematic")
            {
                new NbtInt("Version", 3), new NbtShort("Width", (short)states.Length),
                new NbtShort("Height", 1), new NbtShort("Length", 1),
                new NbtCompound("Blocks")
                {
                    palette, new NbtByteArray("Data", Enumerable.Range(0, states.Length).Select(i => (byte)i).ToArray())
                }
            }
        }).SaveToFile(file, NbtCompression.GZip);
        return file;
    }

    private static WorldView Plan(int width) => new(width * .5, .5, 1d / 32, width * 32, 32)
    {
        SmoothLighting = false, DirectionalShadows = false
    };

    [Fact]
    public async Task PackOverridesJarAndSnapshotsModTexturesBeforeTheFirstFrame()
    {
        string file = Schematic("minecraft:stone", "minecraft:sand", "decor:tile");
        string jar = Archive("client.jar", ("minecraft/textures/block/stone.png", Red),
            ("minecraft/textures/block/sand.png", Green),
            ("minecraft/lang/en_us.json", """{"block.minecraft.sand":"Jar sand"}"""));
        string mods = scratch.CreateSubdirectory("mods").FullName;
        string mod = Archive("mods/decor.jar", ("decor/textures/block/tile.png", Translucent),
            ("decor/lang/en_us.json", """{"block.decor.tile":"Mod tile"}"""));
        string low = Archive("low.zip", ("minecraft/textures/block/stone.png", Green));
        string high = Archive("high.zip", ("minecraft/textures/block/stone.png", Blue));
        using var session = WorldPreviewSession.OpenSchematic(file, default, jar, mods, [low, high]);
        foreach (var path in new[] { jar, mod, low, high })
        {
            using var exclusive = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Assert.True(exclusive.Length > 0);
        }
        Assert.True(session.HasSchematicTextures);
        Assert.Equal("Jar sand", session.SchematicBlock("minecraft:sand")?.Name);
        var tile = Assert.IsType<SchematicBlockInfo>(session.SchematicBlock("decor:tile"));
        Assert.Equal("Mod tile", tile.Name);
        Assert.False(tile.IsMissing || tile.IsModAbsent);
        var icon = Assert.IsType<int[]>(tile.IconPixels);
        Assert.Equal(24 * 24, icon.Length);
        Assert.Equal(0, icon[0]);
        Assert.Equal(160u, (uint)icon[6 * 24 + 12] >> 24);
        Assert.All(icon, color =>
        {
            uint alpha = (uint)color >> 24;
            Assert.True(((color >> 16) & 255) <= alpha && ((color >> 8) & 255) <= alpha && (color & 255) <= alpha);
        });
        var frame = await session.RenderAsync(Plan(3), default);
        Assert.Equal(unchecked((int)0xff3366cc), frame.Pixels[16 * frame.Width + 16]);
        Assert.Equal(unchecked((int)0xff28a666), frame.Pixels[16 * frame.Width + 48]);
        Assert.Equal(160u, (uint)frame.Pixels[16 * frame.Width + 80] >> 24);
        using var original = WorldPreviewSession.OpenSchematic(file, default, jar, mods);
        Assert.Equal(unchecked((int)0xffc65034), original.MaterialColor("minecraft:stone"));
    }

    [Fact]
    public async Task VariantsOfOneBlockUseTheirOwnModelAndShareOneStatisticsEntry()
    {
        string file = Schematic("decor:panel[half=left]", "decor:panel[half=right]");
        string mods = scratch.CreateSubdirectory("mods").FullName;
        Archive("mods/decor.jar",
            ("decor/blockstates/panel.json", """
                {"variants":{"half=left":{"model":"decor:block/left"},"half=right":{"model":"decor:block/right"}}}
                """),
            ("decor/models/block/left.json", """
                {"textures":{"surface":"decor:block/a"},"elements":[{"from":[0,0,0],"to":[8,16,16],"faces":{"up":{"texture":"#surface"}}}]}
                """),
            ("decor/models/block/right.json", """
                {"textures":{"surface":"decor:block/b"},"elements":[{"from":[8,0,0],"to":[16,16,16],"faces":{"up":{"texture":"#surface"}}}]}
                """),
            ("decor/textures/block/a.png", Red), ("decor/textures/block/b.png", Blue));
        using var session = WorldPreviewSession.OpenSchematic(file, default, modsDirectory: mods);
        Assert.Equal(2, Assert.Single(session.Palette).Count);
        var panel = Assert.IsType<SchematicBlockInfo>(session.SchematicBlock("decor:panel"));
        Assert.Contains(Assert.IsType<int[]>(panel.IconPixels), color => color != 0);
        var view = Plan(2);
        var frame = await session.RenderAsync(view, default);
        Assert.Equal(unchecked((int)0xffc65034), frame.Pixels[16 * frame.Width + 8]);
        Assert.Equal(unchecked((int)0xff3366cc), frame.Pixels[16 * frame.Width + 56]);
        Assert.Null(session.Probe(view, .375, .5, default));
        Assert.Null(session.Probe(view, .625, .5, default));
        Assert.Equal("decor:panel", session.Probe(view, .875, .5, default)?.Block);
    }

    [Fact]
    public async Task InvalidTextureAndMissingNamespaceBothFallBackButHaveDifferentReasons()
    {
        string file = Schematic("decor:broken", "absent:tile", "minecraft:stone");
        string mods = scratch.CreateSubdirectory("mods").FullName;
        Archive("mods/decor.jar", ("decor/textures/block/broken.png", "AQID"));
        using var session = WorldPreviewSession.OpenSchematic(file, default, modsDirectory: mods);
        Assert.False(session.HasSchematicTextures);
        Assert.True(session.SchematicBlock("decor:broken") is { IsMissing: true, IsModAbsent: false, IconPixels: null });
        Assert.True(session.SchematicBlock("absent:tile") is { IsMissing: true, IsModAbsent: true, IconPixels: null });
        Assert.True(session.SchematicBlock("minecraft:stone") is { IsMissing: true, IsModAbsent: false });
        Assert.False((await session.RenderAsync(Plan(3), default)).Empty);
    }
}

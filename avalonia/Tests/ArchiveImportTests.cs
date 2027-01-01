// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Security.Cryptography;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class ArchiveImportTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("pcllf-import-").FullName;
    private const string Manifest = """
        {"formatVersion":1,"game":"minecraft","files":[],"dependencies":{"minecraft":"1.20.1"}}
        """;
    private const string Version = """
        {"id":"1.20.1","mainClass":"net.minecraft.client.main.Main","libraries":[],
         "arguments":{"jvm":[],"game":[]},"pcllfIsolated":true}
        """;

    public void Dispose() => Directory.Delete(root, true);

    private static string Write(string directory, string relative, string text)
    {
        string path = Path.Combine(directory, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    [Theory]
    [InlineData("overrides/PCL/Setup.ini", "VersionArgumentIndieV2:False")]
    [InlineData("client-overrides/PCL/Setup.ini", "VersionArgumentIndie:2")]
    [InlineData("client-overrides/pcl/setup.INI", "VersionArgumentIndieV2:False\nVersionArgumentIndieV2:broken")]
    public async Task ImportedPackOverridesCannotSelectTheSharedDirectory(string entry, string original)
    {
        var pack = Path.Combine(root, ".pack");
        Write(pack, "modrinth.index.json", Manifest);
        Write(pack, entry, original + "\nCustomInfo:保留备注");
        var existing = Path.Combine(root, "versions", "existing");
        var oldIni = Write(existing, "PCL/Setup.ini", "VersionArgumentIndieV2:False");
        Write(existing, "existing.json", Version);
        Write(existing, "existing.jar", "fixture");
        var stage = Directory.CreateDirectory(Path.Combine(root, ".install")).FullName;
        await Modpacks.Populate(pack, stage, "new", 1, new Progress<Transfer>(), default);
        var lines = File.ReadAllLines(Path.Combine(stage, "PCL", "Setup.ini"));
        Assert.Contains("CustomInfo:保留备注", lines);
        Assert.Contains("VersionArgumentIndie:1", lines);
        Assert.Equal("VersionArgumentIndieV2:True", Assert.Single(lines, s => s.StartsWith("VersionArgumentIndieV2:")));
        Write(stage, "new.json", Version);
        Write(stage, "new.jar", "fixture");
        Directory.Move(stage, Path.Combine(root, "versions", "new"));

        var games = new InstanceService().Scan(root, default);
        var added = games.Single(g => g.Id == "new");
        Assert.Equal(added.Folder, added.Data);
        Assert.Equal(root, games.Single(g => g.Id == "existing").Data);
        Assert.Equal("VersionArgumentIndieV2:False", File.ReadAllText(oldIni));
    }

    [Fact]
    public async Task PackManifestFilesAlsoPassThroughFinalIsolationCheck()
    {
        var stage = Path.Combine(root, ".install");
        var setup = Write(stage, "PCL/Setup.ini", "VersionArgumentIndieV2:False");
        // A pre-verified local file takes exactly the normal download path without network I/O.
        byte[] bytes = File.ReadAllBytes(setup);
        string row = $$"""
            [{"path":"PCL/Setup.ini","hashes":{"sha512":"{{Convert.ToHexString(SHA512.HashData(bytes))}}"},
              "fileSize":{{bytes.Length}},"downloads":["https://cdn.modrinth.com/data/fixture"]}]
            """;
        var pack = Path.Combine(root, ".pack");
        Write(pack, "modrinth.index.json", Manifest.Replace("[]", row));
        await Modpacks.Populate(pack, stage, "pack", 1, new Progress<Transfer>(), default);
        Assert.True(InstanceCatalogService.ResolveInstanceIsolation(stage, false));
    }

    [Fact]
    public async Task LastOverrideWinsForNotesButCannotResetIsolation()
    {
        var pack = Path.Combine(root, ".pack");
        Write(pack, "modrinth.index.json", Manifest);
        Write(pack, "overrides/PCL/Setup.ini", "VersionArgumentIndieV2:True\nCustomInfo:base");
        Write(pack, "client-overrides/PCL/Setup.ini", "VersionArgumentIndieV2:False\nCustomInfo:client");
        var stage = Directory.CreateDirectory(Path.Combine(root, ".install")).FullName;
        await Modpacks.Populate(pack, stage, "pack", 1, new Progress<Transfer>(), default);
        Assert.True(InstanceCatalogService.ResolveInstanceIsolation(stage, false));
        Assert.Contains("CustomInfo:client", File.ReadAllLines(Path.Combine(stage, "PCL", "Setup.ini")));
    }

    private static void WriteLevel(Stream output)
    {
        using var gzip = new GZipStream(output, CompressionMode.Compress);
        // Named root compound containing a Data compound. Older worlds may omit LastPlayed.
        gzip.Write([10, 0, 0, 10, 0, 4, 68, 97, 116, 97, 0, 0]);
    }

    private string Archive(string name, params string[] entries)
    {
        var archive = Path.Combine(root, name + ".zip");
        using var zip = ZipFile.Open(archive, ZipArchiveMode.Create);
        foreach (var path in entries)
        {
            using var stream = zip.CreateEntry(path).Open();
            if (path.EndsWith("level.dat", StringComparison.Ordinal)) WriteLevel(stream);
            else stream.WriteByte(42);
        }
        return archive;
    }

    [Theory]
    [InlineData(106)]
    [InlineData(107)]
    [InlineData(128)]
    public async Task WorldBackupsWithLongNamesCanBeRestoredWithoutReplacingTheSource(int length)
    {
        var saves = Path.Combine(root, "saves");
        var source = Directory.CreateDirectory(Path.Combine(saves, new string('a', length))).FullName;
        using (var file = File.Create(Path.Combine(source, "level.dat"))) WriteLevel(file);
        var archive = await LibraryFiles.Backup(source, Path.Combine(root, "backups"), default);
        Assert.Equal(Path.GetFileNameWithoutExtension(archive), LibraryFiles.Leaf(Path.GetFileNameWithoutExtension(archive)));
        await GameFiles.RestoreWorldAsync(archive, saves, default);
        await GameFiles.RestoreWorldAsync(archive, saves, default);
        Assert.Equal(3, Directory.GetDirectories(saves).Length);
        foreach (var world in Directory.GetDirectories(saves))
        {
            Assert.Equal(Path.GetFileName(world), LibraryFiles.Leaf(Path.GetFileName(world)));
            Assert.True(File.Exists(Path.Combine(world, "level.dat")));
        }
    }

    [Fact]
    public async Task WrappedWorldIsPromotedAndLegacyLongArchiveNamesStillWork()
    {
        var archive = Archive(new string('w', 107) + "-20261231-010101-abcde",
            "Map/level.dat", "Map/region/r.0.0.mca", "README.txt");
        var saves = Path.Combine(root, "saves");
        await GameFiles.RestoreWorldAsync(archive, saves, default);
        var world = Assert.Single(Directory.GetDirectories(saves));
        Assert.InRange(Path.GetFileName(world).Length, 1, 128);
        Assert.True(File.Exists(Path.Combine(world, "level.dat")));
        Assert.True(File.Exists(Path.Combine(world, "region", "r.0.0.mca")));
        Assert.False(Directory.Exists(Path.Combine(world, "Map")));
        Assert.True(File.Exists(archive));
    }

    [Theory]
    [InlineData("other.dat", null)]
    [InlineData("nested/deeper/level.dat", null)]
    [InlineData("one/level.dat", "two/level.dat")]
    [InlineData("level.dat", "two/level.dat")]
    public async Task RejectsMissingOrAmbiguousWorldsWithoutPublishing(string first, string? second)
    {
        var saves = Directory.CreateDirectory(Path.Combine(root, "saves")).FullName;
        var archive = second == null ? Archive("Map", first) : Archive("Map", first, second);
        await Assert.ThrowsAsync<InvalidDataException>(() => GameFiles.RestoreWorldAsync(archive, saves, default));
        Assert.Empty(Directory.GetFileSystemEntries(saves));
    }

    [Fact]
    public async Task RejectsLinkedEntriesEvenWhenAValidWorldIsPresent()
    {
        var saves = Path.Combine(root, "saves");
        var archive = Archive("linked", "level.dat");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Update))
            zip.CreateEntry("region").ExternalAttributes = unchecked((int)0xa1ff0000);
        await Assert.ThrowsAsync<IOException>(() => GameFiles.RestoreWorldAsync(archive, saves, default));
        Assert.Empty(Directory.GetFileSystemEntries(saves));
    }

    [Fact]
    public void LongNamesKeepUnicodeScalarsAndLeaveRoomForTheTemporaryExtension()
    {
        string emoji = LibraryFiles.FitLeaf(new string('a', 105) + "🌍", "-20261231-010101-abcde", ".zip.partial");
        Assert.Equal(new string('a', 105) + "-20261231-010101-abcde", emoji);
        string chinese = LibraryFiles.FitLeaf(new string('世', 85), "-20261231-010101-abcde", ".zip.partial");
        Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(chinese + ".zip.partial"), 1, 255);
    }

    [Fact]
    public async Task DamagedOrCancelledWorldImportLeavesOnlyOriginalFiles()
    {
        var saves = Directory.CreateDirectory(Path.Combine(root, "saves")).FullName;
        var original = Write(saves, "Map/level.dat", "original");
        var archive = Path.Combine(root, "Map.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        using (var file = zip.CreateEntry("level.dat").Open()) file.Write("damaged"u8);
        await Assert.ThrowsAsync<InvalidDataException>(() => GameFiles.RestoreWorldAsync(archive, saves, default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            GameFiles.RestoreWorldAsync(Archive("Valid", "level.dat"), saves, new CancellationToken(true)));
        await Assert.ThrowsAnyAsync<IOException>(() =>
            GameFiles.RestoreWorldAsync(Archive("Invalid", "level.dat", "../outside"), saves, default));
        Assert.Equal("original", File.ReadAllText(original));
        Assert.Single(Directory.GetFileSystemEntries(saves));
        Assert.False(File.Exists(Path.Combine(saves, "outside")));
    }

    [Fact]
    public async Task NewCopyNameReservesSpaceForTheSuffixAndSkipsExistingDestinations()
    {
        var game = new Instance(root, new string('i', 128), "1.20.1", null);
        Write(game.Folder, game.Id + ".json", Version);
        Write(game.Folder, game.Id + ".jar", "client");
        var archive = await LibraryFiles.Backup(game.Folder, Path.Combine(root, "backups"), default);
        var occupied = GameFiles.NewCopyName(game);
        var original = Write(root, "versions/" + occupied, "keep");
        var name = GameFiles.NewCopyName(game);
        Assert.NotEqual(occupied, name);
        Assert.Equal(name, LibraryFiles.Leaf(name));
        await GameFiles.RestoreCopy(game, archive, name, default);
        Assert.Equal("keep", File.ReadAllText(original));
        Assert.Equal("client", File.ReadAllText(Path.Combine(root, "versions", name, name + ".jar")));
    }
}

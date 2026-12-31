// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class AssetLibraryTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("assets-test-").FullName;
    private Instance Game => new(root, "Local", "1.21.1", null) { Isolated = true };
    private static readonly IProgress<Transfer> Progress = new Progress<Transfer>();
    public void Dispose() => Directory.Delete(root, true);

    private string Write(string relative, string text = "source")
    {
        string path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private string Pack(string name, string metadata)
    {
        var path = Path.Combine(root, name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(zip.CreateEntry(metadata).Open()))
            writer.Write("""{"pack":{"description":"My textures","pack_format":20}}""");
        using var icon = zip.CreateEntry("pack.png").Open();
        icon.Write([1, 2, 3]);
        return path;
    }

    [Fact]
    public void PacksUseSharedMetadataAndPreserveLocksAcrossRecycle()
    {
        var library = new AssetLibrary(Game, AssetKind.ResourcePack);
        var source = Pack("First.zip", "pack.mcmeta");
        var other = Pack("Second.zip", "pack.mcmeta");
        library.Import([source, other], Progress, default);
        var files = library.List(default);
        Assert.Equal(2, files.Length);
        var view = library.Preview(files[0], default);
        Assert.Contains("My textures", view.Detail);
        Assert.Contains("20", view.Detail);
        Assert.Equal(new byte[] { 1, 2, 3 }, view.Image);
        library.Lock(files, true, default);
        Assert.All(library.List(default), file => Assert.True(file.Locked));
        library.Recycle(files, default);
        Assert.Empty(library.List(default));
        var bin = new AssetLibrary(Game, AssetKind.ResourcePack, trash: true);
        Assert.Equal(2, bin.List(default).Length);
        bin.Recycle(bin.List(default), default);
        Assert.All(library.List(default), file => Assert.True(file.Locked));
        library.Lock(library.List(default), false, default);
        Assert.All(library.List(default), file => Assert.False(file.Locked));
        Assert.True(File.Exists(source));
    }

    [Fact]
    public void InvalidShaderOrDuplicateDoesNotPublishPartialBatch()
    {
        var library = new AssetLibrary(Game, AssetKind.ShaderPack);
        var good = Pack("Valid.zip", "shaders/entry.fsh");
        var bad = Pack("Resource.zip", "pack.mcmeta");
        Assert.ThrowsAny<IOException>(() => library.Import([good, bad], Progress, default));
        Assert.Empty(Directory.EnumerateFileSystemEntries(library.DirectoryPath));
        library.Import([good], Progress, default);
        Assert.ThrowsAny<IOException>(() => library.Import([good], Progress, default));
        Assert.Single(library.List(default));
        Assert.ThrowsAny<OperationCanceledException>(() => library.Import([bad], Progress, new CancellationToken(true)));
        Assert.True(File.Exists(good));
    }

    [Fact]
    public void FolderExportSkipsRecycledItemsAndKeepsTheOriginal()
    {
        var game = Game with { Isolated = false };
        var files = new AssetLibrary(game, AssetKind.Schematic);
        var a = Write("input/Builds/part.schem");
        Write("input/Builds/part2.nbt");
        Write("input/Builds/old.txt");
        files.Import([Path.GetDirectoryName(a)!], Progress, default);
        var child = new AssetLibrary(game, AssetKind.Schematic, "Builds");
        Assert.Equal(2, child.List(default).Length);
        child.Recycle([child.List(default).Single(e => e.Name == "part2.nbt")], default);
        var target = Directory.CreateDirectory(Path.Combine(root, "exports")).FullName;
        files.Export(files.List(default), target, Progress, default);
        using var archive = ZipFile.OpenRead(Path.Combine(target, "Builds.zip"));
        Assert.Equal(new[] { "old.txt", "part.schem" }, archive.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
        using var reader = new StreamReader(archive.GetEntry("part.schem")!.Open());
        Assert.Equal("source", reader.ReadToEnd());
        Assert.True(File.Exists(a));
        Assert.ThrowsAny<IOException>(() => files.Export(files.List(default), child.DirectoryPath, Progress, default));
        Assert.ThrowsAny<IOException>(() => new AssetLibrary(game, AssetKind.Schematic, "../other").List(default));
    }

    [Fact]
    public void StaleOrConflictingScreenshotIsNeverOverwritten()
    {
        var library = new AssetLibrary(Game, AssetKind.Screenshot);
        library.Import([Write("a.PNG"), Write("b.bmp")], Progress, default);
        var selection = library.List(default);
        var original = library.Resolve(selection[1]);
        File.AppendAllText(original, " changed");
        Assert.ThrowsAny<IOException>(() => library.Recycle(selection, default));
        Assert.Equal(2, library.List(default).Length);
        var updated = library.List(default);
        library.Recycle(updated, default);
        var trash = new AssetLibrary(Game, AssetKind.Screenshot, trash: true);
        File.WriteAllText(original, "new");
        Assert.ThrowsAny<IOException>(() => trash.Recycle(trash.List(default), default));
        Assert.Equal("new", File.ReadAllText(original));
        Assert.Equal(2, trash.List(default).Length);
        Assert.Equal("source changed", File.ReadAllText(Path.Combine(trash.DirectoryPath, Path.GetFileName(original))));
    }

    [Fact]
    public void UnixLinksAreNotListedOrFollowedDuringCopy()
    {
        if (OperatingSystem.IsWindows()) return;
        var library = new AssetLibrary(Game, AssetKind.Schematic);
        Directory.CreateDirectory(library.DirectoryPath);
        var source = Write("outside.nbt");
        File.CreateSymbolicLink(Path.Combine(library.DirectoryPath, "link.nbt"), source);
        Assert.Empty(library.List(default));
        var folder = Directory.CreateDirectory(Path.Combine(root, "external")).FullName;
        File.CreateSymbolicLink(Path.Combine(folder, "part.schem"), source);
        Assert.ThrowsAny<IOException>(() => library.Import([folder], Progress, default));
        Assert.Equal("source", File.ReadAllText(source));
        Assert.False(Directory.Exists(Path.Combine(library.DirectoryPath, "external")));
    }

    [Fact]
    public async Task LockedRenameMigratesThePreferenceAndNeverQueriesModrinth()
    {
        var library = new AssetLibrary(Game, AssetKind.ResourcePack);
        library.Import([Pack("Base.zip", "pack.mcmeta")], Progress, default);
        var file = Assert.Single(library.List(default));
        library.Lock([file], true, default);
        library.Rename(file, "Renamed.zip", default);
        var renamed = Assert.Single(library.List(default));
        Assert.True(renamed.Locked);
        Assert.Equal("Renamed.zip", renamed.Name);
        Assert.Empty(await library.CheckUpdates([renamed], Progress, default,
            (_, _, _) => throw new InvalidOperationException("Unexpected POST"),
            (_, _) => throw new InvalidOperationException("Unexpected GET")));
        var other = Path.Combine(library.DirectoryPath, "Existing.zip");
        File.WriteAllText(other, "preserved");
        Assert.ThrowsAny<IOException>(() => library.Rename(renamed, "Existing.zip", default));
        Assert.ThrowsAny<IOException>(() => library.Rename(renamed, "../Escape.zip", default));
        Assert.ThrowsAny<IOException>(() => library.Rename(renamed, "Wrong.jar", default));
        Assert.Equal("preserved", File.ReadAllText(other));
        Assert.True(File.Exists(library.Resolve(renamed)));
    }

    private sealed class InlineProgress(Action<Transfer> action) : IProgress<Transfer>
    {
        public void Report(Transfer value) => action(value);
    }

    [Theory]
    [InlineData(AssetKind.ShaderPack)]
    [InlineData(AssetKind.ResourcePack)]
    public async Task MatchingUpdateRechecksLocksAndRollsBackCancellation(AssetKind kind)
    {
        var library = new AssetLibrary(Game, kind);
        var shader = kind == AssetKind.ShaderPack;
        var part = shader ? "shaders/main.fsh" : "pack.mcmeta";
        var source = Pack("Old.zip", part);
        var upgraded = Pack("New.zip", part);
        using (var zip = ZipFile.Open(upgraded, ZipArchiveMode.Update)) zip.CreateEntry("updated.txt");
        library.Import([source], Progress, default);
        var item = Assert.Single(library.List(default));
        var original = File.ReadAllBytes(source);
        var payload = File.ReadAllBytes(upgraded);
        string oldHash = Convert.ToHexStringLower(SHA512.HashData(original));
        string newHash = Convert.ToHexStringLower(SHA512.HashData(payload));
        string channel = "release";
        string category = shader ? "shader" : "resourcepack";

        Task<JObject> Post(string route, object body, CancellationToken ct)
        {
            Assert.Contains(oldHash, JObject.FromObject(body).ToString());
            var newer = route == "version_files/update_individual";
            var record = JObject.FromObject(new
            {
                project_id = "Project", id = newer ? "v2" : "v1", version_number = newer ? "2" : "1",
                version_type = newer ? channel : "release", game_versions = new[] { Game.Version },
                loaders = new[] { shader ? "iris" : "minecraft" },
                date_published = DateTimeOffset.UnixEpoch.AddDays(newer ? 2 : 1),
                files = new[] { new { filename = newer ? "New.zip" : "Old.zip", primary = true,
                    hashes = new { sha512 = newer ? newHash : oldHash }, size = newer ? payload.Length : original.Length,
                    url = "https://cdn.modrinth.com/data/Project/versions/v2/New.zip" } }
            });
            return Task.FromResult(new JObject { [oldHash] = record });
        }
        Task<AssetUpdate[]> Check() => library.CheckUpdates([item], Progress, default, Post,
            (_, _) => Task.FromResult<JToken>(new JArray(new JObject { ["id"] = "Project", ["project_type"] = category })));
        Task FetchFile(Fetch file, CancellationToken ct) => File.WriteAllBytesAsync(file.Target, payload, ct);
        channel = "beta";
        Assert.Empty(await Check());
        channel = "release";
        string real = category;
        category = "mod";
        Assert.Empty(await Check());
        category = real;
        var plan = await Check();
        Assert.Equal("New.zip", Assert.Single(plan).Name);
        var target = Path.Combine(library.DirectoryPath, "New.zip");
        File.WriteAllText(target, "keep");
        await Assert.ThrowsAnyAsync<IOException>(() => library.ApplyUpdates(plan, Progress, default, FetchFile));
        Assert.Equal("keep", File.ReadAllText(target));
        File.Delete(target);
        await Assert.ThrowsAnyAsync<IOException>(() => library.ApplyUpdates(plan, Progress, default, async (file, ct) =>
        {
            await FetchFile(file, ct);
            library.Lock([item], true, ct);
        }));
        Assert.False(File.Exists(target));
        library.Lock([item], false, default);
        using var cancel = new CancellationTokenSource();
        var stop = new InlineProgress(p => { if (p.Done == p.Total) cancel.Cancel(); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => library.ApplyUpdates(plan, stop, cancel.Token, FetchFile));
        Assert.Equal(original, File.ReadAllBytes(library.Resolve(item)));
        Assert.False(File.Exists(target));
        await library.ApplyUpdates(plan, Progress, default, FetchFile);
        Assert.Equal(payload, File.ReadAllBytes(target));
        Assert.Equal(original, File.ReadAllBytes(Path.Combine(library.DirectoryPath, ".pcllf-trash", "Old.zip")));
        Assert.Empty(Directory.EnumerateDirectories(library.DirectoryPath, ".pcl-update-*"));
    }
}

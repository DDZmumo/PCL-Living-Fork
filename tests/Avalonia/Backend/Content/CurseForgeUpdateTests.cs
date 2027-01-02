// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class CurseForgeUpdateTests : IDisposable
{
    private readonly Instance game = new(Directory.CreateTempSubdirectory("更新 ").FullName, "demo", "1.20.1", null)
        { Fabric = "0.16.10" };
    private static readonly IProgress<Transfer> Progress = new Progress<Transfer>();
    public void Dispose() => Directory.Delete(game.Root, true);

    private static byte[] Archive(string entry, int version)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        using (var writer = new StreamWriter(zip.CreateEntry(entry).Open()))
            writer.Write((entry == "pack.mcmeta" ? """{"pack":{"description":"Textures","pack_format":15}}""" :
                """{"id":"library","version":"1","schemaVersion":1}""") + new string(' ', version));
        return buffer.ToArray();
    }

    private static uint Fingerprint(byte[] data) =>
        LocalResourceFileData<ResourceProjectModelData, ResourceVersionModelData>.Fingerprint(
            data.Where(b => b is not (9 or 10 or 13 or 32)).ToArray());

    private static CurseForgeUpdateLookup Provider(byte[] original, byte[] incoming, int category = 6,
        string? fault = null, Action? afterMatch = null)
    {
        JObject Row(int number, byte[] payload)
        {
            string name = "sample-" + number + (category == 6 ? ".jar" : ".zip");
            string[] versions = category switch { 6 => ["1.20.1", "Fabric"], 6552 => ["1.20.1", "Iris"], _ => ["1.20.1"] };
            return JObject.FromObject(new
            {
                id = 4000000 + number, modId = 123, gameId = 432, fileName = name, displayName = name,
                fileDate = $"2025-01-{number:D2}T14:00:00Z", releaseType = 1, downloadCount = 1,
                isAvailable = true, fileLength = payload.Length, fileFingerprint = Fingerprint(payload),
                downloadUrl = $"https://edge.forgecdn.net/files/4000/{number}/{name}",
                hashes = new[] { new { algo = 1, value = Convert.ToHexStringLower(SHA1.HashData(payload)) } },
                dependencies = Array.Empty<object>(), gameVersions = versions
            });
        }

        return new((url, method, body, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            if (url == CurseForgeUpdateLookup.Endpoint)
            {
                Assert.Equal(HttpMethod.Post, method);
                Assert.Equal("""{"fingerprints":[""" + Fingerprint(original) + "]}", body);
                var old = Row(11, original);
                if (fault == "collision") old["hashes"]![0]!["value"] = new string('0', 40);
                if (fault == "unrelated") old["modId"] = 456;
                if (fault == "length") old["fileLength"] = 1;
                if (fault == "fingerprint") old["fileFingerprint"] = Fingerprint(original) ^ 1;
                var match = new JObject { ["id"] = 123, ["file"] = old };
                var matches = new JArray(match);
                if (fault == "ambiguous") matches.Add(match.DeepClone());
                afterMatch?.Invoke();
                return new JObject { ["data"] = new JObject { ["exactMatches"] = matches } };
            }
            Assert.Null(body);
            Assert.Equal(HttpMethod.Get, method);
            Assert.DoesNotContain(fault, new[] { "collision", "unrelated", "length", "fingerprint", "ambiguous", "locked" });
            if (url == CurseForgeCatalog.Api + "123")
                return JObject.FromObject(new { data = new { id = 123, gameId = 432, classId = category,
                    name = "Test", isAvailable = true, allowModDistribution = fault != "denied" } });
            Assert.Equal(CurseForgeCatalog.Api + "123/files?pageSize=50&index=0&gameVersion=1.20.1", url);
            var next = Row(12, incoming);
            if (fault == "loader") next["gameVersions"] = new JArray("1.20.1", "Forge");
            if (fault == "game") next["gameVersions"] = new JArray("1.21", "Fabric");
            if (fault == "alpha") next["releaseType"] = 3;
            if (fault == "cdn") next["downloadUrl"] = "https://example.org/new.jar";
            var beta = Row(13, incoming);
            beta["releaseType"] = 2;
            return new JObject
            {
                ["data"] = new JArray(beta, next),
                ["pagination"] = JObject.FromObject(new { totalCount = 2, index = 0, resultCount = 2 })
            };
        });
    }

    private string Mod(string name, byte[] bytes)
    {
        string file = Path.Combine(Directory.CreateDirectory(LocalMods.Folder(game)).FullName, name);
        File.WriteAllBytes(file, bytes);
        return file;
    }

    private Task<IReadOnlyList<LocalModUpdate>> Offers(CurseForgeUpdateLookup lookup) =>
        LocalModUpdates.Check(game, LocalMods.List(game), Progress, default,
            (_, _, _) => throw new Exception("Unexpected Modrinth disclosure"), lookup);

    [Theory]
    [InlineData("collision")]
    [InlineData("fingerprint")]
    [InlineData("length")]
    [InlineData("unrelated")]
    [InlineData("ambiguous")]
    [InlineData("loader")]
    [InlineData("game")]
    [InlineData("alpha")]
    [InlineData("locked")]
    public async Task IgnoreIneligibleOrUnverifiedMatches(string fault)
    {
        byte[] old = Archive("fabric.mod.json", 1);
        string file = Mod("renamed.jar.disabled", old);
        var lookup = Provider(old, Archive("fabric.mod.json", 2), fault: fault,
            afterMatch: fault == "locked" ? () => LocalMods.Lock(game, [file], true, default) : null);
        Assert.Empty(await Offers(lookup));
        Assert.Equal(old, File.ReadAllBytes(file));
    }

    [Fact]
    public async Task CheckOnlyUnlockedFilesAndVerifyDownloadAndBackupBeforeReplacing()
    {
        byte[] old = Archive("fabric.mod.json", 1), next = Archive("fabric.mod.json", 2);
        string path = Mod("renamed.jar.disabled", old);
        string locked = Mod("locked.jar", [0, 1, 2]);
        LocalMods.Lock(game, [locked], true, default);
        await Assert.ThrowsAnyAsync<IOException>(() => Offers(Provider(old, next, fault: "denied")));
        await Assert.ThrowsAnyAsync<IOException>(() => Offers(Provider(old, next, fault: "cdn")));
        var offer = Assert.Single(await Offers(Provider(old, next)));
        Assert.Equal("sample-12.jar.disabled", offer.Name);
        Assert.Equal(ResourcePlatforms.CurseForge, offer.Platform);
        var desktop = new TestResourceTrash(game.Root);
        Task Download(Fetch request, CancellationToken token)
        {
            Assert.Equal("4000012", request.CurseForgeFileId);
            Assert.Equal("mediafilez.forgecdn.net", new Uri(request.Url).Host);
            return File.WriteAllBytesAsync(request.Target, next, token);
        }
        await Assert.ThrowsAnyAsync<IOException>(() => LocalModUpdates.Apply(game, [offer], Progress, default,
            (f, ct) => File.WriteAllBytesAsync(f.Target, new byte[next.Length], ct), desktop.Move));
        Assert.Equal(old, File.ReadAllBytes(path));
        await Assert.ThrowsAnyAsync<IOException>(() => LocalModUpdates.Apply(game, [offer], Progress, default,
            Download, (_, _) => throw new IOException("trash not available")));
        Assert.Equal(old, File.ReadAllBytes(path));
        await LocalModUpdates.Apply(game, [offer], Progress, default, Download, desktop.Move);
        Assert.Equal(next, File.ReadAllBytes(Path.Combine(LocalMods.Folder(game), offer.Name)));
        Assert.False(File.Exists(path));
        Assert.True(LocalMods.IsLocked(game, locked));
        Assert.Equal(old, File.ReadAllBytes(Path.Combine(Assert.Single(desktop.Moves).Stored, Path.GetFileName(path))));
    }

    [Theory]
    [InlineData(AssetKind.ResourcePack, 12)]
    [InlineData(AssetKind.ShaderPack, 6552)]
    public async Task AssetUpdatesRetainRenamedArchiveAndRollbackFailedPublication(AssetKind kind, int category)
    {
        string part = kind == AssetKind.ShaderPack ? "shaders/main.fsh" : "pack.mcmeta";
        byte[] old = Archive(part, 1), next = Archive(part, 2);
        string path = Path.Combine(game.Root, "中文名称.zip");
        File.WriteAllBytes(path, old);
        var library = new AssetLibrary(game, kind);
        Directory.CreateDirectory(game.Folder);
        library.Import([path], Progress, default);
        var item = Assert.Single(library.List(default));
        var offers = await library.CheckUpdates([item], Progress, default,
            (_, _, _) => throw new Exception("Unexpected Modrinth check"),
            (_, _) => throw new Exception("Unexpected Modrinth request"), Provider(old, next, category));
        Assert.Equal(ResourcePlatforms.CurseForge, Assert.Single(offers).Platform);
        var target = Path.Combine(library.DirectoryPath, item.Name);
        Task Download(Fetch request, CancellationToken token) => File.WriteAllBytesAsync(request.Target, next, token);
        await Assert.ThrowsAnyAsync<IOException>(() => library.ApplyUpdates(offers, Progress, default, Download,
            (_, _) => throw new IOException("recycle failed")));
        Assert.Equal(old, File.ReadAllBytes(target));
        await library.ApplyUpdates(offers, Progress, default, Download, new TestResourceTrash(game.Root).Move);
        Assert.Equal(next, File.ReadAllBytes(target));
        Assert.Equal("中文名称.zip", Assert.Single(library.List(default)).Name);
    }
}

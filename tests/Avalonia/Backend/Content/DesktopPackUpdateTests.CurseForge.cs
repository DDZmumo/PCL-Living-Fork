// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed partial class DesktopPackUpdateTests
{
    private static JObject FileRow(long id, long project, string name) => JObject.FromObject(new
    {
        gameId = 432, modId = project, id, fileName = name, displayName = name, releaseType = 1, fileLength = 24,
        fileDate = "2025-06-11T10:11:12Z", downloadCount = 5, isAvailable = true,
        hashes = new[] { new { algo = 1, value = new string('a', 40) } }, gameVersions = new[] { "1.20.1", "Fabric" },
        downloadUrl = $"https://edge.forgecdn.net/files/{id / 1000}/{id % 1000}/{Uri.EscapeDataString(name)}"
    });

    [Fact]
    public void CurseForgeChecksProjectLatestPageAndExactBaseline()
    {
        bool wrong = false;
        JToken Send(string url, HttpMethod method, string? body, CancellationToken token)
        {
            Assert.Null(body);
            Assert.Equal(HttpMethod.Get, method);
            return new JObject { ["data"] = url switch
            {
                "https://api.curseforge.com/v1/mods/7654" => JObject.FromObject(new { id = 7654, gameId = 432, classId = 4471 }),
                "https://api.curseforge.com/v1/mods/7654/files?pageSize=50" => new JArray(FileRow(4000022, 7654, "new pack.zip")),
                "https://api.curseforge.com/v1/mods/7654/files/3000001" => FileRow(3000001, wrong ? 1 : 7654, "original.zip"),
                _ => throw new InvalidOperationException()
            } };
        }
        var service = new CurseForgePackFiles(Send);
        var versions = service.Versions("7654", "3000001", default);
        Assert.Equal(2, versions.Length);
        var latest = versions.Single(row => row.VersionId == "4000022");
        Assert.Equal(ResourcePlatforms.CurseForge, latest.Platform);
        Assert.Equal("7654", latest.ProjectId);
        Assert.Equal("https://mediafilez.forgecdn.net/files/4000/22/new%20pack.zip", latest.Url);
        Assert.Throws<IOException>(() => Downloads.Trusted(latest.Url));
        wrong = true;
        Assert.Throws<IOException>(() => service.Versions("7654", "3000001", default));
        Assert.Throws<IOException>(() => service.Versions("7654/other", "1", default));
        Assert.Throws<OperationCanceledException>(() => service.Versions("7654", null, new(true)));
    }

    [Theory]
    [InlineData("https://elsewhere.example/files/4000/22/pack.zip")]
    [InlineData("https://edge.forgecdn.net/files/4000/23/pack.zip")]
    [InlineData("http://edge.forgecdn.net/files/4000/22/pack.zip")]
    [InlineData("https://edge.forgecdn.net/files/4000/22/other.zip")]
    [InlineData("https://edge.forgecdn.net/files/4000/22/%2fpack.zip")]
    [InlineData("https://edge.forgecdn.net/files/4000/22/pack.zip?token=secret")]
    public void CurseForgeRefusesUnverifiedDownloads(string url)
    {
        Assert.Throws<IOException>(() => CurseForgePackFiles.Cdn(url, "4000022", "pack.zip"));
    }

    private CatalogFile CursePack(string version, int id, string text, bool file = false)
    {
        var path = Path.Combine(root, id + ".zip");
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            void Add(string relative, string contents)
            {
                using var stream = archive.CreateEntry(relative).Open();
                stream.Write(Encoding.UTF8.GetBytes(contents));
            }
            Add("manifest.json", new JObject
            {
                ["manifestType"] = "minecraftModpack", ["manifestVersion"] = 1, ["version"] = version,
                ["minecraft"] = new JObject { ["version"] = "1.20.1", ["modLoaders"] = new JArray() },
                ["name"] = "Example",
                ["files"] = file ? new JArray(new JObject { ["projectID"] = 99, ["fileID"] = 4000009, ["required"] = true }) : new JArray()
            }.ToString());
            Add("overrides/config/example.txt", text);
        }
        return new(id.ToString(), version, Path.GetFileName(path), path, Convert.ToHexStringLower(SHA1.HashData(File.ReadAllBytes(path))),
            new FileInfo(path).Length, []) { Platform = ResourcePlatforms.CurseForge, ProjectId = "7654", GameVersions = ["1.20.1"] };
    }

    [Theory]
    [InlineData("verified")]
    [InlineData("offline")]
    [InlineData("wrong")]
    [InlineData("stale")]
    [InlineData("unbound")]
    [InlineData("missing")]
    public async Task CurseForgeOnlyConfirmsAnExactPair(string mode)
    {
        var record = JObject.Parse(File.ReadAllText(manifest));
        record["source"] = new JObject { ["platform"] = "CurseForge", ["project"] = "7654", ["version"] = "3000001" };
        if (mode == "unbound") record.Remove("source");
        File.WriteAllText(manifest, record.ToString());
        var source = new DesktopPackUpdate(game, default);
        var original = CursePack("old", 3000001, "player=one");
        var next = CursePack("new", 4000022, "player=two", mode == "missing");
        var service = new CurseForgePackFiles((_, _, _, _) => new JObject { ["data"] = new JArray() });
        int copied = 0;
        Task<DesktopPackPreview> Check() => DesktopPackPreview.Prepare(source, null, next, null, progress, default,
            _ => mode == "offline" ? throw new IOException("offline") :
                Task.FromResult(new[] { original, mode == "wrong" ? next with { ProjectId = "other" } : next }),
            (file, path, _) => { copied++; File.Copy(file.Url, path); return Task.CompletedTask; }, service);
        if (mode is "verified" or "stale")
        {
            using var preview = await Check();
            Assert.Equal(2, copied);
            Assert.True(preview.CanApply, preview.Status);
            Assert.False(preview.CanInstall);
            Assert.Equal("player=one", File.ReadAllText(config));
            if (mode == "stale")
            {
                File.AppendAllText(manifest, "\n");
                Assert.ThrowsAny<IOException>(() => preview.Apply(progress, default, () => { }));
            }
            else
            {
                var backup = preview.Apply(progress, default, () => { });
                Assert.True(File.Exists(Path.Combine(backup, "transaction.json")));
                var updated = JObject.Parse(File.ReadAllText(manifest));
                Assert.Equal("CurseForge", (string?)updated["source"]?["platform"]);
                Assert.Equal("4000022", (string?)updated["source"]?["version"]);
            }
        }
        else
        {
            await Assert.ThrowsAnyAsync<IOException>(Check);
            Assert.Equal(mode == "missing" ? 1 : 0, copied);
        }
        Assert.Equal(mode == "verified" ? "player=two" : "player=one", File.ReadAllText(config));
        Assert.Equal("world data", File.ReadAllText(world));
    }

    [Fact]
    public async Task LocalCurseForgeReferencesUseOnlyFileIdsAndCannotClaimOwnership()
    {
        File.Delete(manifest);
        var next = CursePack("new", 4000022, "player=two", true);
        var service = new CurseForgePackFiles((url, method, body, _) =>
        {
            Assert.Equal("https://api.curseforge.com/v1/mods/files", url);
            Assert.Equal(HttpMethod.Post, method);
            Assert.Equal("{\"fileIds\":[4000009]}", body);
            return new JObject { ["data"] = new JArray(FileRow(4000009, 99, "mod.jar")) };
        });
        using var preview = await DesktopPackPreview.Prepare(new(game, default), next.Url, null, null, progress, default,
            _ => throw new InvalidOperationException(), (_, _, _) => throw new InvalidOperationException(), service);
        Assert.False(preview.CanApply);
        Assert.False(preview.CanInstall);
        Assert.Contains(preview.Differences, item => item.Path == "mods/mod.jar");
        Assert.False(File.Exists(manifest));
        Assert.Equal("player=one", File.ReadAllText(config));
    }
}

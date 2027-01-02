// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class ExportHostedTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("pcllf-export-hosted-").FullName;
    public void Dispose() => Directory.Delete(root, true);

    [Theory]
    [InlineData("missing")]
    [InlineData("hash")]
    [InlineData("source")]
    [InlineData("valid")]
    public async Task OnlyMatchedResourcesUseDownloadReferences(string scenario)
    {
        var game = new Instance(root, "Name", "1.21.1", null) { Fabric = "0.16.10" };
        var jar = "local-mod"u8.ToArray();
        var sha1 = Convert.ToHexStringLower(SHA1.HashData(jar));
        var sha512 = Convert.ToHexStringLower(SHA512.HashData(jar));
        var uri = "https://cdn.modrinth.com/data/fixture/versions/local/mod.jar";
        var mods = Directory.CreateDirectory(Path.Combine(root, "mods"));
        File.WriteAllBytes(Path.Combine(mods.FullName, "local.jar"), jar);
        File.WriteAllText(Path.Combine(root, "options.txt"), "fov:0.5");
        var catalog = ExportCatalog.Scan(game, default);
        var path = Path.Combine(root, "pack.mrpack");
        int requests = 0;
        Task<JObject> Lookup(string[] hashes, CancellationToken _)
        {
            requests++;
            Assert.Equal(sha512, Assert.Single(hashes));
            var row = new JObject
            {
                ["hashes"] = new JObject { ["sha512"] = sha512, ["sha1"] = scenario == "hash" ? "bad" : sha1 },
                ["url"] = scenario == "source" ? "https://example.invalid/test.jar" : uri,
                ["size"] = jar.Length
            };
            return Task.FromResult(scenario == "missing" ? new JObject() : new JObject
            {
                [sha512] = new JObject { ["files"] = new JArray(row) }
            });
        }
        Task Save() => catalog.WriteAsync(path, new("Pack", "1.0", Hosted: true), catalog.Items.Select(i => i.Key),
            new Progress<Transfer>(), default, Lookup);
        if (scenario != "valid")
        {
            await Assert.ThrowsAsync<IOException>(Save);
            Assert.False(File.Exists(path));
            Assert.Equal(1, requests);
            return;
        }
        await Save();
        Assert.Equal(1, requests);
        using var zip = ZipFile.OpenRead(path);
        Assert.Null(zip.GetEntry("overrides/mods/local.jar"));
        Assert.NotNull(zip.GetEntry("overrides/options.txt"));
        using var reader = new StreamReader(zip.GetEntry("modrinth.index.json")!.Open());
        var item = Assert.Single(Assert.IsType<JArray>(JObject.Parse(reader.ReadToEnd())["files"]));
        Assert.Equal("mods/local.jar", (string?)item["path"]);
        Assert.Equal(sha1, (string?)item["hashes"]!["sha1"]);
        Assert.Equal(sha512, (string?)item["hashes"]!["sha512"]);
        Assert.Equal(uri, (string?)item["downloads"]![0]);
    }

    private sealed class ProgressHook(Action<Transfer> handle) : IProgress<Transfer>
    {
        public void Report(Transfer value) => handle(value);
    }

    [Fact]
    public async Task LateCancellationCleansTheTemporaryArchive()
    {
        var game = new Instance(root, "Name", "1.21.1", null);
        File.WriteAllText(Path.Combine(root, "options.txt"), "fov:0.5");
        var catalog = ExportCatalog.Scan(game, default);
        var path = Path.Combine(root, "pack.mrpack");
        using var stop = new CancellationTokenSource();
        var progress = new ProgressHook(status => { if (status.RemainingFiles == 0) stop.Cancel(); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => catalog.WriteAsync(path, new("Pack", "1.0"),
            catalog.Items.Select(i => i.Key), progress, stop.Token));
        Assert.False(File.Exists(path));
        Assert.Empty(Directory.EnumerateFiles(root, "*.partial"));
    }
}

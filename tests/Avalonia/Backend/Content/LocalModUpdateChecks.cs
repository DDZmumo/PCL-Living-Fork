// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class LocalModUpdateChecks : IDisposable
{
    private sealed class Reports(Action<Transfer>? report = null) : IProgress<Transfer>
    {
        public void Report(Transfer value) => report?.Invoke(value);
    }

    private readonly Instance game = new(Directory.CreateTempSubdirectory("pcl-mod-updates-").FullName,
        "example", "1.20.1", null) { Fabric = "0.16.9" };
    private readonly byte[] incoming = Jar("updated");
    private readonly Reports progress = new();
    private string Mods => Path.Combine(game.Data, "mods");
    public LocalModUpdateChecks() => Directory.CreateDirectory(Mods);
    public void Dispose() => Directory.Delete(game.Root, true);

    private static byte[] Jar(string id)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
        using (var writer = new StreamWriter(archive.CreateEntry("fabric.mod.json").Open()))
            writer.Write(new JObject { ["id"] = id, ["version"] = "2.0", ["schemaVersion"] = 1 }.ToString());
        return stream.ToArray();
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA512.HashData(bytes));

    private LocalModUpdate Create(string name, string target)
    {
        string path = Path.Combine(Mods, name);
        var bytes = Jar(name);
        File.WriteAllBytes(path, bytes);
        var file = new CatalogFile("new", "2.0", target, "https://cdn.modrinth.com/data/abc/versions/new/file.jar",
            Hash(incoming), incoming.Length, []) { Loaders = ["Fabric"], GameVersions = [game.Version] };
        return new(path, Hash(bytes), file, game.Version, DirectoryBinding.Capture(Mods));
    }

    private Task Download(Fetch fetch, CancellationToken token) => File.WriteAllBytesAsync(fetch.Target, incoming, token);

    [Fact]
    public async Task UnknownFilesAreQueriedInBatchesWithoutRequestingUpdates()
    {
        var files = Enumerable.Range(0, 101).Select(i =>
        {
            string path = Path.Combine(Mods, i + ".jar");
            File.WriteAllText(path, "file-" + i);
            return path;
        }).ToArray();
        var batches = new List<int>();
        var updates = await LocalModUpdates.Check(game, files, progress, default, (route, payload, _) =>
        {
            Assert.Equal("version_files", route);
            batches.Add(Assert.IsType<JArray>(JObject.FromObject(payload)["hashes"]).Count);
            return Task.FromResult(new JObject());
        });
        Assert.Empty(updates);
        Assert.Equal(new[] { 100, 1 }, batches);
    }

    [Fact]
    public async Task OnlyExactNewerVersionsForTheSameProjectGameAndLoaderAreOffered()
    {
        var old = new JObject();
        var next = new JObject();
        var paths = new List<string>();
        foreach (string id in new[] { "valid", "locked", "older", "wrongGame", "wrongLoader", "wrongProject", "wrongHash", "sameContent" })
        {
            var item = Create(id + ".jar.disabled", id + "-new.jar");
            paths.Add(item.Path);
            if (id == "locked") ResourceUpdateLocks.SetLocked([item.Path], true);
            old[item.OriginalHash] = JObject.FromObject(new
            {
                project_id = id, id = "old", date_published = "2025-01-01T00:00:00Z",
                files = new[] { new { hashes = new { sha512 = id == "wrongHash" ? "none" : item.OriginalHash } } }
            });
            next[item.OriginalHash] = JObject.FromObject(new
            {
                project_id = id == "wrongProject" ? "other" : id, id = "new", version_number = "2.0",
                date_published = id == "older" ? "2024-01-01T00:00:00Z" : "2026-01-01T00:00:00Z",
                game_versions = new[] { id == "wrongGame" ? "1.21" : game.Version },
                loaders = new[] { id == "wrongLoader" ? "forge" : "fabric" },
                files = new[] { new { filename = item.File.Name, url = $"https://cdn.modrinth.com/data/{id}/versions/new/file.jar",
                    hashes = new { sha512 = id == "sameContent" ? item.OriginalHash : Hash(incoming) }, size = incoming.Length } }
            });
        }
        int calls = 0;
        var updates = await LocalModUpdates.Check(game, paths, progress, default, (route, payload, _) =>
        {
            var request = JObject.FromObject(payload);
            Assert.Equal("sha512", (string?)request["algorithm"]);
            var hashes = Assert.IsType<JArray>(request["hashes"]);
            if (calls++ == 0)
            {
                Assert.Equal("version_files", route);
                Assert.Equal(7, hashes.Count);
                return Task.FromResult(old);
            }
            Assert.Equal("version_files/update_individual", route);
            Assert.Equal(6, hashes.Count);
            Assert.All(hashes, row =>
            {
                Assert.Equal(game.Version, (string?)row["game_versions"]?[0]);
                Assert.Equal("fabric", (string?)row["loaders"]?[0]);
            });
            return Task.FromResult(next);
        });
        Assert.Equal(2, calls);
        var update = Assert.Single(updates);
        Assert.Equal("valid-new.jar.disabled", update.Name);
        Assert.Equal("2.0", update.Version);
        var desktop = new TestResourceTrash(game.Root);
        await LocalModUpdates.Apply(game, updates, progress, default, Download, desktop.Move);
        var sent = Assert.Single(desktop.Moves);
        Assert.Equal(update.OriginalHash, Hash(File.ReadAllBytes(Path.Combine(sent.Stored, Path.GetFileName(update.Path)))));
        Assert.False(File.Exists(update.Path));
        Assert.Equal(incoming, File.ReadAllBytes(Path.Combine(Mods, update.Name)));
        Assert.Empty(Directory.EnumerateDirectories(Mods));
    }

    [Fact]
    public async Task ReplacingTheLoaderInvalidatesAnEarlierReview()
    {
        var item = Create("before.jar", "after.jar");
        var changed = game with { Fabric = null, Component = new("Forge", "47.4.10") };
        await Assert.ThrowsAnyAsync<IOException>(() =>
            LocalModUpdates.Apply(changed, [item], progress, default, (_, _) => throw new InvalidOperationException(),
                new TestResourceTrash(game.Root).Move));
        Assert.Equal(item.OriginalHash, Hash(File.ReadAllBytes(item.Path)));
        Assert.False(File.Exists(Path.Combine(Mods, item.Name)));
    }

    [Fact]
    public async Task ReplacingTheModsDirectoryInvalidatesAnEarlierReview()
    {
        var item = Create("original.jar", "replacement.jar");
        Directory.Move(Mods, Path.Combine(game.Root, "previous-mods"));
        Directory.CreateDirectory(Mods);
        var replacement = Jar("replacement");
        File.WriteAllBytes(item.Path, replacement);
        await Assert.ThrowsAnyAsync<IOException>(() =>
            LocalModUpdates.Apply(game, [item], progress, default, (_, _) => throw new InvalidOperationException(),
                new TestResourceTrash(game.Root).Move));
        Assert.Equal(replacement, File.ReadAllBytes(item.Path));
        Assert.Empty(Directory.EnumerateDirectories(Mods));
    }

    [Fact]
    public async Task CancellationAfterFirstPublishRestoresTheWholeBatch()
    {
        var first = Create("one.jar", "one.jar");
        var second = Create("two.jar.old", "two-new.jar");
        using var source = new CancellationTokenSource();
        var cancel = new Reports(p => { if (p.Done == 3) source.Cancel(); });
        var desktop = new TestResourceTrash(game.Root);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            LocalModUpdates.Apply(game, [first, second], cancel, source.Token, Download, desktop.Move));
        Assert.Empty(desktop.Moves);
        Assert.Equal(first.OriginalHash, Hash(File.ReadAllBytes(first.Path)));
        Assert.Equal(second.OriginalHash, Hash(File.ReadAllBytes(second.Path)));
        Assert.False(File.Exists(Path.Combine(Mods, second.Name)));
        Assert.Empty(Directory.EnumerateDirectories(Mods));
    }

    [Fact]
    public async Task WhenRollbackWouldOverwriteAnExternalEditKeepBothCopies()
    {
        var item = Create("one.jar", "one.jar");
        using var source = new CancellationTokenSource();
        var edited = Jar("external");
        var cancel = new Reports(p =>
        {
            if (p.Done != p.Total - 1) return;
            File.WriteAllBytes(item.Path, edited);
            source.Cancel();
        });
        var failure = await Assert.ThrowsAsync<AggregateException>(() =>
            LocalModUpdates.Apply(game, [item], cancel, source.Token, Download, new TestResourceTrash(game.Root).Move));
        string stage = Assert.Single(Directory.EnumerateDirectories(Mods));
        Assert.Contains(stage, failure.Message);
        Assert.Equal(edited, File.ReadAllBytes(item.Path));
        Assert.Equal(item.OriginalHash, Hash(File.ReadAllBytes(Assert.Single(Directory.EnumerateFiles(stage, "*", SearchOption.AllDirectories)))));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SystemReceivesOneCompleteSetAndFailureRestoresEveryOriginal(bool fail)
    {
        var first = Create("one.jar", "one.jar");
        var second = Create("two.jar.old", "two-new.jar");
        string oldFolder = Directory.CreateDirectory(Path.Combine(Mods, ".pcllf-trash")).FullName;
        string legacy = Path.Combine(oldFolder, "one.jar");
        File.WriteAllText(legacy, "previously removed");
        var desktop = new TestResourceTrash(game.Root);
        int calls = 0;
        Task Move(string folder, CancellationToken ct)
        {
            calls++;
            Assert.Equal(new[] { "one.jar", "two.jar.old" },
                Directory.EnumerateFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
            Assert.Equal(incoming, File.ReadAllBytes(first.Path));
            Assert.Equal(incoming, File.ReadAllBytes(Path.Combine(Mods, second.Name)));
            if (fail) throw new IOException("rejected");
            return desktop.Move(folder, ct);
        }
        var task = LocalModUpdates.Apply(game, [first, second], progress, default, Download, Move);
        if (fail)
        {
            var error = await Assert.ThrowsAnyAsync<IOException>(() => task);
            Assert.Contains("rejected", error.Message);
            Assert.Equal(first.OriginalHash, Hash(File.ReadAllBytes(first.Path)));
            Assert.Equal(second.OriginalHash, Hash(File.ReadAllBytes(second.Path)));
            Assert.False(File.Exists(Path.Combine(Mods, second.Name)));
            Assert.Empty(desktop.Moves);
        }
        else
        {
            await task;
            var stored = Assert.Single(desktop.Moves).Stored;
            Assert.Equal(first.OriginalHash, Hash(File.ReadAllBytes(Path.Combine(stored, "one.jar"))));
            Assert.Equal(second.OriginalHash, Hash(File.ReadAllBytes(Path.Combine(stored, "two.jar.old"))));
        }
        Assert.Equal(1, calls);
        Assert.Equal(oldFolder, Assert.Single(Directory.EnumerateDirectories(Mods)));
        Assert.Equal("previously removed", File.ReadAllText(legacy));
    }

    [Theory]
    [InlineData("source-lock")]
    [InlineData("target-lock")]
    [InlineData("collision")]
    [InlineData("external-edit")]
    [InlineData("bad-download")]
    public async Task ChangesDuringTransferCannotOverwriteLocalFiles(string scenario)
    {
        var item = Create("original.jar", "replacement.jar");
        string target = Path.Combine(Mods, item.Name);
        byte[] original = File.ReadAllBytes(item.Path);
        var external = Jar("external");
        await Assert.ThrowsAnyAsync<IOException>(() => LocalModUpdates.Apply(game, [item], progress, default, async (fetch, token) =>
        {
            await Download(fetch, token);
            switch (scenario)
            {
                case "source-lock": ResourceUpdateLocks.SetLocked([item.Path], true); break;
                case "target-lock":
                    File.WriteAllBytes(target, external);
                    ResourceUpdateLocks.SetLocked([target], true);
                    File.Delete(target);
                    break;
                case "collision": File.WriteAllBytes(target, external); break;
                case "external-edit": File.WriteAllBytes(item.Path, external); break;
                case "bad-download": File.WriteAllBytes(fetch.Target, external); break;
            }
        }, new TestResourceTrash(game.Root).Move));
        Assert.Equal(scenario == "external-edit" ? external : original, File.ReadAllBytes(item.Path));
        if (scenario == "collision") Assert.Equal(external, File.ReadAllBytes(target));
        else Assert.False(File.Exists(target));
        Assert.Empty(Directory.EnumerateDirectories(Mods));
    }
}

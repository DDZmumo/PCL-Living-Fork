// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed partial class DesktopPackUpdateTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("lf-pack-update-").FullName;
    private readonly Instance game;
    private readonly string config;
    private readonly string world;
    private readonly string manifest;
    private readonly IProgress<Transfer> progress = new Progress<Transfer>();
    public void Dispose() => Directory.Delete(root, true);

    public DesktopPackUpdateTests()
    {
        game = new Instance(root, "test", "1.20.1", null) { Isolated = true };
        string Write(string file, string text)
        {
            var path = Path.Combine(game.Folder, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
            return path;
        }
        Write("test.json", """{"id":"1.20.1","pcllfIsolated":true,"libraries":[],"arguments":{"jvm":[]}}""");
        config = Write("config/example.txt", "player=one");
        world = Write("saves/world/level.dat", "world data");
        var hash = Convert.ToHexStringLower(SHA1.HashData(File.ReadAllBytes(config)));
        manifest = Write("PCL/ModpackOrigin.json", """
            {"name":"Example","version":"old","minecraft":"1.20.1","schema":2,"complete":true,"associationPolicyVersion":2,
             "loaders":{},"source":{"platform":"Modrinth","project":"Fixture","version":"old"},
             "files":{"config/example.txt":{"hash":"sha1:HASH","optional":false}}}
            """.Replace("HASH", hash));
    }

    private CatalogFile Package(string version, string text, string name = "config/example.txt")
    {
        var path = Path.Combine(root, version + ".mrpack");
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            void Add(string relative, string contents)
            {
                using var stream = archive.CreateEntry(relative).Open();
                stream.Write(Encoding.UTF8.GetBytes(contents));
            }
            Add("modrinth.index.json", """
                {"formatVersion":1,"game":"minecraft","name":"Example","versionId":"VERSION","files":[],"dependencies":{"minecraft":"1.20.1"}}
                """.Replace("VERSION", version));
            Add("overrides/" + name, text);
        }
        return new(version, version, Path.GetFileName(path), path, Convert.ToHexStringLower(SHA512.HashData(File.ReadAllBytes(path))),
            new FileInfo(path).Length, []) { ProjectId = "Fixture", GameVersions = ["1.20.1"] };
    }

    private Task<DesktopPackPreview> Prepare(string old = "player=one", string entry = "config/example.txt")
    {
        var original = Package("old", old);
        var next = Package("new", "player=two", entry);
        return DesktopPackPreview.Prepare(new(game, default), null, next, null, progress, default,
            _ => Task.FromResult(new[] { original, next }), (file, path, _) =>
            {
                File.Copy(file.Url, path);
                return Task.CompletedTask;
            });
    }

    [Fact]
    public async Task VerifiedUpdatePublishesOnlyAfterConfirmationAndCreatesBackup()
    {
        using var preview = await Prepare();
        Assert.True(preview.CanApply, preview.Status);
        Assert.Equal("player=one", File.ReadAllText(config));
        var backup = preview.Apply(progress, default, () => { });
        Assert.True(File.Exists(Path.Combine(backup, "transaction.json")));
        Assert.Equal("player=two", File.ReadAllText(config));
        Assert.Equal("new", (string?)JObject.Parse(File.ReadAllText(manifest))["version"]);
        Assert.Equal("world data", File.ReadAllText(world));
        Assert.False(preview.CanApply);
    }

    [Fact]
    public async Task SelectionChangingDuringCommitRollsBackTheFirstFile()
    {
        using var preview = await Prepare();
        Assert.True(preview.CanApply, preview.Status);
        Assert.Throws<IOException>(() => preview.Apply(progress, default, () =>
        {
            if (File.ReadAllText(config) == "player=two") throw new IOException("selection changed");
        }));
        Assert.Equal("player=one", File.ReadAllText(config));
        Assert.Equal("old", (string?)JObject.Parse(File.ReadAllText(manifest))["version"]);
        Assert.Equal("world data", File.ReadAllText(world));
    }

    [Fact]
    public async Task ModifiedOriginAndPersonalFilesCannotBePublished()
    {
        using var preview = await Prepare();
        Assert.True(preview.CanApply, preview.Status);
        File.AppendAllText(manifest, " ");
        File.WriteAllText(config, "custom");
        Assert.Throws<IOException>(() => preview.Apply(progress, default, () => { }));
        Assert.Equal("custom", File.ReadAllText(config));
    }

    [Theory]
    [InlineData("player=unrelated", "config/example.txt")]
    [InlineData("player=one", "saves/world/level.dat")]
    [InlineData("player=one", "options.txt")]
    [InlineData("player=one", "test.json")]
    public async Task UnverifiedOrProtectedChangesArePreviewOnly(string old, string path)
    {
        using var preview = await Prepare(old, path);
        Assert.False(preview.CanApply);
        Assert.Throws<IOException>(() => preview.Apply(progress, default, () => { }));
        Assert.Equal("player=one", File.ReadAllText(config));
        Assert.Equal("world data", File.ReadAllText(world));
    }

    [Fact]
    public async Task LocalFileWithoutRecordShowsDifferencesWithoutInventingOwnership()
    {
        File.Delete(manifest);
        var next = Package("new", "updated");
        using var preview = await DesktopPackPreview.Prepare(new(game, default), next.Url, null, null, progress, default);
        Assert.False(preview.CanApply);
        Assert.True(preview.CanInstall);
        Assert.Equal("config/example.txt", Assert.Single(preview.Differences).Path);
        Assert.False(File.Exists(manifest));
        Assert.Equal("player=one", File.ReadAllText(config));
    }
}

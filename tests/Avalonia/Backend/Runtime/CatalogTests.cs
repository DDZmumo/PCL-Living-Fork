// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class CatalogTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("catalog-").FullName;
    private Instance Game { get; }
    public CatalogTests() => Game = CreateGame(root);

    internal static Instance CreateGame(string root)
    {
        var game = new Instance(root, "Test", "1.20.1", null) { Fabric = "0.16.0" };
        Directory.CreateDirectory(game.Folder);
        File.WriteAllText(Path.Combine(game.Folder, "Test.json"),
            """{"id":"1.20.1","libraries":[],"arguments":{"jvm":[]},"pcllfFabric":"0.16.0","pcllfIsolated":false}""");
        return game;
    }

    private IEnumerable<string> GameFiles => Directory.EnumerateFileSystemEntries(root).Except([Path.Combine(root, "versions")]);
    private string Mods => Path.Combine(root, "mods");
    public void Dispose() => Directory.Delete(root, true);

    private static JObject Row(string project, string version, byte value = 1) => new()
    {
        ["project_id"] = project, ["id"] = version, ["version_number"] = version,
        ["loaders"] = new JArray("fabric"), ["game_versions"] = new JArray("1.20.1"),
        ["date_published"] = DateTime.UtcNow, ["dependencies"] = new JArray(),
        ["files"] = new JArray(new JObject {
            ["filename"] = project + ".jar", ["url"] = $"https://cdn.modrinth.com/data/{project}.jar",
            ["hashes"] = new JObject { ["sha512"] = Convert.ToHexStringLower(SHA512.HashData(new byte[] { value })) },
            ["size"] = 1, ["primary"] = true
        })
    };

    private static CatalogFile Mod(string project, string version, byte value = 1) => Catalog.Parse(Row(project, version, value));
    private static JToken Project(string url, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Assert.Contains("/project/", url);
        Assert.DoesNotContain("/version", url);
        return new JObject { ["id"] = url.Split('/').Last(), ["project_type"] = "mod",
            ["downloads"] = 1, ["updated"] = DateTime.UtcNow };
    }

    [Fact]
    public void FileAndProjectMetadataKeepExactIdentitiesAndAllCompatibleReleases()
    {
        var row = Row("P", "V");
        row["dependencies"] = JArray.Parse("""
            [{"dependency_type":"required","project_id":"X","version_id":"pin1"},
             {"dependency_type":"required","project_id":null,"version_id":"pin2"},
             {"dependency_type":"optional","project_id":"Y","version_id":"pin3"}]
            """);
        var file = Catalog.Parse(row);
        Assert.Equal("X", Assert.Single(file.Required));
        Assert.Equal(new ModDownloadDependencyReference[] { new("X", "pin1"), new(null, "pin2") }, file.Dependencies);
        var rows = new JArray(Enumerable.Range(0, 45).Select(index =>
        {
            var item = Row("P", "v" + index);
            item["date_published"] = DateTime.UnixEpoch.AddMinutes(index);
            return item;
        }));
        rows.Add(Row("p", "wrongProject"));
        var wrongLoader = Row("P", "wrongLoader");
        wrongLoader["loaders"] = new JArray("forge");
        rows.Add(wrongLoader);
        var wrongGame = Row("P", "wrongGame");
        wrongGame["game_versions"] = new JArray("1.20");
        rows.Add(wrongGame);
        var releases = Catalog.ReadFiles(rows, "P", "1.20.1", "Fabric");
        Assert.Equal(45, releases.Length);
        Assert.Equal("v44", releases[0].VersionId);
        var project = Catalog.ReadProject(JObject.Parse("""
            {"id":"P","title":"demo","versions":["notAVersion"],"game_versions":["1.20.1"],"loaders":["fabric"]}
            """), "mod");
        Assert.Equal("P", project.Id);
        Assert.Equal("Fabric", project.Loaders);
        Assert.Equal("1.20.1", project.GameVersions);
    }

    [Fact]
    public void InstalledHashCanMatchSecondaryFileButCannotIdentifyAnotherVersion()
    {
        var row = Row("P", "v1");
        var file = (JObject)Row("P", "v1", 2)["files"]![0]!;
        file["primary"] = false;
        file["filename"] = "secondary.jar";
        ((JArray)row["files"]!).Add(file);
        var hash = (string)file["hashes"]!["sha512"]!;
        var response = new JObject { [hash] = row };
        Assert.Equal("secondary.jar", Assert.Single(Catalog.ReadInstalled(response, [hash])).Name);
        Assert.Throws<InvalidDataException>(() => Catalog.ReadInstalled(response, ["unexpected"]).ToArray());
        Assert.Throws<InvalidDataException>(() => Catalog.ReadInstalled(new JObject { ["other"] = row }, ["other"]).ToArray());
    }

    [Fact]
    public void FillResolvesVersionOnlyAndLaterPinsAndDropsSupersededDependencies()
    {
        var rootMod = Mod("R", "R1") with { Dependencies = [new("X", null), new(null, "X1")] };
        var latest = Row("X", "X2");
        latest["dependencies"] = JArray.Parse("""[{"dependency_type":"required","project_id":"Old"}]""");
        var pinned = Row("X", "X1");
        pinned["dependencies"] = JArray.Parse("""[{"dependency_type":"required","project_id":"R","version_id":"R1"}]""");
        int pins = 0;
        JToken Read(string url, CancellationToken token)
        {
            if (url.EndsWith("/version/X1")) { pins++; return pinned; }
            if (url.Contains("/project/X/version?")) return new JArray(latest);
            if (url.Contains("/project/Old/version?")) return new JArray(Row("Old", "old1"));
            return Project(url, token);
        }
        var files = Catalog.ResolveMods(Game, [], [rootMod], true, Read, default);
        Assert.Equal("X1", Assert.Single(files).VersionId);
        Assert.Equal(1, pins);
    }

    [Theory]
    [InlineData("wrong", "X1", "1.20.1", "fabric")]
    [InlineData("X", "X2", "1.20.1", "fabric")]
    [InlineData("X", "X1", "1.20.2", "fabric")]
    [InlineData("X", "X1", "1.20.1", "forge")]
    public void ARequiredPinNeverFallsBackToAnotherBuild(string project, string version, string game, string loader)
    {
        var rootMod = Mod("R", "R1") with { Dependencies = [new("X", "X1")] };
        var row = Row(project, version);
        row["loaders"] = new JArray(loader);
        row["game_versions"] = new JArray(game);
        Assert.Throws<IOException>(() => Catalog.ResolveMods(Game, [rootMod], [], true,
            (url, ct) => url.EndsWith("/version/X1") ? row : Project(url, ct), default));
    }

    [Fact]
    public void ConflictingInstalledAndExplicitVersionsStopTheWholeBatch()
    {
        var selected = Mod("A", "A1") with { Dependencies = [new("B", "B2")] };
        var installed = Mod("B", "B1");
        JToken Read(string url, CancellationToken ct) => url.EndsWith("/version/B2") ? Row("B", "B2") : Project(url, ct);
        var conflict = Assert.Throws<IOException>(() => Catalog.ResolveMods(Game, [selected], [installed], true, Read, default));
        Assert.Contains("B1", conflict.Message);
        Assert.Contains("B2", conflict.Message);
        Assert.Throws<IOException>(() => Catalog.ResolveMods(Game, [selected, installed], [], true, Read, default));
        Assert.Throws<IOException>(() => Catalog.ResolveMods(Game, [], [selected, installed], true, Read, default));
        var match = selected with { Dependencies = [new("B", "B1")] };
        Assert.Equal("A1", Assert.Single(Catalog.ResolveMods(Game, [match], [installed], true, Project, default)).VersionId);
        Assert.Empty(Catalog.ResolveMods(Game, [], [match, installed], true,
            (_, _) => throw new InvalidOperationException("Already installed"), default));
    }

    [Fact]
    public void IncompatiblePinsAcrossSelectedProjectsRequireManualReview()
    {
        var first = Mod("A", "A1") with { Dependencies = [new("X", "X1")] };
        var second = Mod("B", "B1") with { Dependencies = [new("X", "X2")] };
        JToken Read(string url, CancellationToken ct) => url.Contains("/version/")
            ? Row("X", url.Split('/').Last()) : Project(url, ct);
        var conflict = Assert.Throws<IOException>(() => Catalog.ResolveMods(Game, [first, second], [], true, Read, default));
        Assert.Contains("X", conflict.Message);
        Assert.Equal(new[] { first, second }, Catalog.ResolveMods(Game, [first, second], [], false,
            (_, _) => throw new InvalidOperationException("Dependencies disabled"), default));
    }

    [Fact]
    public async Task RejectsIncompatiblePrimaryFilesAndDuplicateTargetsBeforeTransfer()
    {
        var project = new Favorite("A", "mod", "A", "");
        var file = Mod("A", "A1");
        await Assert.ThrowsAsync<IOException>(() => Catalog.Prepare(project, file, Game with { Fabric = null }, false, default));
        await Assert.ThrowsAsync<IOException>(() => Catalog.Prepare(project, file with { GameVersions = ["1.20"] }, Game, false, default));
        await Assert.ThrowsAsync<IOException>(() => Catalog.Prepare(project, file with { ProjectId = "other" }, Game, false, default));
        var other = new Favorite("B", "mod", "B", "");
        await Assert.ThrowsAsync<InvalidDataException>(() => Catalog.Prepare(
            [(project, file), (other, Mod("B", "B1", 2) with { Name = file.Name })], Game, true, default));
        var plan = await Catalog.Prepare([(project, file), (project, file)], Game, true, default);
        Assert.Single(plan.Files);
        Assert.Empty(GameFiles);
    }

    private CatalogInstallPlan Pair() =>
        new CatalogTarget(Game, "mod", null).Plan([Mod("A", "A1"), Mod("B", "B1", 2)], default);

    private Task Stage(IEnumerable<Fetch> downloads, int workers, IProgress<Transfer> progress, CancellationToken token)
    {
        int count = 0;
        foreach (var file in downloads)
        {
            Assert.NotEqual(Mods, Path.GetDirectoryName(file.Target));
            File.WriteAllBytes(file.Target, [(byte)++count]);
        }
        Assert.Equal(2, count);
        Assert.False(File.Exists(Path.Combine(Mods, "A.jar")));
        return Task.CompletedTask;
    }

    [Fact]
    public async Task SuccessPublishesVerifiedFilesAndNeverOverwritesExistingOnes()
    {
        await Pair().Publish(new Progress<Transfer>(), default, null, Stage);
        Assert.Equal(Mods, Assert.Single(GameFiles));
        var target = new CatalogTarget(Game, "mod", null);
        Assert.Empty(target.Plan([Mod("A", "A1")], default).Files);
        Assert.Throws<IOException>(() => target.Plan([Mod("A", "A1", 2)], default));
        Assert.Equal(1, Assert.Single(File.ReadAllBytes(Path.Combine(Mods, "A.jar"))));
        Assert.Equal(2, Assert.Single(File.ReadAllBytes(Path.Combine(Mods, "B.jar"))));
    }

    [Fact]
    public async Task TransferAndVerificationFailuresRemoveTheEntireStage()
    {
        await Assert.ThrowsAsync<IOException>(() => Pair().Publish(new Progress<Transfer>(), default, null, (files, _, _, _) =>
        {
            File.WriteAllBytes(files.First().Target, [1]);
            throw new IOException("interrupted");
        }));
        Assert.Empty(GameFiles);
        await Assert.ThrowsAsync<IOException>(() => Pair().Publish(new Progress<Transfer>(), default, null, (files, _, _, _) =>
        {
            foreach (var file in files) File.WriteAllBytes(file.Target, [1]);
            return Task.CompletedTask;
        }));
        Assert.Empty(GameFiles);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellationOrConcurrentWriterAfterFirstMoveRollsBackOnlyOurChanges(bool cancel)
    {
        using var stop = new CancellationTokenSource();
        var first = Path.Combine(Mods, "A.jar");
        var second = Path.Combine(Mods, "B.jar");
        void Validate()
        {
            if (!File.Exists(first)) return;
            if (cancel) stop.Cancel();
            else File.WriteAllText(second, "original");
        }
        var task = Pair().Publish(new Progress<Transfer>(), stop.Token, Validate, Stage);
        if (cancel)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
            Assert.Empty(GameFiles);
        }
        else
        {
            await Assert.ThrowsAnyAsync<IOException>(() => task);
            Assert.Equal("original", File.ReadAllText(second));
            Assert.Equal(Mods, Assert.Single(GameFiles));
        }
        Assert.False(File.Exists(first));
    }

    [Fact]
    public async Task ReplacedFilesArePreservedDuringRollback()
    {
        var first = Path.Combine(Mods, "A.jar");
        void Validate()
        {
            if (!File.Exists(first)) return;
            File.WriteAllText(first, "external replacement");
            throw new IOException("changed");
        }
        await Assert.ThrowsAsync<IOException>(() => Pair().Publish(new Progress<Transfer>(), default, Validate, Stage));
        Assert.Equal("external replacement", File.ReadAllText(Assert.Single(Directory.GetFiles(Mods))));
        Assert.Equal(Mods, Assert.Single(GameFiles));
    }

    [Fact]
    public void RollbackNeverUnlinksAReplacementAfterVerifyingTheOriginal()
    {
        var directory = DirectoryBinding.Capture(Directory.CreateDirectory(Mods).FullName);
        string first = Path.Combine(Mods, "A.jar"), other = Path.Combine(Mods, "other");
        File.WriteAllBytes(first, [1]);
        File.WriteAllBytes(other, [2]);
        int checks = 0;
        ModDownloadStage.RollbackPublishedFile(directory, "A.jar", stream =>
        {
            Assert.Equal(1, stream.ReadByte());
            if (++checks == 1)
            {
                if (OperatingSystem.IsWindows())
                {
                    var error = Record.Exception(() => File.Move(other, first, overwrite: true));
                    Assert.True(error is IOException or UnauthorizedAccessException);
                }
                else
                    File.Move(other, first, overwrite: true);
            }
            return true;
        });
        Assert.Equal(1, checks);
        Assert.Equal(2, Assert.Single(File.ReadAllBytes(Assert.Single(Directory.GetFiles(Mods)))));
        Assert.Empty(Directory.GetDirectories(Mods));
    }

    [Fact]
    public void AConcurrentWriteAfterUnixIsolationKeepsBothFiles()
    {
        if (OperatingSystem.IsWindows()) return;
        var directory = DirectoryBinding.Capture(Directory.CreateDirectory(Mods).FullName);
        string first = Path.Combine(Mods, "A.jar");
        File.WriteAllBytes(first, [1]);
        int checks = 0;
        var failure = Assert.Throws<IOException>(() => ModDownloadStage.RollbackPublishedFile(directory, "A.jar", stream =>
        {
            Assert.Equal(1, stream.ReadByte());
            if (++checks == 2) File.WriteAllBytes(first, [2]);
            return true;
        }));
        Assert.Equal(2, checks);
        Assert.Equal(2, Assert.Single(File.ReadAllBytes(first)));
        string preserved = Assert.Single(Directory.GetFiles(Assert.Single(Directory.GetDirectories(Mods))));
        Assert.Equal(1, Assert.Single(File.ReadAllBytes(preserved)));
        Assert.Contains(Path.GetFileName(Path.GetDirectoryName(preserved)!), failure.Message);
    }

    private string Profile => Path.Combine(Game.Folder, Game.Id + ".json");

    private void WriteProfile(string version, string? fabric)
    {
        var json = new JObject { ["id"] = version, ["libraries"] = new JArray(), ["pcllfIsolated"] = false };
        if (fabric != null) json["pcllfFabric"] = fabric;
        File.WriteAllText(Profile, json.ToString());
    }

    [Theory]
    [InlineData("1.20.2", "0.16.0")]
    [InlineData("1.20.1", "0.15.0")]
    [InlineData("1.20.1", null)]
    [InlineData("Test", null)]
    public void AnAlreadyStaleSelectionCannotStartAPlan(string version, string? fabric)
    {
        WriteProfile(version, fabric);
        Assert.Throws<IOException>(() => Pair());
        Assert.Empty(GameFiles);
    }

    [Theory]
    [InlineData("mod", "version", false)]
    [InlineData("mod", "version", true)]
    [InlineData("mod", "loader", true)]
    [InlineData("mod", "directory", true)]
    [InlineData("resourcepack", "version", false)]
    [InlineData("resourcepack", "loader", true)]
    [InlineData("resourcepack", "directory", true)]
    public async Task ReplacingAnInstanceWithoutChangingIsolationStopsTheBatch(string kind, string change, bool afterFirstMove)
    {
        WriteProfile(Game.Version, Game.Fabric);
        var target = new CatalogTarget(Game, kind, null);
        var plan = target.Plan([Mod("A", "A1"), Mod("B", "B1", 2)], default);
        bool changed = false;
        void Replace()
        {
            if (change == "directory")
            {
                Directory.Move(Game.Folder, Game.Folder + "-old");
                Directory.CreateDirectory(Game.Folder);
            }
            WriteProfile(change == "version" ? "1.20.2" : Game.Version, change == "loader" ? "0.15.0" : Game.Fabric);
            changed = true;
        }
        void Validate()
        {
            if (afterFirstMove && File.Exists(Path.Combine(target.Folder, "A.jar"))) Replace();
        }
        await Assert.ThrowsAsync<IOException>(() => plan.Publish(new Progress<Transfer>(), default, Validate,
            async (files, workers, progress, token) =>
            {
                await Stage(files, workers, progress, token);
                if (!afterFirstMove) Replace();
            }));
        Assert.True(changed);
        Assert.True(File.Exists(Profile));
        Assert.Empty(GameFiles);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChangingIsolationDuringDownloadOrPublicationRollsBackTheBatch(bool afterFirstMove)
    {
        var setup = Path.Combine(Directory.CreateDirectory(Path.Combine(Game.Folder, "PCL")).FullName, "Setup.ini");
        var plan = Pair();
        void Switch() => File.WriteAllText(setup, "VersionArgumentIndieV2:True\r\n");
        void Validate()
        {
            if (afterFirstMove && File.Exists(Path.Combine(Mods, "A.jar"))) Switch();
        }
        var error = await Assert.ThrowsAsync<IOException>(() => plan.Publish(new Progress<Transfer>(), default, Validate,
            async (files, workers, progress, token) =>
            {
                await Stage(files, workers, progress, token);
                if (!afterFirstMove) Switch();
            }));
        Assert.Contains("版本隔离", error.Message);
        Assert.Empty(GameFiles);
        Assert.False(Directory.Exists(Path.Combine(Game.Folder, "mods")));
        Assert.Contains("True", File.ReadAllText(setup));
    }

    [Fact]
    public void MissingProfileDoesNotPermitAnInstallIntoTheSharedDirectory()
    {
        File.Delete(Path.Combine(Game.Folder, "Test.json"));
        Assert.ThrowsAny<IOException>(() => Pair());
        Assert.Empty(GameFiles);
    }

    [Fact]
    public async Task StaleTargetOrLaunchValidationStopsBeforePublication()
    {
        int checks = 0;
        await Assert.ThrowsAsync<IOException>(() => Catalog.Fill(Game, new Progress<Transfer>(), default, () =>
        {
            if (++checks == 2) throw new IOException("changed");
        }));
        Assert.Equal(2, checks);
        var plan = Pair();
        Directory.CreateDirectory(Mods);
        File.WriteAllText(Path.Combine(Mods, "user.jar"), "original");
        await Assert.ThrowsAsync<IOException>(() => plan.Publish(new Progress<Transfer>(), default, null, Stage));
        Assert.Equal("original", File.ReadAllText(Assert.Single(Directory.GetFiles(Mods))));
    }
}

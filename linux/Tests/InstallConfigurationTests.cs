// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLLF.Desktop.Backend;
using System.IO.Compression;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class InstallConfigurationTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("PCL-install-").FullName;
    public void Dispose() => Directory.Delete(root, true);

    private static Release Minecraft(string version) => new(version, DateTimeOffset.UnixEpoch,
        Channel.Stable, "https://piston-meta.mojang.com/fixture", "", true);

    [Fact]
    public void ChangingMinecraftKeepsExplicitChoicesPendingInsteadOfInstallingVanilla()
    {
        var form = new InstallConfiguration(Minecraft("1.20.1"), false, "0.16.9");
        Assert.False(form.Ready);
        Assert.True(form.ResolveFabric([new("0.17.0", true), new("0.16.9", true)]));
        Assert.Equal("0.16.9", form.Loader);
        form.SelectApi(new("api-id", "1", "api.jar", "", "", 0, []));
        form.ChangeMinecraft(Minecraft("1.21.1"));
        Assert.True(form.WantsFabric);
        Assert.False(form.Ready);
        Assert.Null(form.Loader);
        Assert.Null(form.Api);
        Assert.Equal("api-id", form.PreferredApiId);
        Assert.False(form.ResolveFabric([new("0.17.0", true)]));
        Assert.False(form.Ready);
        form.SelectFabric("0.17.0");
        Assert.False(form.Ready);
        form.SelectApi(null);
        Assert.True(form.Ready);
        form.SelectFabric(null);
        form.ChangeMinecraft(Minecraft("1.20.1"));
        Assert.True(form.Ready);
        Assert.False(form.WantsFabric);
        Assert.Throws<InvalidOperationException>(() => form.SelectApi(new("file", "1", "api.jar", "", "", 0, [])));
    }

    [Fact]
    public void InstallFabricActionPrefersStableSupportedLoaderAndWaitsForManualChoiceOtherwise()
    {
        var options = Downloads.ParseFabricVersions(JArray.Parse("""
            [
              {"loader":{"version":"0.20.0-beta.1","stable":false}},
              {"loader":{"version":"0.19.1","stable":true},"launcherMeta":{"mainClass":{"client":"unsupported"}}},
              {"loader":{"version":"0.19.0","stable":true},"launcherMeta":{"mainClass":{"client":"net.fabricmc.loader.impl.launch.knot.KnotClient"}}},
              {"loader":{"version":"0.19.0","stable":true}},
              {"loader":{"version":"bad/path","stable":true}}
            ]
            """));
        Assert.Equal(2, options.Length);
        var form = new InstallConfiguration(Minecraft("1.21.1"), true, null);
        Assert.False(form.ResolveFabric([options[0]]));
        Assert.False(form.Ready);
        Assert.True(form.ResolveFabric(options));
        Assert.Equal("0.19.0", form.Loader);
        form.ChangeMinecraft(Minecraft("1.20.1"));
        Assert.False(form.Ready);
        Assert.True(form.ResolveFabric(options));
        Assert.True(form.Ready);
    }

    [Fact]
    public void LoaderProfileMustMatchBothSelectedVersionsAndContainExactlyOneLoader()
    {
        var profile = JObject.Parse("""
            {"inheritsFrom":"1.20.1","mainClass":"net.fabricmc.loader.impl.launch.knot.KnotClient",
              "libraries":[{"name":"net.fabricmc:fabric-loader:0.16.10"}]}
            """);
        Downloads.ValidateFabricProfile(profile, "1.20.1", "0.16.10");
        Assert.Throws<InvalidDataException>(() => Downloads.ValidateFabricProfile(profile, "1.21.1", "0.16.10"));
        Assert.Throws<InvalidDataException>(() => Downloads.ValidateFabricProfile(profile, "1.20.1", "0.16.9"));
        ((JArray)profile["libraries"]!).Add(new JObject { ["name"] = "net.fabricmc:fabric-loader:0.16.9" });
        Assert.Throws<InvalidDataException>(() => Downloads.ValidateFabricProfile(profile, "1.20.1", "0.16.10"));
    }

    private void WriteJar(string manifest)
    {
        var mods = Directory.CreateDirectory(Path.Combine(root, "mods"));
        using var jar = ZipFile.Open(Path.Combine(mods.FullName, "fabric-api.jar"), ZipArchiveMode.Create);
        using var writer = new StreamWriter(jar.CreateEntry("fabric.mod.json").Open());
        writer.Write(manifest);
    }

    [Fact]
    public void StagedApiChecksActualLoaderAndMinecraftRequirementsBeforePublication()
    {
        WriteJar("""
            {"schemaVersion":1,"id":"fabric-api","version":"0.141.6+1.21.11",
             "depends":{"minecraft":">=1.21.11","fabricloader":">=0.18.0"}}
            """);
        Downloads.VerifyFabricApi(root, "1.21.11", "0.18.0", default);
        Assert.Throws<InvalidDataException>(() => Downloads.VerifyFabricApi(root, "1.21.11", "0.17.9", default));
        Assert.Throws<InvalidDataException>(() => Downloads.VerifyFabricApi(root, "1.21.10", "0.18.0", default));
        Assert.ThrowsAny<OperationCanceledException>(() => Downloads.VerifyFabricApi(root, "1.21.11", "0.18.0", new(true)));
        Assert.Single(Directory.GetFiles(Path.Combine(root, "mods")));
        Assert.False(Directory.Exists(Path.Combine(root, "versions")));
    }

    [Fact]
    public void StagedApiRejectsDifferentModEvenWhenTheFilenameMatches()
    {
        WriteJar("""{"schemaVersion":1,"id":"unrelated","version":"1.0.0"}""");
        Assert.Throws<InvalidDataException>(() => Downloads.VerifyFabricApi(root, "1.20.1", "0.16.9", default));
    }

    [Fact]
    public async Task WrongApiSourceOrGameIsRejectedBeforeAnyDownload()
    {
        var api = new CatalogFile("file", "1.0", "fabric-api.jar", "", "", 0, [])
        {
            ProjectId = Catalog.FabricApiProjectId, Loaders = ["Fabric"], GameVersions = ["1.21.1"]
        };
        var progress = new Progress<Transfer>();
        Task Install(CatalogFile file) => Downloads.Install(root, "Target", "1.20.1", "0.16.10", 1,
            progress, default, selected: Minecraft("1.20.1"), fabricApi: file);
        await Assert.ThrowsAsync<InvalidDataException>(() => Install(api));
        await Assert.ThrowsAsync<InvalidDataException>(() => Install(api with
            { ProjectId = "unrelated", GameVersions = ["1.20.1"] }));
        Assert.Empty(Directory.EnumerateFileSystemEntries(root));
    }

    private (string Path, string Staged, Downloads.RepairTarget Target) BeginRepair()
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "versions", "Test")).FullName;
        File.WriteAllText(Path.Combine(folder, "Test.json"), """{"id":"1.20.1","libraries":[]}""");
        var staged = Path.Combine(root, "client.jar");
        File.WriteAllText(staged, "verified");
        return (folder, staged, Downloads.RepairTarget.Capture(folder, "Test", "1.20.1", null, default));
    }

    [Fact]
    public void RepairRefusesCancelledOrReconfiguredInstanceAndNeverOverwritesNewClient()
    {
        var (folder, staged, target) = BeginRepair();
        Assert.ThrowsAny<OperationCanceledException>(() => target.Finish(staged, new(true)));
        Assert.False(File.Exists(target.Client));
        File.WriteAllText(target.Client, "original");
        Assert.ThrowsAny<IOException>(() => target.Finish(staged, default));
        Assert.Equal("original", File.ReadAllText(target.Client));
        File.Delete(target.Client);
        File.WriteAllText(Path.Combine(folder, "Test.json"), """{"id":"1.21.1","libraries":[]}""");
        Assert.ThrowsAny<IOException>(() => target.Finish(staged, default));
        Assert.Equal("verified", File.ReadAllText(staged));
        Assert.False(File.Exists(target.Client));
    }

    [Fact]
    public void RepairPublishesOnlyTheMissingClient()
    {
        var (folder, staged, target) = BeginRepair();
        var manifest = Path.Combine(folder, "Test.json");
        var original = File.ReadAllBytes(manifest);
        target.Finish(staged, default);
        Assert.Equal("verified", File.ReadAllText(target.Client));
        Assert.Equal(original, File.ReadAllBytes(manifest));
        Assert.False(File.Exists(staged));
    }

    [Fact]
    public void RepairRefusesReplacedDirectoryEvenWithIdenticalManifest()
    {
        var (folder, staged, target) = BeginRepair();
        var moved = Path.Combine(root, "previous");
        Directory.Move(folder, moved);
        Directory.CreateDirectory(folder);
        File.Copy(Path.Combine(moved, "Test.json"), Path.Combine(folder, "Test.json"));
        Assert.ThrowsAny<IOException>(() => target.Finish(staged, default));
        Assert.False(File.Exists(target.Client));
        Assert.True(File.Exists(staged));
    }
}

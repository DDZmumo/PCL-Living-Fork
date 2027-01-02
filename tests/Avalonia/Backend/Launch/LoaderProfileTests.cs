// SPDX-License-Identifier: MPL-2.0
using System.Xml;
using Newtonsoft.Json.Linq;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class LoaderProfileTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("lf-profile-").FullName;
    public void Dispose() => Directory.Delete(root, true);

    [Fact]
    public void OnlySimpleCredentialFreeProxiesCanBeForwardedToTheLoaderInstaller()
    {
        var options = Downloads.InstallerProxy("http://proxy.test:3128", "localhost, .example.test, ::1");
        Assert.Equal("-Dhttps.proxyHost=proxy.test", options[0]);
        Assert.Equal("-Dhttps.proxyPort=3128", options[1]);
        Assert.Contains("|example.test|*.example.test", options[2]);
        Assert.Contains("[::1]", options[2]);
        Assert.Equal(3, options.Length);
        foreach (var proxy in new[] { null, "http://user:secret@proxy.test", "https://proxy.test", "http://proxy.test/file",
            "http://proxy.test/?value", "socks5://127.0.0.1:1234", "url" })
            Assert.Empty(Downloads.InstallerProxy(proxy, null));
        foreach (var bypass in new[] { "*", "internal|*", "foo:123", "10.0.0.0/8" })
            Assert.Empty(Downloads.InstallerProxy("http://localhost:3128", bypass));
    }

    [Fact]
    public void InstallerDiagnosticsDoNotEchoArgumentsOrServerDetails()
    {
        Assert.Contains("证书", Downloads.InstallerFailure("PKIX path building failed: private detail"));
        var message = Downloads.InstallerFailure("java.net.ConnectException: failed for private endpoint");
        Assert.Contains("代理", message);
        Assert.DoesNotContain("private", message);
        Assert.Contains("磁盘", Downloads.InstallerFailure("No space left on device at private path"));
        Assert.Null(Downloads.InstallerFailure("Considering library error_prone_annotations"));
    }

    private string Write(string name, JObject json)
    {
        var path = Directory.CreateDirectory(Path.Combine(root, "versions", name)).FullName;
        File.WriteAllText(Path.Combine(path, name + ".json"), json.ToString());
        return path;
    }

    private static JObject Base(string version) => new()
    {
        ["id"] = version, ["type"] = "release", ["mainClass"] = "net.minecraft.client.main.Main",
        ["libraries"] = new JArray(), ["assetIndex"] = new JObject { ["id"] = "test" },
        ["arguments"] = new JObject { ["game"] = new JArray("--gameDir", "${game_directory}"),
            ["jvm"] = new JArray("-cp", "${classpath}") }
    };

    [Theory]
    [InlineData("26.4-snapshot-10")]
    [InlineData("26.4-snapshot-20")]
    [InlineData("1.21.4-pre10")]
    [InlineData("26.3")]
    [InlineData("25w10a")]
    public void MultipleDigitsAndZerosSurviveRenaming(string version)
    {
        Write("renamed", Base(version));
        var profile = DesktopGameProfile.Read(root, "renamed", default);
        Assert.Equal(version, profile.Game.Version);
        Assert.Equal("net.minecraft.client.main.Main", profile.MainClass());
    }

    [Fact]
    public void ChildUsesParentClientAndRevalidatesSelectedLoader()
    {
        var vanilla = Write("1.20.1", Base("1.20.1"));
        File.WriteAllBytes(Path.Combine(vanilla, "1.20.1.jar"), [42]);
        var child = JObject.Parse("""
            {"id":"fabric-loader-0.16.9-1.20.1","inheritsFrom":"1.20.1",
             "mainClass":"net.fabricmc.loader.impl.launch.knot.KnotClient",
             "libraries":[{"name":"net.fabricmc:fabric-loader:0.16.9"}]}
            """);
        Write("child", child);
        var profile = DesktopGameProfile.Read(root, "child", default);
        Assert.Equal("1.20.1", profile.Game.Version);
        Assert.Equal("0.16.9", profile.Game.Fabric);
        Assert.Equal(Path.Combine(vanilla, "1.20.1.jar"), profile.Game.ClientFile);
        Assert.Equal("net.fabricmc.loader.impl.launch.knot.KnotClient", profile.MainClass());
        child["libraries"]![0]!["name"] = "net.fabricmc:fabric-loader:0.16.10";
        Write("child", child);
        Assert.ThrowsAny<IOException>(() => DesktopGameProfile.Reopen(profile.Game));
    }

    [Fact]
    public void LegacyPatchDisablesSeedNewDesktopSettingsOnly()
    {
        string folder = Write("example", Base("1.20.1"));
        Directory.CreateDirectory(Path.Combine(folder, "PCL"));
        string ini = Path.Combine(folder, "PCL", "Setup.ini");
        File.WriteAllText(ini, "VersionAdvanceDisableJLW:True\nVersionAdvanceDisableKeybindPatch:1\nVersionAdvanceDisableLUA:False\n");
        var original = File.ReadAllBytes(ini);
        var game = DesktopGameProfile.Read(root, "example", default).Game;
        var settings = new WorkspaceData();
        var local = settings.For(game);
        var launch = settings.LaunchSettings(local, 2048);
        Assert.True(launch.DisableJavaWrapper);
        Assert.True(launch.DisableKeybindPatch);
        Assert.False(launch.DisableLwjglAgent);
        local.DisableJavaWrapper = false;
        Assert.False(settings.For(game).DisableJavaWrapper);
        Assert.Equal(original, File.ReadAllBytes(ini));
    }

    [Fact]
    public void BadParentAndUnexpectedMainClassStopBeforeLaunch()
    {
        Write("child", new() { ["id"] = "x", ["inheritsFrom"] = "parent" });
        Write("parent", new() { ["id"] = "y", ["inheritsFrom"] = "child" });
        Assert.Throws<InvalidDataException>(() => DesktopGameProfile.Read(root, "child", default));
        Write("child", new() { ["id"] = "x", ["inheritsFrom"] = "../outside" });
        Assert.ThrowsAny<IOException>(() => DesktopGameProfile.Read(root, "child", default));
        var vanilla = Base("1.20.1");
        vanilla["mainClass"] = "cpw.mods.bootstraplauncher.BootstrapLauncher";
        Write("mismatch", vanilla);
        Assert.Throws<InvalidDataException>(() => DesktopGameProfile.Read(root, "mismatch", default).MainClass());
    }

    [Theory]
    [InlineData("1.7.10", "Forge", "10.13.4.1614", "1.7.10-10.13.4.1614-1.7.10")]
    [InlineData("1.20.1", "Forge", "47.4.10", "1.20.1-47.4.10")]
    [InlineData("1.20.1", "NeoForge", "47.1.106", "1.20.1-47.1.106")]
    [InlineData("1.21.1", "NeoForge", "21.1.172", "21.1.172")]
    [InlineData("26.1.2", "NeoForge", "26.1.2.74", "26.1.2.74")]
    public void MavenCatalogBindsGameAndLoader(string game, string family, string number, string coordinate)
    {
        var xml = $"<metadata><versioning><versions><version>bad</version><version>{coordinate}</version>" +
            $"<version>{coordinate}</version><version>2.0-4.5.6</version></versions></versioning></metadata>";
        Assert.Equal(number, Assert.Single(Downloads.ForgeVersions(xml, game, family)).Version);
        Assert.EndsWith("-" + coordinate + "-installer.jar", Downloads.ForgeInstallerUrl(game, new(family, number)));
    }

    [Fact]
    public void QuiltBuildsAreSortedNumericallyAndStableFirst()
    {
        var choices = new[] { "0.31.0-beta.7", "0.31.0-beta.2", "0.31.0-beta.10", "0.31.0", "0.30.1", "0.31.0" };
        var rows = new JArray(choices.Select(v => new JObject { ["loader"] = new JObject { ["version"] = v } }));
        var result = Downloads.QuiltVersions(rows);
        Assert.Equal(["0.31.0", "0.31.0-beta.10", "0.31.0-beta.7", "0.31.0-beta.2", "0.30.1"],
            result.Select(x => x.Version));
        Assert.True(result[0].Stable);
        Assert.False(result[1].Stable);
    }

    [Fact]
    public void UnknownRepositoriesAndOtherMinecraftVersionsAreRejected()
    {
        Assert.Throws<XmlException>(() => Downloads.MavenMetadata("<!DOCTYPE a [<!ENTITY name 'x'>]><a>&name;</a>"));
        Assert.Throws<InvalidDataException>(() => Downloads.ForgeInstallerUrl("1.20.1", new("Forge", "../../file")));
        Assert.Throws<InvalidDataException>(() => Downloads.ForgeInstallerUrl("1.21.1", new("NeoForge", "21.2.12")));
        var lib = JObject.Parse("""
            {"name":"com.example:trusted:1","downloads":{"artifact":{
                "path":"com/example/trusted/1/trusted-1.jar",
                "sha1":"0000000000000000000000000000000000000000","size":12,
                "url":"https://libraries.minecraft.net/com/example/trusted/1/trusted-1.jar"}}}
            """);
        Assert.NotNull(Downloads.InstallerFile(root, lib));
        lib["downloads"]!["artifact"]!["path"] = "../file";
        Assert.Throws<InvalidDataException>(() => Downloads.InstallerFile(root, lib));
    }

    [Fact]
    public void ComponentSwitchCannotFallBackToVanillaDuringReload()
    {
        var release = new Release("1.20.1", default, Channel.Stable, "", "", true);
        var c = new InstallConfiguration(release, false, null);
        c.SelectFabric("0.16.9");
        c.SelectApi(new("api", "test", "api.jar", "", "", 2, []));
        c.SelectComponent(new("Forge", "47.2.18"));
        Assert.Null(c.Loader);
        Assert.Null(c.Api);
        Assert.False(c.WantsFabric);
        c.SelectOptiFine("OptiFine_1.20.1_HD_U_I6.jar");
        c.ChangeMinecraft(release with { Id = "1.21.1" });
        Assert.True(c.Pending);
        Assert.Null(c.Component);
        Assert.False(c.Ready);
        c.SelectComponent(new("NeoForge", "21.1.172"));
        Assert.Null(c.OptiFine);
        Assert.False(c.Ready);
        c.SelectOptiFine(null);
        Assert.True(c.Ready);
        c.SelectFabric("0.17.0");
        Assert.Null(c.RequestedComponent);
        Assert.Throws<InvalidOperationException>(() => c.SelectOptiFine("test.jar"));
    }

    [Fact]
    public async Task LegacyCatalogUsesFullDistributionWithMixin()
    {
        var version = Assert.Single(await Downloads.ComponentVersions("1.12.2", "LiteLoader", default));
        Assert.Equal("1.12.2-SNAPSHOT", version.Version);
        Assert.EndsWith("/1.12.2-SNAPSHOT/liteloader-1.12.2-SNAPSHOT.jar", Downloads.LiteUrl(version.Version));
        Assert.EndsWith("/1.7.10/liteloader-1.7.10.jar", Downloads.LiteUrl("1.7.10_04"));
        Assert.Empty(await Downloads.ComponentVersions("1.17", "LiteLoader", default));
    }

    [Fact]
    public async Task IndexIdReusedByMojangPreservesPriorData()
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "assets", "indexes")).FullName;
        const string digest = "0000000000000000000000000000000000000000";
        var data = new JObject { ["assetIndex"] = new JObject {
            ["id"] = "5", ["sha1"] = digest, ["url"] = "https://piston-meta.mojang.com/test"
        } };
        Assert.Equal("5", await GameFilePreparation.IndexNameAsync(root, data, default));
        var original = Path.Combine(folder, "5.json");
        File.WriteAllText(original, "prior");
        Assert.Equal("pcllf-" + digest, await GameFilePreparation.IndexNameAsync(root, data, default));
        Assert.Equal("prior", File.ReadAllText(original));
    }

    [Theory]
    [InlineData("Fabric", "0.16.9")]
    [InlineData("Quilt", "0.26.4")]
    [InlineData("Forge", "47.4.10")]
    [InlineData("NeoForge", "47.1.106")]
    public async Task ExportAndReimportKeepExactLoader(string family, string number)
    {
        var game = new Instance(root, "copy", "1.20.1", null) { Isolated = true,
            Fabric = family == "Fabric" ? number : null, Component = family == "Fabric" ? null : new(family, number) };
        Directory.CreateDirectory(Path.Combine(game.Data, "config"));
        File.WriteAllText(Path.Combine(game.Data, "config", "display.toml"), "brightness=1");
        var catalog = ExportCatalog.Scan(game, default);
        string file = Path.Combine(root, "example.mrpack"), unpack = Path.Combine(root, "unpack");
        await catalog.WriteAsync(file, new("example", "1"), catalog.Items.Select(i => i.Key).ToArray(),
            new Progress<Transfer>(), default);
        await LibraryFiles.ExtractNew(file, unpack, default);
        var json = JObject.Parse(File.ReadAllText(Path.Combine(unpack, "modrinth.index.json")));
        var deps = (JObject)json["dependencies"]!;
        Assert.Equal(new LoaderComponent(family, number), Modpacks.ReadLoader(deps));
        deps["other"] = "something";
        Assert.Throws<InvalidDataException>(() => Modpacks.ReadLoader(deps));
    }
}

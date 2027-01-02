// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class ExportCatalogTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("pcllf-export-").FullName;
    private Instance Game => new(root, "Sample", "1.21.1", null) { Isolated = true, Fabric = "0.16.10" };
    public void Dispose() => Directory.Delete(root, true);

    private static string Put(string folder, string relative, string content = "fixture")
    {
        var path = LibraryFiles.Child(folder, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void SharedDirectorySkipsInstancesAndSeparatesPrivateItems()
    {
        var game = Game with { Isolated = false };
        Put(game.Folder, "mods/isolated.jar");
        Put(root, "versions/Other/mods/foreign.jar");
        Put(root, "libraries/minecraft.jar");
        Put(root, "mods/shared.jar");
        Put(root, "mods/old.jar.disabled");
        Put(root, "config/spark/config.json", "{}");
        Put(root, "config/spark/telemetry.json", "{}");
        Put(root, "config/jei/world/local.cfg");
        Put(root, "resourcepacks/Folder/pack.mcmeta", "{}");
        Put(root, "resourcepacks/Folder/assets/item.png");
        Put(root, "shaderpacks/Fast.zip");
        Put(root, "shaderpacks/Fast.zip.txt");
        Put(root, "saves/World/level.dat");
        Put(root, "screenshots/image.png");
        Put(root, "servers.dat");
        var catalog = ExportCatalog.Scan(game, default);
        var items = catalog.Items.ToDictionary(i => i.Key);
        Assert.Equal(10, items.Count);
        Assert.Equal(ExportGroup.Mods, items["mods/shared.jar"].Group);
        Assert.False(items["mods/old.jar.disabled"].Default);
        Assert.True(items["config/spark/config.json"].Default);
        Assert.True(items["config/jei/world/local.cfg"].Personal);
        Assert.Equal(2, items["resourcepacks/Folder"].Count);
        Assert.Equal(ExportGroup.ShaderPacks, items["shaderpacks/Fast.zip"].Group);
        Assert.Equal(ExportGroup.ShaderSettings, items["shaderpacks/Fast.zip.txt"].Group);
        Assert.True(items["saves/World"].Personal);
        Assert.True(items["screenshots/image.png"].Personal);
        Assert.True(items["servers.dat"].Personal);
        Assert.All(catalog.Items.Where(i => i.Personal), i => Assert.False(i.Default));
    }

    [Theory]
    [InlineData("zip", true)]
    [InlineData("mrpack", false)]
    public async Task OfflinePackSurvivesTheDesktopImportPipeline(string extension, bool fabric)
    {
        var game = Game with { Fabric = fabric ? Game.Fabric : null };
        Put(root, "mods/shared.jar");
        Put(game.Data, "PCL/Setup.ini", "LoginMsJson:private");
        Put(game.Data, "resourcepacks/Local/pack.mcmeta", "{}");
        Put(game.Data, "config/render.toml", "distance=12");
        Put(game.Data, "config/mod.json", """{"refreshToken":"private"}""");
        Put(game.Data, "config/mod.cfg", "Authorization: Bearer private");
        Put(game.Data, "config/custom.toml", "mod_secret = 'private'");
        Put(game.Data, "config/settings.ini", "LoginMsJson:private");
        Put(game.Data, "config/Accounts.json.bak");
        Put(game.Data, "config/credentials/data.txt");
        Put(game.Data, "config/test.key");
        Put(game.Data, "screenshots/private.png");
        Put(game.Data, "mods/example.jar");
        var catalog = ExportCatalog.Scan(game, default);
        var selected = catalog.Items.Where(i => i.Default).Select(i => i.Key).ToArray();
        Assert.Equal(3, selected.Length);
        Put(game.Data, "resourcepacks/Local/new.txt");

        var icon = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
        var output = Path.Combine(root, "local." + extension);
        await catalog.WriteAsync(output, new ExportOptions("测试包", "1.2.3", icon), selected, new Progress<Transfer>(), default);
        var temp = Path.Combine(root, "extracted");
        await LibraryFiles.ExtractNew(output, temp, default);
        var manifest = JObject.Parse(File.ReadAllText(Path.Combine(temp, "modrinth.index.json")));
        Assert.Equal("测试包", (string?)manifest["name"]);
        Assert.Equal("1.2.3", (string?)manifest["versionId"]);
        Assert.Equal(game.Version, (string?)manifest["dependencies"]!["minecraft"]);
        Assert.Equal(game.Fabric, (string?)manifest["dependencies"]!["fabric-loader"]);
        Assert.Empty(Assert.IsType<JArray>(manifest["files"]));
        Assert.Equal(icon, File.ReadAllBytes(Path.Combine(temp, "icon.png")));

        var stage = Directory.CreateDirectory(Path.Combine(root, "versions", "New")).FullName;
        await Modpacks.Populate(temp, stage, "New", 1, new Progress<Transfer>(), default);
        var actual = Directory.EnumerateFiles(stage, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(stage, f).Replace(Path.DirectorySeparatorChar, '/')).Order(StringComparer.Ordinal);
        Assert.Equal(new[] { "PCL/Logo.png", "PCL/Setup.ini", "config/render.toml", "mods/example.jar", "resourcepacks/Local/pack.mcmeta" }, actual);
        Assert.Equal(icon, File.ReadAllBytes(Path.Combine(stage, "PCL", "Logo.png")));
        Assert.True(InstanceCatalogService.ResolveInstanceIsolation(stage, false));
        Assert.DoesNotContain("private", File.ReadAllText(Path.Combine(stage, "PCL", "Setup.ini")));
        Assert.Equal("distance=12", File.ReadAllText(Path.Combine(stage, "config", "render.toml")));
    }

    [Fact]
    public void ConfigurationRestoresEscapedAndFolderKeysWithoutAcceptingExternalPaths()
    {
        Put(Game.Data, "mods/[Fabric] #1.jar");
        Put(Game.Data, "mods/excluded.jar");
        Put(Game.Data, "config/protected.json", """{"apiKey":"sample"}""");
        Put(Game.Data, "resourcepacks/Local/pack.mcmeta", "{}");
        Put(Game.Data, "resourcepacks/Local/assets/test.png");
        Put(Game.Data, "saves/Private/level.dat");
        var catalog = ExportCatalog.Scan(Game, default);
        var path = Path.Combine(root, "preset.txt");
        string[] expected = ["mods/[Fabric] #1.jar", "resourcepacks/Local"];
        var settings = new ExportOptions("测试包", "1.0", Hosted: true, Fast: true);
        catalog.SaveConfiguration(path, new(settings, true, expected), default);
        var preset = catalog.ReadConfiguration(path, default);
        Assert.True(preset.Zip);
        Assert.Equal(settings, preset.Options);
        Assert.Equal(expected, preset.Selection.Order(StringComparer.Ordinal));

        var outside = Path.Combine(root, "outside.zip");
        var separator = new string('=', 62);
        File.WriteAllText(path, $"Name:Custom\nVersion:2\nPackPath:{outside}\n{separator}\n" +
            "mods/\n!mods/excluded.jar\nconfig/\nresourcepacks/\n!resourcepacks/Local/assets/\n" +
            $"{separator}\n{outside}\n");
        preset = catalog.ReadConfiguration(path, default);
        Assert.Equal("mods/[Fabric] #1.jar", Assert.Single(preset.Selection));
        Assert.False(File.Exists(outside));
    }

    [Fact]
    public async Task ExplicitPersonalSelectionIncludesOnlyTheChosenWorld()
    {
        Put(Game.Data, "saves/First/level.dat");
        Put(Game.Data, "saves/First/session.lock");
        Put(Game.Data, "saves/First/config/credentials.json");
        Put(Game.Data, "saves/Second/level.dat");
        Put(Game.Data, "screenshots/example.png");
        Put(Game.Data, "servers.dat");
        Put(Game.Data, "command_history.txt");
        var catalog = ExportCatalog.Scan(Game, default);
        Assert.All(catalog.Items, item => Assert.False(item.Default));
        var target = Path.Combine(root, "pack.zip");
        await catalog.WriteAsync(target, new("Pack", "1"), ["saves/First"], new Progress<Transfer>(), default);
        using var zip = System.IO.Compression.ZipFile.OpenRead(target);
        Assert.Equal("overrides/saves/First/level.dat", Assert.Single(zip.Entries, entry =>
            entry.FullName.StartsWith("overrides/saves/", StringComparison.Ordinal)).FullName);
        Assert.Null(zip.GetEntry("overrides/servers.dat"));
        Assert.Null(zip.GetEntry("overrides/screenshots/example.png"));
    }

    [Fact]
    public async Task RejectsUnknownKeysCancellationChangedInputsAndExistingDestinations()
    {
        var source = Put(Game.Data, "config/mod.toml");
        var catalog = ExportCatalog.Scan(Game, default);
        var key = Assert.Single(catalog.Items).Key;
        var target = Path.Combine(root, "output.mrpack");
        Task Save(string item, CancellationToken ct = default) =>
            catalog.WriteAsync(target, new ExportOptions("Pack", "1"), [item], new Progress<Transfer>(), ct);
        await Assert.ThrowsAnyAsync<IOException>(() => Save("../outside.txt"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Save(key, new CancellationToken(true)));
        Assert.False(File.Exists(target));
        File.WriteAllText(target, "existing");
        await Assert.ThrowsAnyAsync<IOException>(() => Save(key));
        Assert.Equal("existing", File.ReadAllText(target));
        File.Delete(target);
        File.AppendAllText(source, "modified");
        await Assert.ThrowsAnyAsync<IOException>(() => Save(key));
        Assert.Empty(Directory.EnumerateFiles(root));
    }
}

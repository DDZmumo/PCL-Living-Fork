// SPDX-License-Identifier: MPL-2.0
using PCLCS;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class PersonalSettingsTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("lf-personal-");
    private readonly WorkspaceData data;
    private readonly Instance game;
    private readonly DesktopPersonalSettings settings;
    private string Store => Path.Combine(root.FullName, "profile");
    private string Options => Path.Combine(game.Data, "options.txt");
    private string Workspace => Path.Combine(root.FullName, "workspace.json");

    public PersonalSettingsTests()
    {
        data = WorkspaceData.Load(Workspace);
        game = new(root.FullName, "一", "1.20.1", null) { Isolated = true };
        Directory.CreateDirectory(game.Folder);
        File.WriteAllText(Path.Combine(game.Folder, game.Id + ".json"),
            """{"id":"1.20.1","libraries":[],"pcllfIsolated":true}""");
        settings = new(data, game, Store);
    }

    public void Dispose() => root.Delete(true);

    [Fact]
    public void FirstLanguageUsesTheSharedWriterWithoutClobberingAChosenLanguage()
    {
        var profile = new Newtonsoft.Json.Linq.JObject
        {
            ["id"] = game.Version, ["clientVersion"] = game.Version, ["libraries"] = new Newtonsoft.Json.Linq.JArray(),
            ["pcllfIsolated"] = true, ["mainClass"] = "net.minecraft.client.main.Main",
            ["arguments"] = new Newtonsoft.Json.Linq.JObject { ["jvm"] = new Newtonsoft.Json.Linq.JArray() }
        };
        File.WriteAllText(Path.Combine(game.Folder, game.Id + ".json"), profile.ToString());
        var actual = Assert.Single(new InstanceService().Scan(root.FullName, default));
        Assert.True(DesktopPersonalSettings.ApplyFirstLanguage(actual, default));
        Assert.Contains("lang:zh_cn", File.ReadAllText(Options));
        File.WriteAllText(Options, "lang:ja_jp\nrenderDistance:18\n");
        Assert.False(DesktopPersonalSettings.ApplyFirstLanguage(actual, default));
        Assert.Equal("lang:ja_jp\nrenderDistance:18\n", File.ReadAllText(Options));
        Assert.Throws<OperationCanceledException>(() =>
            DesktopPersonalSettings.ApplyFirstLanguage(actual, new CancellationToken(true)));
    }

    [Fact]
    public void ImportIsExplicitAndPreparingAnOptedOutInstanceCannotWriteOptions()
    {
        Assert.False(data.PersonalSync);
        Assert.Contains("soundCategory_master", data.PersonalExcluded);
        File.WriteAllText(Options, "version:3465\nfov:0\nrenderDistance:20\nkey_mod.toggle:key.keyboard.g\n");
        Assert.False(settings.Prepare());
        Assert.False(Directory.Exists(Store));
        settings.Import();
        Assert.Equal("70", (string?)settings.Profile()["values"]!["fov"]);
        Assert.Null(settings.Profile()["values"]!["renderDistance"]);
        Assert.Null(settings.Profile()["values"]!["key_mod.toggle"]);
        File.WriteAllText(Options, "fov:1\n");
        Assert.False(settings.Prepare());
        data.PersonalSync = true;
        data.For(game).PersonalIndependent = true;
        Assert.False(settings.Prepare());
        Assert.Equal("fov:1\n", File.ReadAllText(Options));
        Assert.False(File.Exists(Options + ".pcl-backup"));
    }

    [Fact]
    public void PreviewTransferPreservesUnknownValuesBomAndBackup()
    {
        File.WriteAllText(Options, "key_key.jump:key.keyboard.space\nfov:0\nsoundCategory_master:1\n");
        settings.Import();
        const string before = "key_key.jump:key.keyboard.r\r\nfov:1\r\nsoundCategory_master:0.4\r\ngamma:0.5\r\n";
        File.WriteAllText(Options, before, new System.Text.UTF8Encoding(true));
        var bytes = File.ReadAllBytes(Options);
        var preview = settings.Preview();
        Assert.Equal(2, preview.Changed.Count);
        Assert.Equal(2, settings.Transfer(preview, false));
        Assert.Equal(bytes, File.ReadAllBytes(Options + ".pcl-backup"));
        Assert.True(File.ReadAllBytes(Options).AsSpan().StartsWith(System.Text.Encoding.UTF8.Preamble));
        Assert.Equal("key_key.jump:key.keyboard.space\r\nfov:0\r\nsoundCategory_master:0.4\r\ngamma:0.5\r\n", File.ReadAllText(Options));
        Assert.Throws<IOException>(() => settings.Transfer(preview, true));
    }

    [Fact]
    public void StaleSelectionAndProfileRejectTransfers()
    {
        File.WriteAllText(Options, "fov:0\n");
        settings.Import();
        File.WriteAllText(Options, "fov:1\n");
        var preview = settings.Preview();
        data.PersonalExcluded.Add("fov");
        Assert.Throws<IOException>(() => settings.Transfer(preview, false));
        data.PersonalExcluded.Remove("fov");
        settings.Edit([new("fov", "80", "70")], global: true);
        Assert.Throws<IOException>(() => settings.Transfer(preview, true));
        Assert.Throws<IOException>(() => settings.Edit([new("fov", "85", "70")], global: true));
        Assert.Equal("fov:1\n", File.ReadAllText(Options));
        Assert.Equal(1, settings.Transfer(settings.Preview(), true));
        Assert.Equal("110", (string?)settings.Profile()["values"]!["fov"]);
    }

    [Fact]
    public void InGameChangesMakeOnlyThatInstanceIndependent()
    {
        File.WriteAllText(Options, "version:3465\nfov:0\ngamma:1\n");
        settings.Import();
        data.PersonalSync = true;
        File.WriteAllText(Options, "version:3465\nfov:1\ngamma:0\n");
        Assert.True(settings.Prepare());
        Assert.Equal("version:3465\nfov:0\ngamma:0\n", File.ReadAllText(Options));
        settings.Finish();
        Assert.False(data.For(game).PersonalIndependent);
        Assert.True(settings.Prepare());
        File.WriteAllText(Options, "version:3465\nfov:0.5\ngamma:0\n");
        settings.Finish();
        Assert.True(data.For(game).PersonalIndependent);
        Assert.True(WorkspaceData.Load(Workspace).For(game).PersonalIndependent);
        Assert.Equal("70", (string?)settings.Profile()["values"]!["fov"]);
        Assert.False(settings.Prepare());
    }

    [Fact]
    public void FirstLaunchPreservesPackDefaultsAndDoesNotSeedFromUnknownFields()
    {
        new DesktopPersonalSettings(data, null, Store).Edit([new("fov", "90", null)], global: true);
        Directory.CreateDirectory(Path.Combine(game.Data, "config", "yosbr"));
        File.WriteAllText(Path.Combine(game.Data, "config", "yosbr", "options.txt"), "gamma:0.3\nfov:0\n");
        data.PersonalSync = true;
        Assert.True(settings.Prepare());
        Assert.Equal("gamma:0.3\nfov:0.5\n", File.ReadAllText(Options));
        settings.Finish();
        Assert.False(data.For(game).PersonalIndependent);
    }

    [Fact]
    public void ExplicitWritesCheckBusyAndExpectedInstanceValues()
    {
        File.WriteAllText(Options, "fov:0\n");
        data.PersonalBusy = () => true;
        Assert.Throws<IOException>(settings.Import);
        Assert.Throws<IOException>(() => settings.Edit([new("fov", "80", "0")], false));
        data.PersonalBusy = () => false;
        settings.Edit([new("fov", "80", "0")], false);
        Assert.Equal("fov:0.25\n", File.ReadAllText(Options));
        Assert.Throws<IOException>(() => settings.Edit([new("fov", "80", "0")], false));
        Assert.False(settings.Preview().HasProfile);
    }

    [Fact]
    public void RefusesForeignJournalsAndChangedIsolation()
    {
        File.WriteAllText(Options, "fov:0\n");
        settings.Import();
        data.PersonalSync = true;
        var foreign = Directory.CreateDirectory(Path.Combine(Store, "options-sessions"));
        string record = Path.Combine(foreign.FullName, "foreign.json");
        File.WriteAllText(record, "{}");
        Assert.Throws<IOException>(() => settings.Prepare());
        Assert.True(File.Exists(record));
        File.WriteAllText(Path.Combine(game.Folder, game.Id + ".json"),
            """{"id":"1.20.1","libraries":[],"pcllfIsolated":false}""");
        Assert.Throws<IOException>(() => settings.Preview());
    }

    [Fact]
    public void IneligibleAndReplacedInstancesCannotWriteSettings()
    {
        File.WriteAllText(Options, "fov:0\n");
        var managed = new DesktopPersonalSettings(data, game with { ManagedId = Guid.NewGuid() }, Store);
        Assert.Throws<IOException>(managed.Import);
        var preview = settings.Preview();
        File.WriteAllText(Path.Combine(game.Folder, game.Id + ".json"),
            """{"id":"1.19.4","libraries":[],"pcllfIsolated":true}""");
        Assert.Throws<IOException>(() => settings.Transfer(preview, false));
        Assert.Equal("fov:0\n", File.ReadAllText(Options));
    }

    [Fact]
    public void RejectsNonFileAndOversizedOptions()
    {
        Directory.CreateDirectory(Options);
        Assert.Throws<IOException>(settings.Import);
        Directory.Delete(Options);
        using (var file = File.Create(Options)) file.SetLength((4L << 20) + 1);
        Assert.Throws<IOException>(settings.Import);
        Assert.False(Directory.Exists(Store));
    }

    [Fact]
    public void RefusesOptionsLinksAndProfileLinks()
    {
        if (OperatingSystem.IsWindows()) return;
        var target = Path.Combine(root.FullName, "unrelated");
        File.WriteAllText(target, "fov:0\n");
        File.CreateSymbolicLink(Options, target);
        Assert.Throws<IOException>(settings.Import);
        Directory.CreateDirectory(Store);
        File.CreateSymbolicLink(Path.Combine(Store, "personal-options.json"), target);
        Assert.Throws<IOException>(() => settings.Profile());
        Assert.Equal("fov:0\n", File.ReadAllText(target));
    }
}

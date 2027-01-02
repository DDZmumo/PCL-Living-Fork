// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class WpfImportRecoveryTests : IDisposable
{
    private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory("WPF-");
    private string Workspace => Path.Combine(temp.FullName, "workspace.json");
    private string Config => Path.Combine(temp.FullName, "settings.json");
    private string Game => Path.Combine(temp.FullName, "副本");
    private static WpfSettingsSnapshot Read(string game) => new(null, game,
        [new(game, "测试目录", "1.20")], [], new Dictionary<string, string>
        {
            ["UiLauncherColorMode"] = "0", ["LaunchShowLog"] = "1",
            ["LoginMsRefreshToken"] = "never-import", ["LaunchAdvanceRun"] = "never-run"
        });

    public WpfImportRecoveryTests()
    {
        Directory.CreateDirectory(Path.Combine(Game, "versions", "1.20"));
        var prefs = Preferences.Load(Config);
        (prefs with { GameRoot = temp.FullName, Dark = true }).Save();
        var data = WorkspaceData.Load(Workspace);
        data.ProfileName = "Alex";
        data.Profiles.Add(new("Alex"));
        data.Favorites.Add(new("1", "mod", "favorite", "kept"));
        data.ShowLog = false;
        data.Save();
    }

    public void Dispose() => temp.Delete(true);

    private DesktopRuntime Load() => new(Preferences.Load(Config), WorkspaceData.Load(Workspace));

    private void VerifyUnchanged(DesktopRuntime runtime, byte[] bytes)
    {
        Assert.Equal(temp.FullName, runtime.Root);
        Assert.False(runtime.Data.WpfImportOffered);
        Assert.Empty(runtime.Data.Folders);
        Assert.False(runtime.Data.ShowLog);
        Assert.Equal(bytes, File.ReadAllBytes(Workspace));
        Assert.Empty(Directory.GetFiles(temp.FullName, "*.rollback"));
    }

    [Fact]
    public void ReplacedFolderOrChangedSettingsRequireAnotherReview()
    {
        var app = Load();
        var source = Read(Game);
        var review = new WpfSettingsImport(source, app.Services.Capabilities);
        var before = File.ReadAllBytes(Workspace);
        var settings = File.ReadAllBytes(Config);
        foreach (var stale in new WpfSettingsSnapshot?[] { null, source with { GameRoot = null },
            source with { Values = new Dictionary<string, string>() }, source with { JavaSuggestions = ["java"] } })
            Assert.ThrowsAny<IOException>(() => review.Commit(app, stale, "", "Alex", true, false));
        Directory.Move(Game, Game + "-old");
        Directory.CreateDirectory(Path.Combine(Game, "versions", "1.20"));
        Assert.ThrowsAny<IOException>(() => review.Commit(app, Read(Game), "", "Alex", true, false));
        VerifyUnchanged(app, before);
        Assert.Equal(settings, File.ReadAllBytes(Config));
    }

    [Fact]
    public void StalePreviewOrOccupiedSettingsCannotPublishAHalfImport()
    {
        var app = Load();
        var review = new WpfSettingsImport(Read(Game), app.Services.Capabilities);
        var before = File.ReadAllBytes(Workspace);
        using (File.Open(Config + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            Assert.ThrowsAny<IOException>(() => review.Commit(app, Read(Game), "", "Alex", true, false));
        VerifyUnchanged(app, before);
        var other = Preferences.Load(Config);
        (other with { Player = "Other" }).Save();
        Assert.ThrowsAny<IOException>(() => review.Commit(app, Read(Game), "", "Alex", true, false));
        Assert.Equal("Other", Preferences.Load(Config).Player);
        VerifyUnchanged(app, before);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LateSelectionVetoRestoresBothFilesAndAllowsRetry(bool firstRun)
    {
        if (firstRun) { File.Delete(Workspace); File.Delete(Config); }
        var before = firstRun ? null : File.ReadAllBytes(Workspace);
        var settings = firstRun ? null : File.ReadAllBytes(Config);
        var app = Load();
        var draft = app.Data.WpfDraft();
        draft.WpfImportOffered = true;
        var updated = app.Settings with { Dark = false };
        Assert.ThrowsAny<IOException>(() => draft.PublishWpf(updated, () => false));
        Assert.Equal(before, File.Exists(Workspace) ? File.ReadAllBytes(Workspace) : null);
        Assert.Equal(settings, File.Exists(Config) ? File.ReadAllBytes(Config) : null);
        Assert.Empty(Directory.GetFiles(temp.FullName, "*.rollback"));
        draft.PublishWpf(updated, () => true);
        Assert.True(WorkspaceData.Load(Workspace).WpfImportOffered);
        Assert.False(Preferences.Load(Config).Dark);
    }

    [Fact]
    public void ConfirmedImportAndRepeatPreservePreviewAccountAndFavorites()
    {
        for (int i = 0; i < 2; i++)
        {
            var app = Load();
            var review = new WpfSettingsImport(Read(Game), app.Services.Capabilities);
            var result = review.Commit(app, Read(Game), "", "Alex", true, false);
            Assert.Equal(Game, result.GameRoot);
            Assert.Equal(Game, app.Root);
            var reloaded = Load();
            Assert.False(reloaded.Settings.Dark);
            Assert.True(reloaded.Data.ShowLog);
            Assert.Equal(Game, Assert.Single(reloaded.Data.Folders));
            Assert.Equal("1.20", reloaded.Data.Selections[Game]);
            Assert.Equal("Alex", Assert.Single(reloaded.Data.Profiles).Name);
            Assert.Equal("favorite", Assert.Single(reloaded.Data.Favorites).Title);
            Assert.DoesNotContain("never-", File.ReadAllText(Workspace) + File.ReadAllText(Config));
        }
    }
}

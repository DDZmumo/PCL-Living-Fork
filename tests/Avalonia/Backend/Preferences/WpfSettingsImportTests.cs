// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class WpfSettingsImportTests : IDisposable
{
    [Fact]
    public void WindowModesFollowHostCapabilities()
    {
        var settings = Snapshot(new() { ["LaunchArgumentVisible"] = "0", ["LaunchArgumentWindowType"] = "4" });
        var data = new WorkspaceData();
        data.ApplyWpfSettings(settings, DesktopCapabilities.Default);
        Assert.Null(data.Visibility);
        Assert.Equal(1, data.WindowMode);
        data.ApplyWpfSettings(settings, DesktopCapabilities.Default with { CanMaximize = true, CanExitForGame = true });
        Assert.Equal(0, data.Visibility);
        Assert.Equal(4, data.WindowMode);
    }

    [Theory]
    [InlineData("0", 0)]
    [InlineData("2", 1)]
    [InlineData("3", 2)]
    [InlineData("4", 3)]
    [InlineData("5", 4)]
    public void ImportsReadyGameVisibility(string wpf, int expected)
    {
        var data = new WorkspaceData();
        data.ApplyWpfSettings(Snapshot(new() { ["LaunchArgumentVisible"] = wpf, ["LaunchArgumentWindowType"] = "4" }));
        Assert.Equal(OperatingSystem.IsWindows() ? 4 : 1, data.WindowMode);
        if (wpf == "0" && !OperatingSystem.IsWindows()) Assert.Null(data.Visibility);
        else Assert.Equal(expected, data.Visibility);
    }

    private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory("pcllf-wpf-import-");
    public void Dispose() => temp.Delete(true);

    private static WpfSettingsSnapshot Snapshot(Dictionary<string, string> values) =>
        new(null, null, [], [], values);

    [Fact]
    public void RealSetupAndFolderIniMergeIntoThePreviewWithoutWritingToTheSource()
    {
        var preview = Path.Combine(temp.FullName, "preview.json");
        var home = temp.CreateSubdirectory("Launcher");
        var game = home.CreateSubdirectory(".minecraft");
        game.CreateSubdirectory(Path.Combine("versions", "My game"));
        var setup = Path.Combine(home.CreateSubdirectory("PCL").FullName, "Setup.ini");
        var selection = Path.Combine(game.FullName, "PCL.ini");
        var wallpaper = Path.Combine(home.FullName, "wallpaper.jpg");
        File.WriteAllBytes(wallpaper, [0xff, 0xd8, 0xff, 0xd9]);
        const string contents = """
            LaunchFolderSelect:$.minecraft
            UiGlassWallpaperPath:$wallpaper.jpg
            UiLauncherColorMode:0
            UiPanelOpacity:200
            GlassUiPanelOpacity:735
            SystemSystemActivity:1
            UiShowModUpdateBanner:False
            WindowWidth:1210
            WindowHeight:710
            LaunchRamCustom:17
            LaunchRamType:1
            LaunchAdvanceGC:4
            LaunchArgumentWindowType:3
            LaunchArgumentWindowWidth:1400
            LaunchArgumentWindowHeight:900
            LaunchArgumentTitle:Game - {version}
            LaunchArgumentInfo:Preview
            LaunchAdvanceRun:must-never-be-copied
            """;
        File.WriteAllText(setup, contents);
        File.WriteAllText(selection, "Version:My game");
        var source = WpfSettingsSource.ReadSnapshot(setup, home.FullName, null, (section, key) =>
            (section, key) switch
            {
                ("PCL Living Fork", "UiLanguage") => "en-US",
                ("PCL", "LaunchFolders") => "Main>" + game.FullName,
                ("PCL", "LaunchArgumentVisible") => "4",
                ("PCL", "ToolHelpChinese") => "0",
                ("PCL", "ToolDownloadThread") => "63",
                ("PCL", "ToolDownloadSpeed") => "19",
                _ => null
            });
        var data = WorkspaceData.Load(preview);
        data.Folders.Add("existing");
        data.Selections["existing"] = "keep";
        data.Fullscreen = data.AutomaticMemory = true;
        var result = data.ApplyWpfSettings(Assert.IsType<WpfSettingsSnapshot>(source));
        Assert.False(File.Exists(preview));
        Assert.False(result.Dark);
        Assert.Equal(game.FullName, result.GameRoot);
        Assert.Equal(1, result.Folders);
        Assert.Equal(result, data.ApplyWpfSettings(source!));
        data.Save();
        var saved = WorkspaceData.Load(preview);
        Assert.Equal(new[] { "existing", game.FullName }, saved.Folders);
        Assert.Equal("keep", saved.Selections["existing"]);
        Assert.Equal("Main", saved.FolderNames[game.FullName]);
        Assert.Equal("My game", saved.Selections[game.FullName]);
        Assert.Equal("en-US", saved.Language);
        Assert.Equal(.735, saved.Opacity);
        Assert.Equal(1, saved.AnnouncementPreference);
        Assert.False(saved.DefaultChinese);
        Assert.False(saved.ShowModUpdateBanner);
        Assert.Equal((1210, 710), (saved.LauncherWidth, saved.LauncherHeight));
        Assert.Equal(wallpaper, saved.Wallpaper);
        Assert.False(saved.AutomaticMemory);
        Assert.Equal(4096, saved.Memory);
        Assert.Equal(4, saved.GarbageCollector);
        Assert.False(saved.Fullscreen);
        Assert.Equal((3, 1400, 900), (saved.WindowMode, saved.WindowWidth, saved.WindowHeight));
        Assert.Equal("Game - {version}", saved.WindowTitle);
        Assert.Equal("Preview", saved.Information);
        Assert.Equal(3, saved.Visibility);
        Assert.Equal(12, saved.Parallelism);
        Assert.Equal(4096, saved.DownloadLimitKiB);
        Assert.DoesNotContain("must-never-be-copied", File.ReadAllText(preview));
        Assert.Equal(contents, File.ReadAllText(setup));
        Assert.Equal("Version:My game", File.ReadAllText(selection));
    }

    [Fact]
    public void MapsVisualAndMusicPoliciesAndOnlyExplicitVisibilityChanges()
    {
        var data = new WorkspaceData { HiddenFeatures = ["preview-only", "UiHiddenOtherHelp"] };
        var source = Snapshot(new()
        {
            ["UiVisualProfile"] = "2", ["UiPerformanceMode"] = "False", ["UiSkipWindowAnimations"] = "-1",
            ["UiBackgroundSuit"] = "12", ["UiBackgroundOpacity"] = "0", ["UiBackgroundBlur"] = "40",
            ["UiGlassSidebarColor"] = "#Eb7712", ["UiGlassSidebarColorStrength"] = "90",
            ["UiGlassSidebarCustomColors"] = "#FF0000,#ff0000,invalid, #224466",
            ["UiHiddenOtherHelp"] = "false", ["UiHiddenSetupJava"] = "1", ["UiHiddenUnknown"] = "1",
            ["UiMusicVolume"] = "673", ["UiMusicStart"] = "1", ["UiMusicStop"] = "TRUE",
            ["UiMusicRepeatOne"] = "true", ["UiMusicRandom"] = "True",
            ["UiMusicVisualizerEnabled"] = "1", ["UiMusicVisualizerStyle"] = "1", ["UiMusicVisualizerColor"] = "default"
        });
        var result = data.ApplyWpfSettings(source);
        Assert.Null(result.Dark);
        Assert.Equal(2, data.VisualMode);
        Assert.False(data.Motion);
        Assert.True(data.SkipWindowAnimations);
        Assert.Equal((12, 0, 40), (data.BackgroundSuit, data.BackgroundOpacity, data.BackgroundBlur));
        Assert.Equal(("#Eb7712", 90), (data.SidebarColor, data.SidebarStrength));
        Assert.Equal(new[] { "#FF0000", "#224466" }, data.SidebarCustomColors);
        Assert.True(data.HiddenFeatures.SetEquals(["preview-only", "UiHiddenSetupJava"]));
        Assert.Equal((673, MusicGamePolicy.PauseInGame, MusicOrder.RepeatOne), (data.MusicVolume, data.MusicPolicy, data.MusicMode));
        Assert.True(data.MusicVisualizer && data.MusicLineStyle);
        Assert.Equal("default", data.MusicVisualizerColor);
        data.ApplyWpfSettings(Snapshot(new() { ["UiPerformanceMode"] = "0", ["UiMusicStop"] = "0" }));
        Assert.Equal(1, data.VisualMode);
        Assert.True(data.Motion);
        Assert.Equal(MusicGamePolicy.Keep, data.MusicPolicy);
        Assert.Equal(MusicOrder.RepeatOne, data.MusicMode);
    }

    [Fact]
    public void InvalidUnsupportedAndSensitiveSettingsLeaveThePreviewUntouched()
    {
        var data = new WorkspaceData
        {
            Visibility = 2, WindowTitle = "keep", Wallpaper = "existing.png", ProfileName = "Preview",
            JavaPriority = ["trusted"], JavaSuggestions = ["existing"], Endpoint = "local", MusicFiles = ["local.ogg"],
            Games = { ["old"] = new() { Java = "known", Wallpaper = "instance.jpg" } },
            JvmArguments = "-Dfile.encoding=UTF-8", GameArguments = "--disableChat", Home = new(HomeSource.Tips),
            AgentInstructions = "preview", PersonalSync = false
        };
        var before = System.Text.Json.JsonSerializer.Serialize(data);
        var result = data.ApplyWpfSettings(Snapshot(new()
        {
            ["UiLanguage"] = "xx", ["UiLauncherColorMode"] = "3", ["UiPanelOpacity"] = "1001",
            ["UiVisualProfile"] = "-1", ["UiMusicVolume"] = "NaN", ["UiMusicAuto"] = "on",
            ["UiGlassSidebarColor"] = "#XYZ123", ["UiGlassSidebarCustomColors"] = "broken",
            ["UiGlassWallpaperPath"] = Path.Combine(temp.FullName, "gone.png"),
            ["LaunchRamCustom"] = "50", ["LaunchRamType"] = "2", ["LaunchArgumentVisible"] = "1",
            ["LaunchArgumentWindowType"] = "5", ["LaunchArgumentWindowWidth"] = "0", ["LaunchArgumentWindowHeight"] = "100000",
            ["LaunchArgumentTitle"] = "a\nb", ["LaunchArgumentInfo"] = "--custom", ["LaunchAdvanceGC"] = "9999999999999",
            ["ToolDownloadThread"] = "256", ["ToolDownloadSpeed"] = "43", ["ToolLocalModPageSize"] = "17",
            ["LaunchAdvanceJvm"] = "-javaagent:unknown", ["LaunchAdvanceGame"] = "--userProperties",
            ["LaunchAdvanceRun"] = "command", ["LaunchArgumentJavaSelect"] = "untrusted",
            ["LaunchPersonalOptionsSync"] = "true", ["LaunchFastPrepare"] = "true",
            ["LoginMsJson"] = "account", ["CacheAuthAccess"] = "token", ["UiCustomNet"] = "remote",
            ["Home"] = "code", ["Endpoint"] = "remote", ["AgentInstructions"] = "replace"
        }));
        Assert.Equal(new WpfImportResult(0, 0, 0, null), result);
        Assert.Equal(before, System.Text.Json.JsonSerializer.Serialize(data));
    }

    [Fact]
    public void StaleFoldersAndEscapingVersionNamesAreSkippedAndJavaRemainsUntrusted()
    {
        var game = temp.CreateSubdirectory("game");
        game.CreateSubdirectory("versions");
        var other = temp.CreateSubdirectory("other");
        other.CreateSubdirectory("versions");
        var gone = Path.Combine(temp.FullName, "missing");
        var javaHome = Path.Combine(temp.FullName, "not-probed");
        var java = Path.Combine(javaHome, "bin", DesktopTarget.Current.JavaFile);
        var data = new WorkspaceData { JavaPriority = ["trusted"], Selections = { [game.FullName] = "previous" } };
        var result = data.ApplyWpfSettings(new(null, gone,
            [new(game.FullName, "Game", "../versions"), new(game.FullName, "duplicate", null),
             new(other.FullName, "broken\nlabel", "removed"), new("relative", null, null), new(gone, null, null)],
            [javaHome, java, "relative"], new Dictionary<string, string>()));
        Assert.Null(result.GameRoot);
        Assert.Equal(2, result.Folders);
        Assert.Equal("Game", data.FolderNames[game.FullName]);
        Assert.False(data.FolderNames.ContainsKey(other.FullName));
        Assert.Equal("previous", data.Selections[game.FullName]);
        Assert.False(data.Selections.ContainsKey(other.FullName));
        Assert.Equal("trusted", Assert.Single(data.JavaPriority));
        Assert.Equal(1, result.JavaSuggestions);
        Assert.Equal(java, Assert.Single(data.JavaSuggestions));
        Assert.False(Directory.Exists(gone));
        Assert.False(Directory.Exists(javaHome));
    }
}

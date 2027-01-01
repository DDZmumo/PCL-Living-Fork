// SPDX-License-Identifier: MPL-2.0
using System.Text;
using System.Text.Json;
using PCLLF.Desktop.Platform;
using Xunit;

namespace PCLLF.Modern.Tests;

// The reader takes its installation, roaming folder and registry accessor from
// this fixture. Neither Windows nor Unix tests need a real launcher profile.
public sealed class WpfSettingsSourceTests : IDisposable
{
    private readonly DirectoryInfo fixture = Directory.CreateTempSubdirectory("lf-source-");
    private string Home => Path.Combine(fixture.FullName, "启动器 한");
    private string AppData => Path.Combine(fixture.FullName, "Roaming");
    private string Setup => Path.Combine(Home, "PCL", "Setup.ini");
    private string JavaConfig => Path.Combine(AppData, "PCL", "config.json");
    private readonly Dictionary<(string, string), string> registry = [];
    private readonly HashSet<(string, string)> requested = [];
    private const string Fork = "PCL Living Fork";

    public void Dispose() => fixture.Delete(true);

    private WpfSettingsSnapshot? Read(string? location = null) =>
        WpfSettingsSource.ReadSnapshot(location, Home, AppData, (folder, key) =>
        {
            requested.Add((folder, key));
            return registry.GetValueOrDefault((folder, key));
        });

    private static void Write(string path, string content, Encoding? encoding = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, encoding ?? new UTF8Encoding(false));
    }

    [Fact]
    public void ReadOnlyAllowlistRespectsWorkbenchScopeAndRegistryOwnership()
    {
        Write(Setup, """
            UiPanelOpacity:700
            GlassUiPanelOpacity:810
            GlassUiPanelOpacity:825
            UiLanguage:ignored
            UiBackgroundBlur:6
            UiHiddenSetupJava:True
            LaunchArgumentTitle:游戏: 本地
            LaunchAdvanceRun:private
            LaunchAdvanceJvm:private
            LoginLegacyName:private
            UiCustomNet:private
            LaunchArgumentPriority:2
            """, Encoding.Unicode);
        var before = File.ReadAllBytes(Setup);
        registry[(Fork, "UiLanguage")] = "en-US";
        registry[("PCL", "UiLanguage")] = "zh-CN";
        registry[("PCL", "LaunchArgumentPriority")] = "0";
        registry[("PCLDebug", "LaunchArgumentPriority")] = "1";
        registry[("PCL", "LaunchRecentWorlds")] = "True";
        registry[(Fork, "GlassLaunchRecentWorlds")] = "False";
        registry[(Fork, "LoginMsJson_LF")] = "private";
        var snapshot = Assert.IsType<WpfSettingsSnapshot>(Read());
        Assert.Equal(Setup, snapshot.SetupPath);
        Assert.Equal("825", snapshot.Values["UiPanelOpacity"]);
        Assert.Equal("6", snapshot.Values["UiBackgroundBlur"]);
        Assert.Equal("True", snapshot.Values["UiHiddenSetupJava"]);
        Assert.Equal("游戏: 本地", snapshot.Values["LaunchArgumentTitle"]);
        Assert.Equal("en-US", snapshot.Values["UiLanguage"]);
        Assert.Equal("0", snapshot.Values["LaunchArgumentPriority"]);
        Assert.Equal("False", snapshot.Values["LaunchRecentWorlds"]);
        Assert.DoesNotContain("private", snapshot.Values.Values);
        Assert.DoesNotContain(requested, pair => pair.Item2.Contains("Login") || pair.Item2.Contains("Cache") ||
            pair.Item2.Contains("SkinSite") || pair.Item2.Contains("Identify"));
        Assert.Equal(before, File.ReadAllBytes(Setup));
        Assert.False(Directory.Exists(AppData));
        Assert.False(Directory.Exists(Path.Combine(Home, ".minecraft")));
    }

    [Fact]
    public void MissingAndExplicitlyEmptySharedValuesAreDifferent()
    {
        registry[("PCLDebug", "ToolDownloadThread")] = "20";
        registry[("PCLDebug", "LaunchArgumentVisible")] = "3";
        registry[("PCL", "LaunchArgumentVisible")] = "";
        Assert.Equal("20", Read()!.Values["ToolDownloadThread"]);
        Assert.Equal("", Read()!.Values["LaunchArgumentVisible"]);
        registry[(Fork, "LivingPclSharedPreferencesMigrated")] = "True";
        Assert.DoesNotContain("ToolDownloadThread", Read()!.Values.Keys);
    }

    [Fact]
    public void LauncherRootIniAndExecutableResolveDollarAndFolderSelectionsWithoutWriting()
    {
        var game = Path.Combine(Home, ".minecraft");
        var more = Path.Combine(fixture.FullName, "更多");
        var wallpaper = Path.Combine(Home, "背景.png");
        Write(Path.Combine(game, "PCL.ini"), "Version:1.21.1");
        Write(Path.Combine(more, "PCL.ini"), "Version:../other");
        Write(wallpaper, "fixture");
        Write(Setup, "LaunchFolderSelect:$.minecraft\\\r\nUiGlassWallpaperPath:$背景.png\r\n", new UTF8Encoding(true));
        registry[("PCL", "LaunchFolders")] = $"无效>relative|主目录>{game}\\|第二个>{more}\\|缺失>{more}-missing\\";
        foreach (var location in new[] { Home, Path.Combine(Home, "PCL"), Path.Combine(Home, "PCL.exe"), Setup })
        {
            var snapshot = Assert.IsType<WpfSettingsSnapshot>(Read(location));
            Assert.Equal(game, snapshot.GameRoot);
            Assert.Equal(2, snapshot.Folders.Count);
            Assert.Contains(new WpfGameFolder(game, "主目录", "1.21.1"), snapshot.Folders);
            Assert.Contains(new WpfGameFolder(more, "第二个", null), snapshot.Folders);
            Assert.Equal(wallpaper, snapshot.Values["UiGlassWallpaperPath"]);
        }
        Assert.False(File.Exists(Path.Combine(game, "launcher_profiles.json")));
        Assert.False(Directory.Exists(more + "-missing"));
        Assert.Null(Read(Path.Combine(Home, "Invalid.ini")));
    }

    [Fact]
    public void CurrentJavaListKeepsPriorityAndRemovedEntriesStayRemoved()
    {
        var first = Path.Combine(Home, "jdk21", "bin");
        var second = Path.Combine(Home, "jdk17", "bin");
        var hidden = Path.Combine(Home, "jdk8", "bin");
        Write(JavaConfig, JsonSerializer.Serialize(new
        {
            JavaConfigVersion = 1,
            JavaList = new[] { new { Folder = first }, new { Folder = hidden }, new { Folder = second }, new { Folder = first } },
            JavaRemovedList = new[] { hidden },
            Unrelated = "private"
        }));
        var original = File.ReadAllBytes(JavaConfig);
        var snapshot = Assert.IsType<WpfSettingsSnapshot>(Read());
        Assert.Equal(new[] { Path.Combine(first, "java.exe"), Path.Combine(second, "java.exe") }, snapshot.JavaSuggestions);
        Assert.Empty(snapshot.Values);
        Assert.DoesNotContain(requested, pair => pair.Item2.StartsWith("LaunchArgumentJava"));
        Assert.False(Directory.Exists(Home));
        Assert.Equal(original, File.ReadAllBytes(JavaConfig));
        Write(JavaConfig, """{"JavaConfigVersion":1,"JavaList":[]}""");
        Assert.Null(Read());
        Assert.DoesNotContain(requested, pair => pair.Item2.StartsWith("LaunchArgumentJava"));
    }

    [Fact]
    public void IsolatedPreviewRequiresAnExplicitFileAndIgnoresMachinePreferences()
    {
        Write(Setup, "UiLauncherColorMode:1");
        registry[(Fork, "UiLanguage")] = "en-US";
        Write(JavaConfig, JsonSerializer.Serialize(new { JavaConfigVersion = 1, JavaList = new[] { new { Folder = Home } } }));
        Assert.Null(WpfSettingsSource.ReadIsolated(null));
        var snapshot = Assert.IsType<WpfSettingsSnapshot>(WpfSettingsSource.ReadIsolated(Setup));
        Assert.Single(snapshot.Values);
        Assert.Equal("1", snapshot.Values["UiLauncherColorMode"]);
        Assert.Empty(snapshot.JavaSuggestions);
        if (!OperatingSystem.IsWindows()) Assert.Null(WpfSettingsSource.Read(Setup));
    }

    [Fact]
    public void LegacyJavaSelectionComesFirstAndMalformedCandidatesAreIgnored()
    {
        var preferred = Path.Combine(Home, "jdk21", "bin");
        var next = Path.Combine(Home, "jdk17");
        Write(JavaConfig, JsonSerializer.Serialize(new { JavaConfigVersion = 0, JavaList = new[] { new { Folder = Home } } }));
        registry[("PCL", "LaunchArgumentJavaSelect")] = JsonSerializer.Serialize(new { Path = Path.Combine(preferred, "javaw.exe") });
        registry[("PCL", "LaunchArgumentJavaAll")] = JsonSerializer.Serialize(new object[] {
            new { Path = next }, new { Path = preferred }, new { Path = "relative" }, 12, new { Path = @"\\host\share\bin" }
        });
        Assert.Equal(new[] { Path.Combine(preferred, "java.exe"), Path.Combine(next, "bin", "java.exe") }, Read()!.JavaSuggestions);
        registry[("PCL", "LaunchArgumentJavaAll")] = "[broken";
        Assert.Single(Read()!.JavaSuggestions);
    }

    [Fact]
    public void InvalidSourcesDoNotExpandIntoUnrelatedData()
    {
        Assert.Null(Read());
        Assert.Null(WpfSettingsSource.LocalPath("//server/share"));
        Assert.Null(WpfSettingsSource.LocalPath(@"\\?\C:\system"));
        Assert.Null(WpfSettingsSource.LocalPath(@"\/host\share"));
        Assert.Null(WpfSettingsSource.LocalPath("relative"));
        Assert.Null(WpfSettingsSource.LocalPath(Path.Combine(Home, "game:stream")));
        Write(Setup, "LaunchArgumentTitle:地层\nUiGlassWallpaperPath:missing", CodePagesEncodingProvider.Instance.GetEncoding(54936));
        var snapshot = Assert.IsType<WpfSettingsSnapshot>(Read());
        Assert.Equal("地层", snapshot.Values["LaunchArgumentTitle"]);
        Assert.DoesNotContain("UiGlassWallpaperPath", snapshot.Values.Keys);
    }
}

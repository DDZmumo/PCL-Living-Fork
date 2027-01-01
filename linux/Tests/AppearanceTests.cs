// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class AppearanceTests
{
    [Fact]
    public void AutoOnlyTilesWhenBothDimensionsAreBelowHalfTheViewport()
    {
        Assert.Equal(new WallpaperLayout(0, 0, 64, 32, true), WallpaperLayout.Place(800, 600, 64, 32, 0));
        Assert.False(WallpaperLayout.Place(800, 600, 400, 20, 0).Tiled);
        Assert.False(WallpaperLayout.Place(800, 600, 20, 300, 0).Tiled);
        Assert.Equal(new WallpaperLayout(0, 0, 1000, 500, true), WallpaperLayout.Place(800, 600, 1000, 500, 4));
        Assert.Equal(new WallpaperLayout(368, 284, 64, 32, false), WallpaperLayout.Place(800, 600, 64, 32, 1));
        Assert.Equal(new WallpaperLayout(0, 0, 800, 600, false), WallpaperLayout.Place(800, 600, 64, 32, 3));
    }

    [Theory]
    [InlineData(5, 0, 0)]
    [InlineData(9, 0, -500)]
    [InlineData(7, 0, -1000)]
    [InlineData(11, -200, 0)]
    [InlineData(2, -200, -500)]
    [InlineData(12, -200, -1000)]
    [InlineData(6, -400, 0)]
    [InlineData(10, -400, -500)]
    [InlineData(8, -400, -1000)]
    public void CoverRespectsAllNineAnchors(int fit, double x, double y)
    {
        var landscape = WallpaperLayout.Place(800, 600, 2400, 1200, fit);
        Assert.Equal(new WallpaperLayout(x, 0, 1200, 600, false), landscape);
        var portrait = WallpaperLayout.Place(800, 600, 1200, 2400, fit);
        Assert.Equal(new WallpaperLayout(0, y, 800, 1600, false), portrait);
    }

    [Fact]
    public void VideoOnlyStretchesWhenExplicitlyRequested()
    {
        for (var fit = 0; fit <= 12; fit++)
        {
            var rect = WallpaperLayout.Place(800, 600, 64, 32, fit, video: true);
            Assert.Equal(fit == 3 ? new WallpaperLayout(0, 0, 800, 600, false) :
                new WallpaperLayout(-200, 0, 1200, 600, false), rect);
        }
    }

    [Fact]
    public void ResizingDoesNotDistortOrReuseAnOldViewport()
    {
        foreach (var (width, height) in new[] { (800, 600), (2700, 1080), (740, 980), (1301, 735) })
        for (int fit = 0; fit <= 12; fit++)
        {
            if (fit == 3) continue;
            var rect = WallpaperLayout.Place(width, height, 2311, 1713, fit);
            Assert.Equal(2311d / 1713, rect.Width / rect.Height, 9);
            if (fit is 1 or 4) continue;
            Assert.True(rect.X <= .0001 && rect.Y <= .0001);
            Assert.True(rect.X + rect.Width >= width - .0001 && rect.Y + rect.Height >= height - .0001);
        }
        Assert.Equal(default, WallpaperLayout.Place(0, 0, 2400, 1200, 2));
        Assert.Equal(default, WallpaperLayout.Place(800, 600, double.NaN, 10, 2));
    }

    [Fact]
    public void PerformanceDoesNotRequestAnyFrostAndBothFrostedModesHaveDistinctBudgets()
    {
        var quality = WallpaperQuality.ForMode(0);
        var balanced = WallpaperQuality.ForMode(1);
        var performance = WallpaperQuality.ForMode(2);
        Assert.Equal(0, performance.FrostEdge);
        Assert.True(quality.FrostEdge > balanced.FrostEdge && balanced.FrostEdge > 0);
        Assert.True(performance.ImageEdge < balanced.ImageEdge);
        Assert.Equal(balanced, WallpaperQuality.ForMode(-1));
        Assert.Equal(1, WallpaperQuality.DecodeScale(120, 240, quality.ImageEdge));
        Assert.Equal(.5, WallpaperQuality.DecodeScale(3840, 2160, quality.ImageEdge));
        Assert.Equal(.5, WallpaperQuality.DecodeScale(2160, 3840, quality.ImageEdge));
        Assert.Equal(.5, WallpaperQuality.DecodeScale(2160, 2160, quality.ImageEdge));
    }

    [Fact]
    public void GeneralOptionsRoundTripWithoutImportingCachePaths()
    {
        using var files = new TemporaryWorkspace();
        var data = WorkspaceData.Load(files.Path);
        Assert.True(data.DefaultChinese && data.ShowModUpdateBanner);
        Assert.Equal(0, data.AnnouncementPreference);
        data.AnnouncementPreference = 2;
        data.ShowModUpdateBanner = data.DefaultChinese = false;
        data.CacheFolder = Path.GetDirectoryName(files.Path)!;
        Assert.True(PCLLF.Desktop.Platform.DesktopPaths.ValidCacheParent(""));
        Assert.True(PCLLF.Desktop.Platform.DesktopPaths.ValidCacheParent(data.CacheFolder));
        Assert.False(PCLLF.Desktop.Platform.DesktopPaths.ValidCacheParent("relative/to/cache"));
        data.Save();
        Assert.False(PCLLF.Desktop.Platform.DesktopPaths.ValidCacheParent(files.Path));
        var settings = PortableSettings.Capture(WorkspaceData.Load(files.Path));
        using var input = new MemoryStream(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(settings));
        var other = new WorkspaceData();
        PortableSettings.Read(input).Apply(other);
        Assert.Equal("", other.CacheFolder);
        Assert.False(other.DefaultChinese || other.ShowModUpdateBanner);
        Assert.Equal(2, other.AnnouncementPreference);
    }

    [Fact]
    public void WindowPreferencesUseIndependentWpfSizes()
    {
        using var files = new TemporaryWorkspace();
        var data = WorkspaceData.Load(files.Path);
        Assert.Equal((1005, 634), (data.LauncherWidth, data.LauncherHeight));
        data.LauncherWidth = 1110;
        data.LauncherHeight = 740;
        data.Save();
        var saved = WorkspaceData.Load(files.Path);
        Assert.Equal((1110, 740), (saved.LauncherWidth, saved.LauncherHeight));
        Assert.Equal((854, 480), (saved.WindowWidth, saved.WindowHeight));
    }

    [Fact]
    public void AppearancePersistsSeparatelyFromIndividualGameOverrides()
    {
        using var files = new TemporaryWorkspace();
        var data = WorkspaceData.Load(files.Path);
        Assert.Equal("wallpaper", data.SidebarColor);
        Assert.Equal(75, data.SidebarStrength);
        Assert.Equal(748, data.BackgroundOpacity);
        Assert.Equal(.85, data.Opacity);
        data.Opacity = .68;
        data.BackgroundSuit = 11;
        data.BackgroundOpacity = 525;
        data.BackgroundBlur = 27;
        data.SidebarColor = "#B8E3D2";
        data.SidebarStrength = 43;
        data.SidebarCustomColors = ["#B8E3D2"];
        data.SkipWindowAnimations = true;
        data.Wallpaper = "launcher.png";
        data.Games["game"] = new() { Wallpaper = "override.png" };
        data.Save();

        var saved = WorkspaceData.Load(files.Path);
        Assert.Equal(11, saved.BackgroundSuit);
        Assert.Equal(525, saved.BackgroundOpacity);
        Assert.Equal(.68, saved.Opacity);
        Assert.Equal(27, saved.BackgroundBlur);
        Assert.Equal("#B8E3D2", saved.SidebarColor);
        Assert.Equal("#B8E3D2", Assert.Single(saved.SidebarCustomColors));
        Assert.Equal(43, saved.SidebarStrength);
        Assert.True(saved.SkipWindowAnimations);
        Assert.Equal("launcher.png", saved.Wallpaper);
        Assert.Equal("override.png", saved.Games["game"].Wallpaper);
    }

    private sealed class TemporaryWorkspace : IDisposable
    {
        private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("pcl-appearance-");
        internal string Path => System.IO.Path.Combine(folder.FullName, "workspace.json");
        public void Dispose() => folder.Delete(true);
    }
}

// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class PreviewUpdatesTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("LF-update-");
    public void Dispose() => folder.Delete(true);

    [Theory]
    [InlineData("linux-x64", "standalone", "PCLLF-linux-x64.tar.gz")]
    [InlineData("win-x64", "standalone", "PCLLF-win-x64-preview-standalone.zip")]
    [InlineData("win-x64", "framework", "PCLLF-win-x64-preview.zip")]
    [InlineData("osx-arm64", "framework", "PCLLF-osx-arm64-preview.tar.gz")]
    [InlineData("osx-arm64", "app", "PCLLF-osx-arm64-preview-app.tar.gz")]
    public void PreviewMatchesOnlyTheInstalledPackageAndNeverFollowsRemoteAssetLinks(string rid, string mode, string file)
    {
        File.WriteAllText(Path.Combine(folder.FullName, "preview.json"), JObject.FromObject(new {
            product = "org.pcllf.ModernPreview", channel = "preview", rid, mode
        }).ToString());
        var target = PreviewUpdates.ForInstall(folder.FullName, rid, false);
        Assert.Equal(file, target.Package);
        static JObject Release(string name, bool draft = false) => JObject.FromObject(new {
            draft, tag_name = "preview tag", assets = new[] { new { state = "uploaded", name, size = 42,
                browser_download_url = "https://example.invalid/ignored.exe" } }
        });
        JArray releases = [Release("LivingPCL.exe"), Release(file, true), Release("other-" + file)];
        Assert.Null(target.Select(releases));
        releases.Add(Release(file));
        var result = target.Select(releases);
        Assert.Equal("https://github.com/DDZmumo/PCL-Living-Fork/releases/tag/preview%20tag", result?.ReleasePage);
        Assert.Null(PreviewUpdates.ForInstall(folder.FullName, rid, true).Select(releases));
        Assert.Null(PreviewUpdates.ForInstall(folder.FullName, "linux-arm64", false).Select(releases));
    }

    [Fact]
    public void MissingAndUnreadableManifestsDoNotOfferInstallers()
    {
        Assert.True(PreviewUpdates.ForInstall(folder.FullName, "linux-x64", false).Development);
        var path = Path.Combine(folder.FullName, "preview.json");
        foreach (string invalid in new[] { "{", "{}", "[]", """{"product":"other"}""" })
        {
            File.WriteAllText(path, invalid);
            var updates = PreviewUpdates.ForInstall(folder.FullName, "linux-x64", false);
            Assert.False(updates.Development);
            Assert.Null(updates.Package);
        }
    }
}

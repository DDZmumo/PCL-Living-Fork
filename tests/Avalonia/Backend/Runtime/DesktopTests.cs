// SPDX-License-Identifier: MPL-2.0
using PCLCS.Applications;
using PCLLF.Desktop.Platform;
using PCLLF.Desktop.Backend;
using System.Runtime.InteropServices;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class DesktopTests
{
    [Fact]
    public async Task DesktopFilesValidateBeforeCallingTheHost()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "中文 路径,mod.jar");
            File.WriteAllText(path, "original");
            var shell = new TestResourceTrash(folder.FullName);
            var files = new DesktopFiles(shell);
            Assert.Throws<IOException>(() => files.Visit("http://example.com/"));
            Assert.Throws<IOException>(() => files.Visit("https://user@example.com/"));
            Assert.Null(shell.Opened);
            await files.RevealFileAsync(path);
            Assert.Equal(path, shell.Revealed);
            var missing = new TestResourceTrash(folder.FullName) { MissingTools = true };
            var fallback = new DesktopFiles(missing);
            await fallback.RevealFileAsync(path);
            Assert.Equal(folder.FullName, missing.Opened);
            Assert.Null(shell.Opened);
            await Assert.ThrowsAsync<IOException>(() => fallback.MoveToTrash(path, default));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => files.MoveToTrash(path, new(true)));
            Assert.Equal("original", File.ReadAllText(path));
            Assert.Empty(shell.Moves);
        }
        finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData(DesktopFamily.Linux, Architecture.X64, "linux", "natives-linux", "java", true)]
    [InlineData(DesktopFamily.Windows, Architecture.X64, "windows", "natives-windows", "java.exe", true)]
    [InlineData(DesktopFamily.Windows, Architecture.Arm64, "windows", "natives-windows-arm64", "java.exe", false)]
    [InlineData(DesktopFamily.MacOS, Architecture.Arm64, "osx", "natives-macos-arm64", "java", true)]
    [InlineData(DesktopFamily.MacOS, Architecture.X64, "osx", "natives-macos", "java", false)]
    public void PlatformIdentity(DesktopFamily family, Architecture cpu, string os, string suffix, string executable, bool lobby)
    {
        var target = new DesktopTarget(family, cpu);
        Assert.Equal(os, target.MinecraftOS);
        Assert.Equal(suffix, target.NativeClassifier);
        Assert.Equal(executable, target.JavaFile);
        Assert.Equal(lobby, target.SupportsTerracotta);
        Assert.Equal(lobby && !target.Windows, UnixRoomPlatform.Create(target) != null);
        Assert.True(target.IncludesArtifact("com/sample.jar"));
        Assert.False(target.IncludesArtifact("com/sample-natives-windows-x86.jar"));
        Assert.True(target.MatchesArchitecture(cpu == Architecture.Arm64 ? "arm64" : "amd64"));
        Assert.False(target.MatchesArchitecture("x86"));
    }

    [Fact]
    public void DiscoveryOnlyAcceptsAbsoluteRegisteredJdks()
    {
        var mac = new DesktopTarget(DesktopFamily.MacOS, Architecture.Arm64);
        var home = Path.GetFullPath("JDK 17.jdk/Contents/Home");
        var candidates = mac.JavaCandidates([home, "relative-jdk"]).ToArray();
        Assert.Contains(Path.Combine(home, "bin", "java"), candidates);
        Assert.DoesNotContain("/usr/bin/java", candidates);
        Assert.DoesNotContain(Path.Combine("relative-jdk", "bin", "java"), candidates);
        Assert.Contains(Path.Combine(home, "bin", "java.exe"),
            new DesktopTarget(DesktopFamily.Windows, Architecture.X64).JavaCandidates([home]));
    }

    [Fact]
    public void PathsRespectXdgAndSeparatePreviewHostsFromExistingProfiles()
    {
        var home = Path.GetFullPath("测试 user");
        var xdg = Path.Combine(home, "settings");
        DesktopLayout Test(DesktopFamily family) => DesktopLayout.Resolve(family, home, home, home,
            key => key switch { "XDG_CONFIG_HOME" => xdg, "XDG_DATA_HOME" => "relative", _ => null });
        var linux = Test(DesktopFamily.Linux);
        Assert.Equal(Path.Combine(xdg, "pcllf"), linux.Config);
        Assert.Equal(Path.Combine(home, ".local/share", "pcllf"), linux.Data);
        Assert.Equal(Path.Combine(home, ".minecraft"), linux.DefaultGame);
        var mac = Test(DesktopFamily.MacOS);
        Assert.Contains("Application Support", mac.Data);
        Assert.Contains("Caches", mac.Cache);
        Assert.NotEqual(mac.Config, Test(DesktopFamily.Windows).Config);
        foreach (var family in Enum.GetValues<DesktopFamily>())
        {
            var test = DesktopLayout.Resolve(family, home, home, home, key => key == "PCLLF_PREVIEW_HOME" ? xdg : null);
            Assert.Equal(Path.Combine(xdg, "game"), test.DefaultGame);
            Assert.Equal(6, new[] { test.Config, test.Data, test.Logs, test.Runtime, test.Cache, test.DefaultGame }.Distinct().Count());
        }
    }

    [Fact]
    public void LegacyFacesAndPerPlayerCapeSurviveRenameWithoutChangingOtherProfiles()
    {
        var temp = Directory.CreateTempSubdirectory("pcllf-wardrobe");
        try
        {
            var store = new SkinLibraryStore(temp.FullName, _ => { });
            // Minimal IHDR for the store contract. The UI fixture covers real PNG decoding.
            var png = new byte[33];
            Convert.FromHexString("89504E470D0A1A0A0000000D494844520000004000000020").CopyTo(png, 0);
            var skin = store.ImportTexture("Alex", png);
            var cape = store.ImportTexture("Red", png, SkinTextureKind.Cape);
            var data = new WorkspaceData { Profiles = [new("First", Path.Combine(temp.FullName, skin.Id)), new("Second")] };
            var library = new PlayerWardrobe(data, store);
            Assert.Equal(skin.Id, library.Assigned(data.Profiles[0], SkinTextureKind.Skin));
            library.Apply("Second", SkinTextureKind.Skin, skin.Id);
            library.Apply("Second", SkinTextureKind.Cape, cape.Id);
            store.SetModel(skin.Id, SkinModel.Slim);
            var replacement = library.Rename(skin, "New");
            Assert.Equal(SkinModel.Slim, replacement.Model);
            Assert.All(data.Profiles, p => Assert.Equal(Path.Combine(temp.FullName, replacement.Id), p.Skin));
            Assert.NotNull(store.ReadOfflineTextures("Second")!.Cape);
            library.Remove(replacement);
            Assert.All(data.Profiles, p => Assert.Null(p.Skin));
            Assert.Null(store.GetOfflineAppearance("Second").SkinId);
            Assert.Equal(cape.Id, store.GetOfflineAppearance("Second").CapeId);
            Assert.Null(store.GetOfflineAppearance("First").CapeId);
        }
        finally { temp.Delete(true); }
    }
}

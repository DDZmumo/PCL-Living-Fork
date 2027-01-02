// SPDX-License-Identifier: MPL-2.0
using System.Runtime.InteropServices;
using MeloongCore;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class AutomaticJavaTests
{
    private static readonly DesktopTarget Windows = new(DesktopFamily.Windows, Architecture.X64);
    private static readonly DesktopTarget Linux = new(DesktopFamily.Linux, Architecture.X64);
    private static readonly DesktopTarget Mac = new(DesktopFamily.MacOS, Architecture.Arm64);
    private static readonly Instance Game = new(Path.GetTempPath(), "Game", "1.20.1", null)
    {
        JavaRequirement = ValueRange<Version>.ClosedOpen(new(17, 0), new(22, 0))
    };
    private static readonly string Digest = new('a', 40);
    private static JObject RuntimeFile() => new()
    {
        ["sha1"] = Digest, ["size"] = 100,
        ["url"] = $"https://piston-data.mojang.com/v1/objects/{Digest}/java.exe"
    };

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void FixedAndFolderSelectionsCannotTriggerAutomaticReplacement(int mode) =>
        Assert.Throws<IOException>(() => AutomaticJavaRuntime.Range(Game, new() { JavaMode = mode }));

    [Fact]
    public void ActualInstanceAndUserRangesWinOverRecommendedJava()
    {
        var index = JObject.Parse("""
        {"windows-x64":{
          "java-runtime-epsilon":[{"version":{"name":"25.0.5.1-1"}}],
          "java-runtime-beta":[{"version":{"name":"17.0.21.1-1"}}],
          "java-runtime-delta":[{"version":{"name":"21.0.13.1-1"}}]}}
        """);
        var local = new GameSettings { JavaMode = 1, JavaRange = "[21,25)" };
        var range = AutomaticJavaRuntime.Range(Game, local);
        var choice = AutomaticJavaRuntime.Select(index, range, "java-runtime-epsilon", default, Windows);
        Assert.Equal("java-runtime-delta", choice.ComponentName);
        Assert.Throws<IOException>(() => AutomaticJavaRuntime.Range(Game, new() { JavaMode = 1, JavaRange = "[25,26)" }));
        var architecture = DesktopTarget.Current.JavaArch;
        var valid = new JavaRuntime("java", 21, architecture) { ProbedVersion = new(21, 0, 5) };
        Assert.True(Game.Accepts(valid));
        Assert.False(Game.Accepts(valid with { Major = 22, ProbedVersion = new(22, 0, 0) }));
        Assert.False(Game.Accepts(valid with { ProbedVersion = null }));
    }

    [Fact]
    public void PlatformCatalogDoesNotUseWindowsOrRosettaFallbacks()
    {
        var index = JObject.Parse("""
            {"windows-x64":{"windows":[{"version":{"name":"21.0.2"}}]},
             "linux":{"linux":[{"version":{"name":"21.0.2"}}]},
             "mac-os":{"intel":[{"version":{"name":"21.0.2"}}]},
             "mac-os-arm64":{"apple":[{"version":{"name":"21.0.2"}}]}}
            """);
        var range = AutomaticJavaRuntime.Range(Game, new());
        Assert.Equal("linux", AutomaticJavaRuntime.Select(index, range, "windows", default, Linux).ComponentName);
        Assert.Equal("apple", AutomaticJavaRuntime.Select(index, range, "intel", default, Mac).ComponentName);
        index.Remove("mac-os-arm64");
        Assert.Throws<InvalidDataException>(() => AutomaticJavaRuntime.Select(index, range, null, default, Mac));
        Assert.Null(AutomaticJavaRuntime.PlatformKey(new(DesktopFamily.Linux, Architecture.Arm64)));
        Assert.Null(AutomaticJavaRuntime.PlatformKey(new(DesktopFamily.MacOS, Architecture.X64)));
    }

    private static JObject UnixManifest(string entry, string target)
    {
        var raw = RuntimeFile();
        raw["sha1"] = "a9993e364706816aba3e25717850c26c9cd0d89d";
        raw["url"] = $"https://piston-data.mojang.com/v1/objects/{raw["sha1"]}/java";
        raw["size"] = 3;
        var file = new JObject { ["type"] = "file", ["downloads"] = new JObject { ["raw"] = raw } };
        var java = (JObject)file.DeepClone();
        java["executable"] = true;
        return new JObject { ["files"] = new JObject
        {
            [entry] = java, ["legal/java.base/LICENSE"] = file,
            ["legal/compiler/LICENSE"] = new JObject { ["type"] = "link", ["target"] = target }
        } };
    }

    [Theory]
    [InlineData("../../../outside")]
    [InlineData("/bin/java")]
    [InlineData("../compiler/LICENSE")]
    [InlineData("../base/missing")]
    [InlineData("C:/java.exe")]
    [InlineData("..\\java.base\\LICENSE")]
    public void RuntimeLinkMustResolveToAnOriginalFile(string target) =>
        Assert.Throws<InvalidDataException>(() => AutomaticJavaRuntime.Plan(
            UnixManifest("bin/java", target), Path.GetTempPath(), default, Linux));

    [Fact]
    public void MacJavaUsesBundleHomeAndRequiresAnExecutableEntry()
    {
        const string path = "jre.bundle/Contents/Home/bin/java";
        var manifest = UnixManifest(path, "../java.base/LICENSE");
        Assert.Equal(path, AutomaticJavaRuntime.Plan(manifest, Path.GetTempPath(), default, Mac).Entry);
        Assert.Throws<InvalidDataException>(() => AutomaticJavaRuntime.Plan(manifest, Path.GetTempPath(), default, Linux));
        manifest["files"]![path]!["executable"] = false;
        Assert.Throws<InvalidDataException>(() => AutomaticJavaRuntime.Plan(manifest, Path.GetTempPath(), default, Mac));
    }

    [Fact]
    public async Task UnixRuntimeVerifiesBeforeSettingExecuteAndMaterializesLinks()
    {
        if (OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("pcllf-java-layout-");
        try
        {
            var plan = AutomaticJavaRuntime.Plan(UnixManifest("bin/java", "../java.base/LICENSE"), dir.FullName, default, Linux);
            foreach (var file in plan.Files)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file.Target)!);
                File.WriteAllText(file.Target, "abc");
            }
            var path = Assert.Single(plan.Executables).Target;
            File.WriteAllText(path, "bad");
            await Assert.ThrowsAsync<InvalidDataException>(() => plan.PrepareFilesAsync(default));
            Assert.False(File.GetUnixFileMode(path).HasFlag(UnixFileMode.UserExecute));
            File.WriteAllText(path, "abc");
            await plan.PrepareFilesAsync(default);
            await plan.PrepareFilesAsync(default);
            var copy = Assert.Single(plan.Copies);
            Assert.Equal("abc", File.ReadAllText(copy.Path));
            Assert.Null(new FileInfo(copy.Path).LinkTarget);
            Assert.False(File.GetUnixFileMode(copy.Path).HasFlag(UnixFileMode.UserExecute));
            Assert.True(File.GetUnixFileMode(path).HasFlag(UnixFileMode.UserExecute));
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData("../java.exe")]
    [InlineData("C:/java.exe")]
    [InlineData("/bin/other")]
    [InlineData("bin\\other")]
    [InlineData("bin/java.exe:stream")]
    [InlineData("bin/Java.exe")]
    public void ManifestCannotReplaceOrEscapeRuntime(string key)
    {
        var file = new JObject { ["type"] = "file", ["downloads"] = new JObject { ["raw"] = RuntimeFile() } };
        var data = new JObject { ["files"] = new JObject { ["bin/java.exe"] = file, [key] = file } };
        Assert.Throws<InvalidDataException>(() => AutomaticJavaRuntime.Plan(data, Path.GetTempPath(), default, Windows));
    }

    [Fact]
    public void ComponentUrlAndArtifactDigestAreBoundTogether()
    {
        var file = RuntimeFile();
        Assert.Equal(Digest, AutomaticJavaRuntime.Item(file, "x", false).Hash);
        Assert.Throws<InvalidDataException>(() => AutomaticJavaRuntime.Item(file, "x", true));
        file["sha1"] = new string('b', 40);
        Assert.Throws<InvalidDataException>(() => AutomaticJavaRuntime.Item(file, "x", false));
        file["url"] = $"https://example.com/v1/objects/{file["sha1"]}/java.exe";
        Assert.Throws<InvalidDataException>(() => AutomaticJavaRuntime.Item(file, "x", false));
    }

    [Fact]
    public async Task InvalidArchiveIsNotPublishedAndReleasesThePackageLock()
    {
        using var http = new HttpClient(new CorruptArchive());
        var directory = Directory.CreateTempSubdirectory("ava-java-store-");
        try
        {
            var store = ManagedJavaRuntimeStore.ForIndependentProfile(directory.FullName, http);
            var package = new JavaRuntimePackage("123abcd", "temurin", "17.0.1", 17, "x64", "jre", "runtime.zip", 3);
            var archive = new JavaRuntimeArchive(new Uri("https://example.org/runtime.zip"), new string('a', 64));
            for (int attempt = 0; attempt < 2; attempt++)
                await Assert.ThrowsAsync<InvalidDataException>(() => JavaSettingsDownloads.InstallVerifiedAsync(
                    store, package, archive, new Progress<Transfer>(), default));
            Assert.Empty(store.InstalledExecutables(default));
            Assert.Empty(Directory.EnumerateDirectories(directory.FullName, ".install-*"));
            Assert.False(Directory.Exists(Path.Combine(directory.FullName, package.Id)));
        }
        finally { directory.Delete(true); }
    }

    private sealed class CorruptArchive : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                { RequestMessage = request, Content = new ByteArrayContent([1, 2, 3]) });
    }
}

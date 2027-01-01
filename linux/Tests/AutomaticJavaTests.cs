// SPDX-License-Identifier: MPL-2.0
using MeloongCore;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class AutomaticJavaTests
{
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
        var choice = AutomaticJavaRuntime.Select(index, range, "java-runtime-epsilon", default);
        Assert.Equal("java-runtime-delta", choice.ComponentName);
        Assert.Throws<IOException>(() => AutomaticJavaRuntime.Range(Game, new() { JavaMode = 1, JavaRange = "[25,26)" }));
        var architecture = DesktopTarget.Current.JavaArch;
        var valid = new JavaRuntime("java", 21, architecture) { ProbedVersion = new(21, 0, 5) };
        Assert.True(Game.Accepts(valid));
        Assert.False(Game.Accepts(valid with { Major = 22, ProbedVersion = new(22, 0, 0) }));
        Assert.False(Game.Accepts(valid with { ProbedVersion = null }));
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
        Assert.Throws<InvalidDataException>(() => AutomaticJavaRuntime.Plan(data, Path.GetTempPath(), default));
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

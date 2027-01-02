// SPDX-License-Identifier: MPL-2.0
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using Xunit;

namespace PCLLF.Linux.Tests;

public sealed class LaunchSettingsTests
{
    [Theory]
    [InlineData("  ", "")]
    [InlineData("demo。example：25565", "demo.example:25565")]
    [InlineData("127.0.0.1", "127.0.0.1")]
    [InlineData("::1", "[::1]")]
    [InlineData("[2001:db8::1]:25565", "[2001:db8::1]:25565")]
    public void ServerAddressNormalizesPunctuationAndIpv6(string text, string expected) =>
        Assert.Equal(expected, GameSettings.ValidateServer(text));

    [Theory]
    [InlineData("https://example.com")]
    [InlineData("example.com:0")]
    [InlineData("example.com:65536")]
    [InlineData("example.com:")]
    [InlineData("player@example.com")]
    [InlineData("example.com --demo")]
    [InlineData("--gameDir")]
    public void InvalidServerTargetIsNotStored(string input) =>
        Assert.Throws<InvalidDataException>(() => GameSettings.ValidateServer(input));

    [Theory]
    [InlineData(DesktopFamily.Windows, "javac.exe", "javac")]
    [InlineData(DesktopFamily.Linux, "javac", "javac.exe")]
    [InlineData(DesktopFamily.MacOS, "javac", "javac.exe")]
    public void JdkDetectionChecksTheTargetCompiler(DesktopFamily family, string compiler, string wrong)
    {
        var bin = Directory.CreateTempSubdirectory();
        try
        {
            var target = new DesktopTarget(family, Architecture.X64);
            var java = new JavaRuntime(Path.Combine(bin.FullName, target.JavaFile), 21, "x64");
            File.WriteAllText(Path.Combine(bin.FullName, wrong), "");
            Assert.False(WorkspaceData.IsJdk(java, target));
            File.WriteAllText(Path.Combine(bin.FullName, compiler), "");
            Assert.True(WorkspaceData.IsJdk(java, target));
        }
        finally { bin.Delete(true); }
    }

    [Fact]
    public void EveryMemoryStopUsesTheSameMiBAsTheWpfPolicy()
    {
        for (int tick = 0; tick <= 49; tick++)
        {
            int mib = WorkspaceData.RamMiB(tick);
            Assert.Equal((int)Math.Round(PCLCS.InstanceRamPolicy.Manual(tick) * 1024), mib);
            Assert.Equal(tick, WorkspaceData.RamTick(mib));
            Assert.Equal(mib, new WorkspaceData { AutomaticMemory = false, Memory = mib }.ResolveMemory(null));
        }
        Assert.Equal(17, WorkspaceData.RamTick(4096));
    }

    [Fact]
    public void MemoryAndCollectorInheritIndependentlyAndAreCapturedOnce()
    {
        var data = new WorkspaceData { Memory = 4096, GarbageCollector = 4,
            JvmArguments = "-Dfile.encoding=UTF-8", GameArguments = "--disableMultiplayer" };
        var game = new GameSettings { GameArguments = "--disableChat" };
        Assert.Equal(4096, data.ResolveMemory(game));
        game.AutomaticMemory = true;
        Assert.Equal(8192, data.ResolveMemory(game, 64L << 30));
        Assert.Equal(768, data.ResolveMemory(game, 1L << 30));
        game.AutomaticMemory = false;
        game.Memory = 1536;
        Assert.Equal(1536, data.ResolveMemory(game));
        var captured = data.LaunchSettings(game, data.ResolveMemory(game));
        game.GarbageCollector = 3;
        game.GameArguments = "";
        var java = new JavaRuntime("java", 21, "x64");
        Assert.Contains("-XX:G1HeapRegionSize=8M", captured.JvmArguments(java));
        Assert.Contains("-Dfile.encoding=UTF-8", captured.JvmArguments(java));
        Assert.Equal("--disableChat", Assert.Single(captured.GameArguments()));
        var updated = data.LaunchSettings(game, data.ResolveMemory(game));
        Assert.Equal("-Dfile.encoding=UTF-8", Assert.Single(updated.JvmArguments(java)));
        Assert.Equal("--disableMultiplayer", Assert.Single(updated.GameArguments()));
        Assert.False(data.FastPrepare);
        Assert.False(data.Timing);
    }

    [Fact]
    public void AutomaticCollectorsRespectJavaVersionAndVm()
    {
        var settings = new AdvancedLaunchOptions(1);
        var java = new JavaRuntime("java", 21, "amd64");
        Assert.Contains("-XX:+UseG1GC", settings.JvmArguments(java with { Major = 17 }));
        if (!OperatingSystem.IsWindows() || OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
        {
            Assert.Contains("-XX:+ZGenerational", settings.JvmArguments(java));
            Assert.DoesNotContain("-XX:+ZGenerational", settings.JvmArguments(java with { Major = 23 }));
        }
        Assert.Empty(settings.JvmArguments(java with { Machine = "Eclipse OpenJ9 VM" }));
        Assert.Empty(settings.JvmArguments(java with { Arch = "x86" }));
        Assert.Empty(new LaunchOptions().Advanced.JvmArguments(java));
    }

    [Theory]
    [InlineData("-javaagent:file.jar", true)]
    [InlineData("-Dfile.encoding=UTF-8\n-cp injected.jar", true)]
    [InlineData("@args", true)]
    [InlineData("-Xmx128G", true)]
    [InlineData("--disableChat --accessToken private", false)]
    [InlineData("--quickPlayMultiplayer example.com", false)]
    [InlineData("--gameDir .", false)]
    public void AdvancedArgumentsCannotChangeCodeOrIdentity(string text, bool java)
    {
        var error = Assert.Throws<InvalidDataException>(() => AdvancedLaunchOptions.Parse(text, java));
        Assert.DoesNotContain("private", error.Message);
    }

    [Fact]
    public void PortableSettingsExcludePathsCredentialsAndExperimentalConsent()
    {
        var source = new WorkspaceData { Memory = 3584, RecentWorlds = false, FastPrepare = true,
            Model = "private", Endpoint = "private", JavaPriority = ["private"], JvmArguments = "private" };
        var json = JsonSerializer.Serialize(PortableSettings.Capture(source));
        Assert.DoesNotContain("private", json);
        static MemoryStream Stream(string value) => new(System.Text.Encoding.UTF8.GetBytes(value));
        var target = new WorkspaceData { JavaPriority = ["original"] };
        PortableSettings.Read(Stream(json)).Apply(target);
        Assert.Equal(3584, target.Memory);
        Assert.False(target.RecentWorlds);
        Assert.False(target.FastPrepare);
        Assert.Equal("original", Assert.Single(target.JavaPriority));
        Assert.Throws<InvalidDataException>(() => PortableSettings.Read(Stream(json.Replace("3584", "999999"))));
        Assert.Throws<InvalidDataException>(() => PortableSettings.Read(Stream(json.Insert(1, "\"JavaPriority\":[], "))));
        Assert.Throws<InvalidDataException>(() => PortableSettings.Read(Stream("{}")));
        Assert.Throws<InvalidDataException>(() => PortableSettings.Read(new MemoryStream(new byte[65537])));
    }

    [Fact]
    public async Task JavaArchiveValidatesBytesAndPreservesExistingDownloads()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            byte[] content = [1, 2, 3];
            string target = Path.Combine(dir.FullName, "java.zip");
            string digest = Convert.ToHexString(SHA256.HashData(content));
            Task Save(string hash, CancellationToken token = default) => JavaSettingsDownloads.SaveVerified(
                new MemoryStream(content), target, content.Length, hash, new Progress<Transfer>(), token);
            await Assert.ThrowsAsync<InvalidDataException>(() => Save(new string('0', 64)));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Save(digest, new CancellationToken(true)));
            Assert.Empty(dir.GetFiles());
            await Save(digest);
            File.WriteAllText(target, "original");
            await Assert.ThrowsAsync<IOException>(() => Save(Convert.ToHexString(SHA512.HashData(content))));
            Assert.Equal("original", File.ReadAllText(target));
            Assert.Single(dir.GetFiles());
        }
        finally { dir.Delete(true); }
    }
}

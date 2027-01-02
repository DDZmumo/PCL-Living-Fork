// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class LaunchParityTests
{
    private static readonly DependencyReport Block = new([], [new("Missing", true, "a", "b", "b required")], false);

    [Fact]
    public async Task ContinuingRequiresALiveExplicitDecision()
    {
        await Dependencies.RequireDecision(new([], [], false), (_, _) => throw new Exception("unexpected prompt"), default);
        await Assert.ThrowsAsync<InvalidDataException>(() => Dependencies.RequireDecision(Block, null, default));
        await Assert.ThrowsAsync<OpenModManagementException>(() =>
            Dependencies.RequireDecision(Block, (_, _) => Task.FromResult(DependencyAction.Manage), default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Dependencies.RequireDecision(Block, (_, _) => Task.FromResult(DependencyAction.Cancel), default));
        await Dependencies.RequireDecision(Block, (_, _) => Task.FromResult(DependencyAction.Continue), default);
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Dependencies.RequireDecision(Block, (_, _) =>
        {
            cancel.Cancel();
            return Task.FromResult(DependencyAction.Continue);
        }, cancel.Token));
    }

    [Fact]
    public void PartialDownloadsCannotReachOneHundredPercent()
    {
        double last = 0;
        foreach (var phase in Enum.GetValues<LaunchPhase>())
        {
            var next = new LaunchProgress(phase, new(123, 100, "")).Level;
            Assert.InRange(next, last, 1);
            Assert.Equal(phase == LaunchPhase.Ready, next == 1);
            last = next;
        }
        Assert.Equal("0.00%", LaunchProgress.Format(double.NaN));
        Assert.Equal("99.99%", LaunchProgress.Format(.99999999));
        Assert.Equal("100.00%", LaunchProgress.Format(1));
        Assert.True(LaunchProgress.Java(new(1, 2, "")) < new LaunchProgress(LaunchPhase.Checking).Level);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void LaunchSupportUsesTheUnionOfGlobalAndLocalDisables(bool global, bool local)
    {
        var settings = new WorkspaceData();
        settings.ApplyWpfSettings(new(null, null, [], [], new Dictionary<string, string>
        {
            ["LaunchAdvanceDisableJLW"] = global.ToString(),
            ["LaunchAdvanceDisableKeybindPatch"] = global.ToString(),
            ["LaunchAdvanceDisableLUA"] = global.ToString()
        }));
        var advanced = settings.LaunchSettings(new() {
            DisableJavaWrapper = local, DisableKeybindPatch = local, DisableLwjglAgent = local
        }, 2048);
        bool disabled = global || local;
        Assert.Equal(disabled, advanced.DisableJavaWrapper);
        Assert.Equal(disabled, advanced.DisableKeybindPatch);
        Assert.Equal(disabled, advanced.DisableLwjglAgent);
        var game = new Instance(Path.GetTempPath(), "neo", "1.21.1", null) { Component = new("NeoForge", "21.1.172") };
        var profile = new DesktopGameProfile(game, new(), new McVersion("1.21.1"));
        var files = new[] { new LegacyMinecraftLibrary { OriginalName = "org.lwjgl:lwjgl:3.4.1" } };
        var support = LaunchSupport.Resolve(profile, 21, files, advanced);
        Assert.Equal(!disabled, support.Keybind);
        Assert.Equal(!disabled, support.Lwjgl);
        if (disabled) Assert.False(support.Wrapper);
        var args = new List<string>();
        var staged = new Dictionary<string, byte[]>();
        support.Prepare(game.Data, Path.Combine(game.Data, "native"), args, staged.Add);
        Assert.Equal(!disabled, staged.ContainsKey(ModKeybindPatch.FileName));
        Assert.Equal(!disabled, staged.ContainsKey(LaunchSupport.LwjglName));
        Assert.Equal(!disabled, args.Any(a => a.Contains("ModKeybindPatch.jar=")));
        Assert.Equal(!disabled, args.Any(a => a.EndsWith("LwjglUnsafeAgent.jar")));
        if (!disabled)
            Assert.Equal(ModKeybindPatch.Sha256, Convert.ToHexStringLower(SHA256.HashData(staged[ModKeybindPatch.FileName])));
    }

    [Fact]
    public async Task InstallerReceiptsRejectUnrelatedAndDamagedFilesWithoutReplacingThem()
    {
        var root = Directory.CreateTempSubdirectory("lf-receipt-");
        try
        {
            var game = new Instance(root.FullName, "neo", "1.21.1", null) { Component = new("NeoForge", "21.1.172") };
            var entry = new JObject {
                ["path"] = "net/neoforged/neoforge/demo.jar", ["size"] = 3, ["sha256"] = new string('a', 64)
            };
            var profile = new DesktopGameProfile(game, new JObject { ["pcllfInstallerFiles"] = new JArray(entry) }, new McVersion("1.21.1"));
            Assert.True(await Downloads.MissingInstallerFiles(profile, false, default));
            var path = Path.Combine(root.FullName, "libraries", "net", "neoforged", "neoforge", "demo.jar");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "abc");
            await Assert.ThrowsAsync<IOException>(() => Downloads.MissingInstallerFiles(profile, true, default));
            Assert.Equal("abc", File.ReadAllText(path));
            entry["path"] = "config/arbitrary.jar";
            await Assert.ThrowsAsync<InvalidDataException>(() => Downloads.MissingInstallerFiles(profile, true, default));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void OnlyGeneratedSrgMayReuseEquivalentEntriesWithDifferentTimestamps()
    {
        var dir = Directory.CreateTempSubdirectory("lf-srg-");
        string Jar(int year, string value, bool duplicate = false)
        {
            string path = Path.Combine(dir.FullName, Guid.NewGuid().ToString("N") + ".jar");
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            var entry = zip.CreateEntry("net/minecraft/Test.class");
            entry.LastWriteTime = new(year, 1, 2, 3, 4, 0, TimeSpan.Zero);
            using (var writer = new StreamWriter(entry.Open())) writer.Write(value);
            if (duplicate) zip.CreateEntry(entry.FullName);
            return path;
        }
        try
        {
            const string coordinate = "net/minecraft/client/1.16.5-123/client-1.16.5-123-srg.jar";
            Assert.True(Downloads.IsGeneratedSrg(coordinate));
            Assert.False(Downloads.IsGeneratedSrg(coordinate.Replace("-srg", "-extra")));
            Assert.False(Downloads.IsGeneratedSrg(coordinate.Replace("/client/", "/other/")));
            var a = Jar(2020, "abc");
            var b = Jar(2026, "abc");
            Assert.NotEqual(File.ReadAllBytes(a), File.ReadAllBytes(b));
            Assert.Equal(Downloads.SrgContents(a, default), Downloads.SrgContents(b, default));
            Assert.NotEqual(Downloads.SrgContents(a, default), Downloads.SrgContents(Jar(2020, "xyz"), default));
            Assert.Throws<InvalidDataException>(() => Downloads.SrgContents(Jar(2020, "a", true), default));
            Assert.ThrowsAny<OperationCanceledException>(() => Downloads.SrgContents(a, new(true)));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void ExactOptiFineCombinationMatchesWpf()
    {
        var data = JArray.Parse("""
            [{"mcversion":"1.20.1","filename":"OptiFine_1.20.1_HD_U_I6.jar","forge":"Forge 47.2.18"}]
            """);
        Assert.Single(Downloads.ParseOptiFine(data, "1.20.1", new("Forge", "47.2.18")));
        Assert.Empty(Downloads.ParseOptiFine(data, "1.20.1", new("Forge", "47.4.10")));
        Assert.Empty(Downloads.ParseOptiFine(data, "1.20.1", new("NeoForge", "47.1.106")));
    }
}

// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class SharedRuntimeTests
{
    private sealed class Capture<T> : IProgress<T>
    {
        public readonly List<T> Values = [];
        public void Report(T value) { lock (Values) Values.Add(value); }
    }

    [Fact]
    public void LegacyForgeReportsDemoRejectionAcrossReads()
    {
        using var output = new DesktopGameOutput(new Capture<string>(), null, null);
        output.Receive(false, "DEMO MODE DETECTED, FML ");
        Assert.False(output.DemoRejected);
        output.Receive(false, "will not work. Finishing now.\n");
        Assert.True(output.DemoRejected);
    }

    [Fact]
    public void PipeFragmentsStaySeparateRedactedAndBounded()
    {
        var log = new Capture<string>();
        var stages = new Capture<LaunchProgress>();
        using var output = new DesktopGameOutput(log, stages, "test-secret");
        output.Receive(false, "Backend library: LW");
        output.Receive(true, "error test-");
        output.Receive(false, "JGL\r\nReloading Resource");
        output.Receive(true, "secret\n");
        output.Receive(false, "Manager\n");
        output.Receive(false, new string('x', 20000) + "test-");
        output.Receive(false, "secret\nfinal");
        output.Receive(false, default);
        output.Dispose();
        output.Receive(true, "late\n");
        Assert.Equal(["Backend library: LWJGL", "error [已隐藏]", "Reloading ResourceManager",
            "[已省略过长的游戏日志行]", "final"], log.Values);
        Assert.Equal([LaunchPhase.Window, LaunchPhase.Resources], stages.Values.Select(s => s.Phase));
    }

    [Fact]
    public void BothHostsUseTheSameManifestInterpreterWithIndependentFeatures()
    {
        var rules = JArray.Parse("""[{"action":"allow","os":{"name":"linux","arch":"amd64"}}]""");
        var target = new DesktopTarget(DesktopFamily.Linux, System.Runtime.InteropServices.Architecture.X64);
        var cli = new GameManifestRules("linux", "x64", customResolution: true);
        var desktop = new GameManifestRules("linux", "x64", demo: true);
        Assert.True(LaunchPlan.Allowed(rules, target: target));
        Assert.True(cli.Matches(rules));
        var tokens = JArray.Parse("""
            [{"rules":[{"action":"allow","features":{"is_demo_user":true}}],"value":"--demo"},
             {"rules":[{"action":"allow","features":{"has_custom_resolution":true}}],"value":["--width","854"]}]
            """);
        Assert.Equal(["--demo"], desktop.Tokens(tokens));
        Assert.Equal(["--width", "854"], cli.Tokens(tokens));
        Assert.Throws<InvalidDataException>(() => GameManifestRules.Expand("${unknown}", new Dictionary<string, string>()));
    }

    [Theory]
    [InlineData("1.20.1", 17)]
    [InlineData("1.20.5", 21)]
    [InlineData("1.21.1", 21)]
    public void DesktopInfersJavaLikeHeadlessWithoutJavaVersion(string id, int expected)
    {
        using var temp = new TemporaryGame(id);
        var catalog = new InstanceService().Scan(temp.Game.Root, default);
        var game = Assert.Single(catalog);
        Assert.Equal(expected, game.Java);
        var metadata = JObject.Parse(File.ReadAllText(Path.Combine(game.Folder, id + ".json")));
        var version = new PCLCS.McVersion(id, metadata);
        var candidates = new[] { new JavaInstallation("java17", new(17, 0), "x64", "HotSpot"),
            new JavaInstallation("java21", new(21, 0), "x64", "HotSpot") };
        Assert.Equal(expected, JavaCatalog.SelectForInstance(candidates, new(0, null), version, metadata)?.Version.Major);
    }

    private sealed class TemporaryGame : IDisposable
    {
        private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("ava-shared-");
        public Instance Game { get; }
        public TemporaryGame(string id)
        {
            Game = new(root.FullName, id, id, null);
            Directory.CreateDirectory(Game.Folder);
            File.WriteAllText(Path.Combine(Game.Folder, id + ".json"), new JObject
            {
                ["id"] = id, ["clientVersion"] = id, ["type"] = "release",
                ["mainClass"] = "net.minecraft.client.main.Main", ["libraries"] = new JArray(),
                ["arguments"] = new JObject { ["jvm"] = new JArray(), ["game"] = new JArray() }
            }.ToString());
        }
        public void Dispose() => root.Delete(true);
    }

    private sealed class Probe(Action whileProbing) : IJavaDiscoveryService
    {
        public int Calls { get; private set; }
        public Task<JavaRuntime> ProbeAsync(string path, CancellationToken token)
        {
            Calls++;
            whileProbing();
            return Task.FromResult(new JavaRuntime(path, 17, "x64"));
        }
        public Task<IReadOnlyList<JavaRuntime>> DiscoverAsync(CancellationToken token) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData("install")]
    [InlineData("transaction")]
    [InlineData("replacement")]
    public async Task AdmissionIsRecheckedAfterTheJavaProbe(string change)
    {
        using var temp = new TemporaryGame("1.20.1");
        string folder = temp.Game.Folder;
        var probe = new Probe(() =>
        {
            if (change == "replacement")
            {
                Directory.Move(folder, folder + "-retired");
                Directory.CreateDirectory(folder);
            }
            else if (change == "install") File.WriteAllText(Path.Combine(folder, ".pclignore"), "");
            else
            {
                var path = Directory.CreateDirectory(Path.Combine(folder, "PCL", "PackUpdateBackups", "test"));
                File.WriteAllText(Path.Combine(path.FullName, "transaction.json"), """{"complete":false}""");
            }
        });
        var session = new LauncherSession();
        var launcher = new GameLaunchService(session, probe);
        var failure = await Assert.ThrowsAsync<IOException>(() =>
            launcher.RunAsync(temp.Game, "/bin/java", "Steve", new Capture<string>(), default));
        Assert.Equal(1, probe.Calls);
        if (change == "install") Assert.Contains("安装完成", failure.Message);
        if (change == "transaction") Assert.Contains("事务", failure.Message);
        Assert.Null(session.Launching);
        Assert.False(session.Instances.IsAnyLocked);
        Assert.Empty(session.Games);
        Assert.False(File.Exists(Path.Combine(temp.Game.Root, ".pcllf-headless")));
    }
}

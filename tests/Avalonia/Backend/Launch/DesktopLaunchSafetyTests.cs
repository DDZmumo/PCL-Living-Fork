// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Text.Json;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class DesktopLaunchSafetyTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("lf-launch-safety-");
    private readonly Instance game;
    private readonly LauncherSession session = new();
    private string Manifest => Path.Combine(game.Folder, game.Id + ".json");

    public DesktopLaunchSafetyTests()
    {
        game = new(Path.Combine(root.FullName, "game"), "1.20.1", "1.20.1", null);
        Directory.CreateDirectory(game.Folder);
        Directory.CreateDirectory(Path.Combine(game.Root, "assets", "indexes"));
        File.WriteAllText(Path.Combine(game.Root, "assets", "indexes", "test.json"), "{}");
        File.WriteAllText(Path.Combine(game.Folder, game.Id + ".jar"), "test");
        File.WriteAllText(Manifest, """
            {"id":"1.20.1","mainClass":"net.minecraft.client.main.Main","assetIndex":{"id":"test"},
             "libraries":[],"arguments":{"jvm":["-Djava.library.path=${natives_directory}","-cp","${classpath}"],
             "game":["--gameDir","${game_directory}","--test","世界 한 🌍"]}}
            """);
    }

    public void Dispose() => root.Delete(true);

    private static ExternalSession Account() => new("https://example.invalid/yggdrasil", "阿莱克斯",
        Guid.NewGuid().ToString("N"), "session-secret", "client-secret", "e30=");

    [Fact]
    public async Task ExternalLaunchUsesOnlyTheBundledAgentAndKeepsTrialRestrictions()
    {
        var account = Account();
        var options = new LaunchOptions(External: account);
        var java = new JavaRuntime("java", 17, DesktopTarget.Current.JavaArch);
        var folder = LaunchNativeDirectory.Plan(game.Data, root.FullName, OperatingSystem.IsWindows(), authentication: true);
        var json = JObject.Parse(File.ReadAllText(Manifest));
        var args = (JArray)json["arguments"]!["game"]!;
        foreach (var arg in new[] { "${auth_player_name}", "${auth_uuid}", "${auth_access_token}", "${user_type}", "${clientid}" })
            args.Add(arg);
        File.WriteAllText(Manifest, json.ToString());
        var start = await LaunchPlan.CreateAsync(game, java, "Steve", folder, options: options);
        var argument = Assert.Single(start.ArgumentList, value => value.StartsWith("-javaagent:"));
        Assert.Equal($"-javaagent:{Path.GetFileName(folder)}/{ExternalSession.InjectorName}={account.Server}", argument);
        Assert.Contains("-Dauthlibinjector.noLogFile=true", start.ArgumentList);
        Assert.Contains("-Dauthlibinjector.side=client", start.ArgumentList);
        Assert.Contains("-Dauthlibinjector.yggdrasil.prefetched=" + account.MetadataBase64, start.ArgumentList);
        Assert.Contains(account.Name, start.ArgumentList);
        Assert.Contains(account.Id, start.ArgumentList);
        Assert.Contains(account.Token, start.ArgumentList);
        Assert.DoesNotContain(account.ClientId, start.ArgumentList);
        Assert.DoesNotContain("msa", start.ArgumentList);
        Assert.Contains("--demo", start.ArgumentList);
        Assert.Contains("--disableMultiplayer", start.ArgumentList);
        await Assert.ThrowsAsync<IOException>(() =>
            LaunchPlan.CreateAsync(game, java, "Steve", folder, options: options with { World = "save" }));
        Assert.False(Directory.Exists(folder));
        var directory = LaunchNativeDirectory.Create(folder);
        try
        {
            using var agent = directory.PublishInjector();
            Assert.Equal(ExternalSession.VerifiedInjector(), File.ReadAllBytes(Path.Combine(folder, ExternalSession.InjectorName)));
            Assert.Throws<IOException>(() => directory.PublishInjector());
        }
        finally { directory.Remove(); }
        Assert.False(Directory.Exists(folder));
        foreach (var forbidden in new[] { "-javaagent:other.jar", "-Dauthlibinjector.noLogFile=false",
            "-Duser.dir=elsewhere", "-Djava.system.class.loader=other" })
        {
            var unsafeJson = (JObject)json.DeepClone();
            ((JArray)unsafeJson["arguments"]!["jvm"]!).Add(forbidden);
            File.WriteAllText(Manifest, unsafeJson.ToString());
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                LaunchPlan.CreateAsync(game, java, "Steve", folder, options: options));
        }
    }

    private sealed class Capture : IProgress<string>
    {
        public List<string> Lines { get; } = [];
        public void Report(string value) => Lines.Add(value);
    }

    [Fact]
    public void ExternalCredentialsAndBridgePacketsAreRedactedOnBothPipesAndDisk()
    {
        var log = new Capture();
        using var writer = new StringWriter();
        using var output = new DesktopGameOutput(log, null, "session-secret", "client-secret", "metadata",
            "https://example.invalid", "encoded-packet") { Writer = writer };
        output.Receive(false, "session-");
        output.Receive(true, "metad");
        output.Receive(false, "secret client-secret https://example.invalid\n");
        output.Receive(true, "ata encoded-packet\n");
        Assert.Equal(["[已隐藏] [已隐藏] [已隐藏]", "[已隐藏] [已隐藏]"], log.Lines);
        Assert.Equal(string.Join(Environment.NewLine, log.Lines) + Environment.NewLine, writer.ToString());
    }

    [Fact]
    public async Task ParallelVerificationPreservesClasspathAndChecksEveryArtifact()
    {
        var json = JObject.Parse(File.ReadAllText(Manifest));
        var libraries = (JArray)json["libraries"]!;
        string folder = Directory.CreateDirectory(Path.Combine(game.Root, "libraries")).FullName;
        foreach (var name in new[] { "third.jar", "first.jar", "second.jar" })
        {
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(name);
            File.WriteAllBytes(Path.Combine(folder, name), bytes);
            libraries.Add(JObject.FromObject(new { downloads = new { artifact = new {
                path = name, size = bytes.Length, sha1 = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(bytes))
            } } }));
        }
        File.WriteAllText(Manifest, json.ToString());
        var java = new JavaRuntime("java", 17, DesktopTarget.Current.JavaArch);
        var options = new LaunchOptions { Advanced = new(Jvm: "-XX:+AlwaysPreTouch", Game: "--disableChat") };
        var normal = await LaunchPlan.CreateAsync(game, java, "Steve", root.FullName, options: options);
        var fast = options with { FastPrepare = true };
        var parallel = await LaunchPlan.CreateAsync(game, java, "Steve", root.FullName, options: fast);
        Assert.Equal(normal.ArgumentList.ToArray(), parallel.ArgumentList.ToArray());
        Assert.Contains("-XX:+AlwaysPreTouch", parallel.ArgumentList);
        Assert.Contains("--disableChat", parallel.ArgumentList);
        File.WriteAllText(Path.Combine(folder, "first.jar"), "xxxxx.jar");
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            LaunchPlan.CreateAsync(game, java, "Steve", root.FullName, options: fast));
    }

    private sealed class Probe(Action checking) : IJavaDiscoveryService
    {
        public Task<JavaRuntime> ProbeAsync(string path, CancellationToken token)
        {
            checking();
            return Task.FromResult(new JavaRuntime(path, 17, DesktopTarget.Current.JavaArch));
        }
        public Task<IReadOnlyList<JavaRuntime>> DiscoverAsync(CancellationToken token) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task LaunchAbortsWhenIsolationChangesDuringJavaProbe(bool isolated, bool useJson)
    {
        void SetIsolation(bool value)
        {
            if (useJson)
            {
                var json = JObject.Parse(File.ReadAllText(Manifest));
                json["pcllfIsolated"] = value;
                File.WriteAllText(Manifest, json.ToString());
                return;
            }
            var pcl = Directory.CreateDirectory(Path.Combine(game.Folder, "PCL"));
            File.WriteAllText(Path.Combine(pcl.FullName, "Setup.ini"), "VersionArgumentIndieV2:" + value);
        }
        SetIsolation(isolated);
        var target = Assert.Single(new InstanceService().Scan(game.Root, default));
        Assert.Equal(isolated, target.Isolated);
        var launcher = new GameLaunchService(session, new Probe(() => SetIsolation(!isolated)));
        var failure = await Assert.ThrowsAsync<IOException>(() => launcher.RunAsync(target, "unused", "Steve",
            new Progress<string>(), default));
        Assert.Contains("隔离", failure.Message);
        Assert.Empty(session.Games);
        Assert.Null(session.Launching);
        Assert.False(session.Instances.IsAnyLocked);
    }

    [Theory]
    [InlineData("profile 한 🌍")]
    [InlineData("profile;two")]
    public async Task WindowsBootstrapHasAnAsciiPathEvenWithASeparateProfile(string profile)
    {
        string cache = Path.Combine(root.FullName, profile, "cache");
        string folder = LaunchNativeDirectory.Plan(game.Root, cache, windows: true);
        Assert.Equal(game.Root, Path.GetDirectoryName(folder));
        Assert.All(Path.GetRelativePath(game.Root, folder), c => Assert.True(char.IsAscii(c) && c != ';'));
        Assert.False(Directory.Exists(folder));
        byte[]? bridge = null;
        var plan = await LaunchPlan.CreateAsync(game, new("java", 17, DesktopTarget.Current.JavaArch),
            "Steve", folder, supportJar: value => bridge = value);
        if (OperatingSystem.IsWindows() && System.Text.CodePagesEncodingProvider.Instance.GetEncoding(0)?.CodePage != 65001)
        {
            Assert.NotNull(bridge);
            var cp = plan.ArgumentList[plan.ArgumentList.IndexOf("-cp") + 1].Split(';')[0];
            Assert.Equal(Path.Combine(folder, InstalledGameService.BridgeName), Path.GetFullPath(cp, game.Root));
        }
        var binding = LaunchNativeDirectory.Create(folder);
        try
        {
            byte[] payload = bridge ?? [1, 2, 3];
            binding.Publish(payload);
            Assert.Throws<IOException>(() => binding.Publish([0]));
            Assert.Equal(payload, File.ReadAllBytes(Path.Combine(folder, InstalledGameService.BridgeName)));
        }
        finally { binding.Remove(); }
        Assert.False(Directory.Exists(folder));
        Assert.False(Directory.Exists(cache));
    }

    [Fact]
    public async Task FailedProcessStartCleansOnlyThisLaunch()
    {
        var cache = Path.Combine(root.FullName, "profile 한 🌍", "cache");
        var preserved = LaunchNativeDirectory.Plan(game.Root, cache, OperatingSystem.IsWindows());
        Directory.CreateDirectory(preserved);
        var marker = Path.Combine(preserved, "other.txt");
        File.WriteAllText(marker, "do not change");
        var logs = new DesktopLogs(Path.Combine(root.FullName, "logs"));
        var launcher = new GameLaunchService(session, new Probe(() => { }), logs) { CacheDirectory = cache };
        var before = Directory.GetFileSystemEntries(root.FullName, "*", SearchOption.AllDirectories).Order().ToArray();
        // A relative executable is rejected after the bridge has been published.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            launcher.RunAsync(game, "relative-java", "Steve", new Progress<string>(), default));
        Assert.Equal(before, Directory.GetFileSystemEntries(root.FullName, "*", SearchOption.AllDirectories).Order().ToArray());
        Assert.Equal("do not change", File.ReadAllText(marker));
        Assert.False(session.Instances.IsAnyLocked);
        Assert.Equal(GameRunOutcome.None, logs.Export.ReadLastGameRun().Outcome);
    }

    [Fact]
    public void DelayedExitCannotOverwriteTheNewerGameJournal()
    {
        var logs = new DesktopLogs(Path.Combine(root.FullName, "logs"));
        var first = session.TryBeginLaunch(new(game.Folder, game.Folder))!;
        logs.ObserveRun(session, first.SessionId, game.Folder, game.Version, "java", new(true));
        first.Created(Environment.ProcessId);
        first.EndLaunch();
        var other = Directory.CreateDirectory(Path.Combine(root.FullName, "other")).FullName;
        var second = session.TryBeginLaunch(new(other, other))!;
        logs.ObserveRun(session, second.SessionId, other, game.Version, "java", default);
        second.Created(Environment.ProcessId);
        first.Exited(1);
        Assert.Equal("other", logs.Export.ReadLastGameRun().InstanceName);
        Assert.Equal(GameRunOutcome.Running, logs.Export.ReadLastGameRun().Outcome);
        second.Ready();
        second.Exited(0);
        second.EndLaunch();
        Assert.Equal(GameRunOutcome.Normal, logs.Export.ReadLastGameRun().Outcome);
        Assert.False(session.Instances.IsAnyLocked);
    }

    [Fact]
    public void NativeDirectoryNeverAdoptsAnExistingOrReplacedDirectory()
    {
        string folder = LaunchNativeDirectory.Plan(game.Root, Path.Combine(root.FullName, "cache"), windows: true);
        Assert.StartsWith(Path.Combine(root.FullName, "cache", "natives"), folder);
        var binding = LaunchNativeDirectory.Create(folder);
        Assert.Throws<IOException>(() => LaunchNativeDirectory.Create(folder));
        Directory.Move(folder, folder + "-old");
        Directory.CreateDirectory(folder);
        var sentinel = Path.Combine(folder, "unrelated.txt");
        File.WriteAllText(sentinel, "keep");
        Assert.Throws<IOException>(() => binding.Publish([1]));
        Assert.Throws<IOException>(() => binding.Remove());
        Assert.Equal("keep", File.ReadAllText(sentinel));
        Assert.False(File.Exists(Path.Combine(folder, InstalledGameService.BridgeName)));
    }

    [Fact]
    public async Task UnixJournalReceivesExitAfterCancelledCallerAndInheritedPipes()
    {
        if (!OperatingSystem.IsLinux()) return;
        var java = Path.Combine(root.FullName, "java");
        File.WriteAllText(java, """
            #!/bin/sh
            (i=0; while [ ! -f release ] && [ "$i" -lt 300 ]; do sleep 0.05; i=$((i+1)); done) &
            exit 0
            """.Replace("\r", "") + "\n");
        File.SetUnixFileMode(java, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var logs = new DesktopLogs(Path.Combine(root.FullName, "logs"));
        var launcher = new GameLaunchService(session, new Probe(() => { }), logs) {
            CacheDirectory = Path.Combine(root.FullName, "cache")
        };
        var created = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.GameChanged += change => {
            if (change.Change == GameProcessChange.Created) created.TrySetResult(change.ProcessId);
        };
        using var stop = new CancellationTokenSource();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var task = launcher.RunAsync(game, java, "Steve", new Progress<string>(), stop.Token);
        try
        {
            var pid = await created.Task.WaitAsync(timeout.Token);
            try
            {
                using var entry = Process.GetProcessById(pid);
                await entry.WaitForExitAsync(timeout.Token);
            }
            catch (ArgumentException) { /* The short-lived relay has already exited. */ }
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task.WaitAsync(TimeSpan.FromSeconds(3)));
            Assert.True(session.HasRunningGames);
            Assert.True(session.Instances.IsAnyLocked);
            Assert.Equal(GameRunOutcome.Running, logs.Export.ReadLastGameRun().Outcome);
        }
        finally
        {
            File.WriteAllText(Path.Combine(game.Data, "release"), "");
            stop.Cancel();
        }
        while (logs.Export.ReadLastGameRun().Outcome == GameRunOutcome.Running)
            await Task.Delay(20, timeout.Token);
        Assert.False(session.HasRunningGames);
        Assert.False(session.Instances.IsAnyLocked);
        Assert.Equal(GameRunOutcome.Abnormal, logs.Export.ReadLastGameRun().Outcome);
        using var saved = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root.FullName, "logs", "LastGameRun.json")));
        Assert.True(saved.RootElement.GetProperty("ManuallyStopped").GetBoolean());
        Assert.Equal(0, saved.RootElement.GetProperty("ExitCode").GetInt32());
    }
}

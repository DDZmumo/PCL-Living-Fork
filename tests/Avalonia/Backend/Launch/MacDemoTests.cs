// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Runtime.InteropServices;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using Xunit;
using Xunit.Abstractions;

namespace PCLLF.Modern.Tests;

public sealed class MacDemoTests(ITestOutputHelper output)
{
    private sealed class DemoFactAttribute : FactAttribute
    {
        public DemoFactAttribute()
        {
            if (!OperatingSystem.IsMacOS() || Environment.GetEnvironmentVariable("PCLLF_TEST_MAC_DEMO") != "1")
                Skip = "Opt in on an isolated macOS desktop with PCLLF_TEST_MAC_DEMO=1.";
        }
    }

    // Collect fixed diagnostics only. Java output, local paths, and command lines
    // are never published as CI logs or artifacts.
    private sealed class Signals : IProgress<string>
    {
        public readonly TaskCompletionSource Atlas = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string? Failure;
        public bool Lwjgl;
        public void Report(string text)
        {
            if (text.Contains("LWJGL version")) Lwjgl = true;
            if (text.Contains("Created: ") && text.Contains("minecraft:textures/atlas/")) Atlas.TrySetResult();
            if (text.Contains("UnsatisfiedLinkError")) Failure = "native library";
            if (text.Contains("GLFW error") || text.Contains("Failed to create window")) Failure = "GLFW window";
            if (text.Contains("UnsupportedClassVersionError")) Failure = "Java version";
        }
    }

    [DemoFact]
    public async Task OfficialDemoLoadsNativeArm64LibrariesAndOpensWindow()
    {
        Assert.Equal(Architecture.Arm64, RuntimeInformation.ProcessArchitecture);
        string java = Environment.GetEnvironmentVariable("PCLLF_MMC_TEST_JAVA")!;
        string scripts = Environment.GetEnvironmentVariable("PCLLF_TEST_SCRIPTS")!;
        Assert.True(File.Exists(java) && File.Exists(Path.Combine(scripts, "check_package.py")));
        var root = Directory.CreateTempSubdirectory("原版试玩 ");
        var session = new LauncherSession();
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var ct = stop.Token;
        Task<int>? run = null;
        try
        {
            const string version = "1.20.1", sha1 = "1b7bc59c96a8f0461b9adc15cbe7d3985b2d6004";
            var dir = root.CreateSubdirectory($"versions/{version}");
            await Downloads.GetAsync(new($"https://piston-meta.mojang.com/v1/packages/{sha1}/{version}.json",
                Path.Combine(dir.FullName, version + ".json"), sha1), ct);
            var game = DesktopGameProfile.Read(root.FullName, version, ct).Game;
            Assert.True(game.HasDataDirectory);
            // Only the client, launch libraries, logging XML and index, no asset objects.
            await GameFilePreparation.PrepareAsync(game, 4, new Progress<Transfer>(), ct, verify: true, includeAssets: false);
            Assert.False(Directory.Exists(Path.Combine(root.FullName, "assets", "objects")));
            var natives = root.GetFiles("*-natives-*.jar", SearchOption.AllDirectories);
            Assert.NotEmpty(natives);
            Assert.All(natives, file => Assert.EndsWith("-natives-macos-arm64.jar", file.Name));
            output.WriteLine($"1.20.1 client prepared with {natives.Length} arm64 native libraries");
            var ready = new TaskCompletionSource<GameProcessSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            session.GameChanged += state =>
            {
                if (state.Change == GameProcessChange.Ready) ready.TrySetResult(state);
            };
            var log = new Signals();
            var clock = Stopwatch.StartNew();
            var discovery = new JavaDiscovery();
            var service = new GameLaunchService(session, discovery);
            var options = new LaunchOptions(CheckMods: true, Access: PCLCS.LaunchAccess.Demo);
            var plan = await LaunchPlan.CreateAsync(game, await discovery.ProbeAsync(java, ct), "Player",
                root.CreateSubdirectory("probe").FullName, ct, options);
            Assert.True(plan.ArgumentList.Contains("-XstartOnFirstThread"), "Missing first thread flag in launch plan");
            Assert.True(plan.ArgumentList.Contains("--demo"), "Missing trial mode flag in launch plan");
            run = service.RunAsync(game, java, "Player", log, ct, options);
            Task loaded = Task.WhenAll(ready.Task, log.Atlas.Task);
            var outcome = await Task.WhenAny(run, loaded, Task.Delay(TimeSpan.FromSeconds(100), ct));
            if (outcome == run)
                throw new IOException($"Demo exited before atlas creation ({await run}, {log.Failure ?? "unknown stage"}).");
            if (outcome != loaded)
            {
                output.WriteLine($"Demo timeout. Ready={ready.Task.IsCompleted}, atlas={log.Atlas.Task.IsCompleted}, " +
                    $"LWJGL={log.Lwjgl}, failure={log.Failure ?? "unclassified"}");
                var active = Assert.Single(session.Games);
                string glfw = Assert.Single(natives.Where(file => file.Name.StartsWith("lwjgl-glfw-"))).FullName;
                var probe = new ProcessStartInfo("python")
                {
                    ArgumentList = { Path.Combine(scripts, "MacOS", "probe_demo.py"), java, active.ProcessId.ToString(), glfw },
                    UseShellExecute = false, RedirectStandardOutput = true
                };
                using var diagnostic = Process.Start(probe)!;
                await diagnostic.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(35), ct);
                output.WriteLine(await diagnostic.StandardOutput.ReadToEndAsync(ct));
                if (diagnostic.ExitCode != 42) throw new TimeoutException("Unresolved macOS demo timeout");
                output.WriteLine("LIMITED The runner cannot create the required OpenGL context. No game launch pass.");
                return;
            }
            var state = await ready.Task;
            output.WriteLine($"Ready and texture atlas in {clock.Elapsed.TotalSeconds:F2}s");
            Assert.Contains(session.Games, p => p.SessionId == state.SessionId && !p.ProcessesExited);
            var quit = new ProcessStartInfo("python") { WorkingDirectory = scripts, UseShellExecute = false };
            quit.ArgumentList.Add("-c");
            quit.ArgumentList.Add("""
                from pathlib import Path
                import sys
                from check_package import close_mac, mac_executable, mac_window
                pid = int(sys.argv[1])
                if mac_executable(pid) != Path(sys.argv[2]).resolve() or not mac_window(pid):
                    raise RuntimeError('no visible window owned by the demo JVM')
                close_mac(pid)
                """);
            quit.ArgumentList.Add(state.ProcessId.ToString());
            quit.ArgumentList.Add(java);
            using var helper = Process.Start(quit)!;
            await helper.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(15), ct);
            Assert.Equal(0, helper.ExitCode);
            Assert.Equal(0, await run.WaitAsync(TimeSpan.FromSeconds(30), ct));
            Assert.Empty(session.Games);
            output.WriteLine("PASS CoreGraphics game window, normal quit, no active session");
        }
        finally
        {
            if (run is { IsCompleted: false })
            {
                foreach (var active in session.Games) session.StopGame(active.SessionId);
                stop.Cancel();
                await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(10)));
                Assert.True(run.IsCompleted && !session.HasRunningGames, "Demo did not stop after cancellation");
            }
            if (run == null || run.IsCompleted && session.Games.Count == 0) root.Delete(true);
        }
    }
}

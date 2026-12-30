// SPDX-License-Identifier: MPL-2.0
using System.Collections.Immutable;
using System.IO.Compression;
using System.Security.Cryptography;
using PCLCS;
using PCLCS.Applications;
using PCLLF.MMCC.Core;

internal static partial class MmcInstanceBackendTests {
    // Test-HeadlessMmc.py supplies only its generated local pack. No product command
    // can publish this fixture and the fixture transport cannot reach the network.
    internal static bool TryRunHeadlessFixture(string[] args, out int code) {
        code = 1;
        try {
            if (args is ["--cancel-headless-mmc-fixture", var rootPath, var version, var java]) {
                CancelManagedGame(LauncherWorkspace.Open(rootPath), version, java).GetAwaiter().GetResult();
                Console.WriteLine("canceled");
                code = 0;
                return true;
            }
            if (args is not ["--import-headless-mmc-fixture", var folder, var name, var architecture, var major]) return false;
            var workspace = LauncherWorkspace.Open(folder);
            using var fixture = new Fixture();
            var root = workspace.Resolve("versions", name);
            string source = workspace.Resolve("pack.zip");
            var imported = fixture.Backend().ImportAsync(new(source, root, name,
                new("windows", architecture, int.Parse(major), architecture == "x86" ? 32 : 64))).GetAwaiter().GetResult();
            if (imported.Status != MmcInstanceBackendStatus.Succeeded) throw new Exception(imported.Failure);
            Console.WriteLine(imported.Definition!.InstanceId.ToString("D"));
            code = 0;
        } catch (Exception error) {
            Console.Error.WriteLine(error);
        }
        return true;
    }

    private static async Task CancelManagedGame(LauncherWorkspace workspace, string name, string java) {
        using var source = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var session = new LauncherSession();
        bool observed = false, confirmed = false;
        session.GameChanged += change => {
            if (change.Ready && !change.ProcessesExited && !observed) {
                var pins = workspace.Resolve("runtime", ".pcllf-mmc-pins", "pins");
                var receipt = workspace.Resolve("versions", name, "PCL", "MmcSessions");
                observed = session.ManagedGames.HasActive && session.Instances.IsAnyLocked &&
                    Directory.EnumerateFiles(pins, "*.json", SearchOption.AllDirectories).Count() == 1 &&
                    Directory.EnumerateFiles(receipt, "Running.record", SearchOption.AllDirectories).Count() == 1;
                source.Cancel();
            }
            if (change.ExitCode.HasValue) confirmed = change.ProcessesExited && !change.NormalExit;
        };
        await Refusal<OperationCanceledException>(() => session.GamesIn(workspace)
            .LaunchAsync(new(name, "Wait", java, MemoryMiB: 384), false, source.Token));
        Equal(true, observed);
        Equal(true, confirmed);
        Equal(false, session.ManagedGames.HasActive || session.HasRunningGames || session.Instances.IsAnyLocked);
    }

    private static IEnumerable<(string Name, Action Run)> HeadlessCases() {
        yield return ("MMC isolated verification rebinds measured inputs without a desktop, JVM, repair or network",
            () => InspectHeadless().GetAwaiter().GetResult());
        yield return ("MMC package commands require distinct trust even after a dependency continue decision",
            () => RefusePackageCommands().GetAwaiter().GetResult());
        yield return ("MMC admission reuses the published cfg parser and rejects a changed source before launch preparation",
            () => PublishedPreferences().GetAwaiter().GetResult());
        yield return ("Shared MMC launch preferences preserve package, custom, global and forced Java choices", SharedPreferences);
        yield return ("Game output tracks fragmented readiness without merging lines or retaining long output", FragmentedOutput);
        foreach (var test in MmcSessionTests.HeadlessMonitorCases()) yield return test;
    }

    private static LauncherWorkspace HeaderFixture(Fixture fixture) {
        // Header-only JARs exercise inspection and are never executed. The process
        // integration script separately compiles a real Java entrypoint with javac.
        var workspace = LauncherWorkspace.Create(Path.Combine(fixture.Scope, "minecraft"));
        using var zip = ZipFile.Open(fixture.Archive, ZipArchiveMode.Update);
        zip.GetEntry("pack/libraries/fixture.jar")!.Delete();
        using var archive = new ZipArchive(zip.CreateEntry("pack/libraries/fixture.jar").Open(), ZipArchiveMode.Create);
        using var header = archive.CreateEntry("fixture/Game.class").Open();
        header.Write([0xca, 0xfe, 0xba, 0xbe, 0, 0, 0, 52]);
        return workspace;
    }

    private static async Task InspectHeadless() {
        using var fixture = new Fixture(withAssetObject: true);
        var workspace = HeaderFixture(fixture);
        var session = new LauncherSession();
        var games = session.GamesIn(workspace);
        var imported = await fixture.Backend().ImportAsync(new(fixture.Archive, fixture.VersionRoot, "fixture", new("windows", "x86_64", 8)));
        Equal(MmcInstanceBackendStatus.Succeeded, imported.Status);
        File.Delete(fixture.Archive);
        Directory.Delete(fixture.CacheRoot, recursive: true);
        var definition = imported.Definition!;
        var paths = imported.Paths!;
        string staging = Path.Combine(paths.RuntimeRoot, ".staging");
        if (Directory.Exists(staging)) Directory.Delete(staging, false);
        var plan = await games.InspectManagedAsync("fixture");
        Equal(false, Directory.Exists(staging));
        Equal(definition.InstanceId, plan.ManagedId);
        Equal(definition.InstalledProjection!.BoundFingerprint, plan.BoundFingerprint);
        Equal(1L, plan.Generation);
        Equal("fixture.Game", plan.MainClass);
        Equal(8, plan.JavaMajor);
        Equal(1, plan.RequiredClasses);
        Equal(OperatingSystem.IsWindows(), plan.HostSupportsExecution);
        Equal(false, plan.RequiresCommandConfirmation);
        Equal(false, Directory.Exists(fixture.CacheRoot));
        Equal(false, session.Instances.IsAnyLocked);
        Equal(false, session.ManagedGames.HasActive);
        Equal(false, session.HasRunningGames);
        Equal(false, Directory.Exists(Path.Combine(paths.InstanceRoot, "PCL", "MmcSessions")));
        Equal(false, Directory.Exists(workspace.Resolve("runtime")));
        using (var lease = session.Instances.TryReserve(InstanceOperation.Install, paths.InstanceRoot)!)
            await Refusal<IOException>(() => games.InspectManagedAsync("fixture"));
        await Refusal<OperationCanceledException>(() => games.InspectManagedAsync("fixture", new(true)));
        if (!OperatingSystem.IsWindows())
            await Refusal<PlatformNotSupportedException>(() => games.LaunchAsync(new("fixture", "Player"), false, default));

        string jar = Path.Combine(paths.LocalLibraryRoot, "fixture.jar");
        byte[] bytes = File.ReadAllBytes(jar);
        string digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
        string original = paths.ResolveRelative(MmcPathRole.Instance, "PCL/MmcArtifacts/sha256/" + digest);
        File.Delete(original);
        await Refusal<InvalidDataException>(() => games.InspectManagedAsync("fixture"));
        Equal(false, File.Exists(original));
        File.WriteAllBytes(original, bytes);
        File.AppendAllText(jar, "damaged");
        await Refusal<InvalidDataException>(() => games.InspectManagedAsync("fixture"));
        Equal(bytes.Length + 7, File.ReadAllBytes(jar).Length);
        File.WriteAllBytes(jar, bytes);
        Equal(plan, await games.InspectManagedAsync("fixture"));
        File.AppendAllText(Path.Combine(paths.InstanceRoot, "fixture.json"), " ");
        await Refusal<InvalidDataException>(() => games.InspectManagedAsync("fixture"));
        await Refusal<InvalidDataException>(() => games.LaunchAsync(new("fixture", "Player"), true, default));
        Equal(false, session.Instances.IsAnyLocked);
        Equal(false, session.Launching != null);
    }

    private static async Task RefusePackageCommands() {
        using var fixture = new Fixture(extraCfg: "OverrideCommands=true\nPreLaunchCommand=never_execute_secret_fixture");
        var workspace = HeaderFixture(fixture);
        var imported = await fixture.Backend().ImportAsync(new(fixture.Archive, fixture.VersionRoot, "fixture", new("windows", "x86_64", 8)));
        Equal(MmcInstanceBackendStatus.Succeeded, imported.Status);
        var session = new LauncherSession();
        var games = session.GamesIn(workspace);
        var plan = await games.InspectManagedAsync("fixture");
        Equal(true, plan.RequiresCommandConfirmation);
        Equal(false, System.Text.Json.JsonSerializer.Serialize(plan).Contains("secret_fixture"));
        foreach (bool preview in new[] { true, false }) {
            var error = await Refusal<ManagedGameDecisionRequiredException>(() => games.LaunchAsync(
                new("fixture", "Player", Decision: DependencyAction.Continue), preview, default));
            Equal(ManagedGameDecision.Commands, error.Required);
            Equal(false, session.Instances.IsAnyLocked);
            Equal(false, session.ManagedGames.HasActive);
        }
    }

    private static async Task<T> Refusal<T>(Func<Task> operation) where T : Exception {
        try { await operation(); }
        catch (T error) { return error; }
        throw new Exception("Expected refusal " + typeof(T).Name);
    }

    private static async Task PublishedPreferences() {
        using var fixture = new Fixture(extraCfg: "OverrideMemory=true\nMinMemAlloc=128\nMaxMemAlloc=384\nOverrideEnv=true\nEnv=TEST=one");
        var imported = await fixture.Backend().ImportAsync(new(fixture.Archive, fixture.VersionRoot, "fixture", new("windows", "x86_64", 8)));
        Equal(MmcInstanceBackendStatus.Succeeded, imported.Status);
        var definition = imported.Definition!;
        var paths = imported.Paths!;
        var config = MmcInstanceLaunchPreferences.ReadPackage(paths, definition);
        Equal(true, imported.PackageConfiguration!.Values.OrderBy(pair => pair.Key).SequenceEqual(config.Values.OrderBy(pair => pair.Key)));
        Equal(true, imported.PackageConfiguration.EnvironmentOverride.SequenceEqual(config.EnvironmentOverride));
        var inputs = new MmcInstanceLaunchPreferences(config,
            new Dictionary<string, string> { ["MmcMemoryMode"] = "UsePackage" }, new());
        Equal((128, 384), inputs.FixedMemory()!.Value);
        Equal(new JavaPreference(0, null), MmcInstanceLaunchPreferences.RequestJava(new("hint", false)));
        Equal(new JavaPreference(1, null), MmcInstanceLaunchPreferences.RequestJava(new(null, false, "[17,22)")));
        Equal(new JavaPreference(2, null), MmcInstanceLaunchPreferences.RequestJava(new(null, false, InstanceFolderOnly: true)));
        var source = definition.SourceBundle.MetadataRecords.Single(item => item.Kind == MmcSourceRecordKind.Configuration);
        var path = paths.ResolveRelative(MmcPathRole.Instance, source.ObjectRelativePath);
        File.AppendAllText(path, "\nMaxMemAlloc=2048");
        try { _ = MmcInstanceLaunchPreferences.ReadPackage(paths, definition); }
        catch (InvalidDataException) { return; }
        throw new Exception("Mismatched package settings reached MMC admission.");
    }

    private static void SharedPreferences() {
        var package = new MmcConfiguration(MmcConfigurationFormat.Legacy, new Dictionary<string, string> {
            ["JavaPath"] = "machine-local", ["JvmArgs"] = "-Dfoo=\"a b\" -Drepeated=1 -Drepeated=2",
            ["MinMemAlloc"] = "512", ["MaxMemAlloc"] = "4096", ["MinecraftWinWidth"] = "1200",
            ["MinecraftWinHeight"] = "700", ["LaunchMaximized"] = "true"
        }.ToImmutableDictionary());
        Dictionary<string, string> ini = new() {
            ["MmcJavaLocationMode"] = "UsePackage", ["MmcJvmArgsMode"] = "UsePackage",
            ["MmcMemoryMode"] = "UsePackage", ["MmcWindowMode"] = "UsePackage"
        };
        var preferences = new MmcInstanceLaunchPreferences(package, ini, new());
        Equal(new MmcJavaRuntimePreference("machine-local", false), preferences.JavaPreference());
        Equal(true, preferences.JvmArguments("-Dglobal").SequenceEqual(["-Dfoo=a b", "-Drepeated=1", "-Drepeated=2"]));
        Equal((512, 4096), preferences.FixedMemory()!.Value);
        Equal((1200, 700, false, true), preferences.WindowOverride()!.Value);
        Equal(MmcRuntimeWrapperMode.JavaWrapper, preferences.WrapperMode(false));
        Equal(false, preferences.DisableKeybindPatch(false));
        var support = MmcRuntimeLaunchBuilder.SupportInputs(MmcRuntimeWrapperMode.JavaWrapper);
        Equal(2, support.Length);
        foreach (var item in support) Equal(item.ExpectedSha256, Convert.ToHexStringLower(SHA256.HashData(item.Content.Span)));
        Equal(true, MmcRuntimeLaunchBuilder.SupportInputs(MmcRuntimeWrapperMode.DirectMain).IsEmpty);

        ini = new() {
            ["MmcJavaLocationMode"] = "Custom", ["VersionArgumentJavaV2"] = "3",
            ["MmcMemoryMode"] = "Custom", ["VersionRamType"] = "1", ["VersionRamCustom"] = "20",
            ["MmcJvmArgsMode"] = "Custom", ["VersionAdvanceJvm"] = "",
            ["VersionAdvanceDisableJLW"] = "true", ["VersionAdvanceDisableKeybindPatch"] = "1"
        };
        preferences = new(package, ini, new JObject { ["InstanceForcedJava"] = new JObject { ["Folder"] = "selected" } });
        Equal(new MmcJavaRuntimePreference("selected", true), preferences.JavaPreference());
        Equal((0, 5632), preferences.FixedMemory()!.Value);
        Equal(true, preferences.JvmArguments("-Dglobal").IsEmpty);
        Equal(MmcRuntimeWrapperMode.DirectMain, preferences.WrapperMode(false));
        Equal(true, preferences.DisableKeybindPatch(false));
        Equal(true, preferences.WindowOverride() == null);

        preferences = new(package, ImmutableDictionary<string, string>.Empty, new());
        Equal(true, preferences.FixedMemory() == null);
        Equal((0, 3072), preferences.FixedMemory(new Dictionary<string, string> {
            ["LaunchRamType"] = "1", ["LaunchRamCustom"] = "15"
        })!.Value);
        Equal(true, preferences.JvmArguments("-Dglobal").SequenceEqual(["-Dglobal"]));
        Equal(new MmcJavaRuntimePreference(null, false), preferences.JavaPreference());
        try { _ = new MmcInstanceLaunchPreferences(package, ini, new()).JavaPreference(); }
        catch (InvalidDataException) { return; }
        throw new Exception("A missing forced Java was silently replaced.");
    }

    private static void FragmentedOutput() {
        var detector = new GameProcessRunner.ReadinessDetector();
        Equal(false, detector.Append("Created\n\ntextures\r\n-atlas"));
        Equal(false, detector.Append("\rCreated" + new string('x', 65536)));
        Equal(false, detector.Append("tex"));
        Equal(false, detector.Append("tures-a"));
        Equal(true, detector.Append("tlas\n"));
        detector = new();
        Equal(false, detector.Append("Found animation \ninfo\nFound anima"));
        Equal(true, detector.Append("tion info"));
    }
}

using Newtonsoft.Json.Linq;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using System.Runtime.InteropServices;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class BackendTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("pcllf 空 格 ").FullName;
    private const string Id = "1.20.1";
    private static readonly DesktopTarget Linux = new(DesktopFamily.Linux, Architecture.X64);
    private static readonly JavaRuntime Runtime = new("/opt/java 17/bin/java", 17, DesktopTarget.Current.JavaArch);
    private const string Manifest = """
    {
      "id":"1.20.1", "mainClass":"net.minecraft.client.main.Main", "assetIndex":{"id":"5"},
      "libraries":[
        {"name":"test","downloads":{"artifact":{"path":"a/natives-linux.jar"}}},
        {"name":"lwjgl","downloads":{"artifact":{"path":"b/lwjgl-3.3.1-natives-linux.jar"}}},
        {"name":"arm","downloads":{"artifact":{"path":"b/lwjgl-3.3.1-natives-linux-arm64.jar"}}},
        {"name":"mac","rules":[{"action":"allow","os":{"name":"osx"}}],"downloads":{"artifact":{"path":"c/mac.jar"}}},
        {"name":"win","rules":[{"action":"allow","os":{"name":"windows"}}],"downloads":{"artifact":{"path":"c/win.jar"}}}
      ],
      "arguments":{
        "jvm":["-Djava.library.path=${natives_directory}","-cp","${classpath}"],
        "game":["--versionType","${version_type}","--gameDir","${game_directory}","--username","${auth_player_name}","--uuid","${auth_uuid}",
          {"rules":[{"action":"allow","features":{"is_demo_user":true}}],"value":"--demo"},
          {"rules":[{"action":"allow","features":{"has_custom_resolution":true}}],"value":["--width","123"]}]
      }
    }
    """;

    public BackendTests()
    {
        Write("versions/1.20.1/1.20.1.json", Manifest);
        Write("versions/1.20.1/1.20.1.jar");
        Write("libraries/a/natives-linux.jar");
        Write("libraries/b/lwjgl-3.3.1-natives-linux.jar");
        Write("libraries/c/mac.jar");
        Write("libraries/c/win.jar");
        Write("assets/indexes/5.json", "{}");
    }

    private void Write(string name, string text = "sample")
    {
        var path = Path.Combine(root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    public void Dispose() => Directory.Delete(root, true);
    Instance Read() => Assert.Single(new InstanceService().Scan(root, default));

    [Theory]
    [InlineData("VersionArgumentIndieV2:True", true)]
    [InlineData("VersionArgumentIndieV2:False", false)]
    [InlineData("VersionArgumentIndie:1", true)]
    [InlineData("VersionArgumentIndie:2", false)]
    [InlineData("", true)]
    public void ExistingIsolationChoosesOnlyOneTarget(string setting, bool isolated)
    {
        const string folder = "versions/1.20.1/";
        Write(folder + "PCL/Setup.ini", setting);
        Write("options.txt", "lang:en_us\nkey_jump:key.keyboard.space");
        Write(folder + "options.txt", "lang:zh_cn\nkey_jump:key.keyboard.space");
        Write("saves/World/level.dat", "shared");
        Write(folder + "saves/World/level.dat", "local");
        var item = Read();
        Assert.Equal(isolated, item.Isolated);
        Assert.Equal(isolated ? "local" : "shared", File.ReadAllText(LibraryFiles.Child(item.Data, "saves/World/level.dat")));
        GameFiles.Rebind(item, "jump", "key.keyboard.space", "key.keyboard.z");
        Assert.Equal(!isolated, File.ReadAllText(Path.Combine(root, "options.txt")).EndsWith("keyboard.z"));
        Assert.Equal(isolated, File.ReadAllText(Path.Combine(item.Folder, "options.txt")).EndsWith("keyboard.z"));
    }

    [Fact]
    public void UnknownOrManagedTargetCannotWriteSharedOptionsOrResources()
    {
        var managed = Read() with { ManagedId = Guid.NewGuid() };
        Write("versions/1.20.1/PCL/Setup.ini", "VersionArgumentIndieV2:invalid");
        var invalid = Read();
        Write("versions/1.20.1/1.20.1.json", "{}");
        Write("options.txt", "key_jump:key.keyboard.space");
        foreach (var item in new[] { managed, invalid, Read() })
        {
            Assert.Throws<IOException>(() => GameFiles.Rebind(item, "jump", "key.keyboard.space", "key.keyboard.z"));
            Assert.Throws<IOException>(() => LibraryFiles.DataFolder(item, "mods"));
            Assert.Throws<IOException>(() => JobAccess.Update(item));
        }
        Assert.Equal("key_jump:key.keyboard.space", File.ReadAllText(Path.Combine(root, "options.txt")));
    }

    private string FakeJava(string script)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        var file = Path.Combine(root, "bin", "java");
        Write("bin/java", $"""
            #!/bin/sh
            if [ "$1" = "-XshowSettings:properties" ]; then
                echo 'openjdk version "17.0.9"' >&2
                echo '    os.arch = amd64' >&2
                exit 0
            fi
            {script}
            """.Replace("\r", "") + "\n");
        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return file;
    }

    [Fact]
    public async Task CleanExitWithoutReadinessFailsAndReleasesTheInstance()
    {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return;
        var file = FakeJava("echo 'early return' >&2\nexit 0");
        var session = new LauncherSession();
        var launcher = new GameLaunchService(session, new JavaDiscovery());
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var error = await Assert.ThrowsAsync<IOException>(() =>
            launcher.RunAsync(Read(), file, "Steve", new Progress<string>(), timeout.Token));
        Assert.Contains("就绪前", error.Message);
        Assert.Null(session.Launching);
        Assert.Empty(session.Games);
        Assert.False(session.Instances.IsAnyLocked);
    }

    [Fact]
    public async Task SharedSessionCanStopTheReadyDesktopGame()
    {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return;
        var file = FakeJava("echo 'Created: 1024x1024 minecraft:textures/atlas/blocks.png-atlas'\nexec sleep 30");
        var session = new LauncherSession();
        var ready = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.GameChanged += game =>
        {
            if (game.Change == GameProcessChange.Ready) ready.TrySetResult(game.SessionId);
        };
        var launcher = new GameLaunchService(session, new JavaDiscovery());
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var run = launcher.RunAsync(Read(), file, "Steve", new Progress<string>(), timeout.Token);
        try
        {
            var id = await ready.Task.WaitAsync(timeout.Token);
            Assert.True(session.Instances.IsAnyLocked);
            Assert.True(session.StopGame(id));
            Assert.NotEqual(0, await run.WaitAsync(timeout.Token));
            Assert.False(session.StopGame(id));
            Assert.Empty(session.Games);
            Assert.False(session.Instances.IsAnyLocked);
        }
        finally { timeout.Cancel(); }
    }

    [Fact]
    public async Task ProcessPublishesReadyOnceAndDrainsBeforeReleasingTheInstance()
    {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return;
        var instance = Read();
        var file = FakeJava("""
            echo 'Created: 1024x1024 minecraft:textures/atlas/blocks.png-atlas'
            echo 'Found animation info' >&2
            """);
        var session = new LauncherSession();
        var seen = new List<(GameProcessChange Change, bool Reserved)>();
        session.GameChanged += game => seen.Add((game.Change, session.HasGameAt(instance.Folder)));
        var launcher = new GameLaunchService(session, new JavaDiscovery());
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        Assert.Equal(0, await launcher.RunAsync(instance, file, "Steve", new Progress<string>(), timeout.Token));
        Assert.Equal([(GameProcessChange.Created, true), (GameProcessChange.Ready, true), (GameProcessChange.Exited, false)], seen);
        Assert.Null(session.Launching);
        Assert.False(session.Instances.IsAnyLocked);
        Assert.Empty(session.Games);
    }

    [Fact]
    public void LocalReviewOnlyIncludesBoundedErrorEvidence()
    {
        Write("logs/latest.log", "ERROR very old\n" + new string('x', 140000) +
            "\nERROR accessToken=example\n[CHAT] error test\nERROR from /home/example/log at 192.168.0.1" +
            "\nINFO manual\nCaused by: java.lang.IllegalStateException");
        Write("crash-reports/crash-one.txt", "java.lang.OutOfMemoryError: Java heap space");
        var text = AgentInspection.Inspect(Read(), InspectionKind.Errors);
        Assert.Contains("OutOfMemoryError", text);
        Assert.Contains("IllegalStateException", text);
        foreach (var hidden in new[] { "example", "192.168", "very old", "CHAT", "manual", "accessToken" })
            Assert.DoesNotContain(hidden, text);
    }

    [Fact]
    public void LocalReviewHonorsIsolationAndListsCountsInsteadOfWorldNames()
    {
        Write("logs/latest.log", "ERROR shared");
        Write("versions/1.20.1/logs/latest.log", "ERROR isolated");
        Write("versions/1.20.1/saves/Personal World/level.dat");
        Write("versions/1.20.1/mods/foo.jar.disabled");
        var game = Read() with { Isolated = true };
        var errors = AgentInspection.Inspect(game, InspectionKind.Errors);
        Assert.DoesNotContain("shared", errors);
        Assert.Contains("isolated", errors);
        var counts = AgentInspection.Inspect(game, InspectionKind.Folders);
        Assert.DoesNotContain("Personal World", counts);
        Assert.Contains("saves · 1", counts);
        Assert.DoesNotContain(root, counts);
        Assert.Contains("停用 1", AgentInspection.Inspect(game, InspectionKind.Mods));
        Assert.Throws<OperationCanceledException>(() => AgentInspection.Inspect(game, InspectionKind.Mods, new(true)));
    }

    [Fact]
    public async Task LaunchUsesHostClasspathAndSeparateArguments()
    {
        var instance = Read();
        Assert.Null(instance.Problem);
        Assert.Equal(Id, instance.Version);
        var start = await LaunchPlan.CreateAsync(instance, Runtime, "Steve", root);
        Assert.False(start.UseShellExecute);
        Assert.Equal(root, start.WorkingDirectory);
        Assert.Equal(Runtime.Path, start.FileName);
        var args = start.ArgumentList;
        Assert.Equal(root, args[args.IndexOf("--gameDir") + 1]);
        var classpath = args[args.IndexOf("-cp") + 1].Split(Path.PathSeparator);
        Assert.Equal(Path.GetFullPath(Path.Combine(root, "versions/1.20.1/1.20.1.jar")), classpath[^1]);
        Assert.All(classpath, path => Assert.True(File.Exists(path)));
        Assert.Single(args, s => s == "--demo");
        Assert.Contains("--disableMultiplayer", args);
        Assert.DoesNotContain("--width", args);
    }

    [Fact]
    public async Task NativeSelectionAndArgumentsFollowTheSameTarget()
    {
        var json = JObject.Parse(Manifest);
        var libs = (JArray)json["libraries"]!;
        var jvm = (JArray)json["arguments"]!["jvm"]!;
        jvm.Add(JObject.Parse("""{"rules":[{"action":"allow","os":{"name":"osx"}}],"value":"-XstartOnFirstThread"}"""));
        jvm.Add(JObject.Parse("""{"rules":[{"action":"allow","os":{"name":"windows"}}],"value":"-XX:HeapDumpPath=MojangTricksIntelDriversForPerformance_javaw.exe_minecraft.exe.heapdump"}"""));
        string[] names = ["windows", "windows-x86", "macos", "macos-arm64", "linux-arm64"];
        foreach (var name in names)
        {
            var path = $"samples/{name}/lwjgl-3-natives-{name}.jar";
            libs.Add(JObject.FromObject(new { downloads = new { artifact = new { path } } }));
            Write("libraries/" + path);
        }
        Write("versions/1.20.1/1.20.1.json", json.ToString());
        foreach (var target in new[] { Linux, new DesktopTarget(DesktopFamily.Windows, Architecture.X64),
            new DesktopTarget(DesktopFamily.MacOS, Architecture.Arm64), new DesktopTarget(DesktopFamily.MacOS, Architecture.X64) })
        {
            var java = Runtime with { Arch = target.JavaArch };
            if (root.Contains(target.ClasspathSeparator))
            {
                await Assert.ThrowsAsync<IOException>(() => LaunchPlan.CreateAsync(Read(), java, "Steve", root, target: target));
                continue;
            }
            var args = (await LaunchPlan.CreateAsync(Read(), java, "Steve", root, target: target)).ArgumentList;
            Assert.Equal(target.Family == DesktopFamily.MacOS, args.Contains("-XstartOnFirstThread"));
            Assert.Equal(target.Windows, args.Any(a => a.StartsWith("-XX:HeapDumpPath=")));
            var cp = args[args.IndexOf("-cp") + 1].Split(target.Windows ? ';' : ':');
            string[] expected = target.Family switch
            {
                DesktopFamily.Linux => ["a/natives-linux.jar", "b/lwjgl-3.3.1-natives-linux.jar"],
                DesktopFamily.Windows => ["c/win.jar", "samples/windows/lwjgl-3-natives-windows.jar"],
                _ when target.Cpu == Architecture.Arm64 => ["c/mac.jar", "samples/macos-arm64/lwjgl-3-natives-macos-arm64.jar"],
                _ => ["c/mac.jar", "samples/macos/lwjgl-3-natives-macos.jar"]
            };
            Assert.Equal(expected.Select(path => Path.GetFullPath(Path.Combine(root, "libraries", path))), cp[..^1]);
            Assert.Equal(Path.GetFullPath(Path.Combine(root, "versions/1.20.1/1.20.1.jar")), cp[^1]);
            Assert.Single(args, arg => arg == "--demo");
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => LaunchPlan.CreateAsync(Read(), Runtime with { Arch = "x64" }, "Steve", root,
            target: new DesktopTarget(DesktopFamily.MacOS, Architecture.Arm64)));
    }

    [Fact]
    public void ReviewUsesTheProbedJavaPatchVersion()
    {
        var game = Read() with { Fabric = "0.16.9" };
        var mods = Directory.CreateDirectory(Path.Combine(game.Data, "mods"));
        using (var archive = System.IO.Compression.ZipFile.Open(Path.Combine(mods.FullName, "requires-java.jar"),
            System.IO.Compression.ZipArchiveMode.Create))
        using (var writer = new StreamWriter(archive.CreateEntry("fabric.mod.json").Open()))
            writer.Write("""{"schemaVersion":1,"id":"patchtest","version":"1.0.0","depends":{"java":">=17.0.8"}}""");
        Dependencies.Inspect(game, default, true, new Version(17, 0, 12));
        Assert.Throws<InvalidDataException>(() => Dependencies.Inspect(game, default, true, new Version(17, 0, 7)));
    }

    [Fact]
    public async Task CustomWindowAndBrandUseSeparateArguments()
    {
        var game = Read();
        var settings = new LaunchOptions(Information: "PCL Linux", Width: 900, Height: 550);
        var args = (await LaunchPlan.CreateAsync(game, Runtime, "Steve", root, options: settings)).ArgumentList;
        Assert.Equal("PCL Linux", args[args.IndexOf("--versionType") + 1]);
        Assert.Equal("900", args[args.IndexOf("--width") + 1]);
        Assert.Equal("550", args[args.IndexOf("--height") + 1]);
        Assert.Single(args, v => v == "--width");
        Assert.Contains("--demo", args);
        var full = await LaunchPlan.CreateAsync(game, Runtime, "Steve", root, options: settings with { Fullscreen = true });
        Assert.DoesNotContain("--width", full.ArgumentList);
        Assert.Contains("--fullscreen", full.ArgumentList);
    }

    [Fact]
    public async Task ProfileIdMatchesLaunchAndPreservesTrialMode()
    {
        var profile = new Profile("Steve");
        var id = Guid.NewGuid().ToString("D");
        foreach (var item in new[] { profile, profile with { Uuid = id }, profile with { Uuid = "invalid" } })
        {
            var args = (await LaunchPlan.CreateAsync(Read(), Runtime, item.Name, root,
                options: new LaunchOptions(OfflineUuid: item.Uuid))).ArgumentList;
            Assert.Equal(item.PlayerId, args[args.IndexOf("--uuid") + 1]);
            Assert.Contains("--demo", args);
        }
        Assert.Equal(PCLCS.OfflinePlayerUuid.GetDefault("Steve"), profile.PlayerId);
    }

    [Fact]
    public async Task OfflineAccountAndDemoAreSeparateLaunchDecisions()
    {
        var culture = System.Globalization.CultureInfo.GetCultureInfo("en-US");
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.CurrentUICulture = culture;
        Assert.True(OfflineLoginPolicy.RequiresDemoDecision(false));
        Assert.False(OfflineLoginPolicy.RequiresDemoDecision(true));
        System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo("zh-CN");
        Assert.False(OfflineLoginPolicy.RequiresDemoDecision(false));
        var options = new LaunchOptions(Access: PCLCS.LaunchAccess.Proceed);
        var plan = await LaunchPlan.CreateAsync(Read(), Runtime, "Steve", root, options: options);
        Assert.DoesNotContain("--demo", plan.ArgumentList);
        Assert.DoesNotContain("--disableMultiplayer", plan.ArgumentList);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => LaunchPlan.CreateAsync(Read(), Runtime,
            "Steve", root, options: options with { Access = PCLCS.LaunchAccess.Cancel }));
    }

    [Fact]
    public async Task LaunchSettingsRespectDemoAndPerGameData()
    {
        var game = Read() with { Isolated = true };
        var start = await LaunchPlan.CreateAsync(game, Runtime, "Steve", root,
            options: new LaunchOptions(Memory: 4096, Fullscreen: true));
        Assert.Equal(game.Folder, start.WorkingDirectory);
        Assert.Contains("-Xmx4096M", start.ArgumentList);
        Assert.Contains("--fullscreen", start.ArgumentList);
        Assert.Contains("--demo", start.ArgumentList);
        Assert.Contains("--disableMultiplayer", start.ArgumentList);
        await Assert.ThrowsAsync<IOException>(() => LaunchPlan.CreateAsync(game, Runtime, "Steve", root, options: new LaunchOptions(World: "Demo_World")));
        await Assert.ThrowsAsync<IOException>(() => LaunchPlan.CreateAsync(game, Runtime, "Steve", root, options: new LaunchOptions(Server: "localhost")));
    }

    [Fact]
    public async Task SnapshotRestoresAsIndependentVersion()
    {
        var game = Read();
        var archive = await LibraryFiles.Backup(game.Folder, root, default);
        await GameFiles.RestoreCopy(game, archive, "Restored", default);
        var other = new InstanceService().Scan(root, default).Single(i => i.Id == "Restored");
        Assert.Null(other.Problem);
        Assert.Equal(Id, other.Version);
        Assert.True(File.Exists(Path.Combine(other.Folder, "Restored.jar")));
        await Assert.ThrowsAsync<IOException>(() => GameFiles.RestoreCopy(game, archive, Id, default));
    }

    [Fact]
    public async Task CloneHonorsCancellationAndDoesNotReplaceExistingInstances()
    {
        var game = Read();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => LibraryFiles.Clone(game, "Copy", new CancellationToken(true)));
        Assert.Single(new InstanceService().Scan(root, default));
        await LibraryFiles.Clone(game, "Copy", default);
        await Assert.ThrowsAsync<IOException>(() => LibraryFiles.Clone(game, "Copy", default));
        Assert.Equal(2, new InstanceService().Scan(root, default).Count);
    }

    [Fact]
    public void RebindPreservesOtherSettingsAndRejectsStaleChanges()
    {
        var game = Read();
        const string settings = "version:3465\r\nkey_key.jump:key.keyboard.space\r\nkey_key.sneak:key.keyboard.left.shift\r\n";
        Write("options.txt", settings);
        var keys = GameFiles.Bindings(game);
        Assert.Equal("key.keyboard.space", keys["key.jump"]);
        GameFiles.Rebind(game, "key.jump", keys["key.jump"], "key.keyboard.j");
        Assert.Equal(settings.Replace("keyboard.space", "keyboard.j"), File.ReadAllText(Path.Combine(root, "options.txt")));
        Assert.Equal(settings, File.ReadAllText(Path.Combine(root, "options.txt.pcllf-backup")));
        Assert.Throws<IOException>(() => GameFiles.Rebind(game, "key.jump", keys["key.jump"], "key.keyboard.a"));
        Assert.Throws<IOException>(() => GameFiles.Rebind(game, "key.jump", "key.keyboard.j", "key.keyboard.a\nother:1"));
    }

    [Fact]
    public async Task IncompleteOrIncompatibleInstanceIsNotStarted()
    {
        var instance = Read();
        await Assert.ThrowsAsync<InvalidDataException>(() => LaunchPlan.CreateAsync(instance, Runtime with { Major = 21 }, "Steve", root));
        await Assert.ThrowsAsync<InvalidDataException>(() => LaunchPlan.CreateAsync(instance, Runtime, "", root));
        File.Delete(Path.Combine(root, "versions/1.20.1/1.20.1.jar"));
        await Assert.ThrowsAsync<FileNotFoundException>(() => LaunchPlan.CreateAsync(instance, Runtime, "Steve", root));
    }

    [Fact]
    public async Task CancellationAndMissingDemoFlag()
    {
        var instance = Read();
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            LaunchPlan.CreateAsync(instance, Runtime, "Steve", root, new CancellationToken(true)));
        Write("versions/1.20.1/1.20.1.json", Manifest.Replace("is_demo_user", "unavailable"));
        Assert.Contains("--demo", (await LaunchPlan.CreateAsync(Read(), Runtime, "Steve", root)).ArgumentList);
    }

    [Fact]
    public async Task WrongFileSizeFailsBeforeLaunch()
    {
        Write("versions/1.20.1/1.20.1.json", Manifest.Replace("\"path\":", "\"size\":123,\"path\":"));
        await Assert.ThrowsAsync<InvalidDataException>(() => LaunchPlan.CreateAsync(Read(), Runtime, "Steve", root));
    }

    [Theory]
    [InlineData("libraries/test/runtime.jar")]
    [InlineData("versions/1.20.1/1.20.1.jar")]
    [InlineData("assets/indexes/5.json")]
    public async Task CorruptFileWithSameSizeIsRejectedByBothHosts(string relative)
    {
        Write("libraries/test/runtime.jar");
        var path = Path.Combine(root, relative);
        var contents = File.ReadAllBytes(path);
        var sha1 = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(contents)).ToLowerInvariant();
        var json = JObject.Parse(Manifest);
        var meta = new JObject { ["sha1"] = sha1, ["size"] = contents.Length };
        if (relative.StartsWith("libraries/"))
        {
            meta["path"] = "test/runtime.jar";
            json["libraries"]![0]!["downloads"]!["artifact"] = meta;
        }
        else if (relative.StartsWith("versions/")) json["downloads"] = new JObject { ["client"] = meta };
        else { meta["id"] = "5"; json["assetIndex"] = meta; }
        Write("versions/1.20.1/1.20.1.json", json.ToString());
        var game = Read();
        var java = Runtime with { Arch = DesktopTarget.Current.JavaArch };
        await LaunchPlan.CreateAsync(game, java, "Steve", root);
        contents[0] ^= 1;
        File.WriteAllBytes(path, contents);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            InstalledGameService.VerifyFileAsync(path, contents.Length, sha1, default));
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            LaunchPlan.CreateAsync(game, java, "Steve", root));
        Assert.Contains(Path.GetFullPath(path), error.Message);
    }

    [Fact]
    public void CatalogScanSkipsPendingInstallsAndDoesNotWriteGameFiles()
    {
        Write("versions/unfinished/unfinished.json", Manifest);
        Write("versions/unfinished/.pclignore", "");
        Write("PCL.ini", "Version:1.20.1\n");
        string[] Files() => Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal).Select(path => path + ":" + File.GetLastWriteTimeUtc(path).Ticks).ToArray();
        var before = Files();
        var service = new InstanceService();
        var entries = service.Scan(root, default);
        Assert.Equal(Id, Assert.Single(entries).Id);
        Assert.Throws<OperationCanceledException>(() => service.Scan(root, new CancellationToken(true)));
        Assert.Equal(before, Files());
    }

    [Fact]
    public void CatalogPrefersDesktopSelectionAndOnlySeedsNewSettings()
    {
        var local = new Instance(root, "Local", Id, null);
        var chosen = new Instance(root, "Core", Id, null) { SelectedByCore = true, StarredByCore = true };
        var hidden = new Instance(root, "Hidden", Id, null) { HiddenByCore = true };
        Instance[] list = [hidden, local, chosen];
        Assert.Same(chosen, InstanceService.InitialSelection(list, null));
        Assert.Same(local, InstanceService.InitialSelection(list, "Local"));
        Assert.Same(local, InstanceService.InitialSelection([hidden, local], null));
        Assert.Null(InstanceService.InitialSelection([hidden], null));
        var data = new WorkspaceData();
        Assert.True(data.For(chosen).Pinned);
        Assert.True(data.For(hidden).Hidden);
        data.For(chosen).Pinned = false;
        Assert.False(data.For(chosen).Pinned);
    }

    [Fact]
    public void DesktopPreservesTheOrderAndCandidateOfTheUpstreamReader()
    {
        Write("versions/Backup/Backup.json", Manifest);
        Write("versions/Backup/Backup.jar");
        Write("versions/broken/broken.json", "{");
        Write("PCL.ini", "Version:Backup\n");
        var reference = PCLCS.Applications.InstanceCatalogService.Scan(root);
        var desktop = new InstanceService().Scan(root, default);
        Assert.Equal(3, desktop.Count);
        Assert.Equal(reference.Instances.Select(e => e.Id), desktop.Select(e => e.Folder));
        Assert.Equal(reference.Instances.Select(e => e.Starred), desktop.Select(e => e.StarredByCore));
        Assert.Equal(reference.SelectedId, Assert.Single(desktop, e => e.SelectedByCore).Folder);
        Assert.Equal("Backup", InstanceService.InitialSelection(desktop, null)?.Id);
    }

    [Fact]
    public void CatalogExposesOnlyLocalLogoMetadataToDesktopAndBoundsThePayload()
    {
        Write("versions/1.20.1/PCL/Setup.ini", "Logo:PCL\\Logo.png\nLogoCustom:True\n");
        var entry = Assert.Single(InstanceCatalogService.Scan(root).Instances);
        Assert.Equal(@"PCL\Logo.png", entry.Logo);
        Assert.DoesNotContain("Logo", System.Text.Json.JsonSerializer.Serialize(entry));
        Assert.Equal(entry.Logo, Read().Logo);
        Assert.Null(InstanceCatalogService.ReadLocalLogo(entry.Id));
        Write("versions/1.20.1/PCL/Logo.png", "abc");
        Assert.Equal("abc"u8.ToArray(), InstanceCatalogService.ReadLocalLogo(entry.Id));
        using (var output = File.OpenWrite(Path.Combine(entry.Id, "PCL", "Logo.png")))
            output.SetLength(LauncherContentDownload.ImageBytes + 1);
        Assert.Null(InstanceCatalogService.ReadLocalLogo(entry.Id));
        Assert.Throws<OperationCanceledException>(() => InstanceCatalogService.ReadLocalLogo(entry.Id, new(true)));
    }

    [Fact]
    public void BrokenAndInheritedVersionsDoNotBlockScan()
    {
        Write("versions/broken/broken.json", "{");
        Write("versions/mod/mod.json", Manifest.Replace("\"id\":", "\"inheritsFrom\":\"1.20.1\",\"id\":"));
        var result = new InstanceService().Scan(root, default);
        Assert.Equal(3, result.Count);
        // Core can order a valid inherited instance before vanilla even though
        // this preview's launch plan cannot start that inherited instance yet.
        var vanilla = Assert.Single(result, i => i.Problem == null);
        Assert.Equal(Id, vanilla.Id);
        Assert.Equal(new[] { "broken", "mod" }, result.Where(i => i.Problem != null).Select(i => i.Id).Order());
        Assert.Same(vanilla, InstanceService.InitialSelection(result, null));
    }

    [Theory]
    [InlineData("a/natives-linux.jar", "../unsafe.jar")]
    [InlineData("a/natives-linux.jar", "/tmp/unsafe.jar")]
    [InlineData("${game_directory}", "${undefined}")]
    [InlineData("-Djava.library.path=", "-javaagent:")]
    public async Task InvalidMetadataIsRejected(string from, string to)
    {
        Write("versions/1.20.1/1.20.1.json", Manifest.Replace(from, to));
        await Assert.ThrowsAsync<InvalidDataException>(() => LaunchPlan.CreateAsync(Read(), Runtime, "Steve", root));
    }

    [Theory]
    [InlineData("17.0.11", "amd64", 17, true)]
    [InlineData("17.0.2", "aarch64", 17, false)]
    [InlineData("1.8.0_442", "amd64", 8, false)]
    [InlineData("21", "amd64", 21, false)]
    public void JavaMetadata(string version, string arch, int major, bool compatible)
    {
        var java = JavaDiscovery.FromInstallation(new("/bin/java", new Version(major, 0), arch, null),
            [$"JAVA_VERSION=\"{version}\""]);
        Assert.Equal(version, java.Version);
        Assert.Equal(major, java.Major);
        Assert.Equal(compatible, java.Supports(17, Linux));
    }

    [Fact]
    public void LastMatchingRuleWins()
    {
        var rules = JArray.Parse("""[{"action":"allow"},{"action":"disallow","os":{"name":"linux"}}]""");
        Assert.False(LaunchPlan.Allowed(rules, target: Linux));
        rules.Add(JObject.Parse("""{"action":"allow","os":{"arch":"x86_64"}}"""));
        Assert.True(LaunchPlan.Allowed(rules, target: Linux));
    }

    [Fact]
    public async Task ProbeRealJavaIfConfigured()
    {
        if (Environment.GetEnvironmentVariable("PCLLF_TEST_JAVA") is not { } path) return;
        Assert.True((await new JavaDiscovery().ProbeAsync(path, default)).Compatible);
    }
}

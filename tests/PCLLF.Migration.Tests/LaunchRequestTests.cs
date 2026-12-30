// SPDX-License-Identifier: MPL-2.0
using PCLCS;
using PCLCS.Applications;

internal static class LaunchRequestTests {
    internal static IEnumerable<(string Name, Action Run)> Cases() {
        yield return ("bound launch freezes paths, arguments and pixels across selection and directory replacement", Capture);
        yield return ("a launch reservation rejects a request captured from another catalog even for the same version name", MixedRoots);
        yield return ("ordinary launch settings survive changes through JVM, game arguments and script export", Preferences);
        yield return ("directory aliases share admission and replacement invalidates a pending write", Aliases);
        yield return ("portable Java prefers compatible entries in order and refuses a missing explicit executable", Java);
        yield return ("ordinary Java selection honors Minecraft and loader constraints even without javaVersion", OrdinaryJava);
    }

    private static void Capture() {
        DirectoryInfo root = Directory.CreateTempSubdirectory("lf-target-");
        try {
            var version = root.CreateSubdirectory("版本 A").FullName;
            var game = root.CreateSubdirectory("共享目录").FullName;
            var extra = new List<string> { "--quickPlaySingleplayer", "世界 一" };
            var input = new LaunchRequest(new(version, game), root.FullName, new(AccountProvider.Offline, "local"),
                new JavaPreference(0, null), 2048, LaunchWindow.FromLauncher(1280, 800, 144), extra);
            extra.Clear();
            if (input.Arguments.Count != 2 || input.Window.Pixels(legacyScale: false) != (1280, 756) ||
                input.Window.Pixels(legacyScale: true) != (853, 504)) throw new Exception("Snapshot or DPI rounding changed");
            input.Validate();
            Directory.Move(game, game + ".old");
            Directory.CreateDirectory(game);
            Refuses(input.Validate);
        } finally { root.Delete(true); }
    }
    private static void MixedRoots() {
        DirectoryInfo fixture = Directory.CreateTempSubdirectory("lf-launch-roots-");
        try {
            string first = fixture.CreateSubdirectory("first").FullName;
            string second = fixture.CreateSubdirectory("second").FullName;
            Directory.CreateDirectory(Path.Combine(first, "versions", "same"));
            string version = Directory.CreateDirectory(Path.Combine(second, "versions", "same")).FullName;
            string external = fixture.CreateSubdirectory("separate game").FullName;
            var target = new LaunchLocation(version, external);
            var session = new LauncherSession();
            var launch = session.TryBeginLaunch(target)!;
            LaunchRequest Request(string folder) => new(target, folder, new(AccountProvider.Offline, "local"),
                new(0, null), 2048, new(854, 480), []);
            try {
                Refuses(() => launch.Capture(Request(first)));
                if (launch.Request != null) throw new Exception("A foreign catalog populated the active request.");
                launch.Capture(Request(second + Path.DirectorySeparatorChar));
                launch.Request!.Validate(target);
            } finally { launch.EndLaunch(); }
            if (session.Instances.IsAnyLocked || session.Launching != null) throw new Exception("Launch left a reservation.");
        } finally { fixture.Delete(true); }
    }

    private sealed class Instance(string path)
        : LegacyMcInstance<Instance, DayOfWeek, DayOfWeek>(path, new LegacyMinecraftInstanceHost<Instance> {
            HasSaved = (_, _) => true, ReadBoolean = (_, _) => true
        });

    private sealed class Options : ILegacyLaunchOptions<Instance> {
        public Instance Instance { get; set; } = null!;
        public string ServerIp { get; set; } = "";
        public string SaveBatch { get; set; } = null!;
        public List<string> ExtraGameArgs { get; } = [];
        public string QuickPlayWorld { get; set; } = null!;
        public PersonalOptionsSessionData PersonalOptions { get; set; } = null!;
        public QuickPlaySessionData QuickPlay { get; set; } = null!;
        public string EnvironmentPoint { get; set; } = "";
    }

    private static void Preferences() {
        var root = Directory.CreateTempSubdirectory("lf-launch-preferences-");
        try {
            var folder = root.CreateSubdirectory(Path.Combine("versions", "fixture")).FullName;
            const string json = """{"arguments":{"jvm":[],"game":[]}}""";
            var instance = new Instance(folder) {
                JsonText = json, JsonObject = Newtonsoft.Json.Linq.JObject.Parse(json),
                Version = new McVersion("1.20.1")
            };
            var options = new Options { Instance = instance, SaveBatch = Path.Combine(root.FullName, "export.cmd") };
            options.ExtraGameArgs.Add("--initial");
            var session = new LauncherSession();
            var target = new LaunchLocation(folder, folder);
            var java = new PCLCS.Java(root.FullName, new Version(21, 0, 1)) { NativeEncodingName = "utf-8" };
            var encoding = System.Text.Encoding.UTF8;
            bool changed = false, exported = false, canceled = false;
            int reads = 0;
            var engine = new LegacyLaunchEngine<Instance, DayOfWeek, DayOfWeek, Options,
                ILegacyLaunchLoginData, ILegacyLaunchServerData, ILegacyLaunchMicrosoftData, ILegacyLaunchOfflineData, object>(new() {
                Options = () => options, SelectedInstance = () => instance, SelectedJava = () => java,
                SelectedFolder = () => root.FullName, LaunchLifetime = () => session.Launching,
                Dpi = () => 96, RamGb = _ => 2, AvailablePhysicalMemory = () => 8192, IsGbkEncoding = () => false,
                ReadString = (key, _) => changed ? throw new Exception("Read a late option: " + key) : key switch {
                    "VersionAdvanceJvm" => "-Dfixture=first", "LaunchAdvanceJvm" => "-Dfixture=wrong",
                    "LaunchAdvanceGame" => "--launch-source original",
                    "LaunchAdvanceRun" => "echo first-command {setup:Example}", "VersionAdvanceRun" => "echo second-command {setup:Example}",
                    _ => ""
                },
                ReadSafeArgumentSetting = (key, owner) => {
                    if (changed || key != "Example" || owner != instance) throw new Exception("An unbound setting was queried.");
                    reads++;
                    return "early-value";
                },
                ReplaceLaunchArgument = (text, _, _, _, values) => text.Replace("{setup:Example}", values["Example"]),
                ReadInteger = (key, _) => changed ? throw new Exception("Read a late option: " + key) :
                    key == "VersionAdvanceGC" ? 3 : 0,
                ReadBoolean = (key, _) => changed ? throw new Exception("Read a late option: " + key) :
                    key is "LaunchAdvanceDisableJLW" or "VersionAdvanceDisableLUA" or "LaunchAdvanceRunWait",
                LoginLoader = () => new() { ReadOutput = () => new LegacyLaunchLoginResult { Type = "Legacy" } },
                PrepareQuickPlay = (_, _, _, _) => null!, ArgumentReplace = (value, _) => value,
                Encoding = () => encoding, StoreEncoding = value => encoding = value, Arguments = () => "--test",
                Debug = () => false, FilterAccessToken = (value, _) => value, FilterUserName = (value, _) => value,
                StoreCanceledHint = _ => { }, OpenExplorer = path => exported = path == Path.Combine(root.FullName, "export.cmd"),
                StartProcess = _ => throw new Exception("Script export tried to run a command.")
            });
            var launch = session.TryBeginLaunch(target)!;
            try {
                var foreign = new LaunchLocation(Path.Combine(root.FullName, "versions", "other"), folder);
                Refuses(() => engine.CaptureOrdinaryRequest(instance, options, foreign,
                    new(AccountProvider.Offline, "fixture"), new(0, null), null));
                var request = engine.CaptureOrdinaryRequest(instance, options, target,
                    new(AccountProvider.Offline, "fixture"), new(0, null), null);
                if (request.Ordinary is not { GlobalCommand.Wait: true, InstanceCommand.Wait: false } ||
                    request.Java.GarbageCollector != 2 || request.Window.Mode != 0 ||
                    Newtonsoft.Json.JsonConvert.SerializeObject(request).Contains("first-command") ||
                    System.Text.Json.JsonSerializer.Serialize(request).Contains("second-command") ||
                    Newtonsoft.Json.JsonConvert.SerializeObject(request).Contains("early-value") ||
                    System.Text.Json.JsonSerializer.Serialize(request).Contains("early-value"))
                    throw new Exception("Launch settings changed priority or exposed user commands.");
                launch.Capture(request);
                changed = true;
                options.SaveBatch = Path.Combine(root.FullName, "late.cmd");
                options.ExtraGameArgs.Clear();
                options.ExtraGameArgs.AddRange(["--late", "--demo"]);
                var jvm = engine.McLaunchArgumentsJVM();
                var game = engine.McLaunchArgumentsGame();
                if (!jvm.Contains("-Dfixture=first") || jvm.Contains("-Dfixture=wrong") || !jvm.Contains("-XX:+UseG1GC") ||
                    !jvm.Contains("-Xmx2048m") || !game.Contains("--fullscreen") || !game.Contains("original") ||
                    !game.Contains("--initial") || game.Contains("--late") || game.Count(value => value == "--demo") != 1)
                    throw new Exception("The admitted launch did not keep its JVM, GC or game arguments.");
                engine.McLaunchCustom(new() { CancelParent = () => canceled = true });
                var script = File.ReadAllText(request.SaveBatch!);
                if (!canceled || !exported || reads != 1 || !script.Contains("echo first-command early-value") ||
                    !script.Contains("echo second-command early-value"))
                    throw new Exception("Script export used another launch's commands.");
                Directory.Move(folder, folder + "-old");
                Directory.CreateDirectory(folder);
                File.Delete(request.SaveBatch!);
                Refuses(() => engine.McLaunchCustom(new()));
                if (File.Exists(request.SaveBatch)) throw new Exception("Script published for a replaced instance.");
            } finally { launch.EndLaunch(); }
        } finally { root.Delete(true); }
    }

    private static void Aliases() {
        DirectoryInfo root = Directory.CreateTempSubdirectory("lf-alias-");
        try {
            string first = root.CreateSubdirectory("1").FullName;
            string second = root.CreateSubdirectory("2").FullName;
            string alias = Path.Combine(root.FullName, "alias");
            if (OperatingSystem.IsWindows()) {
                // A real directory replacement is also checked without link privileges.
                var identity = DirectoryBinding.Capture(first);
                Directory.Move(first, alias);
                Directory.Move(second, first);
                Refuses(identity.Validate);
                return;
            }
            Directory.CreateSymbolicLink(alias, first);
            var bound = DirectoryBinding.Capture(alias);
            var session = new LauncherSession();
            using var lease = session.Instances.TryReserve(PCLCS.InstanceOperation.Restore, alias);
            if (lease == null || !session.Instances.IsLocked(first)) throw new Exception("Directory alias bypassed admission.");
            Directory.Delete(alias);
            Directory.CreateSymbolicLink(alias, second);
            Refuses(bound.Validate);
        } finally { root.Delete(true); }
    }
    private static void Refuses(Action run) {
        try { run(); } catch (IOException) { return; }
        throw new Exception("Directory changed without invalidating the request.");
    }
    private static void Java() {
        var first = new JavaInstallation("first", new(17, 0, 10), "x64", "HotSpot");
        var next = new JavaInstallation("next", new(21, 0, 2), "ARM64", "HotSpot");
        if (JavaCatalog.Select([first, next], new(0, null), 17) != first ||
            JavaCatalog.Select([first, next], new(0, null), 21) != next ||
            JavaCatalog.Select([first, next], new(3, "missing"), 17) != null)
            throw new Exception("Java preference did not honor order or explicit choice.");
    }

    private static void OrdinaryJava() {
        var java8 = new JavaInstallation("java8", new(8, 0, 491), "x64", "HotSpot");
        var java17 = new JavaInstallation("java17", new(17, 0, 12), "x64", "HotSpot");
        var java21 = new JavaInstallation("java21", new(21, 0, 3), "x64", "HotSpot");
        var java25 = new JavaInstallation("java25", new(25, 0, 1), "x64", "HotSpot");
        var automatic = new JavaPreference(0, null);
        var metadata = JObject.Parse("""{"clientVersion":"1.20.1","releaseTime":"2023-06-12T13:25:51Z"}""");
        var version = new McVersion("fixture", metadata);
        JavaInstallation? Select(JavaPreference preference, params JavaInstallation[] candidates) =>
            JavaCatalog.SelectForInstance(candidates, preference, version, metadata);
        if (Select(automatic, java8, java17, java21) != java17 ||
            Select(new(3, java8.Executable), java8, java17) != null)
            throw new Exception("Missing javaVersion bypassed the 1.20.1 Java 17 floor or replaced an explicit choice.");
        metadata["javaVersion"] = new JObject { ["majorVersion"] = 21 };
        if (Select(automatic, java17, java21) != java21)
            throw new Exception("The manifest's higher Java minimum was ignored.");
        var openJ9 = java21 with { VirtualMachine = "OpenJ9", Executable = "j9" };
        if (Select(automatic, openJ9, java21) != java21 ||
            Select(new(3, openJ9.Executable), openJ9, java21) != openJ9)
            throw new Exception("Automatic VM ranking displaced a compatible explicit selection.");
        if (JavaCatalog.SelectForInstance([java21, java25], automatic, new McVersion("26.1"), new JObject(),
            new JObject { ["java_version"] = 25 }) != java25)
            throw new Exception("Java metadata from the client JAR did not fill a missing javaVersion.");
        metadata = JObject.Parse("""{"clientVersion":"1.12.2","libraries":[{"name":"net.minecraftforge:forge:1.12.2-14.23.5.2860"}]}""");
        version = new McVersion("fixture", metadata);
        if (Select(automatic, java21, java8) != java8 || Select(new(3, java21.Executable), java21, java8) != null)
            throw new Exception("Legacy Forge accepted an incompatible JVM or silently replaced an explicit choice.");
        metadata = new JObject();
        version = new McVersion("1.20.5");
        version.ModLoaderVersions[ModLoaders.Fabric] = "0.16.2";
        if (Select(automatic, java17, java25, java21) != java21 || Select(automatic, java17, java25) != null)
            throw new Exception("Fabric and Minecraft Java bounds were not applied together.");
        if (JavaCatalog.SelectForInstance([java21, java25], automatic, version, metadata,
            new JObject { ["java_version"] = 25 }) != null)
            throw new Exception("A loader upper bound must not erase a conflicting client JAR minimum.");
    }
}

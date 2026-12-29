// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PCLLF.Mac;

// Compile the same installer, path checks and launch preflight as the app.
// The test host has no network transport and uses a freshly created temporary root.
internal static partial class Host {
    private static readonly Fixture Server = new();
    private static readonly HttpClient Net = new(Server);
    private static void Report(string title, double fraction) { }

    private sealed partial class Fixture : HttpMessageHandler {
        private const string Client = "https://piston-data.mojang.com/client.jar";
        private readonly Dictionary<string, byte[]> data = [];
        internal CancellationTokenSource? CancelClient;
        internal Action? DuringClient;
        internal bool CorruptClient;
        internal int AssetRequests, LoaderLookups;

        private static string Digest(byte[] value) => Convert.ToHexStringLower(SHA1.HashData(value));
        private object Add(string url, string text) {
            byte[] bytes = data[url] = Encoding.UTF8.GetBytes(text);
            return new { url, sha1 = Digest(bytes), size = bytes.Length };
        }

        internal Fixture() {
            string hash = Digest("one"u8.ToArray());
            Add($"https://resources.download.minecraft.net/{hash[..2]}/{hash}", "one");
            var asset = new { hash, size = 3 };
            var index = JObject.FromObject(Add("https://piston-meta.mojang.com/index.json",
                JsonConvert.SerializeObject(new { objects = new { first = asset, second = asset } })));
            index["id"] = "17";
            string path = "org/lwjgl/lwjgl/3.3/lwjgl-3.3-natives-macos-arm64.jar";
            var native = JObject.FromObject(Add("https://libraries.minecraft.net/" + path, "native"));
            native["path"] = path;
            static object Feature(string name, params string[] value) => new {
                rules = new[] { new { action = "allow", features = new Dictionary<string, bool> { [name] = true } } }, value
            };
            string profile = JsonConvert.SerializeObject(new {
                id = "1.21.1", mainClass = VanillaMain, assetIndex = index,
                arguments = new {
                    game = new object[] {
                        "--username", "${auth_player_name}", "--version", "${version_name}",
                        "--gameDir", "${game_directory}", "--assetsDir", "${assets_root}",
                        "--assetIndex", "${assets_index_name}", "--uuid", "${auth_uuid}",
                        "--accessToken", "${auth_access_token}", "--clientId", "${clientid}",
                        "--xuid", "${auth_xuid}", "--userType", "${user_type}", "--versionType", "${version_type}",
                        Feature("is_demo_user", "--demo"),
                        Feature("has_custom_resolution", "--width", "${resolution_width}", "--height", "${resolution_height}"),
                        Feature("has_quick_plays_support", "--quickPlayPath", "${quickPlayPath}"),
                        Feature("is_quick_play_multiplayer", "--quickPlayMultiplayer", "${quickPlayMultiplayer}"),
                        Feature("is_quick_play_singleplayer", "--quickPlaySingleplayer", "${quickPlaySingleplayer}")
                    },
                    jvm = new object[] {
                        new { rules = new[] { new { action = "allow", os = new { name = "osx" } } }, value = "-XstartOnFirstThread" },
                        new { rules = new[] { new { action = "allow", os = new { name = "windows" } } }, value = "-Dos.name=Windows 10" },
                        "-Djava.library.path=${natives_directory}", "-cp", "${classpath}"
                    }
                },
                downloads = new { client = Add(Client, "client") },
                libraries = new object[] {
                    new { name = "org.lwjgl:lwjgl:3.3:natives-macos-arm64", downloads = new { artifact = native } },
                    new { name = "org.lwjgl:lwjgl:3.3:natives-macos" }
                }
            });
            var entry = JObject.FromObject(Add("https://piston-meta.mojang.com/version.json", profile));
            entry["id"] = "1.21.1";
            entry["type"] = "release";
            entry["releaseTime"] = "2024-08-08T12:24:45+00:00";
            Add(VersionManifest, new JObject { ["versions"] = new JArray(entry) }.ToString());
            Add(FabricMeta + "1.21.1?limit=20", """[{"loader":{"version":"0.20.1","stable":true}}]""");
            Add(FabricMeta + "1.21.1/0.20.1/profile/json", JsonConvert.SerializeObject(new {
                inheritsFrom = "1.21.1", mainClass = FabricMain,
                arguments = new { jvm = new[] { "-DFabricMcEmu=net.minecraft.client.main.Main" } },
                libraries = new[] { new { name = "net.fabricmc:fabric-loader:0.20.1" } }
            }));
            string loader = "https://maven.fabricmc.net/net/fabricmc/fabric-loader/0.20.1/fabric-loader-0.20.1.jar";
            Add(loader, "loader");
            Add(loader + ".sha1", Digest(data[loader]));
        }

        internal object RuntimeFile(byte[] bytes) {
            string sha1 = Digest(bytes), url = $"https://piston-data.mojang.com/v1/objects/{sha1}/file";
            data[url] = bytes;
            return new { raw = new { sha1, url, size = bytes.Length } };
        }

        internal void SetRuntime(JObject entries) {
            string json = JsonConvert.SerializeObject(new { files = entries });
            string hash = Digest(Encoding.UTF8.GetBytes(json));
            var manifest = Add($"https://piston-meta.mojang.com/v1/packages/{hash}/manifest.json", json);
            var component = new { manifest, version = new { name = "21.0.1" } };
            var platform = new JObject { ["java-runtime-delta"] = new JArray(JObject.FromObject(component)) };
            Add(RuntimeIndex, new JObject { ["mac-os-arm64"] = platform }.ToString());
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) {
            string url = request.RequestUri!.AbsoluteUri;
            if (Override?.Invoke(url,token) is {} requestOverride) return requestOverride;
            if (url == Client) { DuringClient?.Invoke(); CancelClient?.Cancel(); }
            token.ThrowIfCancellationRequested();
            if (request.RequestUri.Host == "resources.download.minecraft.net") Interlocked.Increment(ref AssetRequests);
            if (request.RequestUri.Host == "meta.fabricmc.net" && request.RequestUri.Query.Length > 0)
                Interlocked.Increment(ref LoaderLookups);
            byte[] bytes = url == Client && CorruptClient ? "broken"u8.ToArray() : data[url];
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
        }
    }

    private static void Require(bool ok, string reason) {
        if (!ok) throw new InvalidOperationException(reason);
    }

    private static async Task Reject<T>(Func<Task> action) where T : Exception {
        try { await action(); } catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private static async Task<string> CheckRuntimeLinks(string root) {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
        const string home = "jre.bundle/Contents/Home";
        var entries = new JObject();
        foreach (string path in new[] { "jre.bundle", "jre.bundle/Contents", home, home + "/bin" })
            entries[path] = new JObject { ["type"] = "directory" };
        // Minimal ARM64 Mach-O header for ReadJava's non-executing probe.
        var header = new byte[32];
        new byte[] { 0xcf, 0xfa, 0xed, 0xfe, 12, 0, 0, 1, 0, 0, 0, 0, 2 }.CopyTo(header, 0);
        entries[RuntimeJava] = JObject.FromObject(new { type = "file", executable = true, downloads = Server.RuntimeFile(header) });
        var release = Server.RuntimeFile("JAVA_VERSION=\"21.0.1\"\nOS_ARCH=\"aarch64\""u8.ToArray());
        entries[home + "/release"] = JObject.FromObject(new { type = "file", downloads = release });
        var link = new JObject { ["type"] = "link", ["target"] = "../release" };
        entries[home + "/bin/link"] = link;
        Server.SetRuntime(entries);
        string basePath = Directory.CreateDirectory(Under(root, "运行环境 Java")).FullName;
        var input = new JObject { ["root"] = basePath, ["major"] = 21 };
        async Task<string> Load() => JObject.FromObject(await InstallRuntime(input, default)).Value<string>("path")!;
        string java = await Load();
        string bin = Path.GetDirectoryName(java)!;
        string alias = Path.Combine(bin, "link");
        Require(new FileInfo(alias).LinkTarget == "../release" && File.ReadAllText(alias).Contains("21.0.1"),
            "Relative Java link broke during publication.");
        var mode = File.GetUnixFileMode(java);
        Require(mode.HasFlag(UnixFileMode.UserExecute), "Missing owner execute permission.");
        File.WriteAllText(Path.Combine(bin, ".DS_Store"), "Finder");
        Require(await Load() == java, "Finder metadata invalidated runtime.");
        File.SetUnixFileMode(java, mode & ~UnixFileMode.UserExecute);
        string repaired = await Load();
        Require(repaired != java && File.Exists(java) && File.GetUnixFileMode(repaired).HasFlag(UnixFileMode.UserExecute),
            "An unusable JRE was reused or overwritten.");
        link["target"] = "../../../../../escape";
        await Reject<InvalidDataException>(() => Task.FromResult(ReadRuntimePlan(root, entries)));
        return repaired;
    }

    // The fixture JRE is inspected but never executed.
    private static async Task CheckLaunchPlan(string root, string java, string id, bool fabric, bool demo) {
        string scratch = Directory.CreateDirectory(Under(root, $"临时目录 {id} {demo}")).FullName;
        string folder = Under(root, "versions", id);
        const string address = "[::1]:25565";
        var request = new JObject {
            ["root"] = root, ["id"] = id, ["scratch"] = scratch, ["java"] = java,
            ["player"] = "Player", ["uuid"] = Guid.Empty.ToString("N"), ["demo"] = true,
            ["server"] = address, ["width"] = 1440, ["height"] = 900
        };
        await Reject<IOException>(() => Task.FromResult(Launch(request)));
        if (!demo) {
            request["demo"] = false;
            request["uuid"] = Guid.NewGuid().ToString("N");
            request["multiplayer"] = true;
            request["chat"] = true;
        } else {
            request.Remove("server");
        }
        var plan = JObject.FromObject(Launch(request));
        Require(plan.Value<string>("java") == java && plan.Value<string>("workingDirectory") == folder &&
            plan.Value<string>("scratch") == scratch, "Wrong JVM or game directory.");
        var args = plan["arguments"]!.ToObject<string[]>()!;
        string Value(string flag) => args[args.Select((arg, i) => (arg, i)).Single(x => x.arg == flag).i + 1];
        string[] jars = Value("-cp").Split(':');
        Require(jars[^1] == Under(folder, id + ".jar") && jars.All(File.Exists) &&
            jars.Any(path => path.EndsWith("natives-macos-arm64.jar")) &&
            jars.Any(path => path.EndsWith("fabric-loader-0.20.1.jar")) == fabric, "Wrong macOS classpath.");
        Require(args.Count(arg => arg == "-XstartOnFirstThread") == 1 && args.Contains("-Djava.library.path=" + scratch) &&
            args.Contains(fabric ? FabricMain : VanillaMain) && args.Contains("-DFabricMcEmu=" + VanillaMain) == fabric,
            "Wrong macOS launch entry point or JVM options.");
        Require(Value("--gameDir") == folder && Value("--assetsDir") == Under(root, "assets") && Value("--assetIndex") == "17" &&
            Value("--accessToken") == AccessPlaceholder && Value("--width") == "1440" && Value("--height") == "900",
            "Game argument substitution failed.");
        Require(args.Count(arg => arg == "--demo") == (demo ? 1 : 0) &&
            args.Contains("--disableMultiplayer") == demo && args.Contains("--disableChat") == demo &&
            (demo ? !args.Any(arg => arg.StartsWith("--quickPlay"))
                  : Value("--quickPlayMultiplayer") == address && Value("--quickPlayPath") == Under(scratch, "quickPlay.json")),
            "Incorrect account or Quick Play flags.");
        Console.WriteLine($"Launch plan passed ({id}, {(demo ? "demo" : "Quick Play")}).");
    }

    private static async Task CheckPublication(string root, JObject request) {
        string versions = Under(root, "versions");
        string occupied = Under(versions, "并发实例");
        Server.DuringClient = () => {
            string stage = Directory.EnumerateDirectories(versions, ".pcl-install-*").Single();
            Require(Directory.EnumerateFiles(stage, "*.part").Any(), "Client was not staged on its destination volume.");
            Directory.CreateDirectory(occupied);
        };
        request["name"] = "并发实例";
        await Reject<IOException>(() => Install(request, default));
        Server.DuringClient = null;
        Require(!Directory.EnumerateFileSystemEntries(occupied).Any(), "Concurrent directory overwritten.");

        var unrelated = Directory.CreateTempSubdirectory("pcl-publish-source-");
        try {
            await Reject<IOException>(() => Task.Run(() => PublishDirectory(unrelated.FullName, Under(versions, "other"))));
        } finally { unrelated.Delete(); }

        string stage = Directory.CreateDirectory(Under(root, ".stage")).FullName;
        Directory.CreateDirectory(Under(root, "A"));
        string lower = Under(root, "a");
        bool sensitive = !Directory.Exists(lower);
        if (sensitive) PublishDirectory(stage, lower);
        else await Reject<IOException>(() => Task.Run(() => PublishDirectory(stage, lower)));
        Require(Directory.Exists(lower) && Directory.Exists(stage) != sensitive, "Wrong case collision behavior.");
        Directory.CreateDirectory(Under(versions, "Café"));
        request["name"] = "Cafe\u0301";
        if (Directory.Exists(Under(versions, "Cafe\u0301"))) await Reject<IOException>(() => Install(request, default));
        Console.WriteLine($"Directory publication passed (case-sensitive volume: {sensitive}).");
    }

    private static async Task Main(string[] args) {
        // Pass an optional mounted test volume to keep the system temp directory
        // on a separate device. Only the newly allocated child is removed.
        var temp = args.Length == 0 ? Directory.CreateTempSubdirectory("pcl-install-checks-") :
            new DirectoryInfo(Root(new JObject { ["root"] = args.Single() }))
                .CreateSubdirectory("pcl-install-checks-" + Guid.NewGuid().ToString("N"));
        try {
            string gameRoot = temp.CreateSubdirectory("游戏目录 · Minecraft 数据").FullName;
            var request = new JObject { ["root"] = gameRoot, ["id"] = "1.21.1", ["loader"] = "vanilla" };
            string root = Root(request);
            Environment.SetEnvironmentVariable("PCLLF_BACKUP_SUPPORT",Path.Combine(Path.GetDirectoryName(root)!,"backup-settings"));
            BindDirectory(request);
            await CheckLobby();
            await CheckLauncherUpdates(root);
            string java = await CheckRuntimeLinks(root);
            await CheckJavaManager(root,java);
            await CheckToolboxDownload(root);
            await CheckGameCleanup(root);
            var entry = JObject.FromObject(await Catalog(request, default))["versions"]!.Single();
            Require(entry.Value<string>("id") == "1.21.1" && entry.Value<string>("date") == "2024-08-08" &&
                entry.Value<string>("wikiSlug") == "Java版1.21.1", "Catalog contract.");
            foreach (var (version, type, expected) in new (string, string, string?)[] {
                ("23w12a", "snapshot", "23w12a"),
                ("3D Shareware v1.34", "snapshot", "3D_Shareware_v1.34"),
                ("1.14_combat-3", "snapshot", "Java版Combat_Test_3"),
                ("b1.9-pre6", "old_beta", "Java版Beta_1.9_Prerelease_6"),
                ("a1.2.6", "old_alpha", "Java版Alpha_v1.2.6"),
                ("inf-20100618", "old_alpha", "Java版Infdev_20100618"),
                ("c0.30_survival", "old_alpha", "Java版Classic_0.30（生存模式）"),
                ("rd-132211", "old_alpha", "Java版Pre-classic_rd-132211"),
                ("unknown", "old_alpha", null)
            }) {
                var sample = new JObject { ["id"] = version, ["type"] = type, ["releaseTime"] = "2011-01-01T00:00:00Z" };
                Require(CatalogEntry(sample).wikiSlug == expected, "Version wiki mapping: " + version);
            }
            Require(typeof(PCLCS.LegacyServerAddress).Assembly == typeof(PCLCS.McVersion).Assembly,
                "Server address parser must come from the shared core.");
            Console.WriteLine("Shared version wiki mapping and server address parser passed.");
            await CheckTransferPolicy(root);
            await CheckMetrics(request);
            await CheckLaunchPlan(root, java, "1.21.1", fabric: false, demo: true);
            await CheckLaunchPlan(root, java, "1.21.1", fabric: false, demo: false);
            await Reject<IOException>(() => Install(request, default));

            request["name"] = "测试 Fabric";
            request["loader"] = "fabric";
            string id = JObject.FromObject(await Install(request, default)).Value<string>("id")!;
            var profile = ReadProfile(root, id);
            Require(id == "测试 Fabric" && profile.Fabric == "0.20.1",
                "Fabric profile was not merged correctly.");
            JToken ScanFixture(params MacJava[] runtimes) =>
                JObject.FromObject(ScanProfiles(request, runtimes))["instances"]!.Single(i => i.Value<string>("id") == id);
            var missing = ScanFixture();
            Require(!missing.Value<bool>("ready") && missing.Value<bool>("needsJava") && missing.Value<int>("java") == 21,
                "Missing Java was not detected.");
            var ready = ScanFixture(new MacJava(Under(root, "stub/bin/java"), "21.0.1", 21));
            Require(ready.Value<bool>("ready") && !ready.Value<bool>("needsJava") && ready.Value<string>("reason") == "" &&
                ready.Value<string>("version") == "1.21.1" && ready.Value<string>("loader") == "Fabric 0.20.1", "Scan contract.");
            string dir = Under(root, "versions", id);
            File.WriteAllText(Under(dir, id + ".jar"), "broken");
            File.Delete(Under(dir, id + ".json"));
            Require(!ScanFixture().Value<bool>("needsJava"), "Broken metadata misreported as missing Java.");
            File.WriteAllText(Under(dir, "mods/test.jar"), "keep");
            await Repair(new JObject { ["root"] = root, ["id"] = id }, default);
            var files = CheckFiles(root, ReadProfile(root, id), true);
            Require(files.Classpath.Split(Path.PathSeparator).Contains(Under(dir, id + ".jar")),
                "Classpath lost Chinese characters or spaces.");
            Require(File.ReadAllText(Under(dir, "mods/test.jar")) == "keep", "Repair modified user data.");
            await CheckLaunchPlan(root, java, id, fabric: true, demo: true);
            await CheckLaunchPlan(root, java, id, fabric: true, demo: false);
            await CheckLaunchSettings(root, java, id);
            await CheckPersonalTemplate(root);
            await CheckFirstLanguage(root);
            await CheckVersionRelocation(root,java);
            await CheckResourceOperations(root);
            if (Environment.GetEnvironmentVariable("PCLLF_TEST_RELOCATION_VOLUME") is {Length:>0} second)
                await CheckResourceOperations(Root(new JObject {["root"]=second}));
            Require(Server.AssetRequests == 1 && Server.LoaderLookups == 1, "Lost asset reuse or loader pin.");

            await CheckLegacyProfiles(root,java);
            await CheckVersionOptions(root);
            await CheckComponents(root);
            CheckHistoryMove(root);
            await CheckOptiFine(root,java);
            await CheckOptiFabric(root);
            await CheckWorldLaunch(root, java);
            await CheckForge(root, java);
            await CheckModpack(root);
            await CheckPackageFormats(root);
            await CheckPackUpdate(root);
            await CheckPackExport(root);
            await CheckPublication(root, request);
            request["name"] = "../escape";
            await Reject<IOException>(() => Install(request, default));
            request["name"] = "link";
            Directory.CreateSymbolicLink(Under(root, "versions/link"), dir);
            await Reject<IOException>(() => Install(request, default));
            await Reject<InvalidDataException>(() => InstallText("https://piston-data.mojang.com.invalid/file", default));

            request["name"] = "incomplete";
            using var stop = new CancellationTokenSource();
            Server.CancelClient = stop;
            await Reject<OperationCanceledException>(() => Install(request, stop.Token));
            Server.CancelClient = null;
            Server.CorruptClient = true;
            await Reject<InvalidDataException>(() => Install(request, default));
            Require(!Directory.Exists(Under(root, "versions/incomplete")) &&
                !Directory.EnumerateDirectories(Under(root, "versions"), ".pcl-*").Any(), "Failed install was published or leaked.");
            Server.CorruptClient = false;
            request["name"] = "remount";
            Server.DuringClient = () => {
                Directory.Move(root, root + "-old");
                Directory.CreateDirectory(root);
            };
            await Reject<IOException>(() => Install(request, default));
            Require(Directory.Exists(root + "-old") && !Directory.EnumerateFileSystemEntries(root).Any(),
                "An in-flight download wrote to a replacement directory.");
            Console.WriteLine("Offline installation checks passed.");
        } finally { temp.Delete(true); }
    }
}

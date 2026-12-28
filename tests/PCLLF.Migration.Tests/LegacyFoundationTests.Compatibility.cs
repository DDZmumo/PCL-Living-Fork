using System.ComponentModel;
using System.Reflection;
using PCLCS;
using PCLCS.Startup;
using Pack = PCLCS.ModpackInstallEngine<object, object, PCLCS.ResourceVersionModelData, PCLCS.ResourceProjectModelData, PCLCS.InstanceCloneExportChoiceData, PCLCS.MinecraftOptiFineEntryData>;

internal static partial class LegacyFoundationTests {
    private static void DropPaths() {
        string[] paths = [@"D:\" + new string('测', 304) + ".jar", "unreadable", @"D:\a.zip"];
        int finishes = 0;
        var api = new LegacyDragNativeApi {
            Finish = _ => finishes++,
            QueryPoint = (IntPtr _, ref LegacyDropPoint point) => { point.X = 17; return true; },
            QueryFile = (_, index, buffer, capacity) => {
                if (index == uint.MaxValue) return (uint)paths.Length;
                string path = paths[index];
                if (buffer is null) return (uint)path.Length;
                Assert(capacity == path.Length + 1, "incorrect path buffer size");
                if (index == 1) return 0;
                buffer.Append(path);
                return (uint)path.Length;
            }
        };
        string[]? files = null;
        LegacyDropPoint point = default;
        bool Drop() => LegacyWindowDragNative.TryGetDropInfo(0x233, IntPtr.Zero, ref files, ref point, api);
        Assert(Drop() && files!.SequenceEqual([paths[0], paths[2]]) && finishes == 1 && point.X == 17, "drop lost complete paths");
        paths = [];
        Assert(!Drop() && finishes == 2, "empty drop emitted files or leaked its handle");
        api.QueryFile = (_, _, _, _) => throw new IOException();
        Throws<IOException>(() => Drop());
        Assert(finishes == 3, "exception leaked a drop handle");
    }

    private static void CrashOutput(string root) {
        foreach (bool recent in new[] { false, true })
        foreach (bool existing in new[] { false, true })
        foreach (bool associated in new[] { false, true }) {
            string original = Path.Combine(root, existing ? "latest.log" : "gone.log");
            if (existing) File.WriteAllText(original, "original");
            string? opened = null, selected = null;
            var port = new LegacyCrashHost<object, object> {
                RequestTaskTempFolder = () => root + Path.DirectorySeparatorChar, TempPath = () => root,
                NewUuid = () => 123, ShowWindowToTop = () => { }, HasBaseline = _ => true,
                BuildRecentChanges = _ => new(), AppendRecentAnalysis = (s, _) => s, ChangesText = (_, _) => "fixture",
                MessageBox = (_, _, _, _, third, callback) => {
                    if (recent) return third == "查看输出" ? 3 : 2;
                    callback!();
                    return 1;
                },
                StartProcess = path => { opened = path; if (!associated) throw new Win32Exception(1155); },
                OpenExplorer = path => selected = path
            };
            var analyzer = new LegacyCrashAnalyzer<object, object>(port, recent ? new() : null);
            typeof(LegacyCrashAnalyzer<object, object>).GetField("DirectFile", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(analyzer, new KeyValuePair<string, string[]>(original, ["snapshot"]));
            analyzer.Output(false);
            Assert(opened != null && File.Exists(opened) && (opened == original) == existing, "wrong crash output path");
            Assert(File.ReadAllText(opened!) == (existing ? "original" : "snapshot"), "crash text changed");
            Assert(selected == (associated ? null : opened), "Explorer fallback on wrong path");
        }
    }

    private static void SnapshotNames() {
        foreach (var (name, expected) in new[] {
            ("26.1 Snapshot 1", "26.1-snapshot-1"), ("26.1.2 Snapshot-10", "26.1.2-snapshot-10"),
            ("26.1-snapshot-1", "26.1-snapshot-1"), ("24w42a", "24w42a"),
            ("26.1 Snapshot 1 Unobfuscated", "26.1-snapshot-1"),
            ("1.20.1", "1.20.1"), ("Custom Snapshot 3", "Custom Snapshot 3")
        }) {
            var version = new McVersion("fixture", new JObject { ["libraries"] = new JArray() }, new JObject { ["name"] = name });
            Assert(version.Reliable && version.VanillaName == expected, "wrong manifest ID for " + name);
        }
    }

    private enum FolderKind { Default, Renamed, Custom }
    private static void FolderRecovery(string root) {
        string launcher = Directory.CreateDirectory(Path.Combine(root, "launcher")).FullName + "\\";
        string named = launcher + ".minecraft\\", external = root + "\\offline\\.minecraft\\";
        string saved = "Default alias>" + named + "|Offline>" + external;
        int warnings = 0;
        var folders = new List<LegacyMinecraftFolder<FolderKind>>();
        var loader = new LegacyMinecraftFolderLoader<LegacyMinecraftFolder<FolderKind>, FolderKind>(new() {
            BasePath = () => launcher, AppDataPath = () => root + "\\appdata\\", ModpackEnabled = () => false,
            ReadString = _ => saved, ReadBoolean = _ => false, WriteString = (_, value) => saved = value!,
            StoreFolders = list => folders = list, CreateLauncherProfiles = _ => { },
            CheckPermission = path => LegacyBaseOperations.CheckPermissionWithException(path, () => 31),
            Message = (_, _, _) => warnings++, Warn = (_, _) => { }, Error = (error, _) => throw error
        });
        loader.Load();
        Assert(folders.Count == 1 && folders[0].Name == "Default alias" && saved.Contains("Default alias>" + named),
            "lost the local default folder alias");
        Assert(Directory.Exists(Path.Combine(named, "versions")) && !Directory.Exists(external) && warnings == 1,
            "only the missing external folder should warn");
    }

    private static void PackImport() {
        JArray Modules(params string[] names) => new(names.Select(n => new JObject { ["name"] = n }));
        var file = new JObject { ["fileName"] = "a.JAR", ["FileName"] = "wrong.zip" };
        Assert(Pack.CurseForgeDestination(ResourceVersionRules.CurseForgeFileName(file), Modules("example", "pack.mcmeta")) ==
            ("mods", ResourceTypes.Mod), "a JAR must not become a world or resource pack");
        Assert(Pack.CurseForgeDestination("a.zip", Modules("pack.mcmeta")).Type == ResourceTypes.ResourcePack &&
            Pack.CurseForgeDestination("b.zip", Modules("shaders")).Type == ResourceTypes.Shader &&
            Pack.CurseForgeDestination("c.zip", Modules("level.dat")).Type == ResourceTypes.Map &&
            Pack.CurseForgeDestination("d.zip", null).Type == ResourceTypes.Mod, "pack directory routing changed");
        int prompts = 0, answer = 1;
        var engine = new Pack(new() { ClearIniCache = _ => { }, Message = message => {
            Assert(message.IsWarn && message.ForceWait, "pack arguments require confirmation");
            prompts++;
            return answer;
        } });
        var input = new JObject { ["javaArgument"] = "-Dname=\"a b\" -Xmx4G", ["launchArgument"] = new JArray("--demo", null, "", 7, "--fullscreen") };
        Assert(engine.ConfirmPackArguments(input) == ("-Dname=\"a b\" -Xmx4G", "--demo --fullscreen"), "pack arguments changed");
        answer = 2;
        Assert(engine.ConfirmPackArguments(input) == (null, null), "skipped arguments were kept");
        Assert(engine.ConfirmPackArguments(new JObject()) == (null, null) && prompts == 2, "missing arguments changed settings");
        InFixture(root => {
            var setup = Path.Combine(root, "Setup.ini");
            File.WriteAllText(setup, "VersionAdvanceJvm:old\nVersionAdvanceJvm:second\nVersionAdvanceGame:--demo\nKeep:1\n");
            Assert(engine.ConfirmPackArguments(new JObject { ["javaArgument"] = "-Dflag=1" }, setup) == (null, null),
                "Rejected MCBBS arguments must not be written to the new instance.");
            var remaining = LegacyBaseOperations.ParseIni(File.ReadAllText(setup));
            Assert(remaining.Count == 1 && remaining["Keep"] == "1", "Hidden override arguments survived the skip choice.");
            File.WriteAllText(setup, "VersionAdvanceJvm:old\nVersionAdvanceGame:--demo\n");
            answer = 1;
            Assert(engine.ConfirmPackArguments(new JObject { ["javaArgument"] = "-Dflag=1" }, setup) == ("-Dflag=1", "--demo"),
                "Manifest should override only supplied keys and preserve the other approved values.");
        });
        Throws<InvalidDataException>(() => engine.ConfirmPackArguments(new JObject { ["launchArgument"] = "one\nother" }));
    }
}

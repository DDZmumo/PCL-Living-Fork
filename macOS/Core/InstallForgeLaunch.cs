// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private const string BootstrapMain = "cpw.mods.bootstraplauncher.BootstrapLauncher";
    private const string ForgeMain = "net.minecraftforge.bootstrap.ForgeBootstrap";
    private const string NeoMain = "net.neoforged.fml.startup.Client";

    private static bool IsForgeFlag(string option) => option is "--launchTarget" or "--fml.mcVersion" or
        "--fml.forgeVersion" or "--fml.forgeGroup" or "--fml.mcpVersion" or "--fml.neoForgeVersion" or
        "--fml.neoFormVersion" or "--fml.fmlVersion";

    private static void CheckForgeFlag(MacProfile profile, string key, string value) {
        bool neo = profile.Game.ModLoaders == ModLoaders.NeoForge;
        bool valid = key switch {
            "--launchTarget" => value == (profile.Json.Value<string>("mainClass") == ForgeMain ? "forge_client" : "forgeclient"),
            "--fml.mcVersion" => value == profile.Game.VanillaName && VersionTag(value),
            "--fml.forgeGroup" => !neo && value == "net.minecraftforge",
            "--fml.forgeVersion" or "--fml.neoForgeVersion" => neo == (key == "--fml.neoForgeVersion") &&
                VersionTag(value) && value == profile.Game.ModLoaderVersions[profile.Game.ModLoaders],
            "--fml.neoFormVersion" or "--fml.mcpVersion" or "--fml.fmlVersion" =>
                VersionTag(value) || value.Length is > 0 and < 12 && value.All(char.IsAsciiDigit),
            _ => false
        };
        if (!valid) throw new IOException("Forge 启动参数无效或游戏版本不匹配。");
    }

    // Unlike ordinary classpath entries, FML locates patched output and language
    // providers by their Maven coordinates. The launcher must check them too.
    private static IEnumerable<string> ForgeOutputs(MacProfile profile) {
        var values = new Dictionary<string,string>();
        using var args = MacArguments(profile.Json, "game", false, false).GetEnumerator();
        while (args.MoveNext()) {
            string key = args.Current;
            if (!IsForgeFlag(key)) continue;
            if (!args.MoveNext() || !values.TryAdd(key, args.Current)) throw new IOException("加载器参数重复或缺失。");
            CheckForgeFlag(profile, key, args.Current);
        }
        string main = profile.Json.Value<string>("mainClass") ?? "";
        string version = profile.Game.ModLoaderVersions[profile.Game.ModLoaders];
        string game = profile.Game.VanillaName;
        bool neo = profile.Game.ModLoaders == ModLoaders.NeoForge;
        if (!VersionTag(version) || !VersionTag(game) || (main != NeoMain && !values.ContainsKey("--launchTarget")) ||
            neo && !values.ContainsKey("--fml.neoForgeVersion")) throw new IOException("无法确定加载器版本或启动目标。");
        if (main == ForgeMain) {
            yield return $"net.minecraftforge:forge:{game}-{version}:universal";
            yield return $"net.minecraftforge:forge:{game}-{version}:client";
            yield break;
        }
        if (neo) {
            yield return $"net.neoforged:neoforge:{version}:universal";
            if (main == NeoMain) {
                yield return $"net.neoforged:minecraft-client-patched:{version}";
                yield break;
            }
            yield return $"net.neoforged:neoforge:{version}:client";
        } else {
            if (!values.ContainsKey("--fml.forgeVersion")) throw new IOException("缺少 Forge 版本号。");
            yield return $"net.minecraftforge:forge:{game}-{version}:client";
            yield return $"net.minecraftforge:forge:{game}-{version}:universal";
            foreach (string provider in new[] {"fmlcore", "javafmllanguage", "lowcodelanguage", "mclanguage"})
                yield return $"net.minecraftforge:{provider}:{game}-{version}";
        }
        if (!values.TryGetValue(neo ? "--fml.neoFormVersion" : "--fml.mcpVersion", out string? mapping))
            throw new IOException("缺少 Forge 映射版本。");
        yield return $"net.minecraft:client:{game}-{mapping}:extra";
    }

    private static string LibraryPath(string coordinate) {
        var library = new JObject { ["name"] = coordinate };
        return MacLibraries(new JObject { ["libraries"] = new JArray(library) }).Single()["downloads"]!["artifact"]!.Value<string>("path")!;
    }

    private static void CheckForgeFiles(MacLaunchFiles files, MacProfile profile, Action<string,JToken?> check) {
        var entries = files.Classpath.Split(Path.PathSeparator).ToHashSet(StringComparer.Ordinal);
        string bootstrap = files.MainClass switch {
            ForgeMain => "net.minecraftforge:bootstrap:",
            NeoMain => "net.neoforged.fancymodloader:loader:",
            _ => "cpw.mods:bootstraplauncher:"
        };
        if (!MacLibraries(profile.Json).Any(l => l.Value<string>("name")!.StartsWith(bootstrap, StringComparison.Ordinal)))
            throw new IOException("缺少加载器启动库。");
        foreach (string coordinate in ForgeOutputs(profile)) {
            string path = Under(files.LibraryRoot, LibraryPath(coordinate));
            if (!entries.Contains(path)) check(path, profile.Json["pcllfForgeOutputs"]?[coordinate]);
        }
    }

    private static bool ForgeJvmArgument(string arg, IEnumerator<string> args, List<string> jvm, MacLaunchFiles files,
        MacProfile profile) {
        const string prefix = "${library_directory}/";
        if (arg is "-Djava.net.preferIPv6Addresses=system" or "-XX:+UseCompactObjectHeaders") {
            jvm.Add(arg);
        } else if (arg == "-DlibraryDirectory=${library_directory}") {
            jvm.Add("-DlibraryDirectory=" + files.LibraryRoot);
        } else if (arg == "-p") {
            if (!args.MoveNext() || jvm.Contains("-p")) throw new IOException("模块路径缺失或重复。");
            var jars = files.Classpath.Split(Path.PathSeparator).ToHashSet(StringComparer.Ordinal);
            var modules = args.Current.Split("${classpath_separator}").Select(entry => {
                if (!entry.StartsWith(prefix, StringComparison.Ordinal)) throw new IOException("不支持外部模块目录。");
                string relative = entry[prefix.Length..];
                string file = Under(files.LibraryRoot, relative);
                if (!jars.Contains(file)) throw new IOException("模块不在已校验的依赖库中。");
                return file;
            });
            jvm.Add("-p");
            jvm.Add(string.Join(Path.PathSeparator, modules));
        } else if (arg is "--add-opens" or "--add-exports" or "--add-modules") {
            if (!args.MoveNext() || (arg, args.Current) is not (
                ("--add-opens", "java.base/java.util.jar=cpw.mods.securejarhandler" or
                    "java.base/java.lang.invoke=cpw.mods.securejarhandler" or "java.base/java.lang.invoke=ALL-UNNAMED") or
                ("--add-exports", "java.base/sun.security.util=cpw.mods.securejarhandler" or
                    "jdk.naming.dns/com.sun.jndi.dns=java.naming" or "java.base/jdk.internal.misc=ALL-UNNAMED") or
                ("--add-modules", "ALL-MODULE-PATH")))
                throw new IOException("不支持此加载器指定的 Java 模块权限。");
            jvm.Add(arg);
            jvm.Add(args.Current);
        } else if (arg.IndexOf('=') is int index && index > 0 && arg[..index] is
            "-DignoreList" or "-DmergeModules" or "-Dfml.pluginLayerLibraries" or "-Dfml.gameLayerLibraries") {
            string value = arg[(index + 1)..].Replace("${version_name}.jar", "");
            if (value.Length > 4096 || value.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_' or ',' or '+')))
                throw new IOException("不支持此加载器的库列表。");
            jvm.Add(arg.Replace("${version_name}.jar", profile.Jar + ".jar"));
        } else return false;
        return true;
    }
}

// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLLF.MMCC.Core;

namespace PCLLF.Mac;

internal static partial class Host {
    private const string AccessPlaceholder = "${auth_access_token}";

    static partial void ApplyAccountLaunch(JObject input, string native, List<string> jvm, List<string> game, CancellationToken token);

    private static IEnumerable<string> MacArguments(JObject json, string key, bool demo, bool join, bool single = false) {
        static string Argument(JToken token) => token.Type == JTokenType.String
            ? token.Value<string>()! : throw new IOException("启动参数格式无效。");

        if (json["arguments"]?[key] is not JArray arguments) throw new IOException("此实例缺少现代启动参数。");
        foreach (JToken item in arguments) {
            if (item is not JObject group) {
                yield return Argument(item);
            } else if (MacRules(group["rules"], demo, join, single)) {
                if (group["value"] is JArray values) {
                    foreach (var token in values) yield return Argument(token);
                } else if (group["value"] is { } value) yield return Argument(value);
                else throw new IOException("启动参数缺少内容。");
            }
        }
    }

    private static List<string> MacJvm(MacProfile profile, MacLaunchFiles files, string scratch, int memory) {
        // A version directory can be imported. Only expand known loader templates, never
        // arbitrary JVM options, agent paths, alternate classpaths or @argument files.
        // LWJGL 2 uses AWT's main event thread. +FirstThread is for GLFW.
        List<string> jvm = [profile.LegacyJava8 ? "-Dfile.encoding=UTF-8" : "-XstartOnFirstThread", $"-Xmx{memory}m"];
        using var args = MacArguments(profile.Json, "jvm", false, false).GetEnumerator();
        while (args.MoveNext()) {
            string arg = args.Current;
            if (profile.ForgeLike && ForgeJvmArgument(arg, args, jvm, files, profile)) continue;
            switch (arg) {
                case "-XstartOnFirstThread": break;
                case "-cp" when args.MoveNext() && args.Current == "${classpath}": break;
                case "--add-exports" when args.MoveNext() && args.Current == "java.base/jdk.internal.misc=ALL-UNNAMED":
                    jvm.Add(arg);
                    jvm.Add(args.Current);
                    break;
                case "-XX:StackShadowPages=32":
                case "--enable-native-access=ALL-UNNAMED":
                case "--sun-misc-unsafe-memory-access=allow":
                case "-XX:+UnlockDiagnosticVMOptions":
                case "-XX:-UseBASE64Intrinsics":
                case "-DFabricMcEmu= net.minecraft.client.main.Main ":
                case "-DFabricMcEmu=net.minecraft.client.main.Main":
                    jvm.Add(arg);
                    break;
                case "-Dminecraft.launcher.brand=${launcher_name}": jvm.Add("-Dminecraft.launcher.brand=PCL-Living-Fork"); break;
                case "-Dminecraft.launcher.version=${launcher_version}":
                    jvm.Add("-Dminecraft.launcher.version=" + typeof(Host).Assembly.GetName().Version);
                    break;
                case "-Djava.library.path=${natives_directory}":
                case "-Djava.library.path=${natives_directory}/java":
                case "-Djna.tmpdir=${natives_directory}":
                case "-Djna.tmpdir=${natives_directory}/jna":
                case "-Dorg.lwjgl.system.SharedLibraryExtractPath=${natives_directory}":
                case "-Dorg.lwjgl.system.SharedLibraryExtractPath=${natives_directory}/lwjgl":
                case "-Dio.netty.native.workdir=${natives_directory}":
                case "-Dio.netty.native.workdir=${natives_directory}/netty":
                    jvm.Add(arg.Replace("${natives_directory}", scratch, StringComparison.Ordinal));
                    break;
                default: throw new IOException("版本包含不支持的 JVM 参数。请使用官方版本清单。");
            }
        }
        if (files.MainClass == BootstrapMain && (!jvm.Contains("-p") || !jvm.Contains("--add-modules")))
            throw new IOException("Forge 启动配置缺少模块路径。");
        if (files.Logging != null) jvm.Add("-Dlog4j.configurationFile=" + files.Logging);
        jvm.Add("-cp");
        jvm.Add(files.Classpath);
        return jvm;
    }

    private static List<string> MacGame(JObject input, string workingDirectory, string scratch,
        MacProfile profile, MacLaunchFiles files) {
        bool demo = input.Value<bool?>("demo") ?? true;
        bool multiplayer = !demo && input.Value<bool>("multiplayer");
        bool chat = !demo && input.Value<bool>("chat");
        string server = input.Value<string>("server")?.Trim() ?? "";
        string? world = input.Value<string>("world");
        if (world != null) {
            if (demo || server.Length > 0)
                throw new IOException("快速进入单人世界需要已授权的账号，并且不能同时指定服务器。");
            QuickPlayWorldRules.WorldPath(workingDirectory, world, (_, _) =>
                Under(workingDirectory, "saves", Name(world), "level.dat"));
        }
        if (server.Length > 0) {
            if (!multiplayer) throw new IOException("试玩或当前账号的权限不允许加入服务器。");
            if (server.Length > 280 || !LegacyServerAddress.TryParse(server, out _, out _))
                throw new IOException("服务器地址无效。");
        }

        string player = input.Value<string>("player") ?? "";
        string uuid = input.Value<string>("uuid") ?? "";
        string client = input.Value<string>("clientId") ?? "";
        string xuid = input.Value<string>("xuid") ?? "";
        if (player.Length is < 1 or > 16 || player.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_') ||
            !Guid.TryParseExact(uuid, "N", out Guid guid) && !Guid.TryParseExact(uuid, "D", out guid) ||
            !demo && guid == Guid.Empty || client is not ("" or "0") && !Guid.TryParse(client, out _) ||
            xuid.Length > 32 || !xuid.All(char.IsAsciiDigit))
            throw new IOException("角色信息无效，请重新登录。");
        string Dimension(string name, int fallback) =>
            Math.Clamp(input.Value<int?>(name) ?? fallback, 240, 16384).ToString(CultureInfo.InvariantCulture);

        Dictionary<string, (string Template, string Value)> options = new() {
            ["--username"] = ("${auth_player_name}", player),
            ["--version"] = ("${version_name}", Name(input.Value<string>("id") ?? "")),
            ["--gameDir"] = ("${game_directory}", workingDirectory),
            ["--assetsDir"] = ("${assets_root}", Under(Root(input), "assets")),
            ["--assetIndex"] = ("${assets_index_name}", files.AssetIndex),
            ["--uuid"] = ("${auth_uuid}", guid.ToString("N")),
            ["--accessToken"] = (AccessPlaceholder, AccessPlaceholder),
            ["--clientId"] = ("${clientid}", client),
            ["--xuid"] = ("${auth_xuid}", xuid),
            ["--userType"] = ("${user_type}", "msa"),
            ["--versionType"] = ("${version_type}", profile.Game.IsSnapshot ? "snapshot" : "release"),
            ["--width"] = ("${resolution_width}", Dimension("width", 1280)),
            ["--height"] = ("${resolution_height}", Dimension("height", 720))
        };
        if (profile.LegacyJava8) options["--userProperties"] = ("${user_properties}","{}");
        if (server.Length > 0 || world != null) {
            if (world != null) options["--quickPlaySingleplayer"] = ("${quickPlaySingleplayer}", world);
            else options["--quickPlayMultiplayer"] = ("${quickPlayMultiplayer}", server);
            options["--quickPlayPath"] = ("${quickPlayPath}", Under(scratch, "quickPlay.json"));
        }

        List<string> game = [];
        bool tweak = false;
        using var args = MacArguments(profile.Json, "game", demo, server.Length > 0, world != null).GetEnumerator();
        while (args.MoveNext()) {
            string flag = args.Current;
            if (flag == "--tweakClass" && !tweak && args.MoveNext() &&
                (profile.StandaloneOptiFine && args.Current == OptiFineTweaker ||
                 profile.Game.ModLoaders == ModLoaders.LiteLoader && profile.LegacyJava8 && args.Current == LiteTweaker)) {
                game.Add(flag);
                game.Add(args.Current);
                tweak = true;
                continue;
            }
            if (profile.ForgeLike && IsForgeFlag(flag) && args.MoveNext()) {
                CheckForgeFlag(profile, flag, args.Current);
                game.Add(flag);
                game.Add(args.Current);
                continue;
            }
            if (flag == "--demo") continue; // Enforce the account restrictions even when a profile omitted them.
            if (!options.Remove(flag, out var entry) || !args.MoveNext() || args.Current != entry.Template)
                throw new IOException("版本包含不支持或重复的游戏参数。");
            game.Add(flag);
            game.Add(entry.Value);
        }
        if (profile.Game.ModLoaders == ModLoaders.LiteLoader && !tweak) throw new IOException("LiteLoader 缺少启动入口。");
        if (profile.StandaloneOptiFine && !tweak) throw new IOException("OptiFine 配置缺少指定的启动入口。");
        if (options.ContainsKey("--quickPlayMultiplayer")) {
            if (!profile.Game.Valid || profile.Game.Vanilla >= new Version(20,0) ||
                !LegacyServerAddress.TryParse(server,out string host,out int port))
                throw new IOException("此版本不支持 Quick Play，请移除直连地址后从游戏内加入服务器。");
            game.AddRange(["--server",host,"--port",port.ToString(CultureInfo.InvariantCulture)]);
        }
        if (options.ContainsKey("--quickPlaySingleplayer"))
            throw new IOException("该版本不支持直接进入世界，请先启动游戏。");
        if (options.Keys.Any(k => k is "--username" or "--gameDir" or "--assetsDir" or "--assetIndex" or "--uuid" or "--accessToken"))
            throw new IOException("版本清单缺少必要的角色或目录参数。");
        if (demo) game.Add("--demo");
        if (!multiplayer) game.Add("--disableMultiplayer");
        if (!chat) game.Add("--disableChat");
        return game;
    }

    static object Launch(JObject input, CancellationToken token = default) {
        token.ThrowIfCancellationRequested();
        if (input.Properties().Any(p => p.Name.Contains("token", StringComparison.OrdinalIgnoreCase)))
            throw new IOException("启动计划不能接收访问令牌。");
        string root = Root(input);
        string id = Name(input.Value<string>("id") ?? "");
        string workingDirectory = InstanceDirectory(input);
        string scratch = input.Value<string>("scratch") ?? "";
        string native = Root(new JObject { ["root"] = scratch });
        if (native.Contains(Path.PathSeparator) || native.Any(char.IsControl))
            throw new IOException("Java 原生库的临时目录路径不能包含冒号或控制字符。");
        if (!Directory.Exists(native) || Directory.EnumerateFileSystemEntries(native).Any())
            throw new IOException("请为本次游戏提供空的临时目录。");

        Report("检查 Java 环境", 0.1);
        MacProfile profile = ReadProfile(root, id);
        string? selected = SelectedJava(input, id);
        string java = SelectJava(string.IsNullOrEmpty(selected) ? InstalledJava(input) : [], selected, profile.Java, profile.Fabric,
            forgeLike: profile.ForgeLike);
        Report("校验客户端与支持库", 0.35);
        MacLaunchFiles files = CheckFiles(root, profile, verify: true, token);
        int memory = Math.Clamp(input.Value<int?>("memory") ?? 4096, 512, 1048576);
        var jvm = MacJvm(profile, files, native, memory);
        var game = MacGame(input, workingDirectory, native, profile, files);
        ApplyUserLaunch(input,profile,jvm,game,java,memory);
        ApplyAccountLaunch(input, native, jvm, game, token);
        MmcLaunchClassRequirements.Collect(files.MainClass, jvm, game);
        string[] arguments = [.. jvm, files.MainClass, .. game];
        if (arguments.Count(a => a == AccessPlaceholder) != 1)
            throw new IOException("启动参数中的账号占位符不唯一。");
        token.ThrowIfCancellationRequested();
        foreach (string folder in new[] { "java", "jna", "lwjgl", "netty" })
            Directory.CreateDirectory(Under(native, folder));
        Report("准备启动 Minecraft", 1);
        VerifyLegacyLibraries(root,profile,native,token);
        return new { java, workingDirectory, arguments, scratch, legacyJava8=profile.LegacyJava8 };
    }
}

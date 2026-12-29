// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace PCLLF.Mac;

internal static partial class Host {
    // This payload comes only from the native editor's privately stored,
    // confirmed settings. Never merge it with a downloaded version document.
    private sealed record UserLaunchOptions(string[] Jvm, string[] Game, string Collector,
        string Information, bool Fullscreen);

    static object CheckLaunchOptions(JObject input) {
        _ = ReadUserLaunchOptions(input);
        return new { valid = true };
    }

    private static bool LaunchMatch(string value, string pattern) =>
        Regex.IsMatch(value,pattern,RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));

    private static void CheckLaunchText(string text) {
        if (text.Length > 4096 || text.Any(char.IsControl) || text.StartsWith('@') ||
            LaunchMatch(text,@"(?i)(?:access[_-]?token|auth[_-]?(?:session|token)|refresh[_-]?token|password|passwd|secret|authorization|bearer\s|api[_-]?key|client[_-]?secret|eyJ[\w-]{12,}\.)"))
            throw new IOException("启动设置不能包含账号凭据、参数文件或控制字符。");
    }

    private static UserLaunchOptions ReadUserLaunchOptions(JObject fields) {
        if (fields.Properties().Any(p => p.Name is not ("confirmed" or "jvm" or "game" or "collector" or "information" or "fullscreen")) ||
            fields["confirmed"]?.Type != JTokenType.Boolean || !fields.Value<bool>("confirmed"))
            throw new IOException("请在启动器中确认高级启动设置。");
        string[] ReadList(string key) {
            if (fields[key] == null) return [];
            if (fields[key] is not JArray { Count: <= 128 } values || values.Any(v => v.Type != JTokenType.String))
                throw new IOException("高级启动参数格式无效。");
            var list = values.Values<string>().Select(x=>x!).ToArray();
            if (list.Sum(x=>x.Length) > 8192) throw new IOException("高级启动参数过长。");
            foreach (var text in list) CheckLaunchText(text);
            return list;
        }
        var jvm = ReadList("jvm");
        var game = ReadList("game");
        string mode = fields.Value<string>("collector") ?? "system";
        if (mode is not ("system" or "zgc" or "generational" or "g1" or "tunedG1"))
            throw new IOException("内存管理方式无效。");
        string info = fields.Value<string>("information") ?? "";
        CheckLaunchText(info);
        if (info.Length > 256 || info.StartsWith('-') || info.Any(c=>c is '"' or '“' or '”'))
            throw new IOException("自定义信息过长，或包含不受支持的引号、前导连字符。");
        ValidateJvmExtras(jvm,mode);
        ValidateGameExtras(game);
        return new(jvm,game,mode,info,fields.Value<bool>("fullscreen"));
    }

    private static void ValidateJvmExtras(string[] values,string mode) {
        HashSet<string> keys = new(StringComparer.OrdinalIgnoreCase);
        foreach (string arg in values) {
            string key = arg.Split('=',2)[0];
            if (arg is "-ea" or "-da" or "-esa" or "-dsa" ||
                LaunchMatch(arg,@"\A-X(?:ms|ss)[1-9]\d{0,7}[kKmMgG]?\z")) {
                if (arg.StartsWith("-X",StringComparison.Ordinal)) key = arg[..4];
            } else if (LaunchMatch(arg,@"\A-XX:[+-](?:AlwaysPreTouch|DisableExplicitGC|UseStringDeduplication|ParallelRefProcEnabled|PerfDisableSharedMem|UseNUMA|UseLargePages|UseCompressedOops|UseCompressedClassPointers|TieredCompilation|OmitStackTraceInFastThrow)\z") ||
                LaunchMatch(arg,@"\A-XX:(?:ActiveProcessorCount|CICompilerCount|MaxDirectMemorySize|MaxMetaspaceSize|ReservedCodeCacheSize|SoftRefLRUPolicyMSPerMB|CompileThreshold|MaxInlineLevel|MaxInlineSize|TieredStopAtLevel)=[1-9]\d{0,9}[kKmMgG]?\z")) {
                key = key.Replace(":+",":",StringComparison.Ordinal).Replace(":-",":",StringComparison.Ordinal);
            } else if (LaunchMatch(arg,@"\A-XX:(?:\+Use(?:G1|Z|Parallel|Serial|Shenandoah)GC|[+-](?:ZGenerational|UnlockExperimentalVMOptions|UseCompactObjectHeaders)|(?:G1(?:NewSizePercent|ReservePercent|HeapRegionSize|MaxNewSizePercent)|MaxGCPauseMillis|MinHeapFreeRatio|MaxHeapFreeRatio|ParallelGCThreads|ConcGCThreads|InitiatingHeapOccupancyPercent)=[1-9]\d{0,7}[kKmMgG]?)\z")) {
                if (mode != "system") throw new IOException("如需自定义垃圾回收参数，请将内存管理设为“不指定”。");
                if (arg.StartsWith("-XX:+Use",StringComparison.Ordinal) && arg.EndsWith("GC",StringComparison.Ordinal))
                    key = "collector";
            } else if (LaunchMatch(arg,@"\A-D[A-Za-z][A-Za-z0-9_.-]{0,127}=.*\z")) {
                string property = key[2..];
                // Permit ordinary user properties, locale and graphics tuning.
                // Protect the loader's class path, module and native search paths,
                // authentication, proxy, logging and alternate JVM entry points.
                if (property is not ("user.language" or "user.country" or "user.timezone" or "file.encoding" or
                    "java.net.preferIPv4Stack" or "java.net.preferIPv6Addresses" or "sun.java2d.opengl" or
                    "sun.java2d.metal" or "org.lwjgl.util.Debug" or "org.lwjgl.util.DebugLoader" or "org.lwjgl.util.DebugStack") &&
                    LaunchMatch(property,@"(?i)\A(?:java|javax|sun|jdk|com\.sun|user|os|file|path|class|module|native|jna|netty|io\.netty|org\.lwjgl|lwjgl|auth|http|socks|proxy|log|org\.apache|minecraft|net\.minecraft|fabric|forge|neo|mixin|fml|legacy|bootstrap|optifine|security|process|stdout|stderr|apple|awt|swing|quilt|cpw|org\.objectweb)"))
                    throw new IOException("这项 JVM 属性由启动器管理，不能在自定义参数中覆盖。");
            } else throw new IOException("不支持这项 JVM 参数。可使用普通 -D 属性、-Xms、-Xss 或内存与性能选项，不能更换入口、加载代理或指定参数文件。");
            if (!keys.Add(key)) throw new IOException("请移除重复的 JVM 选项。");
        }
    }

    private static void ValidateGameExtras(string[] args) {
        string[] protectedKeys = ["username","version","versionType","gameDir","assetsDir","assetIndex","uuid","accessToken",
            "clientId","xuid","userType","userProperties","profileProperties","demo","quickPlayPath","quickPlayMultiplayer",
            "quickPlaySingleplayer","quickPlayRealms","server","port","tweakClass","launchTarget","fml","width","height",
            "proxyHost","proxyPort","proxyUser","proxyPass","auth","session","classPath","mainClass","workDir","modsDir"];
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < args.Length; i++) {
            string option = args[i];
            if (!LaunchMatch(option,@"\A--[A-Za-z][A-Za-z0-9_.-]{1,79}(?:=.*)?\z"))
                throw new IOException("游戏参数需要使用 --选项 或 --选项 值 的形式。");
            string key = option[2..].Split('=',2)[0];
            if (protectedKeys.Any(reserved => key.StartsWith(reserved,StringComparison.OrdinalIgnoreCase) ||
                reserved.StartsWith(key,StringComparison.OrdinalIgnoreCase)) || !seen.Add(key))
                throw new IOException("游戏参数重复，或试图覆盖账号、目录、版本及联机设置。");
            if (key is "disableMultiplayer" or "disableChat" or "fullscreen" or "checkGlErrors") {
                if (option.Contains('=')) throw new IOException("此游戏开关不接受参数值。");
                continue;
            }
            if (!option.Contains('=') && i+1 < args.Length && !args[i+1].StartsWith("--",StringComparison.Ordinal)) {
                if (args[i+1].StartsWith('-') && !LaunchMatch(args[i+1],@"\A-\d+(?:\.\d+)?\z"))
                    throw new IOException("游戏参数值不能以选项开头。");
                i++;
            }
        }
    }

    // Matches LF's collector choices and heap sizing on 64-bit HotSpot.
    // JDK 23+ uses generational ZGC by default and newer JDKs remove its flag.
    private static IEnumerable<string> CollectorArguments(string mode,int major,int memory,bool openJ9 = false) {
        if (mode == "system" || openJ9) yield break;
        yield return "-XX:+UnlockExperimentalVMOptions";
        if (major >= 24) yield return "-XX:+UseCompactObjectHeaders";
        if (mode == "zgc" && major >= 15 || mode == "generational" && major >= 21) {
            yield return "-XX:+UseZGC";
            if (major is 21 or 22) yield return "-XX:+ZGenerational";
            yield break;
        }
        yield return "-XX:+UseG1GC";
        yield return "-XX:G1NewSizePercent=20";
        yield return "-XX:G1ReservePercent=20";
        int region = mode == "tunedG1" && major is >= 17 and <= 24
            ? memory switch { <= 2048 => 8, <= 4096 => 16, _ => 32 } : 32;
        yield return "-XX:G1HeapRegionSize=" + region.ToString(CultureInfo.InvariantCulture) + "M";
        yield return "-XX:MaxGCPauseMillis=50";
        if (mode != "tunedG1") yield break;
        yield return "-XX:+PerfDisableSharedMem";
        yield return "-XX:MinHeapFreeRatio=25";
        yield return "-XX:MaxHeapFreeRatio=40";
    }

    private static void ApplyUserLaunch(JObject input,MacProfile profile,List<string> jvm,List<string> game,string java,int memory) {
        if (input["advanced"] == null) return;
        if (input["advanced"] is not JObject data) throw new IOException("高级启动设置格式无效。");
        var custom = ReadUserLaunchOptions(data);
        var runtime = ReadJava(java) ?? throw new MissingJava("指定的 Java 已变化。");
        var flags = CollectorArguments(custom.Collector,runtime.major,memory,runtime.openJ9).ToArray();
        jvm.InsertRange(2,flags);
        foreach (var value in custom.Jvm) {
            string normalized = value.StartsWith("-XX:+",StringComparison.Ordinal) ? value.Replace(":+",":-",StringComparison.Ordinal) : "";
            if (normalized.Length > 0 && flags.Contains(normalized) ||
                value.StartsWith("-XX:-",StringComparison.Ordinal) && flags.Contains(value.Replace(":-",":+",StringComparison.Ordinal)))
                throw new IOException("JVM 参数与当前内存管理方式冲突。");
            if (!jvm.Contains(value)) jvm.Insert(jvm.Count-2,value);
        }
        if (!string.IsNullOrEmpty(custom.Information) && profile.Game.Vanilla.Major < 26) {
            int index = game.IndexOf("--versionType");
            if (index >= 0) game[index+1] = custom.Information;
            else game.AddRange(["--versionType",custom.Information]);
        }
        if (custom.Fullscreen) game.Add("--fullscreen");
        foreach (var value in custom.Game) {
            if (value is "--disableMultiplayer" or "--disableChat" or "--fullscreen" && game.Contains(value)) continue;
            if (value == "--disableMultiplayer" && input.Value<string>("server") is { Length: > 0 })
                throw new IOException("已禁用多人游戏，请先移除直连服务器或相应的游戏参数。");
            game.Add(value);
        }
    }
}

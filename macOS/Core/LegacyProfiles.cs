// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private const string LiteTweaker = "com.mumfrey.liteloader.launch.LiteLoaderTweaker";
    private const string LegacyMacRuntime = "pcllfMacLegacyRuntime";
    private const string LegacyDonor = "1.19";
    private static bool CompatibleLegacy(string? version) =>
        Version.TryParse(version,out var value) && value >= new Version(1,8,9) && value <= new Version(1,18,2);
    private static bool UsesLwjgl2(string? game) =>
        CompatibleLegacy(game) && Version.Parse(game!) < new Version(1,13);

    private static void CheckLegacyChoice(JObject input,string game,ModLoaders loader,string? pin) {
        if (UsesLwjgl2(game)) {
            if (loader is not (ModLoaders.None or ModLoaders.LiteLoader) || input.Value<string>("optiFine") != null)
                throw new IOException("此旧版目前支持原版或列表中的 LiteLoader。");
            if (input["acceptLegacy"]?.Type != JTokenType.Boolean || !input.Value<bool>("acceptLegacy"))
                throw new IOException("请确认安装 Apple 芯片版 LWJGL 2 和 JInput 兼容库。");
        }
        if (loader == ModLoaders.LiteLoader && (LitePin(game) == null || LitePin(game) != pin))
            throw new IOException("此游戏版本没有匹配的 LiteLoader 构建。");
    }

    private static async Task AdaptLegacyProfile(string version, JObject profile, JObject[] catalog,CancellationToken token) {
        if (!CompatibleLegacy(version)) return;
        bool classic = UsesLwjgl2(version);
        if (profile["libraries"] is not JArray libraries) throw new IOException("旧版缺少游戏依赖清单。");
        Report("读取 Apple 芯片兼容库清单",0.018);
        var donorEntry = catalog.SingleOrDefault(item=>item.Value<string>("id")==LegacyDonor)
            ?? throw new IOException("无法获取兼容库所需的 1.19 官方清单。");
        var donorText = await InstallText(donorEntry.Value<string>("url") ?? "",token,
            InstallDigest(donorEntry.Value<string>("sha1")));
        if (InstallJson(donorText) is not JObject donor || donor.Value<string>("id") != LegacyDonor ||
            donor.Value<string>("mainClass") != VanillaMain)
            throw new IOException("无法核实兼容库清单。");
        bool replacesSlf = libraries.Any(item=>item.Value<string>("name")?.StartsWith("org.apache.logging.log4j:log4j-slf4j18-impl:")==true);
        bool Replace(string name) => name.StartsWith("net.java.dev.jna:",StringComparison.Ordinal) ||
            name.StartsWith("org.apache.logging.log4j:",StringComparison.Ordinal) ||
            !classic && (name.StartsWith("org.lwjgl:",StringComparison.Ordinal) ||
                name.StartsWith("ca.weblite:java-objc-bridge:",StringComparison.Ordinal) ||
                name.StartsWith("com.mojang:text2speech:",StringComparison.Ordinal));
        foreach (var item in libraries.ToArray()) {
            token.ThrowIfCancellationRequested();
            string coordinate = item.Value<string>("name") ?? "";
            if (Replace(coordinate)) item.Remove();
            else if (classic && coordinate.StartsWith("org.lwjgl.lwjgl:",StringComparison.Ordinal)) {
                if (coordinate is "org.lwjgl.lwjgl:lwjgl:"+Lwjgl2Version or "org.lwjgl.lwjgl:lwjgl_util:"+Lwjgl2Version)
                    ((JObject)item).Remove("rules");
                else item.Remove();
            } else if (item["natives"] != null) {
                if (!classic || coordinate.Split(':')[0] is not ("net.java.jinput" or "ca.weblite" or "com.mojang" or "tv.twitch"))
                    throw new IOException("旧版使用未知的原生库，无法自动调整。");
                item.Remove();
            }
        }
        // The 1.19 profile supplies complete matching LWJGL 3 Java/native
        // pairs, JNA and logging. Retain Java 8-compatible voice libraries on
        // LWJGL 2: 1.19's text2speech is itself compiled for Java 17.
        foreach (JObject item in MacLibraries(donor)) {
            string coordinate = item.Value<string>("name")!;
            if (!Replace(coordinate) || !replacesSlf && coordinate.Contains(":log4j-slf4j18-impl:")) continue;
            var artifact = item["downloads"]?["artifact"] ?? throw new IOException("兼容库元数据缺失。");
            if (InstallAddress(artifact.Value<string>("url") ?? "").IdnHost != "libraries.minecraft.net")
                throw new IOException("兼容库不是 Mojang 官方发行文件。");
            InstallDigest(artifact.Value<string>("sha1"));
            libraries.Add(item.DeepClone());
        }
        if (classic) {
            foreach (var pin in ArmNatives) libraries.Add(pin.Library());
            if (profile.Value<string>("minecraftArguments") is not {Length:>0} template)
                throw new IOException("旧版游戏参数不完整。");
            var args = template.Split(' ',StringSplitOptions.RemoveEmptyEntries);
            if (!args.Contains("--accessToken") || !args.Contains("--gameDir")) throw new IOException("旧版的游戏参数不受支持。");
            var gameArgs = new JArray(args);
            gameArgs.Add(new JObject {
                ["rules"]=new JArray(new JObject {["action"]="allow",["features"]=new JObject {["has_custom_resolution"]=true}}),
                ["value"]=new JArray("--width","${resolution_width}","--height","${resolution_height}")
            });
            profile["arguments"] = new JObject {
                ["game"]=gameArgs,
                ["jvm"]=new JArray("-Djava.library.path=${natives_directory}","-cp","${classpath}")
            };
            profile.Remove("minecraftArguments");
        }
        profile[LegacyMacRuntime] = classic ? "lwjgl2-arm64":"lwjgl3-arm64";
        profile["javaVersion"] = new JObject {["majorVersion"] = classic ? 8:17};
        var coordinates = MacLibraries(profile).Select(item=>item.Value<string>("name")!).ToHashSet(StringComparer.Ordinal);
        if (classic && (!coordinates.Contains("org.lwjgl.lwjgl:lwjgl:"+Lwjgl2Version) ||
                         !coordinates.Contains("org.lwjgl.lwjgl:lwjgl_util:"+Lwjgl2Version)))
            throw new IOException("没有找到与 Apple 芯片原生库匹配的 LWJGL 2 客户端。");
        if (!classic && new[] {"lwjgl","lwjgl-glfw","lwjgl-openal","lwjgl-opengl","lwjgl-stb","lwjgl-jemalloc","lwjgl-tinyfd"}
            .Any(module=>!coordinates.Contains("org.lwjgl:"+module+":3.3.1") ||
                         !coordinates.Contains("org.lwjgl:"+module+":3.3.1:natives-macos-arm64")))
            throw new IOException("LWJGL 3 的 ARM64 依赖库不完整。");
    }

    private static void AddLiteLoader(JObject profile, string version, string? pin) {
        if (profile.Value<string>(LegacyMacRuntime)!="lwjgl2-arm64" || pin == null || pin != LitePin(version))
            throw new IOException("LiteLoader 与游戏版本不匹配。");
        foreach (var file in LiteFiles(version)) ((JArray)profile["libraries"]!).Add(file.Library());
        profile["mainClass"] = OptiFineMain;
        var args = (JArray)profile["arguments"]!["game"]!;
        args.Add("--tweakClass");
        args.Add(LiteTweaker);
    }
}

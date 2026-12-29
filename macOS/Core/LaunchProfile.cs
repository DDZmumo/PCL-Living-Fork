// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLLF.MMCC.Core;

namespace PCLLF.Mac;

internal static partial class Host {
    private const string VanillaMain = "net.minecraft.client.main.Main";
    private const string FabricMain = "net.fabricmc.loader.impl.launch.knot.KnotClient";

    private sealed record MacProfile(JObject Json, string Jar, McVersion Game, string? Fabric, int Java) {
        public bool LegacyJava8 => Json.Value<string>(LegacyMacRuntime) == "lwjgl2-arm64" && UsesLwjgl2(Game.VanillaName);
        public bool ForgeLike => Game.ModLoaders is ModLoaders.Forge or ModLoaders.NeoForge;
        public bool StandaloneOptiFine => Json.Value<string>("mainClass") == OptiFineMain && Game.ModLoaders == ModLoaders.None;
        public string LoaderLabel => StandaloneOptiFine ? "OptiFine " + Game.OptiFine : Game.ModLoaders == ModLoaders.None ? "原版" :
            Game.ModLoaders + (Game.ModLoaderVersions.TryGetValue(Game.ModLoaders, out var version) ? " " + version : "");
    }
    private sealed record MacLaunchFiles(string MainClass, string Classpath, string AssetIndex, string? Logging, string LibraryRoot);

    private static MacProfile ReadProfile(string root, string id) {
        // Case-sensitive APFS and external disks may hold different parents named Game and game.
        HashSet<string> seen = new(StringComparer.Ordinal);
        Stack<JObject> chain = new();
        string current = id;
        while (true) {
            if (seen.Count >= 16 || !seen.Add(current)) throw new IOException("版本继承层数过多或存在循环。");
            string path = Under(root, "versions", Name(current), current + ".json");
            var file = new FileInfo(path);
            if (!file.Exists) throw new IOException($"缺少版本清单 {current}.json。");
            if (file.Length is <= 0 or > 4194304) throw new IOException("版本清单大小异常。");
            var json = JObject.Parse(File.ReadAllText(path), new JsonLoadSettings {
                DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error
            });
            chain.Push(json);
            if (json.Value<string>("inheritsFrom") is not { Length: > 0 } parent) break;
            current = parent;
        }

        // Vanilla arguments precede the loader's additions. Later library identities win.
        JObject profile = chain.Pop();
        profile["id"] ??= current;
        profile["libraries"] ??= new JArray();
        if (chain.Count > 0) profile["clientVersion"] ??= profile["id"];
        foreach (JObject child in chain)
            profile.Merge(child, new JsonMergeSettings { MergeArrayHandling = MergeArrayHandling.Concat });
        string jar = Name(profile.Value<string>("jar") ?? current);
        return ParseProfile(id, jar, profile);
    }

    private static MacProfile ParseProfile(string id, string jar, JObject profile) {
        // McVersion searches the serialized metadata for loader and snapshot hints.
        // Keep arbitrary display names out of that search without rewriting the user's profile.
        var gameInput = profile;
        string gameId = id;
        if (profile.Value<string>("clientVersion") is { Length: > 0 } client) {
            gameInput = (JObject)profile.DeepClone();
            gameInput["id"] = gameId = client;
        }
        var game = new McVersion(gameId, gameInput);
        game.ModLoaderVersions.TryGetValue(ModLoaders.Fabric, out string? fabric);
        int minimum = profile.Value<string>(LegacyMacRuntime) == "lwjgl2-arm64" && UsesLwjgl2(game.VanillaName) ? 8 :
            game.Valid && game.Vanilla.Major >= 26 ? 25 :
            game.Valid && game.Vanilla >= new Version(20, 0, 5) ? 21 : 17;
        int major = Math.Max(minimum, profile["javaVersion"]?.Value<int?>("majorVersion") ?? 0);
        return new(profile, jar, game, fabric, major);
    }

    private static bool MacRules(JToken? rules, bool demo = false, bool join = false, bool single = false) {
        if (rules is null) return true;
        if (rules is not JArray list) throw new IOException("版本清单中的平台规则格式有误。");
        bool allow = false;
        foreach (var value in list) {
            if (value is not JObject rule) throw new IOException("版本清单中的规则格式有误。");
            if (rule["os"] is JObject os) {
                if (os.Value<string>("name") is not (null or "osx" or "osx-arm64")) continue;
                if (os.Value<string>("arch") is not (null or "aarch64" or "arm64" or "aarch_64")) continue;
                var system = Environment.OSVersion.Version;
                if (os.Value<string>("version") is string pattern &&
                    !Regex.IsMatch(system.ToString(), pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50))) continue;
                if (os["versionRange"] is JObject range &&
                    (range.Value<string>("min") is { } min && system < Version.Parse(min) ||
                     range.Value<string>("max") is { } max && system >= Version.Parse(max))) continue;
            }
            bool Enabled(string name) => name switch {
                "is_demo_user" => demo, "has_custom_resolution" => true,
                "has_quick_plays_support" => join || single,
                "is_quick_play_multiplayer" => join,
                "is_quick_play_singleplayer" => single,
                _ => false
            };
            if (rule["features"] is JObject features &&
                features.Properties().Any(f => f.Value.Type != JTokenType.Boolean || f.Value.Value<bool>() != Enabled(f.Name))) continue;
            allow = rule.Value<string>("action") == "allow";
        }
        return allow;
    }

    // Both installation and launch use this exact selection. Modern native JARs belong on the
    // classpath. LWJGL, JNA and Netty unpack their own libraries in the launch scratch directory.
    static IEnumerable<JObject> MacLibraries(JObject version) {
        if (version["libraries"] is not JArray list || list.Count > 4096)
            throw new IOException("缺少有效的版本依赖清单。");
        Dictionary<string, JObject> selected = new(StringComparer.Ordinal);
        foreach (var item in list) {
            if (item is not JObject entry) throw new IOException("版本依赖信息有误。");
            if (!MacRules(entry["rules"])) continue;
            if (entry["natives"] != null) throw new IOException("此版本需要旧版原生库，请选用支持 Apple 芯片的版本。");
            string name = entry.Value<string>("name") ?? "";
            string[] parts = name.EndsWith("@jar", StringComparison.Ordinal) ? name[..^4].Split(':') : name.Split(':');
            if (parts.Length is < 3 or > 4 || parts.Any(p => p.Length is 0 or > 255 || p is "." or ".." ||
                    p.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_' or '+'))) ||
                parts[0].Split('.').Any(p => p.Length == 0)) throw new IOException("版本依赖坐标无效。");
            var coordinate = new MmcMavenCoordinate(parts[0], parts[1], parts[2], parts.Length == 4 ? parts[3] : "", "jar");
            string classifier = coordinate.Classifier;
            if (classifier.StartsWith("natives-", StringComparison.Ordinal) && classifier != "natives-macos-arm64" ||
                classifier.StartsWith("linux-", StringComparison.Ordinal) || classifier.StartsWith("windows-", StringComparison.Ordinal) ||
                classifier.StartsWith("osx-", StringComparison.Ordinal) && classifier is not ("osx-aarch_64" or "osx-aarch64" or "osx-arm64")) continue;

            string file = string.Join('-', parts.Skip(1)) + ".jar";
            string relative = $"{coordinate.Group.Replace('.', '/')}/{coordinate.Artifact}/{coordinate.Version}/{file}";
            if (entry["downloads"]?["artifact"]?["path"] is JToken declared) {
                if (declared.Value<string>() != relative) throw new IOException("支持库路径与依赖坐标不符。");
                selected[coordinate.Identity] = entry;
            } else {
                // Fabric's standard inherited profile stores checksums directly on the library.
                JObject library = (JObject)entry.DeepClone();
                library["downloads"] ??= new JObject();
                library["downloads"]!["artifact"] ??= new JObject { ["sha1"] = entry["sha1"], ["size"] = entry["size"] };
                library["downloads"]!["artifact"]!["path"] = relative;
                selected[coordinate.Identity] = library;
            }
        }
        return selected.Values;
    }

    private static MacLaunchFiles CheckFiles(string root, MacProfile profile, bool verify, CancellationToken token = default,
        string? staged = null) {
        token.ThrowIfCancellationRequested();
        byte[] buffer = verify ? new byte[65536] : [];
        void Check(string path, JToken? descriptor) {
            token.ThrowIfCancellationRequested();
            var file = new FileInfo(path);
            if (!file.Exists || file.Length <= 0 || descriptor?.Value<long?>("size") is long size && size > 0 && file.Length != size)
                throw new IOException($"缺少文件或文件不完整，请修复 {file.Name}。");
            if (!verify || descriptor?.Value<string>("sha1") is not { Length: > 0 } sha1) return;
            using var source = file.OpenRead();
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
            while (true) {
                token.ThrowIfCancellationRequested();
                int count = source.Read(buffer);
                if (count == 0) break;
                TransferMetrics.Read(count);
                hash.AppendData(buffer, 0, count);
            }
            if (!Convert.ToHexString(hash.GetHashAndReset()).Equals(sha1, StringComparison.OrdinalIgnoreCase))
                throw new IOException($"文件校验失败，请修复 {file.Name}。");
        }

        JObject json = profile.Json;
        string main = json.Value<string>("mainClass") ?? "";
        bool known = profile.Game.ModLoaders switch {
            ModLoaders.None => main == VanillaMain || profile.StandaloneOptiFine,
            ModLoaders.Fabric => main == FabricMain,
            ModLoaders.LiteLoader => profile.LegacyJava8 && main == OptiFineMain &&
                profile.Game.ModLoaderVersions.GetValueOrDefault(ModLoaders.LiteLoader) == LitePin(profile.Game.VanillaName),
            ModLoaders.Forge => main is ForgeMain or BootstrapMain,
            ModLoaders.NeoForge => main is NeoMain or BootstrapMain,
            _ => false
        };
        if (!known || profile.Game.HasOptiFine && !profile.StandaloneOptiFine)
            throw new IOException("实例的加载器或入口与当前支持的原版、Fabric、Forge 和 NeoForge 模板不匹配。");
        if (root.Contains(Path.PathSeparator))
            throw new IOException("Java 在 macOS 上用冒号分隔类路径。请选择路径和磁盘卷名均不含冒号的游戏目录。");
        if (root.Any(char.IsControl)) throw new IOException("游戏目录不能包含控制字符。");
        var libraries = MacLibraries(json).ToList();
        if (profile.StandaloneOptiFine) ValidateOptiFineProfile(profile,libraries);
        VerifyLegacyLibraries(root,profile,null,token);
        if (!libraries.Any(lib => lib.Value<string>("name")!.EndsWith(":natives-macos-arm64", StringComparison.Ordinal)))
            throw new IOException("该版本未提供 Apple 芯片原生库，请选择支持 arm64 的游戏版本。");
        List<string> classpath = [];
        foreach (var library in libraries) {
            token.ThrowIfCancellationRequested();
            JToken artifact = library["downloads"]!["artifact"]!;
            string path = Under(root, "libraries", artifact.Value<string>("path")!);
            Check(path, artifact);
            classpath.Add(path);
        }
        string jar = Under(root, staged ?? "versions/" + profile.Jar, profile.Jar + ".jar");
        Check(jar, json["downloads"]?["client"]);
        classpath.Add(jar);
        string index = Name(json["assetIndex"]?.Value<string>("id") ?? json.Value<string>("assets") ?? "");
        Check(Under(root, "assets/indexes", index + ".json"), json["assetIndex"]);
        string? logging = null;
        if (json["logging"]?["client"]?["file"] is JObject log) {
            logging = Under(root, "assets/log_configs", Name(log.Value<string>("id") ?? ""));
            Check(logging, log);
        }
        var files = new MacLaunchFiles(main, string.Join(Path.PathSeparator, classpath), index, logging, Under(root, "libraries"));
        if (profile.ForgeLike) {
            CheckForgeFiles(files, profile, Check);
            _ = MacJvm(profile, files, "natives", 1024);
        }
        return files;
    }

    static object Scan(JObject input) => ScanProfiles(input, InstalledJava(input));

    private sealed class CloneNode : InstanceCloneGroupNodeData<CloneNode> { }
    private sealed class CloneSet : InstanceCloneGroupSetData<CloneNode> { }

    // LF's cycle detection folds case. Ambiguous paths on case-sensitive volumes
    // remain independent rows, never descendants of a similarly named instance.
    private static Dictionary<string,string> CloneOrigins(string root, string[] folders) {
        var candidates = folders.GroupBy(path => path, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1).Select(group => group.Single());
        var engine = new InstanceCloneGroupsEngine<CloneNode,CloneSet>(
            path => path, path => {
                if (path != root) Under(root,Path.GetRelativePath(root,path));
            }, () => new(), () => new() { ByPath = new(StringComparer.Ordinal) });
        var groups = engine.Build(candidates,CancellationToken.None);
        return groups.ByPath.Values.Where(node => node.ParentFolder != null)
            .ToDictionary(node => node.VersionFolder!,node => Path.GetFileName(node.ParentFolder!)!,StringComparer.Ordinal);
    }

    private static object ScanProfiles(JObject input, MacJava[] automatic) {
        string root = Root(input), versions = Under(root, "versions");
        Dictionary<string, MacJava?> extras = new(StringComparer.Ordinal);
        MacJava? Resolve(string path) {
            if (!extras.TryGetValue(path, out var runtime)) extras[path] = runtime = ReadJava(path);
            return runtime;
        }
        if (input.Value<string>("java") is { Length: > 0 } global) Resolve(global);
        List<object> instances = [];
        if (Directory.Exists(versions)) {
            string[] folders = Directory.GetDirectories(versions)
                .Where(path => !Path.GetFileName(path).StartsWith('.'))
                .Order(StringComparer.OrdinalIgnoreCase).ThenBy(p => p, StringComparer.Ordinal).ToArray();
            var origins = CloneOrigins(root,folders);
            foreach (string directory in folders) {
                string id = Path.GetFileName(directory);
                int java = 0;
                bool needsJava = false, needsOptiFine = false;
                string version = "", loader = "", reason = "";
                try {
                    MacProfile profile = ReadProfile(root, id);
                    version = profile.Game.VanillaName;
                    loader = profile.LoaderLabel;
                    if (profile.Fabric != null) needsOptiFine = OwnedComponents(directory)?.OptiFineEntry != null;
                    java = profile.Java;
                    CheckFiles(root, profile, verify: false);
                    SelectJava(automatic, SelectedJava(input, id), java, profile.Fabric, Resolve, profile.ForgeLike);
                } catch (MissingJava e) {
                    needsJava = true;
                    reason = e.Message;
                } catch (Exception e) when (e is not OutOfMemoryException) {
                    reason = e is IOException ? e.Message : "无法读取此实例的版本清单。";
                    // A missing JSON must not hide the confirmation required
                    // to repair the selected loader with its Java installer.
                    if (loader.Length == 0) {
                        try {
                            if (OwnedComponents(Under(root, "versions", Name(id))) is { } components) {
                                version = components.MinecraftVersion;
                                if (components.OptiFineVersion is { } of) loader = "OptiFine " + of;
                                if (components.ModLoaderVersions.Count == 1) {
                                    var (type, pin) = components.ModLoaderVersions.Single();
                                    loader = type + " " + pin;
                                }
                            }
                        } catch (Exception error) when (error is not OutOfMemoryException) {
                            // Keep the original failure and leave the instance unavailable.
                        }
                    }
                }
                instances.Add(new { id, version, loader, java, ready = reason.Length == 0, reason, needsJava, needsOptiFine, cloneOf = origins.GetValueOrDefault(directory) });
            }
        }
        var runtimes = OrderedJava(automatic.Concat(extras.Values.OfType<MacJava>()),input);
        return new { instances, runtimes };
    }
}

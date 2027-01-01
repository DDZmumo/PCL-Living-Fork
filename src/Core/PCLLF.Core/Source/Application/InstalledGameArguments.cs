// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// Local version-manifest input, adapted from 58ee3737 macOS/Core/Launch.cs.
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using PCLLF.MMCC.Core;

namespace PCLCS.Applications;

/// <summary>Manifest rules and token expansion shared by launchers. Every host supplies its actual features.</summary>
public sealed class GameManifestRules(string platform, string? architecture, bool demo = false, bool customResolution = false) {
    private readonly string? arch = WindowsJavaDiscovery.Architecture(architecture);

    private bool Feature(string name) => name switch {
        "is_demo_user" => demo,
        "has_custom_resolution" => customResolution,
        _ => false
    };

    public bool Matches(JToken? rules) {
        if (rules == null) return true;
        if (rules is not JArray array) throw new InvalidDataException("版本规则无效。");
        bool allowed = false;
        foreach (var rule in array) {
            if (rule["os"] is JObject os) {
                if (os["name"] is { } name && name.ToString() != platform) continue;
                if (os["arch"] is { } required && WindowsJavaDiscovery.Architecture(required.ToString()) != arch) continue;
                if (os["version"] is { } version && !Regex.IsMatch(Environment.OSVersion.Version.ToString(), version.ToString(),
                    RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250))) continue;
            }
            if (rule["features"] is JObject features &&
                features.Properties().Any(p => p.Value.Type != JTokenType.Boolean || (bool)p.Value != Feature(p.Name)))
                continue;
            allowed = (string?)rule["action"] == "allow";
        }
        return allowed;
    }

    public IEnumerable<string> Tokens(JToken? args) {
        if (args == null) yield break;
        if (args is not JArray array) throw new InvalidDataException("启动参数格式无效。");
        foreach (JToken item in array) {
            JToken value = item;
            if (item is JObject group) {
                if (!Matches(group["rules"])) continue;
                value = group["value"] ?? throw new InvalidDataException("缺少启动参数。");
            }
            foreach (var token in value is JArray values ? values.Children() : new[] { value }.AsEnumerable())
                yield return token.Type == JTokenType.String ? token.ToString() : throw new InvalidDataException("启动参数无效。");
        }
    }

    public static string Expand(string argument, IReadOnlyDictionary<string, string> properties) =>
        Regex.Replace(argument, @"\$\{([^}]+)\}", match =>
            properties.TryGetValue(match.Groups[1].Value, out var value) ? value : throw new InvalidDataException("未识别的启动占位符。"));
}

public sealed partial class InstalledGameService {
    private static GameManifestRules RulesFor(JavaInstallation java) =>
        new(PlatformName, java.Architecture, customResolution: true);

    private void VerifyWorld(string game, string world) =>
        QuickPlayWorldRules.WorldPath(game, world, (_, path) => workspace.Check(Path.Combine(path, "level.dat")));

    private ProcessStartInfo Build(InstalledProfile profile, JavaInstallation java, LaunchRequest request,
        OfflineAccount player, string entry, string natives, out byte[]? bridge) {
        var root = workspace.Root;
        string game = profile.GamePath;
        var json = profile.Metadata;
        string classpath = string.Join(Path.PathSeparator, profile.Libraries.Where(item => !item.IsNatives).Select(item => item.LocalPath));
        var pixels = request.Window.Pixels();
        var properties = new Dictionary<string, string> {
            ["auth_player_name"] = player.Name, ["auth_uuid"] = player.Uuid, ["auth_access_token"] = player.Uuid,
            ["auth_session"] = player.Uuid, ["auth_xuid"] = "0", ["clientid"] = "0", ["client_id"] = "0",
            ["user_type"] = "legacy", ["user_properties"] = "{}", ["version_name"] = profile.Name,
            ["version_type"] = (string?)json["type"] ?? "release", ["game_directory"] = game,
            ["natives_directory"] = natives, ["assets_root"] = Path.Combine(root, "assets"),
            ["game_assets"] = Path.Combine(root, "assets", "virtual", "legacy"),
            ["assets_index_name"] = (string?)json["assetIndex"]?["id"] ?? (string?)json["assets"] ?? "legacy",
            ["launcher_name"] = "PCL-Living-Fork", ["launcher_version"] = typeof(InstalledGameService).Assembly.GetName().Version!.ToString(),
            ["library_directory"] = Path.Combine(root, "libraries"), ["classpath"] = classpath, ["classpath_separator"] = Path.PathSeparator.ToString(),
            ["resolution_width"] = pixels.Width.ToString(CultureInfo.InvariantCulture), ["resolution_height"] = pixels.Height.ToString(CultureInfo.InvariantCulture)
        };
        var rules = RulesFor(java);
        string Expand(string arg) => GameManifestRules.Expand(arg, properties);
        var start = new ProcessStartInfo(java.Executable) { UseShellExecute = false, WorkingDirectory = game, CreateNoWindow = true };
        var args = start.ArgumentList;
        args.Add("-Xmx" + request.MemoryMiB.ToString(CultureInfo.InvariantCulture) + "m");
        foreach (var arg in rules.Tokens(json["arguments"]?["jvm"])) {
            if (arg.StartsWith('@') || arg.StartsWith("-javaagent:", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("-agent", StringComparison.OrdinalIgnoreCase)) throw new PlatformNotSupportedException("未授权的 JVM 扩展。");
            if (!arg.StartsWith("-Xmx", StringComparison.OrdinalIgnoreCase)) args.Add(Expand(arg));
        }
        if (!args.Any(arg => arg.StartsWith("-Djava.library.path=", StringComparison.Ordinal))) args.Add("-Djava.library.path=" + natives);
        if (!args.Contains("-cp") && !args.Contains("-classpath") && !args.Contains("--class-path")) {
            args.Add("-cp");
            args.Add(classpath);
        }
        bridge = null;
        var tokens = json["minecraftArguments"] is JValue legacy ? MmcArgumentTokenizer.Tokenize(legacy.ToString()).AsEnumerable()
            : rules.Tokens(json["arguments"]?["game"]);
        // Old manifest targets can contain placeholders owned by other launchers.
        // Remove those tokens before expansion. Never expand the selected world name.
        var gameArgs = tokens.ToList();
        if (request.Server is not null || request.QuickPlayWorld is not null) QuickPlayWorldRules.ClearTargets(gameArgs);
        for (int index = 0; index < gameArgs.Count; index++) gameArgs[index] = Expand(gameArgs[index]);
        gameArgs.AddRange(request.Arguments);
        QuickPlayWorldRules.ApplyTarget(gameArgs, profile.Version, request.QuickPlayWorld, request.Server,
            world => VerifyWorld(game, world));
        bridge = AppendGameArguments(start, java.Version.Major, entry, gameArgs, natives, workspace.Check);
        return start;
    }

    public const string BridgeName = "lf-argv.jar";

    /// <summary>Complete an already validated JVM invocation. The caller publishes any returned bootstrap in its native directory.</summary>
    public static byte[]? AppendGameArguments(ProcessStartInfo start, int javaMajor, string entry, List<string> gameArgs,
        string natives, Action<string> validateClasspath, bool useJavaWrapper = false) {
        var args = start.ArgumentList;
        if (OperatingSystem.IsWindows() && javaMajor >= 8 &&
            (useJavaWrapper || JavaArgumentEncoding.LosesText(entry) || args.Any(JavaArgumentEncoding.LosesText) || gameArgs.Any(JavaArgumentEncoding.LosesText))) {
            return PrepareUnicodeLaunch(start, javaMajor, entry, gameArgs, natives, validateClasspath, useJavaWrapper);
        }
        args.Add(entry);
        foreach (string arg in gameArgs) args.Add(arg);
        return null;
    }

    // java.exe can convert even a CreateProcessW command to the active ANSI code page.
    // The bootstrap must be reachable before any Java code can restore the game arguments.
    private static byte[] PrepareUnicodeLaunch(ProcessStartInfo start, int javaMajor, string entry, List<string> gameArgs, string natives,
        Action<string> validateClasspath, bool useJavaWrapper) {
        var args = start.ArgumentList;
        var restored = new Dictionary<string, string>(StringComparer.Ordinal);
        string game = start.WorkingDirectory;
        string bootstrap = MmcRuntimeFiles.RelativeJavaPath(game, Path.Combine(natives, BridgeName));
        if (JavaArgumentEncoding.LosesText(bootstrap)) throw new InvalidDataException("Java 无法打开本次启动的参数支持文件。");
        int cp = -1;
        for (int i = 0; i < args.Count; i++) {
            if (args[i] is "-cp" or "-classpath" or "--class-path") { cp = ++i; continue; }
            if (!args[i].StartsWith("-D", StringComparison.Ordinal)) continue;
            int split = args[i].IndexOf('=');
            string key = split < 0 ? args[i][2..] : args[i][2..split];
            string value = split < 0 ? "" : args[i][(split + 1)..];
            if (key == "user.dir") {
                // Relative class paths must resolve against the verified game directory.
                if (!Path.IsPathFullyQualified(value) || !PathUtils.IsSame(value, game))
                    throw new InvalidDataException("Java 工作目录与游戏目录不一致。");
                args.RemoveAt(i--);
                continue;
            }
            restored.Remove(key); // Java uses the last occurrence of a property.
            if (!JavaArgumentEncoding.LosesText(args[i])) continue;
            restored[key] = value;
            args[i] = args[i].Replace(natives, MmcRuntimeFiles.RelativeJavaPath(game, natives), StringComparison.OrdinalIgnoreCase);
        }
        if (cp < 0 || cp >= args.Count) throw new InvalidDataException("缺少 Java 类路径。");
        restored["java.class.path"] = args[cp];
        string[] paths = args[cp].Split(Path.PathSeparator)
            .Select(item => Path.GetFullPath(item.Length == 0 ? "." : item, game)).ToArray();
        foreach (var path in paths) validateClasspath(path);
        var relative = paths.Select(path => MmcRuntimeFiles.RelativeJavaPath(game, path)).ToArray();
        if (useJavaWrapper) {
            var wrapper = MmcRuntimeFiles.RelativeJavaPath(game, Path.Combine(natives, "JavaWrapper.jar"));
            if (JavaArgumentEncoding.LosesText(wrapper)) throw new IOException("Java 无法打开启动包装器。");
            bootstrap = "-Djava.class.path=" + wrapper + Path.PathSeparator + bootstrap;
            args.RemoveAt(--cp); // The wrapper and the VM must see the same single class path property.
            args.Add("-Doolloo.jlw.tmpdir=" + MmcRuntimeFiles.RelativeJavaPath(game, natives));
            args.Add("-Doolloo.jlw.debug=false");
            if (javaMajor >= 9) {
                args.Add("--add-exports");
                args.Add("cpw.mods.bootstraplauncher/cpw.mods.bootstraplauncher=ALL-UNNAMED");
            }
            args.Add("oolloo.jlw.Wrapper");
            args.Add("-jar");
            args.Add(wrapper);
        }
        args[cp] = bootstrap;
        bool useManifest = relative.Any(JavaArgumentEncoding.LosesText);
        if (!useManifest) args[cp] += Path.PathSeparator + string.Join(Path.PathSeparator, relative);
        args.Add(MmcRuntimeBridgeTransport.EntryPoint);
        args.Add(MmcRuntimeBridgeTransport.Encode(entry, gameArgs, restored));
        if (MmcRuntimeWindowsCommandLine.LengthIncludingTerminator(start.FileName, args) > MmcRuntimeWindowsCommandLine.MaximumLengthIncludingTerminator) {
            args[cp] = bootstrap;
            useManifest = true;
        }
        MmcRuntimeWindowsCommandLine.Validate(start.FileName, args);
        byte[] jar = MmcRuntimeBridgeTransport.CreateJarBytes();
        return useManifest ? AddClasspathManifest(jar, paths) : jar;
    }

    // A version or JAR name itself may also be unrepresentable. JAR manifests
    // accept escaped URLs, with continuation lines limited to 72 bytes.
    private static byte[] AddClasspathManifest(byte[] jar, string[] paths) {
        if (paths.Any(p => p.Contains('*'))) throw new InvalidDataException("Java 类路径清单不支持通配符。");
        using var output = new MemoryStream();
        output.Write(jar);
        using (var zip = new ZipArchive(output, ZipArchiveMode.Update, leaveOpen: true)) {
            using var manifest = new StreamWriter(zip.CreateEntry("META-INF/MANIFEST.MF").Open(), Encoding.ASCII);
            manifest.Write("Manifest-Version: 1.0\r\n");
            string value = "Class-Path: " + string.Join(" ", paths.Select(p =>
                new Uri(Directory.Exists(p) ? Path.TrimEndingDirectorySeparator(p) + Path.DirectorySeparatorChar : p).AbsoluteUri));
            for (int offset = 0; offset < value.Length; offset += 70) {
                if (offset != 0) manifest.Write(' ');
                manifest.Write(value.AsSpan(offset, Math.Min(70, value.Length - offset)));
                manifest.Write("\r\n");
            }
            manifest.Write("\r\n");
        }
        return output.ToArray();
    }
}

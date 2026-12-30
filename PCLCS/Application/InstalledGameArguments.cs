// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// Local version-manifest input, adapted from 58ee3737 macOS/Core/Launch.cs.
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using PCLLF.MMCC.Core;

namespace PCLCS.Applications;

public sealed partial class InstalledGameService {
    private static bool Matches(JToken? rules, string? arch) {
        if (rules == null) return true;
        if (rules is not JArray array) throw new InvalidDataException("版本规则无效。");
        bool allowed = false;
        foreach (var rule in array) {
            if (rule["os"] is JObject os) {
                if (os["name"] is { } name && name.ToString() != PlatformName) continue;
                if (os["arch"] is { } architecture && WindowsJavaDiscovery.Architecture(architecture.ToString()) != arch) continue;
                if (os["version"] is { } version && !Regex.IsMatch(Environment.OSVersion.Version.ToString(), version.ToString(),
                    RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250))) continue;
            }
            if (rule["features"] is JObject features &&
                features.Properties().Any(p => p.Value.Type != JTokenType.Boolean || (bool)p.Value != (p.Name == "has_custom_resolution")))
                continue;
            allowed = (string?)rule["action"] == "allow";
        }
        return allowed;
    }

    private static IEnumerable<string> Tokens(JToken? args, string? arch) {
        if (args == null) yield break;
        if (args is not JArray array) throw new InvalidDataException("启动参数格式无效。");
        foreach (JToken item in array) {
            JToken value = item;
            if (item is JObject group) {
                if (!Matches(group["rules"], arch)) continue;
                value = group["value"] ?? throw new InvalidDataException("缺少启动参数。");
            }
            foreach (var token in value is JArray values ? values.Children() : new[] { value }.AsEnumerable())
                yield return token.Type == JTokenType.String ? token.ToString() : throw new InvalidDataException("启动参数无效。");
        }
    }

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
        string Expand(string arg) => Regex.Replace(arg, @"\$\{([^}]+)\}", match =>
            properties.TryGetValue(match.Groups[1].Value, out var value) ? value : throw new InvalidDataException("未识别的启动占位符。"));
        var start = new ProcessStartInfo(java.Executable) { UseShellExecute = false, WorkingDirectory = game, CreateNoWindow = true };
        var args = start.ArgumentList;
        args.Add("-Xmx" + request.MemoryMiB.ToString(CultureInfo.InvariantCulture) + "m");
        foreach (var arg in Tokens(json["arguments"]?["jvm"], java.Architecture)) {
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
            : Tokens(json["arguments"]?["game"], java.Architecture);
        // Old manifest targets can contain placeholders owned by other launchers.
        // Remove those tokens before expansion. Never expand the selected world name.
        var gameArgs = tokens.ToList();
        if (request.Server is not null || request.QuickPlayWorld is not null) QuickPlayWorldRules.ClearTargets(gameArgs);
        for (int index = 0; index < gameArgs.Count; index++) gameArgs[index] = Expand(gameArgs[index]);
        gameArgs.AddRange(request.Arguments);
        QuickPlayWorldRules.ApplyTarget(gameArgs, profile.Version, request.QuickPlayWorld, request.Server,
            world => VerifyWorld(game, world));
        if (OperatingSystem.IsWindows() && java.Version.Major >= 8 &&
            (JavaArgumentEncoding.LosesText(entry) || args.Any(JavaArgumentEncoding.LosesText) || gameArgs.Any(JavaArgumentEncoding.LosesText))) {
            bridge = PrepareUnicodeLaunch(start, entry, gameArgs, natives);
            return start;
        }
        args.Add(entry);
        foreach (string arg in gameArgs) args.Add(arg);
        return start;
    }

    private const string BridgeName = "lf-argv.jar";

    // java.exe can convert even a CreateProcessW command to the active ANSI code page.
    // The bootstrap must be reachable before any Java code can restore the game arguments.
    private byte[] PrepareUnicodeLaunch(ProcessStartInfo start, string entry, List<string> gameArgs, string natives) {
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
        foreach (var path in paths) workspace.Check(path);
        var relative = paths.Select(path => MmcRuntimeFiles.RelativeJavaPath(game, path)).ToArray();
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

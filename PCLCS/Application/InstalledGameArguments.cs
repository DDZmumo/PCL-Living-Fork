// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// Local version-manifest input, adapted from 58ee3737 macOS/Core/Launch.cs.
using System.Diagnostics;
using System.Globalization;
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
        OfflineAccount player, string entry, string natives) {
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
        args.Add(entry);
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
        foreach (string arg in gameArgs) args.Add(arg);
        return start;
    }
}

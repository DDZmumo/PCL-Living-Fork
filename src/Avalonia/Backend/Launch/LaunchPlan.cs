using System.Diagnostics;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using PCLCS.Applications;
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Backend;

public static partial class LaunchPlan
{
    private static GameManifestRules Rules(DesktopTarget target, bool demo) =>
        new(target.MinecraftOS, target.JavaArch, demo);

    public static bool Allowed(JToken? rules, bool demo = true, DesktopTarget? target = null) =>
        Rules(target ?? DesktopTarget.Current, demo).Matches(rules);

    static async Task<string> RequiredFileAsync(string folder, string? relative, JToken? metadata, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(relative) || relative.Contains('\\') || relative.Contains(':') ||
            relative.Split('/').Any(part => part is "" or ".." or "."))
            throw new InvalidDataException($"无效的依赖路径：{relative}");
        var file = new FileInfo(LibraryFiles.Child(folder, relative));
        if (!file.Exists || file.Length == 0) throw new FileNotFoundException($"缺少文件：{file.FullName}");
        try
        {
            await InstalledGameService.VerifyFileAsync(file.FullName, (long?)metadata?["size"],
                (string?)metadata?["sha1"], token).ConfigureAwait(false);
        }
        catch (InvalidDataException error)
        {
            throw new InvalidDataException($"{error.Message} {file.FullName}", error);
        }
        return file.FullName;
    }

    public static bool IncludesLibrary(JToken library, DesktopTarget target) =>
        Allowed(library["rules"], target: target) && target.IncludesArtifact((string?)library["downloads"]?["artifact"]?["path"]);

    private static IEnumerable<string> Arguments(JArray array, Dictionary<string, string> values, bool demo, DesktopTarget target) =>
        Rules(target, demo).Tokens(array).Select(arg => GameManifestRules.Expand(arg, values));

    public static JObject ValidateIsolation(Instance instance)
    {
        return DesktopGameProfile.Reopen(instance).Metadata;
    }

    internal static void ValidateAccount(LaunchOptions options, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (options.Access == PCLCS.LaunchAccess.Cancel) throw new OperationCanceledException(token);
        if (options.External != null && options.Account != null) throw new InvalidDataException("请仅选择一个登录账号。");
        if (options.Account?.Expires <= DateTimeOffset.UtcNow) throw new IOException("正版会话已过期，请重新登录。");
        if (options.External?.Expires <= DateTimeOffset.UtcNow) throw new IOException("外置登录已过期，请重新登录。");
        if (options.Account == null && (options.World != null || options.Server != null))
            throw new IOException("快速进入存档或服务器需要已验证的正版账号。");
    }

    public static async Task<ProcessStartInfo> CreateAsync(Instance instance, JavaRuntime runtime, string player,
        string natives, CancellationToken token = default, LaunchOptions? options = null, DesktopTarget? target = null,
        Action<byte[]>? supportJar = null, Action<IReadOnlyList<PCLCS.LegacyMinecraftLibrary>>? resolvedLibraries = null,
        Action<string, byte[]>? runtimeComponent = null, bool localSkin = false)
    {
        options ??= new();
        ValidateAccount(options, token);
        target ??= DesktopTarget.Current;
        var account = options.Account;
        var external = options.External;
        bool demo = account == null && options.Access == PCLCS.LaunchAccess.Demo;
        if (!instance.Accepts(runtime, target))
            throw new InvalidDataException($"请使用 {target.Label} {target.JavaArch} Java {instance.Java}。");
        if (instance.Problem != null) throw new InvalidDataException(instance.Problem);
        player = account?.Name ?? external?.Name ?? player.Trim();
        if (external != null && (player.Length is 0 or > 16 || player.Any(c => !char.IsLetterOrDigit(c) && c != '_')))
            throw new InvalidDataException("外置登录角色名称无效。");
        if (external == null && !Regex.IsMatch(player, @"\A[A-Za-z0-9_]{1,16}\z"))
            throw new InvalidDataException("玩家名称限 1–16 位英文字母、数字或下划线。");
        var root = instance.Root;
        if (root.Contains(target.ClasspathSeparator) || instance.Id.Contains(target.ClasspathSeparator))
            throw new IOException($"游戏路径不能含有 Java 类路径分隔符 {target.ClasspathSeparator}。");
        var profile = DesktopGameProfile.Reopen(instance, token, checkIsolation: false);
        var json = profile.Metadata;
        string main = profile.MainClass();
        string? legacy = (string?)json["minecraftArguments"];
        var jvm = json["arguments"]?["jvm"] as JArray;
        var game = json["arguments"]?["game"] as JArray;
        string index = await GameFilePreparation.IndexNameAsync(root, json, token).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(legacy) && (jvm == null || game == null))
            throw new InvalidDataException("版本配置缺少游戏参数。");
        var version = profile.Minecraft;
        var offline = account == null && external == null ? OfflineLoginPolicy.Authorize(player, version.Vanilla, false) : null;
        var java = new JavaInstallation(runtime.Path, runtime.ProbedVersion ?? new Version(runtime.Major, 0),
            runtime.Arch, runtime.Machine);
        if (JavaCatalog.SelectForInstance([java], new(0, null), version, json) == null)
            throw new InvalidDataException("当前 Java 不符合此实例及加载器的版本要求。");
        var assets = Path.Combine(root, "assets");
        await RequiredFileAsync(Path.Combine(assets, "indexes"), index + ".json", json["assetIndex"], token);
        string libraryRoot = Path.Combine(root, "libraries");
        var libraries = ResolveLibraries(profile, target, token);
        await VerifyLibraries(libraries, options.FastPrepare, token).ConfigureAwait(false);
        var client = await RequiredFileAsync(instance.ClientFolder, (instance.ClientVersion ?? instance.Id) + ".jar",
            json["downloads"]?["client"], token).ConfigureAwait(false);
        var files = libraries.Where(l => !l.IsNatives).Select(l => l.LocalPath).Append(client).ToArray();
        resolvedLibraries?.Invoke(libraries);
        var values = new Dictionary<string, string> {
            ["natives_directory"] = natives, ["launcher_name"] = "PCLLF", ["launcher_version"] = "modern-preview",
            ["classpath"] = string.Join(target.ClasspathSeparator, files), ["classpath_separator"] = target.ClasspathSeparator.ToString(), ["version_name"] = instance.Id,
            ["assets_root"] = assets, ["assets_index_name"] = index, ["game_directory"] = instance.Data,
            ["library_directory"] = libraryRoot, ["libraries_directory"] = libraryRoot, ["primary_jar"] = client,
            ["game_assets"] = Path.Combine(assets, "virtual", "legacy"), ["user_properties"] = "{}",
            ["auth_player_name"] = player, ["auth_uuid"] = account?.Id ?? external?.Id ??
                (PCLCS.OfflinePlayerUuid.TryNormalize(options.OfflineUuid, out var id) ? id : offline!.Uuid),
            ["auth_access_token"] = account?.Token ?? external?.Token ?? "0", ["auth_xuid"] = account?.Xuid ?? "0", ["clientid"] = account?.ClientId ?? "0",
            ["user_type"] = account != null ? "msa" : external != null ? "mojang" : "legacy", ["version_type"] = string.IsNullOrWhiteSpace(options.Information) || options.Information.StartsWith('-')
                ? "release" : options.Information
        };
        values["auth_session"] = values["access_token"] = values["auth_access_token"];
        values["client_id"] = values["clientid"];
        var start = new ProcessStartInfo(runtime.Path) {
            WorkingDirectory = instance.Data, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        var args = start.ArgumentList;
        args.Add("-Xms256M");
        args.Add($"-Xmx{Math.Clamp(options.Memory, WorkspaceData.MinimumMemoryMiB, WorkspaceData.MaximumMemoryMiB)}M");
        foreach (var arg in options.Advanced.JvmArguments(runtime)) args.Add(arg);
        AddJvmArguments(args, profile, jvm, values, files, demo, external != null || localSkin, target);
        if (json["logging"]?["client"]?["file"] is JObject log)
        {
            var config = await RequiredFileAsync(Path.Combine(assets, "log_configs"), (string?)log["id"], log, token);
            args.Add("-Dlog4j.configurationFile=" + config);
        }
        if (external != null)
        {
            // Only the host can supply the agent. The relative path is an ASCII
            // session leaf even when the game path contains '=' or Unicode.
            string folder = Path.GetRelativePath(instance.Data, natives);
            if (!LaunchNativeDirectory.IsLocalName(folder) ||
                !Uri.TryCreate(external.Server, UriKind.Absolute, out var endpoint) || endpoint.Scheme != "https" ||
                endpoint.UserInfo.Length != 0 || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0)
                throw new InvalidDataException("外置登录的认证配置无效。");
            args.Add($"-javaagent:{folder}/{ExternalSession.InjectorName}={endpoint.AbsoluteUri.TrimEnd('/')}");
            if (target.Windows) args.Add("-Djavax.net.ssl.trustStoreType=WINDOWS-ROOT");
            args.Add("-Dauthlibinjector.side=client");
            args.Add("-Dauthlibinjector.noLogFile=true");
            args.Add("-Dauthlibinjector.yggdrasil.prefetched=" + external.MetadataBase64);
        }
        LaunchSupport? support = null;
        if (runtimeComponent != null && supportJar != null)
        {
            support = LaunchSupport.Resolve(profile, runtime.Major, libraries, options.Advanced);
            support.Prepare(instance.Data, natives, args, runtimeComponent);
        }
        var gameArgs = string.IsNullOrWhiteSpace(legacy) ? Arguments(game!, values, demo, target).ToList()
            : PCLLF.MMCC.Core.MmcArgumentTokenizer.Tokenize(legacy).Select(a => GameManifestRules.Expand(a, values)).ToList();
        gameArgs.AddRange(options.Advanced.GameArguments());
        if (demo)
        {
            if (!gameArgs.Contains("--demo")) gameArgs.Add("--demo");
            if (!gameArgs.Contains("--disableMultiplayer")) gameArgs.Add("--disableMultiplayer");
        }
        if (options.Fullscreen) gameArgs.Add("--fullscreen");
        else if (options.Width is > 0 and <= 99999 && options.Height is > 0 and <= 99999)
        {
            gameArgs.AddRange(["--width", options.Width.ToString(), "--height", options.Height.ToString()]);
        }
        PCLCS.QuickPlayWorldRules.ApplyTarget(gameArgs, version,
            options.World == null ? null : LibraryFiles.Leaf(options.World), options.Server);
        if (supportJar == null)
        {
            // Read-only plans expose their expanded arguments without any machine-specific transport.
            args.Add(main);
            foreach (var arg in gameArgs) args.Add(arg);
        }
        else if (InstalledGameService.AppendGameArguments(start, runtime.Major, main, gameArgs, natives, path =>
        {
            if (!files.Contains(path, StringComparer.OrdinalIgnoreCase)) throw new IOException("Java 类路径已更改。");
        }, useJavaWrapper: support?.Wrapper == true) is { } bridge) supportJar(bridge);
        if (target.Windows && supportJar != null) PCLCS.MmcRuntimeWindowsCommandLine.Validate(start.FileName, args);
        return start;
    }
}

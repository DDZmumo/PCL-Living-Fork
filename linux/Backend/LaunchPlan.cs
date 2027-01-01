using System.Diagnostics;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using PCLCS.Applications;
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Backend;

// 1.20.1 ships LWJGL natives as classpath JARs. LWJGL extracts them at runtime.
public static class LaunchPlan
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
        var file = new FileInfo(Path.Combine(folder, relative));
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

    internal static JObject ValidateIsolation(Instance instance)
    {
        var metadata = InstanceService.Read(instance.Folder, instance.Id);
        var isolated = InstanceCatalogService.ResolveInstanceIsolation(instance.Folder, metadata.Value<bool?>("pcllfIsolated"));
        if (isolated != instance.Isolated)
            throw new IOException("版本隔离设置已更改，请刷新并重新选择实例。");
        return metadata;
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
        Action<byte[]>? supportJar = null)
    {
        options ??= new();
        ValidateAccount(options, token);
        target ??= DesktopTarget.Current;
        var account = options.Account;
        var external = options.External;
        bool demo = account == null && options.Access == PCLCS.LaunchAccess.Demo;
        if (!runtime.Supports(instance.Java, target))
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
        var json = InstanceService.Read(instance.Folder, instance.Id);
        string main = instance.Fabric == null ? "net.minecraft.client.main.Main" : "net.fabricmc.loader.impl.launch.knot.KnotClient";
        if (!InstanceService.IsModern(instance.Version) || (string?)json["id"] != instance.Version || json["inheritsFrom"] != null ||
            (string?)json["mainClass"] != main || json["arguments"]?["jvm"] is not JArray jvm ||
            json["arguments"]?["game"] is not JArray game || json["assetIndex"]?["id"] is not JValue index)
            throw new InvalidDataException("版本配置不完整，或主类不受支持。");

        var version = new PCLCS.McVersion(instance.Id, json);
        var offline = account == null && external == null ? OfflineLoginPolicy.Authorize(player, version.Vanilla, false) : null;
        var java = new JavaInstallation(runtime.Path, runtime.ProbedVersion ?? new Version(runtime.Major, 0),
            runtime.Arch, runtime.Machine);
        if (JavaCatalog.SelectForInstance([java], new(0, null), version, json) == null)
            throw new InvalidDataException("当前 Java 不符合此实例及加载器的版本要求。");
        var assets = Path.Combine(root, "assets");
        await RequiredFileAsync(Path.Combine(assets, "indexes"), index + ".json", json["assetIndex"], token);
        var libraries = new List<(string? Path, JToken? Metadata)>();
        foreach (var library in json["libraries"]!)
        {
            token.ThrowIfCancellationRequested();
            if (!IncludesLibrary(library, target)) continue;
            var artifact = library["downloads"]?["artifact"];
            var path = (string?)artifact?["path"];
            if (path?.Contains(target.ClasspathSeparator) == true) throw new InvalidDataException("依赖路径含有类路径分隔符。");
            libraries.Add((path, artifact));
        }
        // Classpath order is significant even when independent hashes finish out of order.
        var files = new string[libraries.Count + 1];
        string libraryRoot = Path.Combine(root, "libraries");
        async ValueTask VerifyLibrary(int i, CancellationToken ct)
        {
            var (path, metadata) = libraries[i];
            files[i] = await RequiredFileAsync(libraryRoot, path, metadata, ct).ConfigureAwait(false);
        }
        if (options.FastPrepare && libraries.Count > 1)
            await Parallel.ForEachAsync(Enumerable.Range(0, libraries.Count),
                new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = token }, VerifyLibrary).ConfigureAwait(false);
        else
            for (int i = 0; i < libraries.Count; i++) await VerifyLibrary(i, token).ConfigureAwait(false);
        files[^1] = await RequiredFileAsync(instance.Folder, instance.Id + ".jar", json["downloads"]?["client"], token);
        var values = new Dictionary<string, string> {
            ["natives_directory"] = natives, ["launcher_name"] = "PCLLF", ["launcher_version"] = "modern-preview",
            ["classpath"] = string.Join(target.ClasspathSeparator, files), ["classpath_separator"] = target.ClasspathSeparator.ToString(), ["version_name"] = instance.Id,
            ["assets_root"] = assets, ["assets_index_name"] = index.ToString(), ["game_directory"] = instance.Data,
            ["auth_player_name"] = player, ["auth_uuid"] = account?.Id ?? external?.Id ??
                (PCLCS.OfflinePlayerUuid.TryNormalize(options.OfflineUuid, out var id) ? id : offline!.Uuid),
            ["auth_access_token"] = account?.Token ?? external?.Token ?? "0", ["auth_xuid"] = account?.Xuid ?? "0", ["clientid"] = account?.ClientId ?? "0",
            ["user_type"] = account != null ? "msa" : external != null ? "mojang" : "legacy", ["version_type"] = string.IsNullOrWhiteSpace(options.Information) || options.Information.StartsWith('-')
                ? "release" : options.Information
        };
        var start = new ProcessStartInfo(runtime.Path) {
            WorkingDirectory = instance.Data, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        var args = start.ArgumentList;
        args.Add("-Xms256M");
        args.Add($"-Xmx{Math.Clamp(options.Memory, WorkspaceData.MinimumMemoryMiB, WorkspaceData.MaximumMemoryMiB)}M");
        foreach (var arg in options.Advanced.JvmArguments(runtime)) args.Add(arg);
        foreach (var arg in Arguments(jvm, values, demo, target))
        {
            bool platformArgument = target.Family == DesktopFamily.MacOS && arg == "-XstartOnFirstThread" ||
                target.Windows && arg == "-XX:HeapDumpPath=MojangTricksIntelDriversForPerformance_javaw.exe_minecraft.exe.heapdump";
            if (arg.StartsWith("-Dauthlibinjector.", StringComparison.OrdinalIgnoreCase) ||
                external != null && (arg.StartsWith("-Duser.dir=", StringComparison.Ordinal) ||
                    arg.StartsWith("-Djava.system.class.loader=", StringComparison.Ordinal)) ||
                !platformArgument && !arg.StartsWith("-D", StringComparison.Ordinal) && arg != "-cp" && arg != values["classpath"])
                throw new InvalidDataException("检测到非原版 JVM 参数。");
            args.Add(arg);
        }
        int cp = args.IndexOf("-cp");
        if (cp < 0 || cp + 1 >= args.Count || args[cp + 1] != values["classpath"])
            throw new InvalidDataException("版本信息缺少 Java 类路径。");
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
        var gameArgs = Arguments(game, values, demo, target).ToList();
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
        if (options.World != null) gameArgs.AddRange(["--quickPlaySingleplayer", LibraryFiles.Leaf(options.World)]);
        if (options.Server != null) gameArgs.AddRange(["--quickPlayMultiplayer", options.Server]);
        if (supportJar == null)
        {
            // Read-only plans expose their expanded arguments without any machine-specific transport.
            args.Add(main);
            foreach (var arg in gameArgs) args.Add(arg);
        }
        else if (InstalledGameService.AppendGameArguments(start, runtime.Major, main, gameArgs, natives, path =>
        {
            if (!files.Contains(path, StringComparer.OrdinalIgnoreCase)) throw new IOException("Java 类路径已更改。");
        }) is { } bridge) supportJar(bridge);
        if (target.Windows && supportJar != null) PCLCS.MmcRuntimeWindowsCommandLine.Validate(start.FileName, args);
        return start;
    }
}

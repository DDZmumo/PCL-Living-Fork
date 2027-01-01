// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Backend;

/// <summary>The batch file identifies a saved, local offline launch. It supplies no paths,
/// JVM options, account fields or game arguments to the host.</summary>
public static class LaunchScriptExport
{
    public const string Command = "--launch-script";
    private const string Executable = "PCLLF.Desktop.Windows.exe";
    private const string Stale = "启动器、账号、Java 或实例设置已变化，请在当前实例的概览中重新导出启动脚本。";
    private sealed record Plan(Instance Game, string Player, string Java, LaunchOptions Options, string Host, string Key);

    internal static string Ticket(LaunchAccess access, string hash)
    {
        if (hash.Length != 64 || !hash.All(char.IsAsciiHexDigitUpper)) throw new IOException("启动脚本标识无效。");
        return access switch {
            LaunchAccess.Demo => "LF1-D-" + hash,
            LaunchAccess.Proceed => "LF1-O-" + hash,
            _ => throw new IOException("未确认离线登录或试玩。")
        };
    }

    internal static (LaunchAccess Access, string Hash) Parse(string key)
    {
        if (key.Length != 70) throw new IOException("启动脚本格式无效。");
        var mode = key[4] == 'D' ? LaunchAccess.Demo : LaunchAccess.Proceed;
        var hash = key[6..];
        if (Ticket(mode, hash) != key) throw new IOException("启动脚本格式无效。");
        return (mode, hash);
    }

    internal static string Render(string host, string key)
    {
        _ = Parse(key);
        // The only non-constant path in the batch is this installation's apphost.
        // Do not rely on escaping arbitrary cmd.exe expansion or redirection syntax.
        if (host.Length is < 4 or > 1024 || !char.IsAsciiLetter(host[0]) || host[1..3] != @":\" ||
            !host.EndsWith("\\" + Executable, StringComparison.OrdinalIgnoreCase) ||
            host.Any(c => char.IsControl(c) || "%!\"&^|<>*/?".Contains(c)) || host.AsSpan(2).Contains(':') ||
            host[3..].Split('\\').Any(part => part is "" or "." or ".."))
            throw new IOException("启动器安装路径不适合批处理脚本，请使用不含命令行特殊字符的本地路径。");
        return "@echo off\r\nsetlocal EnableExtensions DisableDelayedExpansion\r\n" +
            "\"%SystemRoot%\\System32\\chcp.com\" 65001 >nul || exit /b 1\r\n" +
            $"\"{host}\" {Command} {key}\r\n" +
            "if not errorlevel 1 exit /b 0\r\n" +
            "echo 启动失败。请从启动器检查本地实例、离线账号和 Java，设置变化后请重新导出。\r\n" +
            "pause\r\nexit /b 1\r\n";
    }

    internal static Profile OfflinePlayer(Instance game, Preferences settings, WorkspaceData data, LaunchAccess access)
    {
        if (!game.HasDataDirectory || settings.GameRoot != game.Root ||
            data.Selections.GetValueOrDefault(game.Root) != game.Id || !data.Games.TryGetValue(game.Folder, out var local))
            throw new IOException(Stale);
        if (!local.AllowsLogin(null, null)) throw new IOException("此实例已固定在线登录方式，无法导出离线脚本。");
        if (access != LaunchAccess.Demo && (access != LaunchAccess.Proceed || OfflineLoginPolicy.RequiresDemoDecision(data.HintBuy)))
            throw new IOException("请先完成正版验证或明确选择试玩。");
        string? player = local.Profile ?? data.ProfileName;
        if (player == null || data.ProfileName != settings.Player) throw new IOException(Stale);
        var matches = data.Profiles.Where(p => p.Name == player).Take(2).ToArray();
        if (matches.Length != 1) throw new IOException(Stale);
        return matches[0];
    }

    private static void Local(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") || path.StartsWith("//") ||
            path.AsSpan(2).Contains(':') || new DriveInfo(Path.GetPathRoot(path)!).DriveType != DriveType.Fixed)
            throw new IOException("启动脚本只支持本机固定磁盘上的启动器、配置、Java 和游戏。");
        CloneService.NoLinks(path);
    }

    private static async Task<string> Digest(string path, CancellationToken token)
    {
        Local(path);
        await using var input = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(input, token).ConfigureAwait(false));
    }

    private static async Task<Plan> ReadAsync(LaunchAccess access, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("启动脚本目前仅支持 Windows 独立宿主。");
        var host = Path.Combine(AppContext.BaseDirectory, Executable);
        Local(host);
        if (!string.Equals(Environment.ProcessPath, host, StringComparison.OrdinalIgnoreCase) || !File.Exists(host))
            throw new IOException("请使用 Windows 独立宿主 PCLLF.Desktop.Windows.exe 打开后导出。");
        Local(DesktopPaths.Config);
        Local(DesktopPaths.Data);
        Local(DesktopPaths.Logs);
        var preferences = Path.Combine(DesktopPaths.Config, "settings.json");
        var workspace = Path.Combine(DesktopPaths.Config, "workspace.json");
        var prefHash = await Digest(preferences, token);
        var dataHash = await Digest(workspace, token);
        var settings = Preferences.Load();
        var data = WorkspaceData.Load();
        DesktopPaths.ConfigureCache(data.CacheFolder);
        Local(DesktopPaths.Cache);
        string root = settings.GameRoot;
        Local(root);
        if (!data.Selections.TryGetValue(root, out var id)) throw new IOException(Stale);
        InstanceInstaller.ValidateName(LibraryFiles.Leaf(id));
        string folder = LibraryFiles.Child(root, "versions/" + id);
        Local(folder);
        Local(Path.Combine(folder, id + ".json"));
        var binding = DirectoryBinding.Capture(folder);
        var game = new InstanceService().Scan(root, token).SingleOrDefault(item => item.Id == id) ?? throw new IOException(Stale);
        var profile = OfflinePlayer(game, settings, data, access);
        var local = data.For(game);
        // Replaying a launch cannot run a new discovery scan or choose an unconfirmed executable.
        if (local.EffectiveJavaMode == 1 || local.EffectiveJavaMode == 2 && string.IsNullOrEmpty(local.FolderJava))
            throw new IOException("脚本需要固定的 Java 路径，请先在实例 Java 设置中指定。");
        string java = local.ResolveJava(game, settings.JavaPath, []);
        if (string.IsNullOrWhiteSpace(java) || !Path.GetFileName(java).Equals("java.exe", StringComparison.OrdinalIgnoreCase))
            throw new IOException("请先选择本地 Java。");
        Local(java);
        if (local.EffectiveJavaMode == 2) GameSettings.CheckInstanceJava(game, java);
        if (data.WindowMode == 2 && !(local.Fullscreen ?? data.Fullscreen))
            throw new IOException("启动脚本没有启动器窗口，请先改用默认或自定义游戏窗口大小。");
        InstalledGameService.VerifyOrdinaryInstance(folder, token);
        var metadata = DesktopGameProfile.Reopen(game, token);
        await CheckLocalInputs(game, metadata, token).ConfigureAwait(false);
        int memory = data.ResolveMemory(local);
        var options = new LaunchOptions(memory, local.Fullscreen ?? data.Fullscreen, Information:
            string.IsNullOrWhiteSpace(local.Information) ? data.Information : local.Information,
            Priority: data.Priority, Width: data.WindowMode == 3 ? data.WindowWidth : 0,
            Height: data.WindowMode == 3 ? data.WindowHeight : 0, OfflineUuid: profile.PlayerId,
            CheckMods: data.CheckMods, AutoFill: false, Access: access)
        {
            Advanced = data.LaunchSettings(local, memory),
            InstanceFolderJava = local.EffectiveJavaMode == 2,
            FastPrepare = data.FastPrepare,
            DefaultChinese = data.DefaultChinese,
            MaximizeWindow = data.WindowMode == 4 && !(local.Fullscreen ?? data.Fullscreen),
            Backups = data.BackupPolicy(local),
            Personal = data.PersonalSync && !local.PersonalIndependent ? new DesktopPersonalSettings(data, game) : null
        };
        var identity = JsonSerializer.SerializeToUtf8Bytes(new {
            Schema = 1, Access = access, Environment.MachineName, Environment.UserDomainName, Environment.UserName,
            Host = host, Build = typeof(LaunchScriptExport).Assembly.ManifestModule.ModuleVersionId,
            DesktopPaths.Config, game.Folder, game.Data, game.Version, game.Fabric, game.Component, game.LiteLoader, game.OptiFine, game.Java, profile.Name, profile.PlayerId,
            Created = Directory.GetCreationTimeUtc(folder).Ticks, Executable = java, JavaDigest = await Digest(java, token),
            Manifest = await Digest(Path.Combine(folder, id + ".json"), token),
            EffectiveManifest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                metadata.Metadata.ToString(Newtonsoft.Json.Formatting.None)))),
            Client = await Digest(game.ClientFile, token),
            Settings = prefHash, Workspace = dataHash
        });
        binding.Validate();
        if (prefHash != await Digest(preferences, token) || dataHash != await Digest(workspace, token))
            throw new IOException(Stale);
        return new(game, profile.Name, java, options, host, Ticket(access, Convert.ToHexString(SHA256.HashData(identity))));
    }

    private static async Task CheckLocalInputs(Instance game, DesktopGameProfile profile, CancellationToken token)
    {
        var metadata = profile.Metadata;
        Local(game.ClientFile);
        foreach (var library in LaunchPlan.ResolveLibraries(profile, DesktopTarget.Current, token))
        {
            token.ThrowIfCancellationRequested();
            Local(library.LocalPath);
        }
        var index = await GameFilePreparation.IndexNameAsync(game.Root, metadata, token).ConfigureAwait(false);
        _ = LibraryFiles.Child(game.Root, "assets/indexes/" + index + ".json");
        if ((string?)metadata["logging"]?["client"]?["file"]?["id"] is { } file)
            _ = LibraryFiles.Child(game.Root, "assets/log_configs/" + file);
        _ = LibraryFiles.Child(game.Data, "mods");
    }

    public static async Task ExportAsync(Instance game, string player, string javaPath, LaunchAccess access,
        string target, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("仅支持 Windows 启动脚本。");
        Local(target);
        if (Path.Exists(target)) throw new IOException("文件已存在，请选择新的脚本名称。");
        var plan = await ReadAsync(access, token);
        if (game.Folder != plan.Game.Folder || game.Data != plan.Game.Data || game.Version != plan.Game.Version ||
            game.Loader != plan.Game.Loader || player != plan.Player || javaPath != plan.Java)
            throw new IOException(Stale);
        var runtime = await new JavaDiscovery().ProbeAsync(plan.Java, token);
        if (plan.Options.CheckMods && game.HasLoader)
            Dependencies.Inspect(game, token, true, runtime.ProbedVersion);
        var natives = LaunchNativeDirectory.Plan(game.Data, DesktopPaths.Cache, windows: true);
        _ = await LaunchPlan.CreateAsync(game, runtime, player, natives, token, plan.Options, supportJar: _ => { });
        if ((await ReadAsync(access, token)).Key != plan.Key) throw new IOException(Stale);
        await WriteNewAsync(target, Render(plan.Host, plan.Key), token);
    }

    internal static async Task WriteNewAsync(string path, string text, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(path) || !path.EndsWith(".bat", StringComparison.OrdinalIgnoreCase))
            throw new IOException("请选择新的本地 .bat 文件。");
        InstanceInstaller.ValidateName(Path.GetFileName(path));
        var folder = DirectoryBinding.Capture(Path.GetDirectoryName(path)!);
        var temp = Path.Combine(folder.LogicalPath, ".lf-script-" + Guid.NewGuid().ToString("N") + ".tmp");
        bool owned = false;
        try
        {
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true))
            {
                owned = true;
                await output.WriteAsync(Encoding.UTF8.GetBytes(text), ct);
            }
            ct.ThrowIfCancellationRequested();
            folder.Validate();
            File.Move(temp, path, overwrite: false);
            owned = false;
        }
        finally { if (owned) { folder.Validate(); File.Delete(temp); } }
    }

    // The dedicated WinExe entry accepts exactly the locally issued fingerprint.
    // File arguments, Java paths, account details and version names are never accepted.
    public static async Task<int> RunAsync(string key)
    {
        try
        {
            var (mode, _) = Parse(key);
            var plan = await ReadAsync(mode, default);
            if (plan.Key != key) return 1;
            string journal = LibraryFiles.Child(DesktopPaths.Logs, "LastGameRun.json");
            if (File.Exists(journal)) InstanceMaintenance.CheckJournal(journal, [plan.Game.Folder, plan.Game.Data]);
            var logs = new DesktopLogs(DesktopPaths.Logs);
            var launcher = new GameLaunchService(new LauncherSession(), new JavaDiscovery(), logs);
            int exit = await launcher.RunAsync(plan.Game, plan.Java, plan.Player, new Progress<string>(), default, plan.Options);
            return exit == 0 ? 0 : 1;
        }
        catch (Exception) { return 1; }
    }
}

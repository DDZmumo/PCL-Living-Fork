// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Backend;

/// <summary>The script identifies a saved, local offline launch. It supplies no paths,
/// JVM options, account fields or game arguments to the host.</summary>
public sealed class LaunchScriptExport(ILaunchScriptPlatform platform, DesktopServices services)
{
    public string Extension => platform.Extension;
    public const string Command = "--launch-script";
    internal const string Executable = "PCLLF.Desktop.Windows.exe";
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

    internal static string CommandLine(string host, string key)
    {
        _ = Parse(key);
        // The only non-constant path in the batch is this installation's apphost.
        // Do not rely on escaping arbitrary cmd.exe expansion or redirection syntax.
        if (host.Length is < 4 or > 1024 || !char.IsAsciiLetter(host[0]) || host[1..3] != @":\" ||
            !host.EndsWith("\\" + Executable, StringComparison.OrdinalIgnoreCase) ||
            host.Any(c => char.IsControl(c) || "%!\"&^|<>*/?".Contains(c)) || host.AsSpan(2).Contains(':') ||
            host[3..].Split('\\').Any(part => part is "" or "." or ".."))
            throw new IOException("启动器安装路径不适合批处理脚本，请使用不含命令行特殊字符的本地路径。");
        return $"\"{host}\" {Command} {key}";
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

    private void Local(string path)
    {
        platform.ValidateLocal(path);
        CloneService.NoLinks(path);
    }

    private async Task<string> Digest(string path, CancellationToken token)
    {
        Local(path);
        await using var input = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(input, token).ConfigureAwait(false));
    }

    private async Task<Plan> ReadAsync(LaunchAccess access, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var host = platform.LocateHost();
        Local(host);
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
        if (string.IsNullOrWhiteSpace(java) || !Path.GetFileName(java).Equals(DesktopTarget.Current.JavaFile,
                DesktopTarget.Current.Windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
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

    private async Task CheckLocalInputs(Instance game, DesktopGameProfile profile, CancellationToken token)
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

    public async Task ExportAsync(Instance game, string player, string javaPath, LaunchAccess access,
        string target, CancellationToken token)
    {
        PackGuard.ThrowIfLocked(PackFeature.Export);
        token.ThrowIfCancellationRequested();
        Local(target);
        if (Path.Exists(target)) throw new IOException("文件已存在，请选择新的脚本名称。");
        var plan = await ReadAsync(access, token);
        if (game.Folder != plan.Game.Folder || game.Data != plan.Game.Data || game.Version != plan.Game.Version ||
            game.Loader != plan.Game.Loader || player != plan.Player || javaPath != plan.Java)
            throw new IOException(Stale);
        var runtime = await new JavaDiscovery(services.Java).ProbeAsync(plan.Java, token);
        if (plan.Options.CheckMods && game.HasLoader)
            Dependencies.Inspect(game, token, true, runtime.ProbedVersion);
        var natives = LaunchNativeDirectory.Plan(game.Data, DesktopPaths.Cache, windows: DesktopTarget.Current.Windows);
        _ = await LaunchPlan.CreateAsync(game, runtime, player, natives, token, plan.Options, supportJar: _ => { });
        if ((await ReadAsync(access, token)).Key != plan.Key) throw new IOException(Stale);
        await WriteNewAsync(target, platform.Render(plan.Host, plan.Key), token, Extension);
    }

    internal static async Task WriteNewAsync(string path, string text, CancellationToken ct, string extension = "bat")
    {
        ct.ThrowIfCancellationRequested();
        if (extension is not ("bat" or "sh" or "command") || !Path.IsPathFullyQualified(path) ||
            !path.EndsWith("." + extension, StringComparison.OrdinalIgnoreCase))
            throw new IOException("请选择与当前平台脚本格式匹配的新文件。");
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
            if (!OperatingSystem.IsWindows() && extension is "sh" or "command")
                File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.Move(temp, path, overwrite: false);
            owned = false;
        }
        finally { if (owned) { folder.Validate(); File.Delete(temp); } }
    }

    // Workers do not start a second window or receive activations. Keep the
    // profile lease on this thread for the lifetime of the game.
    public static int RunWorker(string[] args, DesktopHostServices host)
    {
        if (args is not [Command, var key] || host.LaunchScripts == null) return 1;
        try
        {
            _ = Parse(key);
            using var lease = DesktopSession.TryAcquireWorker(DesktopPaths.Config);
            if (lease != null && new LaunchScriptExport(host.LaunchScripts, host).RunAsync(key).GetAwaiter().GetResult() == 0)
                return 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { }
        Console.Error.WriteLine("启动失败。请关闭当前启动器，确认本地实例、离线账号和 Java。设置变化后请重新导出。");
        return 1;
    }

    // The dedicated worker accepts exactly the locally issued fingerprint.
    // File arguments, Java paths, account details and version names are never accepted.
    public async Task<int> RunAsync(string key)
    {
        try
        {
            var (mode, _) = Parse(key);
            var plan = await ReadAsync(mode, default);
            if (plan.Key != key) return 1;
            string journal = LibraryFiles.Child(DesktopPaths.Logs, "LastGameRun.json");
            if (File.Exists(journal)) InstanceMaintenance.CheckJournal(journal, [plan.Game.Folder, plan.Game.Data]);
            var logs = new DesktopLogs(DesktopPaths.Logs);
            var launcher = new GameLaunchService(new LauncherSession(), new JavaDiscovery(services.Java), logs, services);
            int exit = await launcher.RunAsync(plan.Game, plan.Java, plan.Player, new Progress<string>(), default, plan.Options);
            return exit == 0 ? 0 : 1;
        }
        catch (Exception) { return 1; }
    }
}

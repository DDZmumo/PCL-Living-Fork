// SPDX-License-Identifier: MPL-2.0
using System.Text;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Backend;

public sealed partial class GameLaunchService
{
    private async Task<int> RunManagedAsync(Instance game, string javaPath, string player, IProgress<string> log,
        CancellationToken token, LaunchOptions options, IProgress<LaunchProgress>? status)
    {
        var source = game.ManagedSelection;
        if (source == null || game.Problem != null || source.Id != game.ManagedId ||
            source.Instance != game.Id || source.Root != game.Root)
            throw new IOException(game.Problem ?? "MMC 实例身份已变化，请刷新列表后重新选择。");
        status?.Report(new(LaunchPhase.Checking));
        log.Report($"核对 MMC 已发布环境和 Java {game.Java}…");
        var java = await ProbeForLaunchAsync(game, javaPath, options, token).ConfigureAwait(false);
        if (!game.Accepts(java) || options.JavaRange is { } range && !GameSettings.JavaInRange(range, java))
            throw new IOException($"此 MMC 实例需要已发布的 Java {game.Java}。请先选择对应的版本。");
        if (options.External != null) await options.External.ValidateAsync(token).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => RunProcess(null, null, game, options.Account?.Name ?? options.External?.Name ??
                player.Trim(), java, options, log, status, token), token).ConfigureAwait(false);
        }
        catch (ManagedGameDecisionRequiredException ex)
        {
            throw new IOException(ex.Required switch
            {
                ManagedGameDecision.Commands => "此实例有未经确认的命令。请在实例设置中核对启动偏好，未执行任何命令。",
                ManagedGameDecision.Java => "此实例固定了其他 Java。请在实例设置中核对 Java 偏好。",
                _ => "当前系统或 Java 与已发布的环境不同，请在实例设置中确认切换运行环境。"
            }, ex);
        }
    }

    private async Task<GameProcessResult> LaunchManagedAsync(Instance game, string player, JavaRuntime java,
        LaunchOptions options, DesktopGameOutput output, IProgress<string> log, Action<LaunchLifetime> bind, CancellationToken token,
        Action<bool>? setMaximizeWindow = null)
    {
        var account = options.Account;
        var external = options.External;
        var provider = account != null ? AccountProvider.Microsoft : external != null ? AccountProvider.Auth : AccountProvider.Offline;
        var uuid = account?.Id ?? external?.Id ?? OfflineLoginPolicy.Authorize(player, new McVersion(game.Version).Vanilla, false).Uuid;
        if (provider == AccountProvider.Offline && OfflinePlayerUuid.TryNormalize(options.OfflineUuid, out string? custom)) uuid = custom;
        string access = account?.Token ?? external?.Token ?? uuid;
        var credentials = new MmcRuntimeAccountSnapshot(player, uuid, access, "token:" + access + ":" + uuid,
            account == null ? "legacy" : "msa", "{}", external?.ClientId ?? uuid, account?.ClientId, account?.Xuid);
        var appearance = Skins.Capture(player, options, java.Major, log);
        var login = new DesktopManagedLogin(provider, credentials, options.Access, () => LaunchPlan.ValidateAccount(options, token))
        {
            OpenLocalSkin = appearance == null ? null : ct => Skins.OpenAsync(appearance, log, ct),
            OnSkinUnavailable = () => DesktopSkin.Unavailable(log),
            Server = external?.Server,
            Metadata = external == null ? null : Encoding.UTF8.GetString(Convert.FromBase64String(external.MetadataBase64)),
            ExtraGame = [.. options.Advanced.GameArguments()],
            ExtraJvm = [.. options.Advanced.JvmArguments(java)],
            DisableJavaWrapper = options.Advanced.DisableJavaWrapper,
            DisableKeybindPatch = options.Advanced.DisableKeybindPatch,
            Fullscreen = options.Fullscreen, MaximizeWindow = options.MaximizeWindow, OnWindowResolved = setMaximizeWindow,
            OnReserved = bind, Output = output.Receive,
            ReviewPackageCommands = options.ReviewManaged is { } review ? (commands, ct) => review(game, commands, ct) : null,
            ReviewBeforeLaunch = async (data, runtime, ct) =>
            {
                AutomaticBackups.RecoverBeforeLaunch(data, DesktopPaths.Data, log, ct);
                if (options.CheckMods && game.HasLoader)
                {
                    var report = Dependencies.Review(game, data, ct, runtime);
                    await Dependencies.RequireDecision(report, options.ReviewMods, ct).ConfigureAwait(false);
                }
            }
        };
        // Use the same complete-line redactor as the native host. Never cache a live login in the workspace.
        output.Redact = line => login.Redact?.Invoke(line) ?? line;
        bool sized = options.Width is >= 100 and <= 32768 && options.Height is >= 100 and <= 32768;
        var input = new InstalledGameOptions(game.Id, player, java.Path, options.Memory, sized ? options.Width : 854,
            sized ? options.Height : 480, options.Server, options.World,
            options.CheckMods ? DependencyAction.NeedsInput : DependencyAction.Continue)
        {
            UseInstanceMemory = true, UseInstanceWindow = true
        };
        var result = await InstalledGameService.LaunchDesktopManagedAsync(session, game.ManagedSelection!, input,
            login, false, token).ConfigureAwait(false);
        if (result.ProcessId == null || result.ExitCode == null) throw new IOException("未收到 MMC 游戏进程的退出状态。");
        return new(result.ProcessId.Value, result.ExitCode.Value, result.Ready);
    }
}

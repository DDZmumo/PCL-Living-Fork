// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using PCLCS.Applications;
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Backend;

public enum LaunchPhase { Dependencies, Checking, Created, Window, Resources, Ready }
public readonly record struct LaunchProgress(LaunchPhase Phase, Transfer? Transfer = null);

public interface IGameLaunchService
{
    Task<int> RunAsync(Instance instance, string javaPath, string player, IProgress<string> log,
        CancellationToken token, LaunchOptions? options = null, IProgress<LaunchProgress>? status = null);
}

public sealed class GameLaunchService(LauncherSession session, IJavaDiscoveryService discovery, DesktopLogs? logs = null) : IGameLaunchService
{
    public async Task<int> RunAsync(Instance instance, string javaPath, string player, IProgress<string> log,
        CancellationToken token, LaunchOptions? options = null, IProgress<LaunchProgress>? status = null)
    {
        token.ThrowIfCancellationRequested();
        options ??= new();
        var target = new LaunchLocation(instance.Folder, instance.Data);
        var lifetime = session.TryBeginLaunch(target) ?? throw new IOException("实例正在使用，或有其他启动任务正在进行。");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            lifetime.ArmCancellation(stop.Cancel);
            var account = options.Account == null ? new AccountReference(AccountProvider.Offline, options.OfflineUuid)
                : new AccountReference(AccountProvider.Microsoft, options.Account.Id);
            var window = options is { Width: > 0 and <= 99999, Height: > 0 and <= 99999 }
                ? new LaunchWindow(options.Width, options.Height) : new LaunchWindow(854, 480);
            // Capture identities before an asynchronous probe or dependency download.
            // The authenticated command line must never become part of a session snapshot.
            var request = new LaunchRequest(target, instance.Root, account, new(3, javaPath),
                Math.Clamp(options.Memory, 512, 32768), window, [], options.Server, options.World);
            lifetime.Capture(request);
            void ValidateTarget()
            {
                stop.Token.ThrowIfCancellationRequested();
                request.Validate(target);
                InstalledGameService.VerifyOrdinaryInstance(instance.Folder, stop.Token);
            }
            ValidateTarget();
            status?.Report(new(LaunchPhase.Checking));
            log.Report("检查 Java 和实例依赖…");
            var java = await discovery.ProbeAsync(javaPath, stop.Token);
            ValidateTarget();
            if (options.CheckMods && instance.Fabric != null)
            {
                status?.Report(new(LaunchPhase.Dependencies));
                if (options.AutoFill)
                {
                    var download = new Progress<Transfer>(p => status?.Report(new(LaunchPhase.Dependencies, p)));
                    await Catalog.Fill(instance, download, stop.Token);
                }
                log.Report(await Task.Run(() => Dependencies.Inspect(instance, stop.Token, true, java.ProbedVersion), stop.Token));
            }
            ValidateTarget();
            var natives = Path.Combine(DesktopPaths.Cache, "natives", Guid.NewGuid().ToString("N"));
            byte[]? bridge = null;
            var start = await Task.Run(() => LaunchPlan.CreateAsync(instance, java, player, natives, stop.Token, options,
                supportJar: bytes => bridge = bytes), stop.Token);
            ValidateTarget();
            Directory.CreateDirectory(natives);
            var binding = DirectoryBinding.Capture(natives);
            try
            {
                if (bridge != null)
                {
                    binding.Validate();
                    using var stream = new FileStream(Path.Combine(natives, InstalledGameService.BridgeName),
                        FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    stream.Write(bridge);
                }
                ValidateTarget();
                return await RunProcess(lifetime, start, instance, player, java, options, log, status, stop.Token);
            }
            finally
            {
                // A detached Unix child can still own a pipe and use the native files.
                if (!lifetime.PreserveNativeDirectory)
                {
                    try { binding.Validate(); Directory.Delete(natives, recursive: true); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Report(e.Message); }
                }
            }
        }
        finally { lifetime.EndLaunch(); }
    }

    private async Task<int> RunProcess(LaunchLifetime lifetime, ProcessStartInfo start, Instance instance,
        string player, JavaRuntime java, LaunchOptions options, IProgress<string> log,
        IProgress<LaunchProgress>? status, CancellationToken token)
    {
        using var titleStop = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var output = new DesktopGameOutput(log, status, options.Account?.Token);
        Task rename = Task.CompletedTask;
        void Changed(GameProcessSnapshot snapshot)
        {
            if (snapshot.SessionId != lifetime.SessionId) return;
            if (snapshot.Change == GameProcessChange.Created && logs != null)
            {
                logs.Write("选择的 Java：" + java);
                output.Writer = logs.GameOutput();
            }
            if (snapshot.Change == GameProcessChange.Exited) output.Dispose();
            logs?.Backend.RecordGameChange(snapshot, instance.Data, instance.Version, java.Path, token.IsCancellationRequested);
            if (token.IsCancellationRequested) return;
            if (snapshot.Change == GameProcessChange.Ready)
            {
                status?.Report(new(LaunchPhase.Ready));
                return;
            }
            if (snapshot.Change is not (GameProcessChange.Created or GameProcessChange.Followed)) return;
            if (snapshot.Change == GameProcessChange.Created) status?.Report(new(LaunchPhase.Created));
            int pid = snapshot.ProcessId;
            log.Report($"Minecraft {instance.Version} · {java} · 进程 {pid}");
            if (options.Priority is 0 or 2)
            {
                try
                {
                    using var process = Process.GetProcessById(pid);
                    process.PriorityClass = options.Priority == 0 ? ProcessPriorityClass.AboveNormal : ProcessPriorityClass.BelowNormal;
                }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                { log.Report("系统未能更改游戏优先级，保持当前值。" + e.Message); }
            }
            if (snapshot.Change == GameProcessChange.Created && !string.IsNullOrWhiteSpace(options.WindowTitle))
                rename = GameWindow.SetTitle(pid, options.WindowTitle.Replace("{version}", instance.Version)
                    .Replace("{name}", instance.Id).Replace("{user}", player), log, titleStop.Token);
        }
        session.GameChanged += Changed;
        try
        {
            var result = await GameProcessRunner.RunAsync(lifetime, start, token, output.Receive).ConfigureAwait(false);
            if (!result.Ready && result.ExitCode == 0)
                throw new IOException("游戏在就绪前退出，请查看启动日志。");
            return result.ExitCode;
        }
        finally
        {
            session.GameChanged -= Changed;
            titleStop.Cancel();
            await rename.ConfigureAwait(false);
        }
    }
}

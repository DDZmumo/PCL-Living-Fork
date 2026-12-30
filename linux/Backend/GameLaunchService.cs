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

public sealed class GameLaunchService(LauncherSession session, IJavaDiscoveryService discovery) : IGameLaunchService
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
            if (options.CheckMods && instance.Fabric != null)
            {
                status?.Report(new(LaunchPhase.Dependencies));
                if (options.AutoFill)
                {
                    var download = new Progress<Transfer>(p => status?.Report(new(LaunchPhase.Dependencies, p)));
                    await Catalog.Fill(instance, download, stop.Token);
                }
                log.Report(await Task.Run(() => Dependencies.Inspect(instance, stop.Token, true), stop.Token));
            }
            status?.Report(new(LaunchPhase.Checking));
            log.Report("检查 Java 和实例依赖…");
            var java = await discovery.ProbeAsync(javaPath, stop.Token);
            var natives = Path.Combine(DesktopPaths.Cache, "natives", Guid.NewGuid().ToString("N"));
            var start = await Task.Run(() => LaunchPlan.Create(instance, java, player, natives, stop.Token, options), stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(natives);
            try
            {
                request.Validate(new(instance.Folder, start.WorkingDirectory));
                return await RunProcess(lifetime, start, instance, player, java, options, log, status, stop.Token);
            }
            finally
            {
                try { Directory.Delete(natives, recursive: true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Report(e.Message); }
            }
        }
        finally { lifetime.EndLaunch(); }
    }

    // The desktop needs live, redacted output and title/priority hooks. Use the core
    // admission, start and ready contracts while retaining ownership of the two pipes.
    private static async Task<int> RunProcess(LaunchLifetime lifetime, ProcessStartInfo start, Instance instance,
        string player, JavaRuntime java, LaunchOptions options, IProgress<string> log,
        IProgress<LaunchProgress>? status, CancellationToken token)
    {
        using var child = GameProcessRunner.Start(start, info => Process.Start(info)!, token);
        using var titleStop = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task output = Task.CompletedTask, errors = Task.CompletedTask, rename = Task.CompletedTask;
        int ready = 0;
        void Stop()
        {
            try { if (!child.HasExited) child.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) when (child.HasExited) { }
        }
        async Task Pump(StreamReader reader)
        {
            try
            {
                while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
                {
                    log.Report(options.Account is { } account ? line.Replace(account.Token, "[已隐藏]") : line);
                    if (Volatile.Read(ref ready) != 0 || token.IsCancellationRequested) continue;
                    if (GameProcessRunner.IsReadyLine(line) && Interlocked.Exchange(ref ready, 1) == 0)
                    {
                        lifetime.Ready();
                        lifetime.EndLaunch();
                        status?.Report(new(LaunchPhase.Ready));
                    }
                    else if (line.Contains("Backend library: LWJGL")) status?.Report(new(LaunchPhase.Window));
                    else if (line.Contains("Reloading ResourceManager")) status?.Report(new(LaunchPhase.Resources));
                }
            }
            catch { Stop(); throw; }
        }
        try
        {
            lifetime.Created(child.Id);
            status?.Report(new(LaunchPhase.Created));
            log.Report($"Minecraft {instance.Version} · {java} · 进程 {child.Id}");
            output = Pump(child.StandardOutput);
            errors = Pump(child.StandardError);
            if (options.Priority is 0 or 2)
            {
                try { child.PriorityClass = options.Priority == 0 ? ProcessPriorityClass.AboveNormal : ProcessPriorityClass.BelowNormal; }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                { log.Report("系统未能更改游戏优先级，保持当前值。" + e.Message); }
            }
            if (!string.IsNullOrWhiteSpace(options.WindowTitle))
                rename = GameWindow.SetTitle(child.Id, options.WindowTitle.Replace("{version}", instance.Version)
                    .Replace("{name}", instance.Id).Replace("{user}", player), log, titleStop.Token);
            await child.WaitForExitAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return child.ExitCode;
        }
        finally
        {
            if (token.IsCancellationRequested) lifetime.RequestCancellation();
            titleStop.Cancel();
            Stop();
            await child.WaitForExitAsync().ConfigureAwait(false);
            try { await Task.WhenAll(output, errors, rename).ConfigureAwait(false); }
            finally { lifetime.Exited(child.ExitCode); }
        }
    }
}

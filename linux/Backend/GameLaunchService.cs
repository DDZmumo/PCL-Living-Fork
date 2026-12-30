using System.Diagnostics;
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Backend;

public interface IGameLaunchService
{
    Task<int> RunAsync(Instance instance, string javaPath, string player, IProgress<string> log, CancellationToken token, LaunchOptions? options = null);
}

public sealed class GameLaunchService(IJavaDiscoveryService discovery) : IGameLaunchService
{
    public async Task<int> RunAsync(Instance instance, string javaPath, string player, IProgress<string> log,
        CancellationToken token, LaunchOptions? options = null)
    {
        log.Report("检查 Java 和实例依赖…");
        var java = await discovery.ProbeAsync(javaPath, token);
        var natives = Path.Combine(DesktopPaths.Cache, "natives", Guid.NewGuid().ToString("N"));
        var start = await Task.Run(() => LaunchPlan.Create(instance, java, player, natives, token, options), token);
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(natives);
        try
        {
            using var child = Process.Start(start) ?? throw new IOException("游戏进程未能启动。");
            if (options is { Priority: 0 or 2 })
            {
                try { child.PriorityClass = options.Priority == 0 ? ProcessPriorityClass.AboveNormal : ProcessPriorityClass.BelowNormal; }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                { log.Report("系统未能更改游戏优先级，保持当前值。" + e.Message); }
            }
            using var titleStop = CancellationTokenSource.CreateLinkedTokenSource(token);
            var rename = string.IsNullOrWhiteSpace(options?.WindowTitle) ? Task.CompletedTask :
                PCLLF.Desktop.Platform.GameWindow.SetTitle(child.Id, options.WindowTitle.Replace("{version}", instance.Version).Replace("{name}", instance.Id)
                    .Replace("{user}", player), log, titleStop.Token);
            log.Report($"Minecraft {instance.Version} · {java} · 进程 {child.Id}");
            async Task Pump(StreamReader reader)
            {
                while (await reader.ReadLineAsync() is { } line) log.Report(options?.Account is { } account ? line.Replace(account.Token, "[已隐藏]") : line);
            }
            var output = Pump(child.StandardOutput);
            var errors = Pump(child.StandardError);
            try { await child.WaitForExitAsync(token); }
            catch (OperationCanceledException)
            {
                if (!child.HasExited) child.Kill(entireProcessTree: true);
                await child.WaitForExitAsync();
                throw;
            }
            finally { titleStop.Cancel(); await Task.WhenAll(output, errors, rename); }
            return child.ExitCode;
        }
        finally
        {
            try { Directory.Delete(natives, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Report(e.Message); }
        }
    }
}

// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;

namespace PCLLF.Desktop.Platform;

public static class GameWindow
{
    // xdotool can only see X11/XWayland windows. Never target a window belonging to a different JVM.
    public static async Task SetTitle(int pid, string title, IProgress<string> log, CancellationToken token)
    {
        if (!DesktopTarget.Current.SupportsGameTitle)
        {
            log.Report(DesktopTarget.Current.TitleHelp);
            return;
        }
        var info = new ProcessStartInfo("/usr/bin/xdotool") { UseShellExecute = false, RedirectStandardOutput = true,
            ArgumentList = { "search", "--all", "--onlyvisible", "--pid", pid.ToString(), "--limit", "1",
                "--name", "^Minecraft", "set_window", "--name", title } };
        try
        {
            // GLFW replaces the original title during loading and when joining/leaving worlds.
            // Re-query by process instead of retaining an XID which could later be reused.
            var timer = Stopwatch.StartNew();
            bool found = false;
            while (!token.IsCancellationRequested)
            {
                using var proc = Process.Start(info)!;
                try { await proc.WaitForExitAsync(token); }
                catch (OperationCanceledException) { if (!proc.HasExited) proc.Kill(); return; }
                found |= proc.ExitCode == 0;
                if (!found && timer.Elapsed.TotalSeconds > 90) { log.Report("未找到可修改标题的 X11 游戏窗口。"); return; }
                await Task.Delay(timer.Elapsed.TotalSeconds < 60 ? 1500 : 5000, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { log.Report("设置游戏标题失败。" + ex.Message); }
    }
}

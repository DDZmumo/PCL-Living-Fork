// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Platform;
using Microsoft.Win32.SafeHandles;
using System.Diagnostics;
using System.Text;

namespace PCLLF.Host.Windows;

internal sealed class WindowsGameWindow : IGameWindowService
{
    public async Task SetTitle(int pid, string title, IProgress<string> log, CancellationToken token,
        string? javaPath, Func<bool>? current, bool maximize)
    {
        try
        {
            if (javaPath == null || !Path.IsPathFullyQualified(javaPath) || current == null || !current()) return;
            // Open once during Created. Never reopen by PID after a delay or follow another JVM.
            using var process = GameWindowNative.OpenProcess(GameWindowNative.QueryLimited | GameWindowNative.Synchronize, 0, (uint)pid);
            if (process.IsInvalid || !Alive(process, pid)) return;
            var image = new StringBuilder(32768);
            uint length = (uint)image.Capacity;
            if (GameWindowNative.QueryFullProcessImageNameW(process, 0, image, ref length) == 0 ||
                !GameWindowPolicy.MatchesJavaImage(Path.GetFullPath(javaPath), image.ToString()))
            {
                log.Report("无法核对本次 Java 进程的路径，已跳过游戏标题设置。");
                return;
            }
            await WatchWindows(process, pid, title, current, log, token, maximize).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { log.Report("设置游戏标题失败。" + error.Message); }
    }

    private static bool Alive(SafeProcessHandle process, int pid) =>
        GameWindowNative.GetProcessId(process) == (uint)pid && GameWindowNative.WaitForSingleObject(process, 0) == GameWindowNative.WaitTimeout;

    private static async Task WatchWindows(SafeProcessHandle process, int pid, string title,
        Func<bool> current, IProgress<string> log, CancellationToken token, bool maximize)
    {
        var timer = Stopwatch.StartNew();
        var type = new StringBuilder(256);
        var text = new StringBuilder(Math.Clamp(title.Length + 48, 512, 32768));
        bool found = false, failed = false;
        (nint Window, uint Thread, string? Class, string? Title) applied = default;
        while (true)
        {
            // Keep window enumeration and the bounded message off the launch callback thread.
            await Task.Delay(found ? 1000 : 500, token).ConfigureAwait(false);
            if (!current() || !Alive(process, pid)) return;
            if (!found && timer.Elapsed.TotalSeconds > 90)
            {
                log.Report("未找到可修改标题的 Windows 游戏窗口。");
                return;
            }
            nint candidate = 0;
            uint thread = 0;
            string? caption = null, windowClass = null;
            int Visit(nint window, nint unused)
            {
                if (token.IsCancellationRequested) return 0;
                uint tid = GameWindowNative.GetWindowThreadProcessId(window, out var owner);
                if (tid == 0 || owner != (uint)pid || GameWindowNative.IsWindowVisible(window) == 0 ||
                    GameWindowNative.GetClassNameW(window, type, type.Capacity) <= 0 ||
                    GameWindowNative.GetWindowTextW(window, text, text.Capacity) <= 0) return 1;
                string value = text.ToString(), className = type.ToString();
                // An AWT window loses its original Minecraft prefix after the first
                // successful write. Continue refreshing {time} only for that same window.
                if (applied != (window, tid, className, value) &&
                    !GameWindowPolicy.IsGameWindow(pid, owner, true, className, value)) return 1;
                // Multiple matching windows are ambiguous. Wait for the splash to close.
                if (candidate != 0) { candidate = 0; return 0; }
                candidate = window;
                thread = tid;
                caption = value;
                windowClass = className;
                return 1;
            }
            if (GameWindowNative.EnumWindows(Visit, 0) == 0 || candidate == 0) continue;
            found = true;
            string desired = GameWindowPolicy.FormatTitle(title, DateTime.Now);
            if (caption == desired && !maximize) continue;
            if (!current() || !Alive(process, pid) || token.IsCancellationRequested) return;
            if (GameWindowNative.IsWindowVisible(candidate) == 0 ||
                GameWindowNative.GetClassNameW(candidate, type, type.Capacity) <= 0 || type.ToString() != windowClass ||
                GameWindowNative.GetWindowThreadProcessId(candidate, out var verifiedOwner) != thread || verifiedOwner != (uint)pid ||
                token.IsCancellationRequested) continue;
            if (maximize)
            {
                // Apply once, and only to this JVM's verified, unambiguous game window.
                // Do not undo a player's later manual resize or minimization.
                maximize = false;
                if (GameWindowNative.IsIconic(candidate) == 0 && GameWindowNative.IsZoomed(candidate) == 0)
                    _ = GameWindowNative.ShowWindowAsync(candidate, 3); // SW_SHOWMAXIMIZED
                if (string.IsNullOrWhiteSpace(title)) return;
                if (caption == desired) continue;
            }
            // A blocked render thread must not stall shutdown. Do not post a string pointer asynchronously.
            if (GameWindowNative.SendMessageTimeoutW(candidate, GameWindowNative.SetText, 0, desired, GameWindowNative.SendFlags, 250, out var result) != 0 &&
                result != 0)
            {
                applied = (candidate, thread, windowClass, desired);
                continue;
            }
            if (!failed && !token.IsCancellationRequested) log.Report("游戏窗口未响应标题设置，将在下次检查时重试。");
            failed = true;
        }
    }
}

// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

[assembly: InternalsVisibleTo("PCLLF.Linux.Tests")]

namespace PCLLF.Desktop.Platform;

public static class GameWindow
{
    public static async Task SetTitle(int pid, string title, IProgress<string> log, CancellationToken token,
        string? javaPath = null, Func<bool>? current = null, bool maximize = false)
    {
        if (token.IsCancellationRequested || pid <= 0 || title.Contains('\0') ||
            string.IsNullOrWhiteSpace(title) && (!OperatingSystem.IsWindows() || !maximize)) return;
        if (OperatingSystem.IsWindows())
        {
            try
            {
                if (javaPath == null || !Path.IsPathFullyQualified(javaPath) || current == null || !current()) return;
                // Open once during Created. Never reopen by PID after a delay or follow another JVM.
                using var process = Native.OpenProcess(Native.QueryLimited | Native.Synchronize, 0, (uint)pid);
                if (process.IsInvalid || !Alive(process, pid)) return;
                var image = new StringBuilder(32768);
                uint length = (uint)image.Capacity;
                if (Native.QueryFullProcessImageNameW(process, 0, image, ref length) == 0 ||
                    !MatchesJavaImage(Path.GetFullPath(javaPath), image.ToString()))
                {
                    log.Report("无法核对本次 Java 进程的路径，已跳过游戏标题设置。");
                    return;
                }
                await WatchWindows(process, pid, title, current, log, token, maximize).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error) { log.Report("设置游戏标题失败。" + error.Message); }
            return;
        }
        // xdotool can only see X11/XWayland windows.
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

    internal static bool MatchesJavaImage(string expected, string actual)
    {
        if (expected.Length < 4 || !char.IsAsciiLetter(expected[0]) || expected[1] != ':' ||
            expected[2] != '\\' || !expected.Equals(actual, StringComparison.OrdinalIgnoreCase)) return false;
        var file = expected[(expected.LastIndexOf('\\') + 1)..];
        return file.Equals("java.exe", StringComparison.OrdinalIgnoreCase) ||
            file.Equals("javaw.exe", StringComparison.OrdinalIgnoreCase);
    }

    // Same visible game classes and exclusions as PCLCS.LegacyWatcher.TryGetMinecraftWindow.
    // Unlike the WPF relay path, a different PID is never a candidate.
    internal static bool IsGameWindow(int pid, uint owner, bool visible, string windowClass, string caption)
    {
        if (pid <= 0 || owner != (uint)pid || !visible ||
            windowClass is not ("GLFW30" or "SDL_app" or "LWJGL" or "SunAwtFrame") ||
            string.IsNullOrWhiteSpace(caption) || caption is "SDL_app" or "PopupMessageWindow" ||
            caption.StartsWith("GLFW", StringComparison.Ordinal) || caption.StartsWith("FML", StringComparison.Ordinal) ||
            caption.StartsWith("Quilt Loader", StringComparison.Ordinal) ||
            caption.EndsWith("Hidden Utility Window", StringComparison.Ordinal)) return false;
        return windowClass != "SunAwtFrame" || caption.StartsWith("Minecraft", StringComparison.OrdinalIgnoreCase) &&
            !caption.Contains("console", StringComparison.OrdinalIgnoreCase) &&
            !caption.Contains("launcher", StringComparison.OrdinalIgnoreCase);
    }

    internal static string FormatTitle(string title, DateTime now) => title
        .Replace("{date}", now.ToString("yyyy/M/d", CultureInfo.InvariantCulture))
        .Replace("{time}", now.ToString("HH:mm:ss", CultureInfo.InvariantCulture));

    private static bool Alive(SafeProcessHandle process, int pid) =>
        Native.GetProcessId(process) == (uint)pid && Native.WaitForSingleObject(process, 0) == Native.WaitTimeout;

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
                uint tid = Native.GetWindowThreadProcessId(window, out var owner);
                if (tid == 0 || owner != (uint)pid || Native.IsWindowVisible(window) == 0 ||
                    Native.GetClassNameW(window, type, type.Capacity) <= 0 ||
                    Native.GetWindowTextW(window, text, text.Capacity) <= 0) return 1;
                string value = text.ToString(), className = type.ToString();
                // An AWT window loses its original Minecraft prefix after the first
                // successful write. Continue refreshing {time} only for that same window.
                if (applied != (window, tid, className, value) &&
                    !IsGameWindow(pid, owner, true, className, value)) return 1;
                // Multiple matching windows are ambiguous. Wait for the splash to close.
                if (candidate != 0) { candidate = 0; return 0; }
                candidate = window;
                thread = tid;
                caption = value;
                windowClass = className;
                return 1;
            }
            if (Native.EnumWindows(Visit, 0) == 0 || candidate == 0) continue;
            found = true;
            string desired = FormatTitle(title, DateTime.Now);
            if (caption == desired && !maximize) continue;
            if (!current() || !Alive(process, pid) || token.IsCancellationRequested) return;
            if (Native.IsWindowVisible(candidate) == 0 ||
                Native.GetClassNameW(candidate, type, type.Capacity) <= 0 || type.ToString() != windowClass ||
                Native.GetWindowThreadProcessId(candidate, out var verifiedOwner) != thread || verifiedOwner != (uint)pid ||
                token.IsCancellationRequested) continue;
            if (maximize)
            {
                // Apply once, and only to this JVM's verified, unambiguous game window.
                // Do not undo a player's later manual resize or minimization.
                maximize = false;
                if (Native.IsIconic(candidate) == 0 && Native.IsZoomed(candidate) == 0)
                    _ = Native.ShowWindowAsync(candidate, 3); // SW_SHOWMAXIMIZED
                if (string.IsNullOrWhiteSpace(title)) return;
                if (caption == desired) continue;
            }
            // A blocked render thread must not stall shutdown. Do not post a string pointer asynchronously.
            if (Native.SendMessageTimeoutW(candidate, Native.SetText, 0, desired, Native.SendFlags, 250, out var result) != 0 &&
                result != 0)
            {
                applied = (candidate, thread, windowClass, desired);
                continue;
            }
            if (!failed && !token.IsCancellationRequested) log.Report("游戏窗口未响应标题设置，将在下次检查时重试。");
            failed = true;
        }
    }

    private static class Native
    {
        internal const uint QueryLimited = 0x1000, Synchronize = 0x100000, WaitTimeout = 258;
        internal const uint SetText = 0x000C, SendFlags = 0x0001 | 0x0002 | 0x0020; // BLOCK | ABORTIFHUNG | ERRORONEXIT
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        internal delegate int EnumCallback(nint window, nint parameter);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        internal static extern SafeProcessHandle OpenProcess(uint access, int inherit, uint pid);
        [DllImport("kernel32.dll", ExactSpelling = true)]
        internal static extern uint GetProcessId(SafeProcessHandle process);
        [DllImport("kernel32.dll", ExactSpelling = true)]
        internal static extern uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);
        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        internal static extern int QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, StringBuilder image, ref uint size);
        [DllImport("user32.dll", ExactSpelling = true)]
        internal static extern int EnumWindows(EnumCallback callback, nint parameter);
        [DllImport("user32.dll", ExactSpelling = true)]
        internal static extern uint GetWindowThreadProcessId(nint window, out uint pid);
        [DllImport("user32.dll", ExactSpelling = true)]
        internal static extern int IsWindowVisible(nint window);
        [DllImport("user32.dll", ExactSpelling = true)]
        internal static extern int IsIconic(nint window);
        [DllImport("user32.dll", ExactSpelling = true)]
        internal static extern int IsZoomed(nint window);
        [DllImport("user32.dll", ExactSpelling = true)]
        internal static extern int ShowWindowAsync(nint window, int command);
        [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        internal static extern int GetClassNameW(nint window, StringBuilder type, int capacity);
        [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        internal static extern int GetWindowTextW(nint window, StringBuilder text, int capacity);
        [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        internal static extern nint SendMessageTimeoutW(nint window, uint message, nuint wParam, string text,
            uint flags, uint timeout, out nuint result);
    }
}

// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Globalization;

namespace PCLCS.Applications;

// Linux Process.StartTime converts a monotonic timestamp with a different
// estimate of boot time in each process. Use the kernel's exact clock ticks
// when two processes need to identify the same live JVM.
internal static class GameProcessIdentity
{
    internal static long StartStamp(Process game)
    {
        if (!OperatingSystem.IsLinux()) return game.StartTime.ToUniversalTime().Ticks;
        if (game.HasExited) throw new IOException("游戏进程已退出。");
        var stat = File.ReadAllText($"/proc/{game.Id}/stat");
        // The command name (field 2) may contain any number of spaces or ')'.
        int end = stat.LastIndexOf(')');
        if (end < 2) throw new IOException("无法读取游戏进程标识。");
        var fields = stat[(end + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length < 20 || !long.TryParse(fields[22 - 3], NumberStyles.None, CultureInfo.InvariantCulture, out long start)
            || start <= 0 || game.HasExited) throw new IOException("无法确认游戏进程标识。");
        return start;
    }
}

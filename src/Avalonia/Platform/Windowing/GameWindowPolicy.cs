// SPDX-License-Identifier: MPL-2.0
using System.Globalization;

namespace PCLLF.Desktop.Platform;

public static class GameWindowPolicy
{
    public static bool MatchesJavaImage(string expected, string actual)
    {
        if (expected.Length < 4 || !char.IsAsciiLetter(expected[0]) || expected[1] != ':' ||
            expected[2] != '\\' || !expected.Equals(actual, StringComparison.OrdinalIgnoreCase)) return false;
        var file = expected[(expected.LastIndexOf('\\') + 1)..];
        return file.Equals("java.exe", StringComparison.OrdinalIgnoreCase) ||
            file.Equals("javaw.exe", StringComparison.OrdinalIgnoreCase);
    }

    // Same visible game classes and exclusions as PCLCS.LegacyWatcher.TryGetMinecraftWindow.
    // Unlike the WPF relay path, a different PID is never a candidate.
    public static bool IsGameWindow(int pid, uint owner, bool visible, string windowClass, string caption)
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

    public static string FormatTitle(string title, DateTime now) => title
        .Replace("{date}", now.ToString("yyyy/M/d", CultureInfo.InvariantCulture))
        .Replace("{time}", now.ToString("HH:mm:ss", CultureInfo.InvariantCulture));
}

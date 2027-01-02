// SPDX-License-Identifier: MPL-2.0

namespace PCLLF.Desktop.Platform;

public static class DesktopPaths
{
    private static DesktopLayout Layout = DesktopLayout.Resolve(DesktopTarget.Current.Family,
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Environment.GetEnvironmentVariable);
    // Called by the entry point before the first session, profile or service.
    internal static void UseBundle(string key)
    {
        if (bundleKey != null) throw new InvalidOperationException("此进程已绑定随包配置。");
        Layout = Layout.ForBundle(key);
        bundleKey = key;
    }
    private static string? bundleKey;

    public static string Config => Layout.Config;
    public static string Data => Layout.Data;
    private static string? configuredCache;
    public static string Cache => configuredCache ?? Layout.Cache;

    // Preview caches remain separate from another launcher's files, even when
    // a user chooses a shared cache parent. Changes apply on the next startup.
    public static void ConfigureCache(string? parent) =>
        configuredCache = !string.IsNullOrWhiteSpace(parent) && ValidCacheParent(parent)
            ? Path.Combine(Path.GetFullPath(parent), "PCLLF-ModernCache", bundleKey ?? "") : null;

    public static bool ValidCacheParent(string? parent)
    {
        if (string.IsNullOrWhiteSpace(parent)) return true;
        if (parent.Length > 512 || parent.Any(char.IsControl) || !Path.IsPathFullyQualified(parent)) return false;
        if (OperatingSystem.IsWindows() && (!char.IsAsciiLetter(parent[0]) || parent[1] != ':' ||
            parent.AsSpan(2).Contains(':') || parent.IndexOfAny(['<', '>', '"', '|', '?', '*']) >= 0)) return false;
        try
        {
            var directory = new DirectoryInfo(Path.Combine(Path.GetFullPath(parent), "PCLLF-ModernCache"));
            for (; directory != null; directory = directory.Parent)
            {
                if (directory.LinkTarget != null || File.Exists(directory.FullName)) return false;
                if (directory.Exists && (directory.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            }
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        { return false; }
    }
    public static string Logs => Layout.Logs;
    public static string Runtime => Layout.Runtime;
    public static string DefaultGame => Layout.DefaultGame;
}

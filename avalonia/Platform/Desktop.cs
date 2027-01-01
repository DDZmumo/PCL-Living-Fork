using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace PCLLF.Desktop.Platform;

public interface IDesktopService
{
    Task<string?> PickFolderAsync();
    Task<string?> PickExecutableAsync();
    void OpenFolder(string path);
}

public sealed record DesktopLayout(string Config, string Data, string Cache, string Logs, string Runtime, string DefaultGame)
{
    public static DesktopLayout Resolve(DesktopFamily family, string home, string appData, string cacheRoot,
        Func<string, string?> get)
    {
        static string Preview(string root) => Path.Combine(root, "PCLLF", "ModernPreview");
        if (get("PCLLF_PREVIEW_HOME") is { Length: > 0 } test && Path.IsPathFullyQualified(test))
            return new(Path.Combine(test, "config"), Path.Combine(test, "data"), Path.Combine(test, "cache"),
                Path.Combine(test, "logs"), Path.Combine(test, "runtime"), Path.Combine(test, "game"));
        if (family != DesktopFamily.Linux)
        {
            // Never silently adopt an existing WPF or SwiftUI profile on preview hosts.
            bool mac = family == DesktopFamily.MacOS;
            var root = Preview(mac ? Path.Combine(home, "Library", "Application Support") : appData);
            var local = Preview(mac ? Path.Combine(home, "Library", "Caches") : cacheRoot);
            return new(Path.Combine(root, "Config"), Path.Combine(root, "Data"), Path.Combine(local, "Cache"),
                mac ? Preview(Path.Combine(home, "Library", "Logs")) : Path.Combine(local, "Logs"),
                Path.Combine(local, "Runtime"), Path.Combine(root, "game"));
        }
        string Under(string key, string fallback) => Path.Combine(get(key) is { Length: > 0 } value &&
            Path.IsPathFullyQualified(value) ? value : Path.Combine(home, fallback), "pcllf");
        return new(Under("XDG_CONFIG_HOME", ".config"), Under("XDG_DATA_HOME", ".local/share"),
            Under("XDG_CACHE_HOME", ".cache"), Path.Combine(Under("XDG_STATE_HOME", ".local/state"), "logs"),
            Path.Combine(Under("XDG_RUNTIME_DIR", ".cache"), "runtime"), Path.Combine(home, ".minecraft"));
    }
}

public static class DesktopPaths
{
    private static readonly DesktopLayout Layout = DesktopLayout.Resolve(DesktopTarget.Current.Family,
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Environment.GetEnvironmentVariable);
    public static string Config => Layout.Config;
    public static string Data => Layout.Data;
    private static string? configuredCache;
    public static string Cache => configuredCache ?? Layout.Cache;

    // Preview caches remain separate from another launcher's files, even when
    // a user chooses a shared cache parent. Changes apply on the next startup.
    public static void ConfigureCache(string? parent) =>
        configuredCache = !string.IsNullOrWhiteSpace(parent) && ValidCacheParent(parent)
            ? Path.Combine(Path.GetFullPath(parent), "PCLLF-ModernCache") : null;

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

    public static void OpenFolder(string path)
    {
        if (!Directory.Exists(path)) throw new DirectoryNotFoundException("游戏目录不存在。");
        Open(Path.GetFullPath(path));
    }

    public static async Task RevealFileAsync(string path)
    {
        var file = Path.GetFullPath(path);
        if (!File.Exists(file)) throw new FileNotFoundException("文件已移动或删除。", file);
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                Process.Start(new ProcessStartInfo(explorer, $"/select,\"{file}\"") { UseShellExecute = false })?.Dispose();
                return;
            }
            var start = OperatingSystem.IsMacOS()
                ? new ProcessStartInfo("/usr/bin/open") { ArgumentList = { "-R", file } }
                : new ProcessStartInfo("dbus-send")
                {
                    ArgumentList = { "--session", "--print-reply", "--reply-timeout=3000",
                        "--dest=org.freedesktop.FileManager1", "/org/freedesktop/FileManager1",
                        "org.freedesktop.FileManager1.ShowItems", "array:string:" + new Uri(file).AbsoluteUri.Replace(",", "%2C"), "string:" }
                };
            using var process = Process.Start(start);
            if (process != null)
            {
                await process.WaitForExitAsync();
                if (process.ExitCode == 0) return;
            }
        }
        catch (System.ComponentModel.Win32Exception) { /* File selection is optional on minimal desktops. */ }
        OpenFolder(Path.GetDirectoryName(file)!);
    }

    public static void Visit(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.UserInfo != "") throw new IOException("地址无效。");
        Open(uri.AbsoluteUri);
    }

    private static void Open(string location)
    {
        var platform = DesktopTarget.Current;
        var start = platform.Windows ? new ProcessStartInfo(location) { UseShellExecute = true } :
            new ProcessStartInfo(platform.Linux ? "xdg-open" : "/usr/bin/open")
                { UseShellExecute = false, ArgumentList = { location } };
        Process.Start(start)?.Dispose();
    }

    public static async Task MoveToTrash(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (OperatingSystem.IsWindows())
        {
            const Microsoft.VisualBasic.FileIO.RecycleOption recycle = Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin;
            const Microsoft.VisualBasic.FileIO.UIOption ui = Microsoft.VisualBasic.FileIO.UIOption.AllDialogs;
            if (Directory.Exists(path)) Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(path, ui, recycle);
            else Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path, ui, recycle);
            if (File.Exists(path) || Directory.Exists(path)) throw new IOException("已取消移入回收站。");
            return;
        }
        if (OperatingSystem.IsMacOS())
        {
            MacTrash.Move(path, token);
            return;
        }
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("此平台暂未接入废纸篓，文件已保留。");
        using var child = Process.Start(new ProcessStartInfo("gio")
        {
            UseShellExecute = false, ArgumentList = { "trash", "--", path }
        }) ?? throw new IOException("无法打开桌面回收站。");
        await child.WaitForExitAsync();
        if (child.ExitCode != 0) throw new IOException("无法移入桌面回收站。");
    }

    private static class MacTrash
    {
        private const string Foundation = "/System/Library/Frameworks/Foundation.framework/Foundation";
        private const string ObjC = "/usr/lib/libobjc.A.dylib";
        private const string Unavailable = "无法使用 macOS 废纸篓，文件已保留。";
        // Load once for the lifetime of Foundation's registered Objective-C classes.
        private static readonly Lazy<bool> Loaded = new(() => NativeLibrary.TryLoad(Foundation, out _));

        internal static void Move(string path, CancellationToken token)
        {
            if (!Path.IsPathFullyQualified(path) || path.Contains('\0') ||
                !string.Equals(Path.GetFullPath(path), path, StringComparison.Ordinal))
                throw new IOException("废纸篓需要明确的本地绝对路径。");
            path = Path.TrimEndingDirectorySeparator(path);
            if (Path.GetDirectoryName(path) is not { } parent || Path.GetFileName(path).Length == 0)
                throw new IOException("不能将根目录移入废纸篓。");

            // Pass a literal filesystem path, not URL text, AppleScript or a command line.
            // Reject malformed UTF-16 instead of substituting a different filename.
            var bytes = new System.Text.UTF8Encoding(false, true).GetBytes(path + "\0");
            if (!Loaded.Value) throw new IOException(Unavailable);
            try
            {
                // Desktop jobs run on worker threads without an AppKit event-loop pool.
                var pool = Send(GetClass("NSAutoreleasePool"), Selector("new"));
                if (pool == 0) throw new IOException(Unavailable);
                try
                {
                    var manager = Send(GetClass("NSFileManager"), Selector("defaultManager"));
                    var urlClass = GetClass("NSURL");
                    var makeUrl = Selector("fileURLWithFileSystemRepresentation:isDirectory:relativeToURL:");
                    var trash = Selector("trashItemAtURL:resultingItemURL:error:");
                    var responds = Selector("respondsToSelector:");
                    if (Responds(urlClass, responds, makeUrl) == 0 || Responds(manager, responds, trash) == 0)
                        throw new IOException(Unavailable);
                    var attributes = File.GetAttributes(path);
                    if ((attributes & FileAttributes.ReparsePoint) != 0 || new DirectoryInfo(parent).LinkTarget != null)
                        throw new IOException("目录或文件已变为链接，已取消移入废纸篓。");
                    var directory = (attributes & FileAttributes.Directory) != 0;
                    var url = FileUrl(urlClass, makeUrl, bytes, directory ? (byte)1 : (byte)0, 0);
                    if (url == 0) throw new IOException(Unavailable);
                    token.ThrowIfCancellationRequested();
                    // This is the only mutation. Let Foundation choose the volume's
                    // Trash and resolve collisions. Never retry with a permanent delete.
                    if (TrashItem(manager, trash, url, 0, 0) == 0)
                        throw new IOException("macOS 无法将此项目移入废纸篓，请检查磁盘和访问权限。");
                }
                finally { Drain(pool, Selector("drain")); }
            }
            catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                throw new IOException(Unavailable);
            }
        }

        // Use fixed signatures for objc_msgSend on both Apple silicon and Intel.
        // The manager and URL are borrowed until the autorelease pool drains.
        [DllImport(ObjC, EntryPoint = "objc_getClass", ExactSpelling = true)]
        private static extern nint GetClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
        [DllImport(ObjC, EntryPoint = "sel_registerName", ExactSpelling = true)]
        private static extern nint Selector([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
        [DllImport(ObjC, EntryPoint = "objc_msgSend", ExactSpelling = true)]
        private static extern nint Send(nint receiver, nint selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend", ExactSpelling = true)]
        private static extern byte Responds(nint receiver, nint selector, nint method);
        [DllImport(ObjC, EntryPoint = "objc_msgSend", ExactSpelling = true)]
        private static extern void Drain(nint pool, nint selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend", ExactSpelling = true)]
        private static extern nint FileUrl(nint receiver, nint selector, [In] byte[] path, byte isDirectory, nint relativeTo);
        [DllImport(ObjC, EntryPoint = "objc_msgSend", ExactSpelling = true)]
        private static extern byte TrashItem(nint manager, nint selector, nint url, nint resultingUrl, nint error);
    }
}

public sealed record Preferences(string GameRoot, string JavaPath, bool Dark, string Player = "Steve")
{
    static string FileName => Path.Combine(DesktopPaths.Config, "settings.json");

    private ProfileFile? storage;

    public static Preferences Load()
    {
        var file = new ProfileFile(FileName);
        var settings = file.Load(() => new Preferences(DesktopPaths.DefaultGame, "", true),
            value => value is { GameRoot: not null, JavaPath: not null, Player: not null });
        settings.storage = file;
        return settings;
    }

    public void Save() => (storage ??= new ProfileFile(FileName)).Save(this);
}

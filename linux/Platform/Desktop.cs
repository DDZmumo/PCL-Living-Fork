using System.Diagnostics;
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
    public static string Cache => Layout.Cache;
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
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("此平台暂未接入废纸篓，文件已保留。");
        using var child = Process.Start(new ProcessStartInfo("gio")
        {
            UseShellExecute = false, ArgumentList = { "trash", "--", path }
        }) ?? throw new IOException("无法打开桌面回收站。");
        await child.WaitForExitAsync();
        if (child.ExitCode != 0) throw new IOException("无法移入桌面回收站。");
    }
}

public sealed record Preferences(string GameRoot, string JavaPath, bool Dark, string Player = "Steve")
{
    static string FileName => Path.Combine(DesktopPaths.Config, "settings.json");

    public static Preferences Load()
    {
        try
        {
            if (File.Exists(FileName) && JsonSerializer.Deserialize<Preferences>(File.ReadAllText(FileName))
                is { GameRoot: not null, JavaPath: not null } saved) return saved;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(e.Message);
        }
        return new(DesktopPaths.DefaultGame, "", true);
    }

    public void Save()
    {
        Directory.CreateDirectory(DesktopPaths.Config);
        var temp = FileName + "." + Guid.NewGuid().ToString("N");
        File.WriteAllText(temp, JsonSerializer.Serialize(this));
        File.Move(temp, FileName, true);
    }
}

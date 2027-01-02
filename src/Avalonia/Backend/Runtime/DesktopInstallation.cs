// SPDX-License-Identifier: MPL-2.0
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using PCLCS.Applications;

namespace PCLLF.Desktop.Backend;

// Per installation, independent of the profile lease. Multiple profiles and workers
// can run concurrently. An installer must have exclusive access before either rename.
internal static class DesktopInstallation
{
    internal const string Busy = "预览程序正在更新，或安装事务尚未完成。请退出所有预览进程并运行 install.py verify 后再试。";
    private const string State = ".pcllf-preview.json";
    private const string Pending = ".pcllf-pending.json";
    private const string Lock = ".pcllf-install.lock";

    internal static bool TryHold(out FileStream? lease)
    {
        try
        {
            lease = Hold(AppContext.BaseDirectory, OperatingSystem.IsMacOS());
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            lease = null;
            Console.Error.WriteLine(Busy);
            return false;
        }
    }

    internal static FileStream? Hold(string directory, bool mac)
    {
        var app = new DirectoryInfo(directory);
        if (mac)
        {
            if (app.Name != "MacOS" || app.Parent?.Name != "Contents" || app.Parent.Parent == null) return null;
            app = app.Parent.Parent;
        }
        var parent = app.Parent;
        if (parent == null) return null;
        if (parent.Name == "versions" && app.Name.Length == 64 && app.Name.All(char.IsAsciiHexDigit) &&
            parent.Parent != null && File.Exists(Path.Combine(parent.Parent.FullName, State)))
            throw new IOException("请先用 install.py rollback 激活此版本。");
        if (!app.Name.Equals(mac ? "PCL Living Fork Preview.app" : "current", StringComparison.OrdinalIgnoreCase))
            return null;
        var root = parent.FullName;
        var file = Path.Combine(root, Lock);
        if (!File.Exists(Path.Combine(root, State)) && !File.Exists(file)) return null;
        if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) throw new IOException(Busy);

        // Windows OpenRead denies the installer's write access in both open orders.
        // Unix uses the same BSD flock as install.py, not a POSIX record lock.
        var stream = LauncherWorkspace.OpenRegularFile(file);
        try
        {
            const int Shared = 1, NonBlocking = 4;
            if (!OperatingSystem.IsWindows() && flock(stream.SafeFileHandle, Shared | NonBlocking) != 0)
                throw new IOException(Busy);
            if (!File.Exists(Path.Combine(root, State)) || File.Exists(Path.Combine(root, Pending)) ||
                !File.Exists(Path.Combine(directory, "preview.json")))
                throw new IOException(Busy);
            return stream;
        }
        catch { stream.Dispose(); throw; }
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int flock(SafeFileHandle file, int operation);
}

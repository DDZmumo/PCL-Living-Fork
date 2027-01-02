// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Backend;

namespace PCLLF.Host.Windows;

internal sealed class WindowsLaunchScript : ILaunchScriptPlatform
{
    public string LocateHost()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("启动脚本目前仅支持 Windows 独立宿主。");
        var host = Path.Combine(AppContext.BaseDirectory, LaunchScriptExport.Executable);
        ValidateLocal(host);
        if (!string.Equals(Environment.ProcessPath, host, StringComparison.OrdinalIgnoreCase) || !File.Exists(host))
            throw new IOException("请使用 Windows 独立宿主 PCLLF.Desktop.Windows.exe 打开后导出。");
        return host;
    }

    public void ValidateLocal(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") || path.StartsWith("//") ||
            path.AsSpan(2).Contains(':') || new DriveInfo(Path.GetPathRoot(path)!).DriveType != DriveType.Fixed)
            throw new IOException("启动脚本只支持本机固定磁盘上的启动器、配置、Java 和游戏。");
    }

    public string Render(string host, string key)
    {
        var command = LaunchScriptExport.CommandLine(host, key);
        return "@echo off\r\nsetlocal EnableExtensions DisableDelayedExpansion\r\n" +
            "\"%SystemRoot%\\System32\\chcp.com\" 65001 >nul || exit /b 1\r\n" +
            command + "\r\n" +
            "if not errorlevel 1 exit /b 0\r\n" +
            "echo 启动失败。请从启动器检查本地实例、离线账号和 Java，设置变化后请重新导出。\r\n" +
            "pause\r\nexit /b 1\r\n";
    }
}

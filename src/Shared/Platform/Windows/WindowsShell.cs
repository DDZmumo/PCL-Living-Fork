// SPDX-License-Identifier: MPL-2.0
// Adapted from LF ModBase and ModCrash, original repository LICENCE.
using System.Diagnostics;
using MeloongCore;
using MeloongCore.Extensions;

namespace PCLCS.Platform;

public static class WindowsShell
{
    // The old .NET Framework constructor implicitly enabled shell execution.
    public static Process StartProcess(string fileName, string arguments = "") =>
        StartProcess(new ProcessStartInfo(fileName, arguments) { UseShellExecute = true });

    public static Process StartProcess(ProcessStartInfo start)
    {
        if (OperatingSystem.IsWindows())
        {
            start.FileName = PathUtils.ToShortPath(start.FileName);
            if (!string.IsNullOrEmpty(start.WorkingDirectory))
                start.WorkingDirectory = PathUtils.ToShortPath(start.WorkingDirectory);
        }
        // Launch arguments and browser URLs may include account credentials.
        string target = Uri.TryCreate(start.FileName, UriKind.Absolute, out var uri) && !uri.IsFile
            ? uri.Scheme : Path.GetFileName(start.FileName);
        Logger.Info($"启动进程：{target}");
        return Process.Start(start)!;
    }

    public static int RunAsAdmin(string argument, string executablePath)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        using var process = StartProcess(new ProcessStartInfo(executablePath, argument) { Verb = "runas", UseShellExecute = true })
            ?? throw new IOException("无法启动提权进程。");
        process.WaitForExit();
        return process.ExitCode;
    }

    public static void OpenExplorer(string location)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        location = location.Replace('/', '\\').Trim(' ', '"');
        using var process = location.EndsWith('\\')
            ? StartProcess(location)
            : StartProcess("explorer", $"/select,\"{location}\"");
    }

    public static void OpenFileOrReveal(string path, Action<string> open, Action<string> reveal)
    {
        try { open(path); }
        catch (Exception error)
        {
            error.ThrowIfCanceled();
            Logger.Warn(error, "无法使用默认程序打开游戏输出，改为定位文件");
            reveal(path);
        }
    }
}

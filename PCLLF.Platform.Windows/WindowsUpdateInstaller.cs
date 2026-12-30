// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// Moved from LF ModLauncherUpdate. The host supplies its bounded native bundle parser.
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;

namespace PCLCS.Platform;

public sealed class WindowsUpdateInstaller(string displayName, Func<string, string, bool> inspectBundle) : ILauncherUpdateInstaller {
    private const string Command = "--livingpcl-update";

    public void BeginReplacement(string staged, string expectedHash) {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("当前平台不支持 Windows 启动器替换。");
        using var parent = Process.GetCurrentProcess();
        string? target = parent.MainModule?.FileName;
        if (string.IsNullOrEmpty(target)) throw new InvalidOperationException("无法确定当前启动器的位置。");
        string folder = Path.GetDirectoryName(staged) ?? throw new InvalidDataException("更新程序位置无效。");
        if (!LauncherRuntimePaths.IsUpdateFolder(folder)) throw new InvalidDataException("更新程序位置无效。");
        // Hold the actual file open through CreateProcess so it cannot be exchanged after validation.
        using var candidate = File.OpenRead(staged);
        ValidateExecutable(staged, expectedHash);
        var start = new ProcessStartInfo(staged) {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = folder,
            ArgumentList = { Command, parent.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), Path.GetFileName(target), expectedHash }
        };
        using var helper = Process.Start(start) ?? throw new IOException("无法启动更新替换程序。");
        if (helper.WaitForExit(500)) throw new IOException("更新替换程序未能正常启动。");
    }

    /// <summary>Consume the existing four-argument apphost protocol before initializing a UI.</summary>
    public bool HandleUpdateCommand(string[] arguments) {
        if (arguments.Length == 0 || arguments[0] != Command) return false;
        if (arguments.Length != 4) throw new InvalidDataException("更新参数不完整。");
        if (!int.TryParse(arguments[1], out int parentId) || parentId <= 0)
            throw new InvalidDataException("更新进程号无效。");
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("当前平台不支持 Windows 启动器替换。");
        // EntryAssembly.Location is empty for the single-file launcher.
        string? staged = Environment.ProcessPath;
        if (string.IsNullOrEmpty(staged)) throw new InvalidDataException("无法确定更新程序的位置。");
        string? folder = Path.GetDirectoryName(staged);
        string? root = Path.GetDirectoryName(Path.GetDirectoryName(folder));
        if (folder is null || root is null || !LauncherRuntimePaths.IsUpdateFolder(folder))
            throw new InvalidDataException("更新程序位置无效。");
        string name = arguments[2];
        if (string.IsNullOrWhiteSpace(name) || Path.GetFileName(name) != name ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("更新目标无效。");
        string target = Path.Combine(root, name);
        ValidateExecutable(staged, arguments[3]);
        Process? parent = null;
        try { parent = Process.GetProcessById(parentId); }
        catch (ArgumentException) { } // The original launcher may have already exited.
        using (parent) {
            if (parent is not null) {
                if (!string.Equals(parent.MainModule?.FileName, target, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("更新进程与目标不一致。");
                if (!parent.WaitForExit(20000)) throw new TimeoutException("原启动器尚未退出。");
            }
        }
        ReplaceExecutable(staged, target, arguments[3], true);
        return true;
    }

    public void ValidateExecutable(string FileName, string ExpectedHash)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(ExpectedHash ?? "", @"\A[0-9a-fA-F]{64}\z"))
            throw new Exception("更新校验值无效。");
        using (var Stream = File.OpenRead(FileName))
        using (var Hash = SHA256.Create())
        {
            string Actual = BitConverter.ToString(Hash.ComputeHash(Stream)).Replace("-", "");
            if (!Actual.Equals(ExpectedHash, StringComparison.OrdinalIgnoreCase))
                throw new Exception("更新文件 SHA256 校验失败。");
        }
        if (!IsLivingExecutable(FileName))
            throw new Exception("更新文件不是 PCL Living Fork 启动器。");
    }

    // 兼容新旧构建的程序集名称，且产品信息须属于 LivingPCL，避免覆盖官方程序。
    public bool IsLivingExecutable(string FileName)
    {
        try
        {
            // Preserve the original managed candidate validation exactly.
            string? Identity = AssemblyName.GetAssemblyName(FileName).Name;
            return (Identity == "LivingPCL" || Identity == "Plain Craft Launcher 2") && new[] { "LivingPCL", displayName }.Contains(FileVersionInfo.GetVersionInfo(FileName).ProductName, StringComparer.Ordinal);
        }
        catch (BadImageFormatException)
        {
            // A native apphost has no managed assembly header. Its bounded
            // v6 manifest and actual entry DLL must prove LF identity; a
            // VersionInfo caption alone cannot authorize replacement.
            return inspectBundle(FileName, displayName);
        }
    }

    // 沿用官方 PCL 的流程：运行已下载的新 EXE，由新进程替换退出后的旧 EXE。
    public void ReplaceExecutable(string Staged, string Target, string ExpectedHash, bool Restart)
    {
        if (Restart && !OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("当前平台不支持 Windows 启动器替换。");
        ValidateExecutable(Staged, ExpectedHash);
        string Temporary = Target + ".updating-" + Guid.NewGuid().ToString("N");
        string Backup = Target + ".update-backup-" + Guid.NewGuid().ToString("N");
        DateTime cleanupCutoff = DateTime.UtcNow;
        bool Replaced = false;
        bool HadTarget = File.Exists(Target);
        if (HadTarget && !IsLivingExecutable(Target))
            throw new Exception("更新目标不是 PCL Living Fork 启动器。");
        try
        {
            File.Copy(Staged, Temporary);
            ValidateExecutable(Temporary, ExpectedHash);
            if (HadTarget)
            {
                File.Replace(Temporary, Target, Backup, true);
            }
            else
            {
                File.Move(Temporary, Target);
            }
            Replaced = true;
            if (Restart)
            {
                using var Started = Process.Start(new ProcessStartInfo(Target) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(Target) });
                if (Started is null || Started.WaitForExit(3000))
                    throw new Exception("新版本启动失败。");
            }
            if (File.Exists(Backup))
                File.Delete(Backup);
        }
        catch
        {
            if (Replaced)
            {
                if (HadTarget && File.Exists(Backup))
                {
                    File.Copy(Backup, Target, true);
                    File.Delete(Backup);
                }
                else if (!HadTarget && File.Exists(Target))
                {
                    File.Delete(Target);
                }
            }
            throw;
        }
        finally
        {
            if (File.Exists(Temporary))
                File.Delete(Temporary);
        }
        if (Restart) PCLCS.LauncherUpdateCleanup.MarkInstalled(Target, ExpectedHash, cleanupCutoff);
    }
}

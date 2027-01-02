// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using PCLLF.Agent.Core.Workspace;

namespace PCLLF.Agent.Core.Tools;

internal enum WorkspaceHandleDeleteStatus
{
    Deleted,
    NotFound,
    ConcurrentChange,
    SharingConflict,
    BoundaryViolation
}

/// <summary>
/// Kernel-handle file verification and deletion on Windows:
/// - Opens with GENERIC_READ | DELETE and FILE_SHARE_READ only (rejecting concurrent writers and renamers).
/// - Verifies the open handle is not a reparse point and resolves inside the workspace via GetFinalPathNameByHandleW.
/// - Marks the exact verified handle for deletion via SetFileInformationByHandle(FileDispositionInfo).
/// Linux and Darwin share the open-handle checks here. Their mutation lifecycle is a
/// shared descriptor-relative transaction in UnixWorkspace.Target.
/// </summary>
internal static class SafeWorkspaceHandleOps
{
    private const uint GenericRead = 0x80000000;
    private const uint DeleteAccess = 0x00010000;
    private const uint FileShareRead = 0x00000001;
    private const uint OpenExisting = 3;
    private const uint FileFlagOpenReparsePoint = 0x00200000;
    private const uint FileFlagSequentialScan = 0x08000000;
    private const uint FileAttributeReparsePoint = 0x00000400;
    private const uint FileAttributeDirectory = 0x00000010;
    private const int FileDispositionInfoClass = 4;
    private const uint FileNameNormalized = 0;
    private const int ErrorFileNotFound = 2;
    private const int ErrorPathNotFound = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct FileDispositionInfo
    {
        public byte DeleteFile;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public uint CreationTimeLow;
        public uint CreationTimeHigh;
        public uint LastAccessTimeLow;
        public uint LastAccessTimeHigh;
        public uint LastWriteTimeLow;
        public uint LastWriteTimeHigh;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(
        SafeFileHandle hFile,
        out ByHandleFileInformation lpFileInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(
        SafeFileHandle hFile,
        int fileInformationClass,
        ref FileDispositionInfo lpFileInformation,
        int dwBufferSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(
        SafeFileHandle hFile,
        [Out] char[] lpszFilePath,
        uint cchFilePath,
        uint dwFlags);

    internal static string? TryGetFinalPath(SafeFileHandle handle)
    {
        if (UnixWorkspace.Supported) return UnixWorkspace.FinalPath(handle);
        if (!OperatingSystem.IsWindows() || handle.IsInvalid || handle.IsClosed) return null;
        uint needed = GetFinalPathNameByHandleW(handle, Array.Empty<char>(), 0, FileNameNormalized);
        if (needed == 0 || needed > 32768) return null;
        char[] buffer = new char[needed];
        uint written = GetFinalPathNameByHandleW(handle, buffer, needed, FileNameNormalized);
        if (written == 0 || written >= needed) return null;
        string path = new(buffer, 0, (int)written);
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            return @"\\" + path.Substring(8);
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
            return path.Substring(4);
        return path;
    }

    internal static bool IsHandleInsideWorkspace(SafeFileHandle handle, AgentWorkspaceGuard guard, string expectedPath)
    {
        if (UnixWorkspace.Supported) return UnixWorkspace.IsAuthorized(handle, guard, expectedPath);
        if (!OperatingSystem.IsWindows()) return false;
        string? finalPath = TryGetFinalPath(handle);
        if (!string.Equals(finalPath, Path.GetFullPath(expectedPath), StringComparison.OrdinalIgnoreCase)) return false;
        WorkspacePathResolution res = guard.Resolve(finalPath!);
        return res.IsInsideWorkspace && !res.IsProtectedSelfBinary;
    }

    // A file name may be replaced atomically. Keep its physical parent chain fixed
    // until the operation and the cleanup of its sibling files have both finished.
    internal sealed class ParentLease : IDisposable
    {
        private readonly Stack<SafeFileHandle> _pins = new();

        public static ParentLease Acquire(string filePath, bool createParents = false)
        {
            var lease = new ParentLease();
            try
            {
                string parent = Path.GetDirectoryName(Path.GetFullPath(filePath))!;
                if (!OperatingSystem.IsWindows())
                    throw new PlatformNotSupportedException("当前平台无法验证工作区目录句柄，已取消文件修改。");
                var directories = new Stack<string>();
                for (var dir = new DirectoryInfo(parent); dir.Parent != null; dir = dir.Parent)
                    directories.Push(dir.FullName);
                // Metadata-only access does not participate in Win32 share checks.
                const uint listDirectory = 0x00000001;
                const uint backupSemantics = 0x02000000;
                while (directories.TryPop(out string? path))
                {
                    if (createParents && !Directory.Exists(path)) Directory.CreateDirectory(path);
                    SafeFileHandle pin = CreateFileW(NativePath(path), listDirectory, (uint)(FileShare.Read | FileShare.Write),
                        IntPtr.Zero, OpenExisting, FileFlagOpenReparsePoint | backupSemantics, IntPtr.Zero);
                    lease._pins.Push(pin);
                    if (pin.IsInvalid || !GetFileInformationByHandle(pin, out var info) ||
                        (info.FileAttributes & (FileAttributeDirectory | FileAttributeReparsePoint)) != FileAttributeDirectory ||
                        !string.Equals(TryGetFinalPath(pin), path, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("无法锁定工作区目录，路径已变化或正在被占用。");
                }
                return lease;
            }
            catch
            {
                lease.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            while (_pins.TryPop(out var pin)) pin.Dispose();
        }
    }

    private static string NativePath(string path) => path.StartsWith(@"\\?\", StringComparison.Ordinal)
        ? path : path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;

    internal static async Task<(WorkspaceHandleDeleteStatus Status, string? ErrorMessage)> TryVerifyAndDeleteByHandleAsync(
        string filePath,
        string expectedSha256Hex,
        AgentWorkspaceGuard? boundaryGuard,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows())
        {
            return (WorkspaceHandleDeleteStatus.BoundaryViolation, "当前平台无法验证文件句柄，已取消删除。");
        }

        string winPath = NativePath(Path.GetFullPath(filePath));
        using SafeFileHandle handle = CreateFileW(
            winPath,
            GenericRead | DeleteAccess,
            FileShareRead,
            IntPtr.Zero,
            OpenExisting,
            FileFlagSequentialScan | FileFlagOpenReparsePoint,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            if (err == ErrorFileNotFound || err == ErrorPathNotFound)
                return (WorkspaceHandleDeleteStatus.NotFound, null);
            return (WorkspaceHandleDeleteStatus.SharingConflict, new Win32Exception(err).Message);
        }

        if (!GetFileInformationByHandle(handle, out ByHandleFileInformation info))
        {
            int err = Marshal.GetLastWin32Error();
            return (WorkspaceHandleDeleteStatus.SharingConflict, new Win32Exception(err).Message);
        }

        if ((info.FileAttributes & FileAttributeReparsePoint) != 0)
        {
            return (WorkspaceHandleDeleteStatus.BoundaryViolation, "Target path changed to a reparse point/symlink; delete aborted.");
        }

        if ((info.FileAttributes & FileAttributeDirectory) != 0)
        {
            return (WorkspaceHandleDeleteStatus.ConcurrentChange, "Target path is now a directory.");
        }

        if (boundaryGuard is not null && !IsHandleInsideWorkspace(handle, boundaryGuard, filePath))
        {
            return (WorkspaceHandleDeleteStatus.BoundaryViolation, "Opened file handle resolved outside workspace boundaries; delete aborted.");
        }

        try
        {
            await using var stream = new FileStream(handle, FileAccess.Read, 65536, isAsync: false);
            byte[] digest = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
            string currentHash = Convert.ToHexString(digest);
            if (!string.Equals(currentHash, expectedSha256Hex, StringComparison.Ordinal))
            {
                return (WorkspaceHandleDeleteStatus.ConcurrentChange, null);
            }

            cancellationToken.ThrowIfCancellationRequested();
            FileDispositionInfo disposition = new() { DeleteFile = 1 };
            if (!SetFileInformationByHandle(handle, FileDispositionInfoClass, ref disposition, Marshal.SizeOf<FileDispositionInfo>()))
            {
                int err = Marshal.GetLastWin32Error();
                return (WorkspaceHandleDeleteStatus.SharingConflict, new Win32Exception(err).Message);
            }

            return (WorkspaceHandleDeleteStatus.Deleted, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (WorkspaceHandleDeleteStatus.SharingConflict, ex.Message);
        }
    }

    // CREATE_NEW with DELETE access allows a failed write to retire exactly the
    // object we just created, even before a digest of its complete contents exists.
    internal static SafeFileHandle CreateTemporary(string path)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        const uint genericWrite = 0x40000000, createNew = 1, overlapped = 0x40000000;
        var handle = CreateFileW(NativePath(path), genericWrite | DeleteAccess, 0, IntPtr.Zero,
            createNew, overlapped | FileFlagOpenReparsePoint, IntPtr.Zero);
        if (!handle.IsInvalid) return handle;
        int error = Marshal.GetLastWin32Error();
        handle.Dispose();
        throw new IOException("无法创建工作区临时文件。", new Win32Exception(error));
    }

    internal static void DiscardTemporary(SafeFileHandle handle)
    {
        FileDispositionInfo disposition = new() { DeleteFile = 1 };
        if (!SetFileInformationByHandle(handle, FileDispositionInfoClass, ref disposition, Marshal.SizeOf<FileDispositionInfo>()))
            throw new IOException("临时文件写入失败且无法清理。", new Win32Exception(Marshal.GetLastWin32Error()));
    }
}

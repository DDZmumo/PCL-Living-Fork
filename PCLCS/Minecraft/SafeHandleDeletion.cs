// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PCLCS;

internal enum HandleDeleteStatus {
    Deleted,
    NotFound,
    ContentMismatch,
    ReparsePoint,
    IoError
}

/// <summary>
/// Verifies an open regular file before deletion. Windows disposes the handle,
/// while Unix first isolates the entry and rechecks the pinned file.
/// </summary>
internal static class SafeHandleDeletion {
    private const uint GenericRead = 0x80000000;
    private const uint DeleteAccess = 0x00010000;
    private const uint FileShareRead = 0x00000001;
    private const uint OpenExisting = 3;
    private const uint FileFlagOpenReparsePoint = 0x00200000;
    private const uint FileFlagSequentialScan = 0x08000000;
    private const uint FileAttributeReparsePoint = 0x00000400;
    private const uint FileAttributeDirectory = 0x00000010;
    private const int FileDispositionInfoClass = 4;
    private const int ErrorFileNotFound = 2;
    private const int ErrorPathNotFound = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct FileDispositionInfo {
        public byte DeleteFile;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation {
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

    internal static HandleDeleteStatus TryVerifyAndDelete(
        string path,
        Func<FileStream, bool> verify,
        out string? errorMessage) {
        errorMessage = null;
#if NET
        if (OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()) return UnixHandleDeletion.TryVerifyAndDelete(path, verify, out errorMessage);
#endif
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
            errorMessage = "当前平台不支持按文件句柄安全删除，已保留原文件。";
            return HandleDeleteStatus.IoError;
        }

        string fullPath = Path.GetFullPath(path);
        string winPath = fullPath;
        if (fullPath.Length >= 248 && !fullPath.StartsWith(@"\\?\", StringComparison.Ordinal))
            winPath = fullPath.StartsWith(@"\\", StringComparison.Ordinal)
                ? @"\\?\UNC\" + fullPath.Substring(2) : @"\\?\" + fullPath;

        using SafeFileHandle handle = CreateFileW(
            winPath,
            GenericRead | DeleteAccess,
            FileShareRead,
            IntPtr.Zero,
            OpenExisting,
            FileFlagSequentialScan | FileFlagOpenReparsePoint,
            IntPtr.Zero);

        if (handle.IsInvalid) {
            int err = Marshal.GetLastWin32Error();
            if (err == ErrorFileNotFound || err == ErrorPathNotFound) return HandleDeleteStatus.NotFound;
            errorMessage = new System.ComponentModel.Win32Exception(err).Message;
            return HandleDeleteStatus.IoError;
        }

        if (!GetFileInformationByHandle(handle, out ByHandleFileInformation info)) {
            int err = Marshal.GetLastWin32Error();
            errorMessage = new System.ComponentModel.Win32Exception(err).Message;
            return HandleDeleteStatus.IoError;
        }

        if ((info.FileAttributes & FileAttributeReparsePoint) != 0) {
            errorMessage = "目标文件为链接或重解析点，拒绝删除。";
            return HandleDeleteStatus.ReparsePoint;
        }

        if ((info.FileAttributes & FileAttributeDirectory) != 0) {
            errorMessage = "目标是目录而非文件。";
            return HandleDeleteStatus.ContentMismatch;
        }

        try {
            // OPEN_REPARSE_POINT only applies to the leaf. Bind the entire opened
            // path to the approved name before reading, then dispose this exact handle.
            string expected = fullPath.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)
                ? @"\\" + fullPath.Substring(8)
                : fullPath.StartsWith(@"\\?\", StringComparison.Ordinal) ? fullPath.Substring(4) : fullPath;
            if (!string.Equals(MmcCanonicalPaths.ForHandle(handle), expected, StringComparison.OrdinalIgnoreCase)) {
                errorMessage = "目标文件实际路径与预期不一致，拒绝删除。";
                return HandleDeleteStatus.ReparsePoint;
            }
            using FileStream stream = new(handle, FileAccess.Read, 64 * 1024, isAsync: false);
            if (!verify(stream)) return HandleDeleteStatus.ContentMismatch;

            FileDispositionInfo disposition = new() { DeleteFile = 1 };
            if (!SetFileInformationByHandle(handle, FileDispositionInfoClass, ref disposition, Marshal.SizeOf(typeof(FileDispositionInfo)))) {
                int err = Marshal.GetLastWin32Error();
                errorMessage = new System.ComponentModel.Win32Exception(err).Message;
                return HandleDeleteStatus.IoError;
            }
            return HandleDeleteStatus.Deleted;
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            errorMessage = ex.Message;
            return HandleDeleteStatus.IoError;
        }
    }
}

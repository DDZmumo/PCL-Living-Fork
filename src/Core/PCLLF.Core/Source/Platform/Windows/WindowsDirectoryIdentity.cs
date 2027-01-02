// SPDX-License-Identifier: MPL-2.0
using Microsoft.Win32.SafeHandles;

namespace PCLCS.Platform;

internal static class WindowsDirectoryIdentity {
    [StructLayout(LayoutKind.Sequential)]
    private struct Information {
        public uint Attributes, BirthLow, BirthHigh, AccessLow, AccessHigh, WriteLow, WriteHigh,
            Volume, LengthHigh, LengthLow, Links, IndexHigh, IndexLow;
    }
    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security,
        uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out Information info);

    internal static DirectoryIdentity Read(string path) {
        using var handle = CreateFileW(PathUtils.ForApi(path), 0, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero,
            3, 0x02000000 | 0x00200000, IntPtr.Zero);
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info) ||
            (info.Attributes & (uint)(FileAttributes.ReparsePoint | FileAttributes.Directory)) != (uint)FileAttributes.Directory)
            throw new IOException("无法读取 Windows 目录身份。");
        return new(info.Volume, ((ulong)info.IndexHigh << 32) | info.IndexLow, ((long)info.BirthHigh << 32) | info.BirthLow, 0);
    }
}

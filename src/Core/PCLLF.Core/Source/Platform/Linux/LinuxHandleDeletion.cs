// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using Microsoft.Win32.SafeHandles;
using PCLCS.Platform;

namespace PCLCS;

// Linux arm64 and x86-64 use syscall 437 for openat2. Require a kernel
// supporting RESOLVE_NO_SYMLINKS instead of falling back to following links.
internal static class LinuxHandleDeletion {
    [StructLayout(LayoutKind.Sequential)]
    private struct OpenHow { public ulong Flags, Mode, Resolve; }
    private static OpenHow Options => new() { Flags = 0x80000 | 0x800, Resolve = 4 }; // CLOEXEC | NONBLOCK
    [DllImport("libc", EntryPoint = "syscall", SetLastError = true)]
    private static extern nint OpenAt2(nint call, nint root, string path, in OpenHow how, nuint size);
    [DllImport("libc", EntryPoint = "syscall", SetLastError = true)]
    private static extern nint OpenAt2(nint call, SafeFileHandle root, string name, in OpenHow how, nuint size);
    [DllImport("libc", EntryPoint = "flock", SetLastError = true)]
    private static extern int Flock(SafeFileHandle file, int operation);
    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int StatAt(SafeFileHandle fd, string name, int flags, uint mask, out LinuxDirectoryIdentity.Stat value);
    [DllImport("libc", EntryPoint = "mkdirat", SetLastError = true)]
    internal static extern int MkdirAt(SafeFileHandle dir, string name, uint mode);
    [DllImport("libc", EntryPoint = "renameat2", SetLastError = true)]
    internal static extern int RenameAt(SafeFileHandle dir, string name, SafeFileHandle next, string target, uint flags);
    [DllImport("libc", EntryPoint = "unlinkat", SetLastError = true)]
    internal static extern int UnlinkAt(SafeFileHandle dir, string name, int flags);
    [DllImport("libc", EntryPoint = "geteuid")]
    internal static extern uint EffectiveUser();

    internal static SafeFileHandle Open(string name) {
        if (RuntimeInformation.ProcessArchitecture is not (Architecture.X64 or Architecture.Arm64))
            throw new PlatformNotSupportedException("此 Linux 架构不支持句柄校验。");
        return new(OpenAt2(437, -100, name, Options, 24), true);
    }

    internal static SafeFileHandle Child(SafeFileHandle dir, string name, bool directory) {
        var file = new SafeFileHandle(OpenAt2(437, dir, name, Options, 24), true);
        if (!directory && !file.IsInvalid && Flock(file, 6) != 0) { // LOCK_EX | LOCK_NB
            file.Dispose();
            throw new IOException("文件被占用，已保留原内容。");
        }
        return file;
    }

    internal static UnixFileIdentity Inspect(SafeFileHandle file) =>
        InspectAt(file, "", out var identity) ? identity : throw new IOException("无法读取文件句柄身份。");

    internal static bool InspectAt(SafeFileHandle dir, string name, out UnixFileIdentity identity) {
        const int noFollow = 0x100, emptyPath = 0x1000;
        if (StatAt(dir, name, noFollow | (name.Length == 0 ? emptyPath : 0), 0x7ff, out var value) != 0) {
            identity = default;
            return false;
        }
        const uint needed = 1 | 2 | 8 | 0x80 | 0x100; // type, mode, uid, ctime, inode
        if ((value.Mask & needed) != needed) throw new IOException("缺少文件身份信息。");
        identity = value.Identity;
        return true;
    }
}

// SPDX-License-Identifier: MPL-2.0
#if NET
using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PCLCS;

// Darwin has no FileDispositionInfo. Pin the parent and the opened file,
// atomically isolate one entry, then recheck its identity and bytes. Never
// unlink the public pathname, even if the caller just verified its contents.
internal static class MacHandleDeletion {
    private const string LibSystem = "/usr/lib/libSystem.B.dylib";
    // Darwin sys/fcntl.h, sys/stat.h and sys/stdio.h.
    private const int NoFollowAny = 0x20000000, CloseOnExec = 0x01000000, DirectoryOnly = 0x00100000;
    private const int NonBlock = 4, ExclusiveLock = 0x20, NoFollow = 0x100;
    private const int AtNoFollow = 0x20;

    // Darwin struct stat with 64-bit inodes (both arm64 and x86_64).
    [StructLayout(LayoutKind.Explicit, Size = 144)]
    internal struct Stat {
        [FieldOffset(0)] public int Device;
        [FieldOffset(4)] public ushort Mode;
        [FieldOffset(8)] public ulong Inode;
        [FieldOffset(16)] public uint Owner;
        [FieldOffset(64)] public long ChangeTime;
        [FieldOffset(72)] public long ChangeNanos;
        [FieldOffset(80)] public long BirthTime;
        [FieldOffset(88)] public long BirthNanos;

        public UnixFileIdentity Identity => new(unchecked((uint)Device), Inode, Owner, Mode, ChangeTime, ChangeNanos);
    }

    [DllImport(LibSystem, EntryPoint = "open", SetLastError = true)]
    private static extern int Open(string path, int flags);
    [DllImport(LibSystem, EntryPoint = "openat", SetLastError = true)]
    private static extern int OpenAt(SafeFileHandle parent, string name, int flags);
    [DllImport(LibSystem, EntryPoint = "mkdirat", SetLastError = true)]
    internal static extern int MkdirAt(SafeFileHandle parent, string name, ushort mode);
    [DllImport(LibSystem, EntryPoint = "renameatx_np", SetLastError = true)]
    internal static extern int RenameAt(SafeFileHandle source, string name, SafeFileHandle destination, string target, uint flags);
    [DllImport(LibSystem, EntryPoint = "unlinkat", SetLastError = true)]
    internal static extern int UnlinkAt(SafeFileHandle parent, string name, int flags);
    [DllImport(LibSystem, EntryPoint = "geteuid")]
    internal static extern uint EffectiveUser();
    [DllImport(LibSystem, EntryPoint = "fstat", SetLastError = true)]
    private static extern int Fstat(SafeFileHandle handle, out Stat stat);
    [DllImport(LibSystem, EntryPoint = "fstatat", SetLastError = true)]
    private static extern int FstatAt(SafeFileHandle handle, string file, out Stat stat, int flags);
    [DllImport(LibSystem, EntryPoint = "fstat$INODE64", SetLastError = true)]
    private static extern int FstatIntel(SafeFileHandle handle, out Stat stat);
    [DllImport(LibSystem, EntryPoint = "fstatat$INODE64", SetLastError = true)]
    private static extern int FstatAtIntel(SafeFileHandle handle, string file, out Stat stat, int flags);

    private static bool Intel => RuntimeInformation.ProcessArchitecture == Architecture.X64;
    internal static SafeFileHandle DirectoryHandle(string path) =>
        new((IntPtr)Open(path, DirectoryOnly | NoFollowAny | CloseOnExec), ownsHandle: true);
    internal static Platform.DirectoryIdentity DirectoryId(string path) {
        using var current = DirectoryHandle(path);
        if (current.IsInvalid) throw new IOException("无法核对 macOS 目录身份。");
        Stat stat = Inspect(current);
        return new(unchecked((uint)stat.Device), stat.Inode, stat.BirthTime, stat.BirthNanos);
    }

    internal static SafeFileHandle ChildHandle(SafeFileHandle parent, string name, bool directory) =>
        new((IntPtr)OpenAt(parent, name, (directory ? DirectoryOnly : NonBlock | ExclusiveLock) | NoFollow | CloseOnExec), true);
    internal static SafeFileHandle ReadHandle(string name) =>
        new((IntPtr)Open(name, NoFollowAny | NonBlock | CloseOnExec), true);
    internal static Stat Inspect(SafeFileHandle fd) {
        int result = Intel ? FstatIntel(fd, out var value) : Fstat(fd, out value);
        if (result != 0) throw new IOException("无法确认已打开文件的身份。");
        return value;
    }
    internal static bool InspectAt(SafeFileHandle dir, string name, out Stat value) =>
        (Intel ? FstatAtIntel(dir, name, out value, AtNoFollow) : FstatAt(dir, name, out value, AtNoFollow)) == 0;
}
#endif

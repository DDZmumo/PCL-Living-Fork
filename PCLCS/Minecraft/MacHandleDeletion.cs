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
    private const int AtNoFollow = 0x20, AtRemoveDir = 0x80;
    private const uint RenameExclusive = 4;
    private const ushort OwnerOnly = 0x1c0; // 0700

    // Darwin struct stat with 64-bit inodes (both arm64 and x86_64).
    [StructLayout(LayoutKind.Explicit, Size = 144)]
    private struct Stat {
        [FieldOffset(0)] public int Device;
        [FieldOffset(4)] public ushort Mode;
        [FieldOffset(8)] public ulong Inode;
        [FieldOffset(16)] public uint Owner;
        [FieldOffset(64)] public long ChangeTime;
        [FieldOffset(72)] public long ChangeNanos;

        public bool SameFile(Stat other) => Device == other.Device && Inode == other.Inode;
        public bool Unchanged(Stat other) => SameFile(other) && ChangeTime == other.ChangeTime && ChangeNanos == other.ChangeNanos;
    }

    [DllImport(LibSystem, EntryPoint = "open", SetLastError = true)]
    private static extern int Open(string path, int flags);
    [DllImport(LibSystem, EntryPoint = "openat", SetLastError = true)]
    private static extern int OpenAt(SafeFileHandle parent, string name, int flags);
    [DllImport(LibSystem, EntryPoint = "mkdirat", SetLastError = true)]
    private static extern int MkdirAt(SafeFileHandle parent, string name, ushort mode);
    [DllImport(LibSystem, EntryPoint = "renameatx_np", SetLastError = true)]
    private static extern int RenameAt(SafeFileHandle source, string name, SafeFileHandle destination, string target, uint flags);
    [DllImport(LibSystem, EntryPoint = "unlinkat", SetLastError = true)]
    private static extern int UnlinkAt(SafeFileHandle parent, string name, int flags);
    [DllImport(LibSystem, EntryPoint = "geteuid")]
    private static extern uint EffectiveUser();
    [DllImport(LibSystem, EntryPoint = "fstat", SetLastError = true)]
    private static extern int Fstat(SafeFileHandle handle, out Stat stat);
    [DllImport(LibSystem, EntryPoint = "fstatat", SetLastError = true)]
    private static extern int FstatAt(SafeFileHandle handle, string file, out Stat stat, int flags);
    [DllImport(LibSystem, EntryPoint = "fstat$INODE64", SetLastError = true)]
    private static extern int FstatIntel(SafeFileHandle handle, out Stat stat);
    [DllImport(LibSystem, EntryPoint = "fstatat$INODE64", SetLastError = true)]
    private static extern int FstatAtIntel(SafeFileHandle handle, string file, out Stat stat, int flags);

    private static bool Intel => RuntimeInformation.ProcessArchitecture == Architecture.X64;
    private static SafeFileHandle DirectoryHandle(string path) =>
        new((IntPtr)Open(path, DirectoryOnly | NoFollowAny | CloseOnExec), ownsHandle: true);
    private static SafeFileHandle ChildHandle(SafeFileHandle parent, string name, int flags) =>
        new((IntPtr)OpenAt(parent, name, flags | NoFollow | CloseOnExec), ownsHandle: true);
    private static Stat Inspect(SafeFileHandle fd) {
        int result = Intel ? FstatIntel(fd, out var value) : Fstat(fd, out value);
        if (result != 0) throw new IOException("无法确认已打开文件的身份。");
        return value;
    }
    private static bool InspectAt(SafeFileHandle dir, string name, out Stat value) =>
        (Intel ? FstatAtIntel(dir, name, out value, AtNoFollow) : FstatAt(dir, name, out value, AtNoFollow)) == 0;

    private static HandleDeleteStatus Error(out string? message) {
        int code = Marshal.GetLastPInvokeError();
        message = new System.ComponentModel.Win32Exception(code).Message;
        return code switch {
            2 => HandleDeleteStatus.NotFound, // ENOENT
            62 => HandleDeleteStatus.ReparsePoint, // ELOOP
            _ => HandleDeleteStatus.IoError
        };
    }

    // flock holds the inode, but does not stop a different process renaming it.
    // Check that recovery data still has its validated identity and contents.
    internal static Action GuardRecoveryFile(FileStream stream) {
        var expected = Inspect(stream.SafeFileHandle);
        return () => {
            using var current = new SafeFileHandle((IntPtr)Open(stream.Name, NoFollowAny | NonBlock | CloseOnExec), true);
            if (current.IsInvalid || !expected.Unchanged(Inspect(current)))
                throw new IOException("恢复前备份在清理期间已变化，请核对后重试。");
        };
    }

    internal static HandleDeleteStatus TryVerifyAndDelete(string path, Func<FileStream, bool> verify, out string? error) {
        error = null;
        string full = Path.GetFullPath(path);
        string? parent = Path.GetDirectoryName(full);
        string name = Path.GetFileName(full);
        if (parent == null || name.Length == 0) return HandleDeleteStatus.ContentMismatch;
        try {
            using var dir = DirectoryHandle(parent);
            if (dir.IsInvalid || !InspectAt(dir, name, out var original)) return Error(out error);
            if ((original.Mode & 0xf000) == 0xa000) return HandleDeleteStatus.ReparsePoint;
            if ((original.Mode & 0xf000) != 0x8000) return HandleDeleteStatus.ContentMismatch;
            using var handle = ChildHandle(dir, name, NonBlock | ExclusiveLock);
            if (handle.IsInvalid) return Error(out error);
            if (!original.SameFile(Inspect(handle))) return HandleDeleteStatus.ContentMismatch;
            using var stream = new FileStream(handle, FileAccess.Read, bufferSize: 1, isAsync: false);
            if (!verify(stream) || !original.Unchanged(Inspect(handle))) return HandleDeleteStatus.ContentMismatch;
            string staging = ".pcl-delete-" + Guid.NewGuid().ToString("N");
            if (MkdirAt(dir, staging, OwnerOnly) != 0) return Error(out error);
            using var temporary = ChildHandle(dir, staging, DirectoryOnly);
            if (temporary.IsInvalid) return Error(out error);
            Stat owned = Inspect(temporary);
            if ((owned.Mode & 0x1ff) != OwnerOnly || owned.Owner != EffectiveUser() || owned.Device != original.Device)
                throw new IOException("无法在当前卷建立私有临时目录，已保留原文件。");
            bool moved = false;
            try {
                if (!InspectAt(dir, name, out var current) || !original.Unchanged(current))
                    return HandleDeleteStatus.ContentMismatch;
                if (RenameAt(dir, name, temporary, name, RenameExclusive) != 0) return Error(out error);
                moved = true;
                if (!InspectAt(temporary, name, out var isolated) || !original.SameFile(isolated))
                    return HandleDeleteStatus.ContentMismatch;
                stream.Position = 0;
                if (!verify(stream)) return HandleDeleteStatus.ContentMismatch;
                using var currentParent = DirectoryHandle(parent);
                if (currentParent.IsInvalid || !Inspect(dir).SameFile(Inspect(currentParent)) ||
                    !InspectAt(dir, staging, out var directory) || !owned.SameFile(directory) ||
                    InspectAt(dir, name, out _) || Marshal.GetLastPInvokeError() != 2 ||
                    !InspectAt(temporary, name, out var after) || !isolated.Unchanged(after))
                    return HandleDeleteStatus.ContentMismatch;
                if (UnlinkAt(temporary, name, 0) != 0) return Error(out error);
                moved = false;
                return HandleDeleteStatus.Deleted;
            } finally {
                // Never replace a concurrent writer's new entry while rolling back.
                if (moved && RenameAt(temporary, name, dir, name, RenameExclusive) != 0)
                    throw new IOException("原位置已变化，已保留待核查文件：" + Path.Combine(parent, staging, name));
                if (InspectAt(dir, staging, out var entry) && owned.SameFile(entry))
                    UnlinkAt(dir, staging, AtRemoveDir);
            }
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            error = ex.Message;
            return HandleDeleteStatus.IoError;
        }
    }
}
#endif

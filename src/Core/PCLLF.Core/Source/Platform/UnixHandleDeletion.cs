// SPDX-License-Identifier: MPL-2.0
// Shared file retirement protocol extracted from MacHandleDeletion.cs at 58ee3737.
#if NET
using Microsoft.Win32.SafeHandles;

namespace PCLCS;

internal readonly record struct UnixFileIdentity(ulong Device, ulong Inode, uint Owner, ushort Mode, long ChangeTime, long ChangeNanos) {
    internal bool SameFile(UnixFileIdentity other) => Device == other.Device && Inode == other.Inode;
    internal bool Unchanged(UnixFileIdentity other) => SameFile(other) && ChangeTime == other.ChangeTime && ChangeNanos == other.ChangeNanos;
}

internal static class UnixHandleDeletion {
    private const ushort OwnerOnly = 0x1c0;
    private static bool Linux => OperatingSystem.IsLinux();
    private static SafeFileHandle DirectoryHandle(string parent) =>
        Linux ? LinuxHandleDeletion.Open(parent) : MacHandleDeletion.DirectoryHandle(parent);
    private static SafeFileHandle ChildHandle(SafeFileHandle dir, string name, bool directory) =>
        Linux ? LinuxHandleDeletion.Child(dir, name, directory) : MacHandleDeletion.ChildHandle(dir, name, directory);
    private static UnixFileIdentity Inspect(SafeFileHandle file) =>
        Linux ? LinuxHandleDeletion.Inspect(file) : MacHandleDeletion.Inspect(file).Identity;
    private static bool InspectAt(SafeFileHandle dir, string name, out UnixFileIdentity identity) {
        if (Linux) return LinuxHandleDeletion.InspectAt(dir, name, out identity);
        bool result = MacHandleDeletion.InspectAt(dir, name, out var stat);
        identity = stat.Identity;
        return result;
    }
    private static int MkdirAt(SafeFileHandle dir, string name) => Linux
        ? LinuxHandleDeletion.MkdirAt(dir, name, OwnerOnly) : MacHandleDeletion.MkdirAt(dir, name, OwnerOnly);
    private static int RenameAt(SafeFileHandle source, string name, SafeFileHandle destination, string target) => Linux
        ? LinuxHandleDeletion.RenameAt(source, name, destination, target, 1) // RENAME_NOREPLACE
        : MacHandleDeletion.RenameAt(source, name, destination, target, 4); // RENAME_EXCL
    private static int UnlinkAt(SafeFileHandle parent, string name, int flags) => Linux
        ? LinuxHandleDeletion.UnlinkAt(parent, name, flags) : MacHandleDeletion.UnlinkAt(parent, name, flags);
    private static uint EffectiveUser() => Linux ? LinuxHandleDeletion.EffectiveUser() : MacHandleDeletion.EffectiveUser();

    private static HandleDeleteStatus Error(out string? message) {
        int code = Marshal.GetLastPInvokeError();
        message = new System.ComponentModel.Win32Exception(code).Message;
        return code switch {
            2 => HandleDeleteStatus.NotFound, // ENOENT
            40 when OperatingSystem.IsLinux() => HandleDeleteStatus.ReparsePoint,
            62 when OperatingSystem.IsMacOS() => HandleDeleteStatus.ReparsePoint, // ELOOP
            _ => HandleDeleteStatus.IoError
        };
    }

    // flock holds the inode, but does not stop a different process renaming it.
    // Check that recovery data still has its validated identity and contents.
    internal static Action GuardRecoveryFile(FileStream stream) {
        var expected = Inspect(stream.SafeFileHandle);
        return () => {
            using var current = Linux ? LinuxHandleDeletion.Open(stream.Name) : MacHandleDeletion.ReadHandle(stream.Name);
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
            using var handle = ChildHandle(dir, name, false);
            if (handle.IsInvalid) return Error(out error);
            if (!original.SameFile(Inspect(handle))) return HandleDeleteStatus.ContentMismatch;
            using var stream = new FileStream(handle, FileAccess.Read, bufferSize: 1, isAsync: false);
            if (!verify(stream) || !original.Unchanged(Inspect(handle))) return HandleDeleteStatus.ContentMismatch;
            string staging = ".pcl-delete-" + Guid.NewGuid().ToString("N");
            if (MkdirAt(dir, staging) != 0) return Error(out error);
            using var temporary = ChildHandle(dir, staging, true);
            if (temporary.IsInvalid) return Error(out error);
            var owned = Inspect(temporary);
            if ((owned.Mode & 0xf000) != 0x4000 || (owned.Mode & 0x1ff) != OwnerOnly || owned.Owner != EffectiveUser() || owned.Device != original.Device)
                throw new IOException("无法在当前卷建立私有临时目录，已保留原文件。");
            bool moved = false;
            try {
                if (!InspectAt(dir, name, out var current) || !original.Unchanged(current))
                    return HandleDeleteStatus.ContentMismatch;
                if (RenameAt(dir, name, temporary, name) != 0) return Error(out error);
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
                if (moved && RenameAt(temporary, name, dir, name) != 0)
                    throw new IOException("原位置已变化，已保留待核查文件：" + Path.Combine(parent, staging, name));
                if (InspectAt(dir, staging, out var entry) && owned.SameFile(entry))
                    UnlinkAt(dir, staging, Linux ? 0x200 : 0x80);
            }
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            error = ex.Message;
            return HandleDeleteStatus.IoError;
        }
    }
}
#endif

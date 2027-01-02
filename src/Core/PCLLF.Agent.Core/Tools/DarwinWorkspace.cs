// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.

using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace PCLLF.Agent.Core.Tools;

internal static partial class UnixWorkspace
{
    private static class Darwin
    {
        private const string LibSystem = "/usr/lib/libSystem.B.dylib";
        private const int NoFollowAny = 0x20000000, NoFollow = 0x100, NonBlocking = 4, CloseOnExec = 0x01000000;
        private const int DirectoryOnly = 0x00100000, SharedLock = 0x10, ExclusiveLock = 0x20;
        private const int CreateExclusive = 0x200 | 0x800 | 2; // O_CREAT | O_EXCL | O_RDWR
        private const int AtNoFollow = 0x20, GetPath = 50;
        private static bool Intel => RuntimeInformation.ProcessArchitecture == Architecture.X64;

        // Darwin's 64-bit inode variant of struct stat, arm64 and x86_64.
        [StructLayout(LayoutKind.Explicit, Size = 144)]
        private struct DarwinStat
        {
            [FieldOffset(0)] internal int Device;
            [FieldOffset(4)] internal ushort Mode;
            [FieldOffset(6)] internal ushort Links;
            [FieldOffset(8)] internal ulong Inode;
            [FieldOffset(16)] internal uint Owner;
            [FieldOffset(20)] internal uint Group;
            [FieldOffset(48)] internal long Modified;
            [FieldOffset(56)] internal long ModifiedNanos;
            [FieldOffset(64)] internal long Changed;
            [FieldOffset(72)] internal long ChangedNanos;
            [FieldOffset(96)] internal long Size;

            internal readonly Stat Identity => new(unchecked((uint)Device), Mode, Links, Inode, Owner, Group, Modified,
                ModifiedNanos, Changed, ChangedNanos, Size);
        }

        [DllImport(LibSystem, EntryPoint = "open", SetLastError = true)]
        private static extern int Open(string path, int flags);
        [DllImport(LibSystem, EntryPoint = "openat", SetLastError = true)]
        private static extern int OpenAt(SafeFileHandle dir, string name, int flags);
        [DllImport(LibSystem, EntryPoint = "openat", SetLastError = true)]
        private static extern int CreateAtIntel(SafeFileHandle dir, string name, int flags, int mode);
        [DllImport(LibSystem, EntryPoint = "fcntl", SetLastError = true)]
        private static extern int PathIntel(SafeFileHandle fd, int command, [Out] byte[] path);
        // In the Darwin arm64 calling convention variadic arguments start on the
        // stack. Fill the unused integer argument registers for openat and fcntl.
        [DllImport(LibSystem, EntryPoint = "openat", SetLastError = true)]
        private static extern int CreateAtArm(SafeFileHandle dir, string name, int flags,
            nint x3, nint x4, nint x5, nint x6, nint x7, int mode);
        [DllImport(LibSystem, EntryPoint = "fcntl", SetLastError = true)]
        private static extern int PathArm(SafeFileHandle fd, int command,
            nint x2, nint x3, nint x4, nint x5, nint x6, nint x7, [Out] byte[] path);
        [DllImport(LibSystem, EntryPoint = "fstat", SetLastError = true)]
        private static extern int Fstat(SafeFileHandle fd, out DarwinStat stat);
        [DllImport(LibSystem, EntryPoint = "fstat$INODE64", SetLastError = true)]
        private static extern int FstatIntel(SafeFileHandle fd, out DarwinStat stat);
        [DllImport(LibSystem, EntryPoint = "fstatat", SetLastError = true)]
        private static extern int FstatAt(SafeFileHandle dir, string name, out DarwinStat stat, int flags);
        [DllImport(LibSystem, EntryPoint = "fstatat$INODE64", SetLastError = true)]
        private static extern int FstatAtIntel(SafeFileHandle dir, string name, out DarwinStat stat, int flags);
        [DllImport(LibSystem, EntryPoint = "mkdirat", SetLastError = true)]
        internal static extern int MkdirAt(SafeFileHandle dir, string name, ushort mode);
        [DllImport(LibSystem, EntryPoint = "geteuid")]
        internal static extern uint EffectiveUser();
        [DllImport(LibSystem, EntryPoint = "renameatx_np", SetLastError = true)]
        internal static extern int RenameAt(SafeFileHandle from, string source, SafeFileHandle to, string name, uint flags);
        [DllImport(LibSystem, EntryPoint = "unlinkat", SetLastError = true)]
        internal static extern int UnlinkAt(SafeFileHandle dir, string name, int flags);
        [DllImport(LibSystem, EntryPoint = "fdopendir", SetLastError = true)]
        private static extern nint OpenDirectoryStream(SafeFileHandle fd);
        [DllImport(LibSystem, EntryPoint = "fdopendir$INODE64", SetLastError = true)]
        private static extern nint OpenDirectoryStreamIntel(SafeFileHandle fd);
        [DllImport(LibSystem, EntryPoint = "readdir", SetLastError = true)]
        private static extern nint ReadEntry(nint directory);
        [DllImport(LibSystem, EntryPoint = "readdir$INODE64", SetLastError = true)]
        private static extern nint ReadEntryIntel(nint directory);
        [DllImport(LibSystem, EntryPoint = "closedir")]
        internal static extern int CloseDirectoryStream(nint directory);

        [DllImport(LibSystem, EntryPoint = "fcopyfile", SetLastError = true)]
        private static extern int CopyAttributes(SafeFileHandle source, SafeFileHandle target, nint state, uint flags);
        [DllImport(LibSystem, EntryPoint = "fchmod", SetLastError = true)]
        internal static extern int SetMode(SafeFileHandle fd, ushort mode);
        [DllImport(LibSystem, EntryPoint = "fchown", SetLastError = true)]
        internal static extern int SetOwner(SafeFileHandle fd, uint owner, uint group);

        internal static SafeFileHandle DirectoryHandle(string path) =>
            Handle(Open(path, NoFollowAny | DirectoryOnly | CloseOnExec));

        internal static SafeFileHandle OpenDirectory(SafeFileHandle dir, string name) =>
            Handle(OpenAt(dir, name, DirectoryOnly | NoFollow | CloseOnExec));

        internal static SafeFileHandle OpenRead(string path) =>
            Handle(Open(path, NoFollowAny | CloseOnExec | NonBlocking | SharedLock));

        internal static SafeFileHandle OpenOriginal(SafeFileHandle dir, string name) =>
            Handle(OpenAt(dir, name, NoFollow | NonBlocking | CloseOnExec | ExclusiveLock));

        internal static SafeFileHandle CreatePayload(SafeFileHandle folder, string slot)
        {
            const int flags = CreateExclusive | NoFollow | NonBlocking | CloseOnExec | ExclusiveLock;
            return Handle(Intel ? CreateAtIntel(folder, slot, flags, OwnerFile) :
                CreateAtArm(folder, slot, flags, 0, 0, 0, 0, 0, OwnerFile));
        }

        internal static void PreserveAttributes(SafeFileHandle source, SafeFileHandle payload, Stat prior, Stat temporary)
        {
            const uint copyAclAndExtendedAttributes = 1 | 4;
            if ((temporary.Group != prior.Group && SetOwner(payload, uint.MaxValue, prior.Group) != 0) ||
                CopyAttributes(source, payload, 0, copyAclAndExtendedAttributes) != 0 ||
                SetMode(payload, (ushort)(prior.Mode & 0x1ff)) != 0) throw Changed();
        }

        internal static nint DirectoryStream(SafeFileHandle cursor) =>
            Intel ? OpenDirectoryStreamIntel(cursor) : OpenDirectoryStream(cursor);

        internal static nint Next(nint stream) => Intel ? ReadEntryIntel(stream) : ReadEntry(stream);

        internal static string? EntryName(nint raw)
        {
            // Darwin struct dirent, 64-bit inode fields.
            int length = (ushort)Marshal.ReadInt16(raw, 18);
            if (length == 0 || length > 1023 || length + 21 >= (ushort)Marshal.ReadInt16(raw, 16)) return null;
            return Marshal.PtrToStringUTF8(raw + 21, length);
        }

        internal static Stat Inspect(SafeFileHandle fd)
        {
            if ((Intel ? FstatIntel(fd, out var item) : Fstat(fd, out item)) != 0) throw Changed();
            return item.Identity;
        }

        internal static bool InspectAt(SafeFileHandle dir, string name, out Stat item)
        {
            int rc = Intel ? FstatAtIntel(dir, name, out var raw, AtNoFollow) : FstatAt(dir, name, out raw, AtNoFollow);
            item = raw.Identity;
            if (rc == 0) return true;
            if (Marshal.GetLastPInvokeError() == NotFound) return false;
            throw Changed();
        }

        internal static string? FinalPath(SafeFileHandle fd)
        {
            if (fd.IsClosed || fd.IsInvalid) return null;
            var bytes = new byte[1024]; // MAXPATHLEN
            if ((Intel ? PathIntel(fd, GetPath, bytes) : PathArm(fd, GetPath, 0, 0, 0, 0, 0, 0, bytes)) != 0)
                return null;
            int length = Array.IndexOf(bytes, (byte)0);
            if (length <= 0) return null;
            try { return Utf8.GetString(bytes, 0, length); }
            catch (DecoderFallbackException) { return null; }
        }
    }
}

// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.

using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace PCLLF.Agent.Core.Tools;

internal static partial class UnixWorkspace
{
    private static class Linux
    {
        // The Linux UAPI openat2 and statx layouts are identical on arm64 and x86-64.
        // Do not fall back to path-based operations if the kernel or libc lacks support.
        private const int OpenAt2Number = 437, CurrentDirectory = -100;
        private const ulong PathOnly = 0x200000, CloseOnExec = 0x80000, NonBlocking = 0x800;
        private const ulong NoSymlinks = 4, Beneath = 8;
        private const int AtNoFollow = 0x100, AtEmptyPath = 0x1000;
        private const int SharedLock = 1, ExclusiveLock = 2, NonBlockingLock = 4, WouldBlock = 11;

        [StructLayout(LayoutKind.Sequential)]
        private struct OpenHow
        {
            public ulong Flags, Mode, Resolve;
        }

        [StructLayout(LayoutKind.Explicit, Size = 256)]
        private struct Statx
        {
            [FieldOffset(0)] internal uint Mask;
            [FieldOffset(16)] internal uint Links;
            [FieldOffset(20)] internal uint Owner;
            [FieldOffset(24)] internal uint Group;
            [FieldOffset(28)] internal ushort Mode;
            [FieldOffset(32)] internal ulong Inode;
            [FieldOffset(40)] internal long Size;
            [FieldOffset(96)] internal long Changed;
            [FieldOffset(104)] internal uint ChangedNanos;
            [FieldOffset(112)] internal long Modified;
            [FieldOffset(120)] internal uint ModifiedNanos;
            [FieldOffset(136)] internal uint DeviceMajor;
            [FieldOffset(140)] internal uint DeviceMinor;

            internal readonly Stat Identity => new(((ulong)DeviceMajor << 32) | DeviceMinor, Mode, Links,
                Inode, Owner, Group, Modified, ModifiedNanos, Changed, ChangedNanos, Size);
        }

        [DllImport("libc", EntryPoint = "syscall", SetLastError = true)]
        private static extern nint OpenAt2(nint call, nint root, string name, in OpenHow how, nuint size);
        [DllImport("libc", EntryPoint = "syscall", SetLastError = true)]
        private static extern nint OpenAt2(nint call, SafeFileHandle root, string name, in OpenHow how, nuint size);
        [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
        private static extern int StatAt(SafeFileHandle fd, string name, int flags, uint mask, out Statx stat);
        [DllImport("libc", EntryPoint = "readlink", SetLastError = true)]
        private static extern nint ReadLink(string path, [Out] byte[] bytes, nuint size);
        [DllImport("libc", EntryPoint = "open", SetLastError = true)]
        private static extern int Open(string path, int flags);
        [DllImport("libc", EntryPoint = "flock", SetLastError = true)]
        private static extern int Lock(SafeFileHandle file, int operation);
        [DllImport("libc", EntryPoint = "mkdirat", SetLastError = true)]
        internal static extern int MkdirAt(SafeFileHandle dir, string name, uint mode);
        [DllImport("libc", EntryPoint = "renameat2", SetLastError = true)]
        internal static extern int RenameAt(SafeFileHandle dir, string name, SafeFileHandle next, string target, uint flags);
        [DllImport("libc", EntryPoint = "unlinkat", SetLastError = true)]
        internal static extern int UnlinkAt(SafeFileHandle dir, string name, int flags);
        [DllImport("libc", EntryPoint = "geteuid")]
        internal static extern uint EffectiveUser();
        [DllImport("libc", EntryPoint = "fdopendir", SetLastError = true)]
        internal static extern nint DirectoryStream(SafeFileHandle fd);
        [DllImport("libc", EntryPoint = "readdir64", SetLastError = true)]
        internal static extern nint Next(nint stream);
        [DllImport("libc", EntryPoint = "closedir")]
        internal static extern int CloseDirectoryStream(nint stream);
        [DllImport("libc", EntryPoint = "fchmod", SetLastError = true)]
        private static extern int SetMode(SafeFileHandle fd, uint mode);
        [DllImport("libc", EntryPoint = "fchown", SetLastError = true)]
        private static extern int SetOwner(SafeFileHandle fd, uint owner, uint group);
        [DllImport("libc", EntryPoint = "flistxattr", SetLastError = true)]
        private static extern nint ListAttributes(SafeFileHandle fd, [Out] byte[] names, nuint size);
        [DllImport("libc", EntryPoint = "fgetxattr", SetLastError = true)]
        private static extern nint GetAttribute(SafeFileHandle fd, string name, [Out] byte[] value, nuint size);
        [DllImport("libc", EntryPoint = "fsetxattr", SetLastError = true)]
        private static extern int SetAttribute(SafeFileHandle fd, string name, byte[] value, nuint size, int flags);
        [DllImport("libc", EntryPoint = "fremovexattr", SetLastError = true)]
        private static extern int RemoveAttribute(SafeFileHandle fd, string name);

        internal static Stat Inspect(SafeFileHandle fd) => InspectAt(fd, "", out var item) ? item : throw Changed();

        internal static bool InspectAt(SafeFileHandle dir, string name, out Stat item)
        {
            // type, mode, link count, uid, gid, mtime, ctime, inode and size.
            const uint required = 0x3df;
            int flags = AtNoFollow | (name.Length == 0 ? AtEmptyPath : 0);
            if (StatAt(dir, name, flags, required, out var raw) != 0)
            {
                item = default;
                if (Marshal.GetLastPInvokeError() == NotFound) return false;
                throw Changed();
            }
            if ((raw.Mask & required) != required || raw.Size < 0) throw Changed();
            item = raw.Identity;
            return true;
        }

        internal static SafeFileHandle OpenPath(string path)
        {
            if (RuntimeInformation.ProcessArchitecture is not (Architecture.X64 or Architecture.Arm64)) throw Changed();
            var how = new OpenHow { Flags = PathOnly | CloseOnExec, Resolve = NoSymlinks };
            return Handle(checked((int)OpenAt2(OpenAt2Number, CurrentDirectory, path, how, 24)));
        }

        private static SafeFileHandle Child(SafeFileHandle dir, string name, ulong flags, uint mode = 0)
        {
            var how = new OpenHow { Flags = flags | CloseOnExec, Mode = mode, Resolve = NoSymlinks | Beneath };
            return Handle(checked((int)OpenAt2(OpenAt2Number, dir, name, how, 24)));
        }

        internal static SafeFileHandle OpenPathAt(SafeFileHandle dir, string name) => Child(dir, name, PathOnly);
        internal static SafeFileHandle Cursor(SafeFileHandle dir) => Child(dir, ".", NonBlocking);

        // Validate a regular, single-link inode before opening it for I/O. Reopen only that
        // pinned object through procfs, so a directory race cannot substitute a FIFO or device.
        private static SafeFileHandle Reopen(SafeFileHandle pinned, int operation)
        {
            var expected = Inspect(pinned);
            if (!expected.IsFile) throw Changed();
            var fd = Handle(Open(ProcPath(pinned), (int)(CloseOnExec | NonBlocking)));
            GC.KeepAlive(pinned);
            return Locked(fd, operation, expected);
        }

        private static SafeFileHandle Locked(SafeFileHandle fd, int operation, Stat? expected = null)
        {
            try
            {
                if (Lock(fd, operation | NonBlockingLock) != 0)
                    throw Marshal.GetLastPInvokeError() == WouldBlock ? new BusyException() : Changed();
                var current = Inspect(fd);
                if (!current.IsFile || (expected is { } prior && !prior.Unchanged(current))) throw Changed();
                return fd;
            }
            catch { fd.Dispose(); throw; }
        }

        internal static SafeFileHandle OpenRead(string path)
        {
            using var pinned = OpenPath(path);
            return Reopen(pinned, SharedLock);
        }

        internal static SafeFileHandle OpenOriginal(SafeFileHandle dir, string name)
        {
            using var pinned = OpenPathAt(dir, name);
            return Reopen(pinned, ExclusiveLock);
        }

        internal static SafeFileHandle CreatePayload(SafeFileHandle dir, string name)
        {
            const ulong create = 2 | 0x40 | 0x80; // O_RDWR | O_CREAT | O_EXCL
            return Locked(Child(dir, name, create | NonBlocking, OwnerFile), ExclusiveLock);
        }

        private static string ProcPath(SafeFileHandle fd) => $"/proc/self/fd/{fd.DangerousGetHandle()}";

        internal static string? FinalPath(SafeFileHandle fd)
        {
            if (fd.IsClosed || fd.IsInvalid) return null;
            byte[] bytes = new byte[4096];
            bool held = false;
            try
            {
                fd.DangerousAddRef(ref held);
                nint length = ReadLink(ProcPath(fd), bytes, (nuint)bytes.Length);
                return length <= 0 || length >= bytes.Length ? null : Utf8.GetString(bytes, 0, (int)length);
            }
            catch (DecoderFallbackException) { return null; }
            finally { if (held) fd.DangerousRelease(); }
        }

        internal static string? EntryName(nint raw)
        {
            // linux_dirent64 names are NUL terminated. Do not round-trip invalid UTF-8
            // through replacement characters into a different, potentially valid filename.
            int capacity = (ushort)Marshal.ReadInt16(raw, 16) - 19;
            if (capacity is <= 1 or > 4096) return null;
            var bytes = new byte[capacity];
            Marshal.Copy(raw + 19, bytes, 0, capacity);
            int length = Array.IndexOf(bytes, (byte)0);
            if (length <= 0) return null;
            try { return Utf8.GetString(bytes, 0, length); }
            catch (DecoderFallbackException) { return null; }
        }

        private static Dictionary<string, byte[]> Attributes(SafeFileHandle fd)
        {
            const int limit = 65536;
            var names = new byte[limit];
            int count = checked((int)ListAttributes(fd, names, limit));
            if (count < 0 || count > limit) throw Changed();
            var result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            if (count == 0) return result;
            var value = new byte[limit];
            int remaining = 1024 * 1024;
            for (int start = 0; start < count;)
            {
                int end = Array.IndexOf(names, (byte)0, start, count - start);
                if (end <= start) throw Changed();
                string name;
                try { name = Utf8.GetString(names, start, end - start); }
                catch (DecoderFallbackException) { throw Changed(); }
                int length = checked((int)GetAttribute(fd, name, value, limit));
                if (length < 0 || length > limit || length > remaining ||
                    !result.TryAdd(name, value[..length])) throw Changed();
                remaining -= length;
                start = end + 1;
            }
            return result;
        }

        internal static void PreserveAttributes(SafeFileHandle source, SafeFileHandle payload, Stat prior, Stat temporary)
        {
            // Only reproduce user metadata and access ACLs. A new file must never be granted
            // capabilities or different security labels by an ordinary text edit.
            static bool Copyable(string key) => key == "system.posix_acl_access" || key.StartsWith("user.", StringComparison.Ordinal);
            if ((prior.Mode & 0xe00) != 0 ||
                (temporary.Group != prior.Group && SetOwner(payload, uint.MaxValue, prior.Group) != 0)) throw Changed();
            var original = Attributes(source);
            var inherited = Attributes(payload);
            foreach (string key in inherited.Keys)
                if (!original.ContainsKey(key) && (!Copyable(key) || RemoveAttribute(payload, key) != 0)) throw Changed();
            foreach (var (key, value) in original)
            {
                if (key is "security.capability" or "security.ima" or "security.evm") throw Changed();
                if (inherited.TryGetValue(key, out var existing) && existing.AsSpan().SequenceEqual(value)) continue;
                if (!Copyable(key) || SetAttribute(payload, key, value, (nuint)value.Length, 0) != 0) throw Changed();
            }
            if (SetMode(payload, (uint)(prior.Mode & 0x1ff)) != 0) throw Changed();
            var copied = Inspect(payload);
            var restored = Attributes(payload);
            if (copied.Owner != prior.Owner || copied.Group != prior.Group || copied.Mode != prior.Mode ||
                restored.Count != original.Count || original.Any(pair =>
                    !restored.TryGetValue(pair.Key, out var bytes) || !bytes.AsSpan().SequenceEqual(pair.Value)))
                throw Changed();
        }
    }
}

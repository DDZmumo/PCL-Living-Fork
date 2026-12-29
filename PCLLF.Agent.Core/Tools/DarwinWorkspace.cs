// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.

using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using PCLLF.Agent.Core.Workspace;

namespace PCLLF.Agent.Core.Tools;

// Darwin file descriptors pin objects, not their names. Never authorize a
// destination by following an alias, and never open a FIFO while checking it.
internal static partial class DarwinWorkspace
{
    private const string LibSystem = "/usr/lib/libSystem.B.dylib";
    private const int NoFollowAny = 0x20000000, NoFollow = 0x100, NonBlocking = 4, CloseOnExec = 0x01000000;
    private const int DirectoryOnly = 0x00100000, SharedLock = 0x10, ExclusiveLock = 0x20;
    private const int CreateExclusive = 0x200 | 0x800 | 2; // O_CREAT | O_EXCL | O_RDWR
    private const int AtNoFollow = 0x20, AtRemoveDir = 0x80, GetPath = 50;
    private const int NotFound = 2, AlreadyExists = 17, WouldBlock = 35;
    private const ushort OwnerDirectory = 0x1c0, OwnerFile = 0x180; // 0700, 0600
    private const uint Swap = 2, Exclusive = 4;
    private static bool Intel => RuntimeInformation.ProcessArchitecture == Architecture.X64;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    // Darwin's 64-bit inode variant of struct stat, arm64 and x86_64.
    [StructLayout(LayoutKind.Explicit, Size = 144)]
    private struct Stat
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

        internal bool IsFile => (Mode & 0xf000) == 0x8000 && Links == 1;
        internal bool IsDirectory => (Mode & 0xf000) == 0x4000;
        internal bool Same(Stat other) => Device == other.Device && Inode == other.Inode;
        internal bool Unchanged(Stat other) => Same(other) && Size == other.Size && Links == other.Links &&
            Modified == other.Modified && ModifiedNanos == other.ModifiedNanos &&
            Changed == other.Changed && ChangedNanos == other.ChangedNanos;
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
    private static extern int Fstat(SafeFileHandle fd, out Stat stat);
    [DllImport(LibSystem, EntryPoint = "fstat$INODE64", SetLastError = true)]
    private static extern int FstatIntel(SafeFileHandle fd, out Stat stat);
    [DllImport(LibSystem, EntryPoint = "fstatat", SetLastError = true)]
    private static extern int FstatAt(SafeFileHandle dir, string name, out Stat stat, int flags);
    [DllImport(LibSystem, EntryPoint = "fstatat$INODE64", SetLastError = true)]
    private static extern int FstatAtIntel(SafeFileHandle dir, string name, out Stat stat, int flags);
    [DllImport(LibSystem, EntryPoint = "mkdirat", SetLastError = true)]
    private static extern int MkdirAt(SafeFileHandle dir, string name, ushort mode);
    [DllImport(LibSystem, EntryPoint = "geteuid")]
    private static extern uint EffectiveUser();
    [DllImport(LibSystem, EntryPoint = "renameatx_np", SetLastError = true)]
    private static extern int RenameAt(SafeFileHandle from, string source, SafeFileHandle to, string name, uint flags);
    [DllImport(LibSystem, EntryPoint = "unlinkat", SetLastError = true)]
    private static extern int UnlinkAt(SafeFileHandle dir, string name, int flags);
    [DllImport(LibSystem, EntryPoint = "fdopendir", SetLastError = true)]
    private static extern nint OpenDirectoryStream(SafeFileHandle fd);
    [DllImport(LibSystem, EntryPoint = "fdopendir$INODE64", SetLastError = true)]
    private static extern nint OpenDirectoryStreamIntel(SafeFileHandle fd);
    [DllImport(LibSystem, EntryPoint = "readdir", SetLastError = true)]
    private static extern nint ReadEntry(nint directory);
    [DllImport(LibSystem, EntryPoint = "readdir$INODE64", SetLastError = true)]
    private static extern nint ReadEntryIntel(nint directory);
    [DllImport(LibSystem, EntryPoint = "closedir")]
    private static extern int CloseDirectoryStream(nint directory);

    private static IOException Changed() => new("Workspace path changed or could not be verified. Operation aborted.");
    private sealed class BusyException() : IOException("Workspace file is in use.");
    private static SafeFileHandle Handle(int raw)
    {
        if (raw >= 0) return new SafeFileHandle(raw, ownsHandle: true);
        throw Marshal.GetLastPInvokeError() switch
        {
            NotFound => new FileNotFoundException(),
            WouldBlock => new BusyException(),
            _ => Changed()
        };
    }

    private static Stat Inspect(SafeFileHandle fd)
    {
        if ((Intel ? FstatIntel(fd, out var item) : Fstat(fd, out item)) != 0) throw Changed();
        return item;
    }

    private static bool InspectAt(SafeFileHandle dir, string name, out Stat item)
    {
        int rc = Intel ? FstatAtIntel(dir, name, out item, AtNoFollow) : FstatAt(dir, name, out item, AtNoFollow);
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

    private static bool AtPath(SafeFileHandle fd, string path) =>
        FinalPath(fd) is { } actual && string.Equals(actual.Normalize(), path.Normalize(), StringComparison.Ordinal);

    private static SafeFileHandle DirectoryHandle(string path)
    {
        var handle = Handle(Open(path, NoFollowAny | DirectoryOnly | CloseOnExec));
        try
        {
            if (!Inspect(handle).IsDirectory || !AtPath(handle, path)) throw Changed();
            return handle;
        }
        catch { handle.Dispose(); throw; }
    }

    private static void VerifyDirectory(SafeFileHandle dir, string expected)
    {
        using var current = DirectoryHandle(expected);
        if (!Inspect(current).Same(Inspect(dir)) || !AtPath(dir, expected)) throw Changed();
    }

    // Also check unresolved targets. A new file may have missing ancestors,
    // but every existing component must have been reached without a link.
    internal static bool IsSafePath(string path, string root)
    {
        try
        {
            if (path.Any(char.IsControl) || Utf8.GetByteCount(path) >= 1024) return false;
            string current = path;
            while (!string.Equals(current, root, StringComparison.Ordinal))
            {
                string? parent = Path.GetDirectoryName(current);
                if (parent == null) return false;
                try
                {
                    using var dir = DirectoryHandle(parent);
                    if (!InspectAt(dir, Path.GetFileName(current), out var entry)) return true;
                    return entry.IsDirectory || (current == path && entry.IsFile);
                }
                catch (FileNotFoundException) { current = parent; }
            }
            using var registered = DirectoryHandle(root);
            return true;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { return false; }
    }

    internal static bool IsAuthorized(SafeFileHandle fd, AgentWorkspaceGuard guard, string path)
    {
        try
        {
            if (!AtPath(fd, path) || !Inspect(fd).IsFile) return false;
            var resolution = guard.Resolve(path);
            if (!resolution.IsInsideWorkspace || resolution.IsProtectedSelfBinary || resolution.ResolvedPhysicalPath != path)
                return false;
            using var dir = DirectoryHandle(Path.GetDirectoryName(path)!);
            return InspectAt(dir, Path.GetFileName(path), out var entry) && entry.IsFile && entry.Same(Inspect(fd));
        }
        catch (IOException) { return false; }
    }

    internal static FileStream OpenRead(string path, AgentWorkspaceGuard guard)
    {
        var fd = Handle(Open(path, NoFollowAny | CloseOnExec | NonBlocking | SharedLock));
        try
        {
            if (!IsAuthorized(fd, guard, path)) throw Changed();
            return new FileStream(fd, FileAccess.Read, 65536, isAsync: false);
        }
        catch { fd.Dispose(); throw; }
    }

    internal readonly record struct Entry(string Path, bool Directory, long Size);

    internal static IEnumerable<Entry> Entries(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var folder = DirectoryHandle(path);
        using var cursor = Handle(OpenAt(folder, ".", DirectoryOnly | NoFollow | CloseOnExec));
        nint stream = Intel ? OpenDirectoryStreamIntel(cursor) : OpenDirectoryStream(cursor);
        if (stream == 0) throw Changed();
        cursor.SetHandleAsInvalid(); // ownership passed to closedir
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                nint raw = Intel ? ReadEntryIntel(stream) : ReadEntry(stream);
                if (raw == 0)
                {
                    if (Marshal.GetLastPInvokeError() != 0) throw Changed();
                    break;
                }
                // Darwin struct dirent, 64-bit inode fields.
                int length = (ushort)Marshal.ReadInt16(raw, 18);
                if (length == 0 || length > 1023 || length + 21 >= (ushort)Marshal.ReadInt16(raw, 16)) continue;
                string? name = Marshal.PtrToStringUTF8(raw + 21, length);
                if (name is null or "." or ".." || name.Contains('/') || name.Any(char.IsControl)) continue;
                string entry = Path.Combine(path, name);
                if (AgentWorkspaceGuard.IsSensitivePath(entry) || !InspectAt(folder, name, out var item) ||
                    (!item.IsDirectory && !item.IsFile) || item.Inode != unchecked((ulong)Marshal.ReadInt64(raw))) continue;
                if (!AtPath(folder, path)) throw Changed();
                yield return new Entry(entry, item.IsDirectory, item.Size);
            }
            VerifyDirectory(folder, path);
        }
        finally { CloseDirectoryStream(stream); }
    }
}

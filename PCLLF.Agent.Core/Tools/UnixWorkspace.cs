// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.

using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using PCLLF.Agent.Core.Workspace;

namespace PCLLF.Agent.Core.Tools;

// Unix descriptors pin objects, not their names. All lookups on a public path
// reject aliases. A replacement or delete uses only names relative to verified
// directory descriptors and retains the displaced file until verification.
internal static partial class UnixWorkspace
{
    internal static bool Supported => OperatingSystem.IsMacOS() || OperatingSystem.IsLinux();
    private static bool OnLinux => OperatingSystem.IsLinux();
    private const int NotFound = 2, AlreadyExists = 17;
    private const ushort OwnerDirectory = 0x1c0, OwnerFile = 0x180; // 0700, 0600
    private static readonly UTF8Encoding Utf8 = new(false, true);

    private readonly record struct Stat(ulong Device, ushort Mode, uint Links, ulong Inode, uint Owner, uint Group,
        long Modified, long ModifiedNanos, long Changed, long ChangedNanos, long Size)
    {
        internal bool IsFile => (Mode & 0xf000) == 0x8000 && Links == 1;
        internal bool IsDirectory => (Mode & 0xf000) == 0x4000;
        internal bool Same(Stat other) => Device == other.Device && Inode == other.Inode;
        internal bool Unchanged(Stat other) => this == other;
    }

    private static Stat Inspect(SafeFileHandle fd) => OnLinux ? Linux.Inspect(fd) : Darwin.Inspect(fd);

    private static bool InspectAt(SafeFileHandle dir, string name, out Stat item) =>
        OnLinux ? Linux.InspectAt(dir, name, out item) : Darwin.InspectAt(dir, name, out item);

    internal static string? FinalPath(SafeFileHandle fd) => OnLinux ? Linux.FinalPath(fd) : Darwin.FinalPath(fd);

    private static uint EffectiveUser() => OnLinux ? Linux.EffectiveUser() : Darwin.EffectiveUser();

    private static int MkdirAt(SafeFileHandle dir, string name, ushort mode) =>
        OnLinux ? Linux.MkdirAt(dir, name, mode) : Darwin.MkdirAt(dir, name, mode);

    private static int UnlinkAt(SafeFileHandle dir, string name, bool directory) =>
        OnLinux ? Linux.UnlinkAt(dir, name, directory ? 0x200 : 0) : Darwin.UnlinkAt(dir, name, directory ? 0x80 : 0);

    private enum RenameMode { Exclusive, Swap }
    private static int RenameAt(SafeFileHandle from, string source, SafeFileHandle to, string name, RenameMode mode) =>
        OnLinux ? Linux.RenameAt(from, source, to, name, mode == RenameMode.Swap ? 2u : 1u) // EXCHANGE / NOREPLACE
                : Darwin.RenameAt(from, source, to, name, mode == RenameMode.Swap ? 2u : 4u); // SWAP / EXCL

    private static IOException Changed() => new("Workspace path changed or could not be verified. Operation aborted.");
    private sealed class BusyException() : IOException("Workspace file is in use.");
    private static SafeFileHandle Handle(int raw)
    {
        if (raw >= 0) return new SafeFileHandle(raw, ownsHandle: true);
        throw Marshal.GetLastPInvokeError() switch
        {
            NotFound => new FileNotFoundException(),
            35 when OperatingSystem.IsMacOS() => new BusyException(),
            _ => Changed()
        };
    }

    private static bool AtPath(SafeFileHandle fd, string path) =>
        FinalPath(fd) is { } actual && (OnLinux ? actual == path :
            string.Equals(actual.Normalize(), path.Normalize(), StringComparison.Ordinal));

    private static SafeFileHandle DirectoryHandle(string path)
    {
        var handle = OnLinux ? Linux.OpenPath(path) : Darwin.DirectoryHandle(path);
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
            if (path.Any(char.IsControl) || Utf8.GetByteCount(path) >= (OnLinux ? 4096 : 1024)) return false;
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
        var fd = OnLinux ? Linux.OpenRead(path) : Darwin.OpenRead(path);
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
        using var cursor = OnLinux ? Linux.Cursor(folder) : Darwin.OpenDirectory(folder, ".");
        nint stream = OnLinux ? Linux.DirectoryStream(cursor) : Darwin.DirectoryStream(cursor);
        if (stream == 0) throw Changed();
        cursor.SetHandleAsInvalid(); // ownership passed to closedir
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                nint raw = OnLinux ? Linux.Next(stream) : Darwin.Next(stream);
                if (raw == 0)
                {
                    if (Marshal.GetLastPInvokeError() != 0) throw Changed();
                    break;
                }
                string? name = OnLinux ? Linux.EntryName(raw) : Darwin.EntryName(raw);
                if (name is null or "." or ".." || name.Contains('/') || name.Any(char.IsControl)) continue;
                string entry = Path.Combine(path, name);
                if (AgentWorkspaceGuard.IsSensitivePath(entry) || !InspectAt(folder, name, out var item) ||
                    (!item.IsDirectory && !item.IsFile) || item.Inode != unchecked((ulong)Marshal.ReadInt64(raw))) continue;
                if (!AtPath(folder, path)) throw Changed();
                yield return new Entry(entry, item.IsDirectory, item.Size);
            }
            VerifyDirectory(folder, path);
        }
        finally
        {
            if (OnLinux) Linux.CloseDirectoryStream(stream);
            else Darwin.CloseDirectoryStream(stream);
        }
    }
}

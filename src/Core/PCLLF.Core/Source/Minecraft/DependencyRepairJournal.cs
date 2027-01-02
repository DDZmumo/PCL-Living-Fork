// SPDX-License-Identifier: MPL-2.0
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace PCLCS;

/// <summary>One approved leaf under mods. Null means absent, otherwise a bare SHA-1 hex digest.</summary>
public sealed record DependencyRepairChange(string FileName, string? BeforeSha1, string? AfterSha1);

/// <summary>
/// A session-local inverse for a single repair. The caller owns instance identity, approvals,
/// locks and modpack policy. Only the existing file transaction may write into mods.
/// </summary>
public sealed class DependencyRepairJournal : IDisposable {
    private sealed record Entry(string Target, string? Before, string? After, string? Backup);
    private enum Phase { Prepared, Sealed, Applying, Undone }
    private readonly object gate = new();
    private readonly string stage;
    private readonly Entry[] entries;
    private Phase phase;
    private bool disposed;

    private DependencyRepairJournal(string stage, Entry[] entries) {
        this.stage = stage;
        this.entries = entries;
    }

    public static DependencyRepairJournal Prepare(string modsRoot, string privateRoot,
        IReadOnlyList<DependencyRepairChange> changes, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        string mods = Root(modsRoot), storage = Root(privateRoot);
        if (!string.Equals(Path.GetFileName(mods), "mods", StringComparison.OrdinalIgnoreCase) ||
            storage.Equals(mods, StringComparison.OrdinalIgnoreCase) ||
            storage.StartsWith(mods + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException(LauncherText.Get("模组目录或撤销暂存目录不安全。"));
        if (changes.Count == 0) throw new IOException(LauncherText.Get("没有可记录的模组改动。"));
        string stage = Path.Combine(storage, "repair-" + Guid.NewGuid().ToString("N"));
        var entries = new Entry[changes.Count];
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < entries.Length; i++) {
            token.ThrowIfCancellationRequested();
            var change = changes[i];
            string name = change.FileName;
            if (string.IsNullOrWhiteSpace(name) || name != name.Trim() || name.Contains('/') || name.Contains('\\') ||
                !names.Add(name)) throw new IOException(LauncherText.Get("修复清单包含无效或重复的文件名。"));
            MmcInstancePaths.ValidateSegments(name);
            string jar = name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".old", StringComparison.OrdinalIgnoreCase) ? Path.GetFileNameWithoutExtension(name) : name;
            if (!jar.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(jar[..^4]))
                throw new IOException(LauncherText.Get("仅能记录 mods 目录下的模组 JAR 及其禁用版本。"));
            string? before = Digest(change.BeforeSha1), after = Digest(change.AfterSha1);
            if (before == after) throw new IOException(LauncherText.Get("修复清单中包含未发生变化的文件。"));
            entries[i] = new Entry(Path.Combine(mods, name), before, after,
                before is null ? null : Path.Combine(stage, Guid.NewGuid().ToString("N") + ".bak"));
        }
        var journal = new DependencyRepairJournal(stage, entries);
        journal.VerifyBefore(token);
        Directory.CreateDirectory(stage);
        try {
            foreach (var entry in entries) {
                if (entry.Backup is null) continue;
                MmcInstancePaths.EnsureNoLinks(entry.Target);
                MmcInstancePaths.EnsureNoLinks(entry.Backup);
                FileTaskProgress.Copy(entry.Target, entry.Backup, token, null);
                Verify(entry.Backup, entry.Before, token);
            }
            token.ThrowIfCancellationRequested();
            return journal;
        } catch {
            journal.Dispose();
            throw;
        }
    }

    private static string Root(string path) {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\?\", StringComparison.Ordinal) ||
            path.StartsWith(@"\\.\", StringComparison.Ordinal)) throw new IOException(LauncherText.Get("修复目录必须是绝对路径。"));
        if (path.Length <= Path.GetPathRoot(path)!.Length) throw new IOException(LauncherText.Get("修复目录不能是卷根目录。"));
        path = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!Path.IsPathFullyQualified(path)) throw new IOException(LauncherText.Get("修复目录不能是卷根目录。"));
        MmcInstancePaths.ValidateSegments(path.AsSpan(Path.GetPathRoot(path)!.Length));
        string full = Path.GetFullPath(path);
        MmcInstancePaths.CheckDirectoryRole(full);
        return MmcCanonicalPaths.ForTrustedRoot(full);
    }

    private static string? Digest(string? value) {
        if (value is null) return null;
        if (value.Length != 40 || !value.All(Uri.IsHexDigit)) throw new IOException(LauncherText.Get("修复清单缺少有效的 SHA-1 校验值。"));
        return "sha1:" + value.ToLowerInvariant();
    }

    private static void Verify(string path, string? expected, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        MmcInstancePaths.EnsureNoLinks(path);
        var attributes = MmcInstancePaths.Attributes(path);
        if (attributes is null && expected is null) return;
        if (attributes is not null && expected is not null && (attributes & FileAttributes.Directory) == 0) {
            using var pin = File.OpenRead(path);
            if (OperatingSystem.IsWindows() && (!GetFileInformationByHandle(pin.SafeFileHandle, out var info) ||
                info.Links != 1 || !string.Equals(MmcCanonicalPaths.ForHandle(pin.SafeFileHandle), path, StringComparison.OrdinalIgnoreCase)))
                throw new IOException(LauncherText.Get("无法确认模组文件的实际路径或存在硬链接。"));
            if (FileTaskProgress.Digest(path, token, null) == expected) return;
        }
        throw new IOException(LauncherText.Get("文件已变化，请重新检查：") + Path.GetFileName(path));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation {
        internal uint Attributes, CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh, Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation info);

    private void Require(Phase expected) {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (phase != expected) throw new InvalidOperationException(LauncherText.Get("本次修复记录当前不可用于此操作。"));
    }

    public void VerifyBefore(CancellationToken token) {
        lock (gate) {
            Require(Phase.Prepared);
            foreach (var entry in entries) Verify(entry.Target, entry.Before, token);
        }
    }

    public void VerifyAfter(CancellationToken token) {
        lock (gate) {
            Require(Phase.Sealed);
            foreach (var entry in entries) Verify(entry.Target, entry.After, token);
        }
    }

    public void Seal(CancellationToken token) {
        lock (gate) {
            Require(Phase.Prepared);
            foreach (var entry in entries) Verify(entry.Target, entry.After, token);
            phase = Phase.Sealed;
        }
    }

    public void Undo(Action<List<Tuple<string, string?, string?>>, CancellationToken> applyTransaction, CancellationToken token) {
        ArgumentNullException.ThrowIfNull(applyTransaction);
        lock (gate) {
            Require(Phase.Sealed);
            phase = Phase.Applying;
        }
        bool committed = false;
        var copies = new List<string>();
        try {
            var operations = new List<Tuple<string, string?, string?>>(entries.Length);
            foreach (var entry in entries) {
                Verify(entry.Target, entry.After, token);
                string? restore = null;
                if (entry.Backup is not null) {
                    // Keep the original for retries, even if a failed transaction consumed the input.
                    MmcInstancePaths.EnsureNoLinks(entry.Backup);
                    restore = Path.Combine(stage, Guid.NewGuid().ToString("N") + ".restore");
                    copies.Add(restore);
                    FileTaskProgress.Copy(entry.Backup, restore, token, null);
                    Verify(restore, entry.Before, token);
                }
                operations.Add(Tuple.Create(entry.Target, restore, entry.After));
            }
            token.ThrowIfCancellationRequested();
            applyTransaction(operations, token);
            committed = true;
        } finally {
            foreach (string path in copies) TryDelete(path);
            lock (gate) {
                phase = committed ? Phase.Undone : Phase.Sealed;
                if (disposed || committed) CleanUp();
            }
        }
    }

    // Never recursively remove an externally populated directory or follow a redirected stage.
    private static void TryDelete(string path, bool directory = false) {
        try {
            MmcInstancePaths.EnsureNoLinks(path);
            if (directory) Directory.Delete(path); else File.Delete(path);
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
    private void CleanUp() {
        foreach (var entry in entries)
            if (entry.Backup is not null) TryDelete(entry.Backup);
        TryDelete(stage, directory: true);
    }
    public void Dispose() {
        lock (gate) {
            if (disposed) return;
            disposed = true;
            if (phase is Phase.Prepared or Phase.Sealed) CleanUp();
        }
    }
}

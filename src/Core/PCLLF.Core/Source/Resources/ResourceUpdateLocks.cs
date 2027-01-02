// SPDX-License-Identifier: MPL-2.0
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Text;
using System.Threading;
using MeloongCore;
using Microsoft.Win32.SafeHandles;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PCLCS;

/// <summary>Local to the game directory. Neither the online cache nor the exported resource carries this preference.</summary>
public static class ResourceUpdateLocks {
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    // The resource keys retain their historical case-insensitive semantics. Separate game
    // directories on a case-sensitive volume must never share a lock file or its lease.
    private static readonly StringComparer StorePaths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static readonly ConcurrentDictionary<string, Store> Stores = new(StorePaths);

    // A single session-wide hint invalidates display snapshots immediately across LF
    // processes, including snapshots of a missing file. External editors and platforms
    // without named mappings fall back to a short expiry. No commit trusts this hint.
    private static class Changes {
        private static readonly MemoryMappedFile? Mapping;
        private static readonly MemoryMappedViewAccessor? View;

        static Changes() {
            if (!OperatingSystem.IsWindows()) return;
            try {
                Mapping = MemoryMappedFile.CreateOrOpen(@"Local\PCLLF.ResourceUpdateLocks.v1", sizeof(long));
                View = Mapping.CreateViewAccessor(0, sizeof(long));
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) {
                Mapping?.Dispose();
            }
        }

        public static long Stamp => View?.ReadInt64(0) ?? 0;
        public static void Notify() => View?.Write(0, Stopwatch.GetTimestamp());
    }

    private sealed class Store(string file) {
        private const int SnapshotMilliseconds = 250;
        private static readonly UTF8Encoding StrictUtf8 = new(false, true);
        public string FileName => file;
        private readonly object gate = new();
        private HashSet<string>? keys;
        private long stamp, expires;

        public bool IsLocked(string key) {
            lock (gate) {
                if (stamp != Changes.Stamp || Environment.TickCount64 >= expires) {
                    try { Refresh(); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
                }
                // An unreadable file also gets a short-lived, fail-closed snapshot.
                return keys?.Contains(key) ?? true;
            }
        }

        // A commit always refreshes once per root under the lease. Display reads can
        // also refresh concurrently with an atomic file move. Published sets are immutable.
        public HashSet<string> Refresh() {
            lock (gate) {
                keys = null;
                stamp = Changes.Stamp;
                try {
                    using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                    using var reader = new StreamReader(input, StrictUtf8);
                    var data = JArray.Parse(reader.ReadToEnd());
                    var current = new HashSet<string>(Names);
                    foreach (var value in data) {
                        if (value.Type != JTokenType.String || string.IsNullOrWhiteSpace((string?)value))
                            throw new IOException(LauncherText.Get("资源锁定配置损坏。"));
                        current.Add((string)value!);
                    }
                    return keys = current;
                } catch (FileNotFoundException) { return keys = new(Names); }
                catch (DirectoryNotFoundException) { return keys = new(Names); }
                catch (Exception ex) when (ex is JsonException or DecoderFallbackException) {
                    throw new IOException(LauncherText.Get("资源锁定配置损坏。"), ex);
                } finally { expires = Environment.TickCount64 + SnapshotMilliseconds; }
            }
        }

        public SafeFileHandle Acquire(long deadline) {
            string folder = Path.GetDirectoryName(file)!;
            if (!Directory.Exists(Path.GetDirectoryName(folder))) throw new IOException(LauncherText.Get("资源已移动或删除，请刷新列表。"));
            Directory.CreateDirectory(folder);
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                throw new IOException(LauncherText.Get("无法在链接目录中保存资源锁定配置。"));
            // The sidecar is stable across atomic replacement of the JSON. Only an open
            // handle owns the lease, so a process exit never leaves a stale reservation.
            for (;;) {
                try { return File.OpenHandle(file + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
                catch (IOException ex) when (!OperatingSystem.IsWindows() || (ex.HResult & 0xffff) == 32) {
                    if (Environment.TickCount64 >= deadline) throw new IOException(LauncherText.Get("正在替换资源，请稍后再试。"), ex);
                    Thread.Sleep(5);
                }
            }
        }

        public void Write(HashSet<string> next) {
            string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                File.WriteAllText(temp, JsonConvert.SerializeObject(next.OrderBy(key => key, Names)));
                File.Move(temp, file, true);
                Changes.Notify();
                lock (gate) {
                    keys = next;
                    stamp = Changes.Stamp;
                    expires = Environment.TickCount64 + SnapshotMilliseconds;
                }
            } finally { File.Delete(temp); }
        }
    }

    private static (Store Store, string Key, string Path)? Locate(string? path) {
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path)) return null;
        string full = Path.GetFullPath(PathUtils.RemoveExtendedPrefix(path));
        var folder = Directory.GetParent(full);
        if (folder is null) return null;
        if (Names.Equals(folder.Parent?.Name, "mods") && folder.Name.StartsWith("1.", StringComparison.Ordinal))
            folder = folder.Parent!;
        if (Names.Equals(folder.Name, "mods")) full = ModFileNames.EnabledPath(full);
        else if (!Names.Equals(folder.Name, "resourcepacks") && !Names.Equals(folder.Name, "shaderpacks")) return null;
        if (folder.Parent is not { } root) return null;
        string file = Path.Combine(root.FullName, "PCL", "ResourceUpdateLocks.json");
        return (Stores.GetOrAdd(file, static name => new Store(name)), Path.GetRelativePath(root.FullName, full), path);
    }

    public static bool IsLocked(string? path) => Locate(path) is { } item && item.Store.IsLocked(item.Key);

    public static bool Toggle(string path) => Change([path], null);

    public static void SetLocked(IEnumerable<string> paths, bool locked) => Change(paths, locked);

    // Freeze the selection before acquiring a lease. Revalidate every actual file under it.
    private static bool Change(IEnumerable<string> paths, bool? requested) {
        var items = paths.Select(path => Locate(path) ?? throw new IOException(LauncherText.Get("该资源不支持锁定更新。"))).ToArray();
        if (items.Length == 0) return requested == true;
        var store = items[0].Store;
        if (items.Any(item => item.Store != store)) throw new IOException(LauncherText.Get("请选择同一实例中的资源。"));
        using var lease = Acquire([store]);
        var next = new HashSet<string>(store.Refresh(), Names);
        bool changed = false;
        foreach (var item in items) {
            if (!File.Exists(item.Path)) throw new IOException(LauncherText.Get("资源已移动或删除，请刷新列表。"));
            requested ??= !next.Contains(item.Key);
            changed |= requested.Value ? next.Add(item.Key) : next.Remove(item.Key);
        }
        if (changed) store.Write(next);
        return requested == true;
    }

    public static void Rename(string source, string destination) {
        if (Locate(source) is not { } item) {
            File.Move(source, destination);
            return;
        }
        if (Locate(destination) is not { } target || target.Store != item.Store)
            throw new IOException(LauncherText.Get("无法保留资源锁定。"));
        using var lease = Acquire([item.Store]);
        var current = item.Store.Refresh();
        if (!current.Contains(item.Key) || Names.Equals(item.Key, target.Key)) {
            File.Move(source, destination);
            return;
        }
        var next = new HashSet<string>(current, Names);
        next.Remove(item.Key);
        next.Add(target.Key);
        File.Move(source, destination);
        try { item.Store.Write(next); }
        catch { File.Move(destination, source); throw; }
    }

    public static void Check(string path) {
        if (IsLocked(path)) throw Locked(path);
    }

    private static IOException Locked(string path) =>
        new(LauncherText.Format("资源已锁定，请先解除锁定：{0}", Path.GetFileName(path)));

    public static IDisposable BeginReplace(IEnumerable<string> paths) => BeginMutation(paths, true);

    // Enabling/disabling keeps the same preference key and is valid even for a locked mod.
    public static IDisposable BeginStatusChange(IEnumerable<string> paths) => BeginMutation(paths, false);

    private static IDisposable BeginMutation(IEnumerable<string> paths, bool checkLocks) {
        var groups = paths.Select(Locate).Where(item => item.HasValue).Select(item => item!.Value)
            .GroupBy(item => item.Store).ToArray();
        var lease = Acquire(groups.Select(group => group.Key));
        try {
            if (checkLocks) foreach (var group in groups) {
                var current = group.Key.Refresh();
                foreach (var item in group)
                    if (current.Contains(item.Key)) throw Locked(item.Path);
            }
            return lease;
        } catch { lease.Dispose(); throw; }
    }

    // Never spin or sleep on a dispatcher. Background workers share one bounded
    // contention budget for the whole batch, even if they need several roots.
    private static Lease Acquire(IEnumerable<Store> stores) {
        long deadline = Environment.TickCount64 + (SynchronizationContext.Current is null ? 250 : 0);
        var handles = new List<SafeFileHandle>();
        try {
            foreach (var store in stores.OrderBy(store => store.FileName, StorePaths))
                handles.Add(store.Acquire(deadline));
            return new Lease(handles);
        } catch {
            foreach (var handle in handles) handle.Dispose();
            throw;
        }
    }

    private sealed class Lease(List<SafeFileHandle> handles) : IDisposable {
        private List<SafeFileHandle>? held = handles;
        public void Dispose() {
            var current = Interlocked.Exchange(ref held, null);
            if (current is null) return;
            foreach (var handle in current) handle.Dispose();
        }
    }
}

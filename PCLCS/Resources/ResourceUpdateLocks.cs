// SPDX-License-Identifier: MPL-2.0
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MeloongCore;
using Newtonsoft.Json;

namespace PCLCS;

/// <summary>Local to the game directory. Neither the online cache nor the exported resource carries this preference.</summary>
public static class ResourceUpdateLocks {
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly ConcurrentDictionary<string, Store> Stores = new(Names);
    private static readonly object Gate = new();
    private static readonly HashSet<string> Replacing = new(Names);

    private sealed class Store(string file) {
        private HashSet<string>? keys;
        public HashSet<string> Read() {
            if (keys is not null) return keys;
            try {
                var data = JsonConvert.DeserializeObject<string[]>(File.ReadAllText(file));
                return keys = new HashSet<string>(data ?? throw new IOException("资源锁定配置为空。"), Names);
            } catch (FileNotFoundException) { return keys = new(Names); }
            catch (DirectoryNotFoundException) { return keys = new(Names); }
        }

        public void Write(HashSet<string> next) {
            string folder = Path.GetDirectoryName(file)!;
            Directory.CreateDirectory(folder);
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("无法在链接目录中保存资源锁定配置。");
            string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                File.WriteAllText(temp, JsonConvert.SerializeObject(next.OrderBy(key => key, Names)));
                File.Move(temp, file, true);
                keys = next;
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
        if (Names.Equals(folder.Name, "mods")) {
            if (full.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) || full.EndsWith(".old", StringComparison.OrdinalIgnoreCase))
                full = Path.ChangeExtension(full, null);
        } else if (!Names.Equals(folder.Name, "resourcepacks") && !Names.Equals(folder.Name, "shaderpacks")) return null;
#if NET
        // The macOS resource manager disables ZIPs in place. Validate the physical
        // filename in Change but keep one lock identity for both enabled states.
        else if (OperatingSystem.IsMacOS() && full.EndsWith(".zip.disabled", StringComparison.OrdinalIgnoreCase))
            full = Path.ChangeExtension(full, null);
#endif
        if (folder.Parent is not { } root) return null;
        string file = Path.Combine(root.FullName, "PCL", "ResourceUpdateLocks.json");
        return (Stores.GetOrAdd(file, static name => new Store(name)), Path.GetRelativePath(root.FullName, full), full);
    }

    public static bool IsLocked(string? path) {
        if (Locate(path) is not { } item) return false;
        lock (Gate) {
            try { return item.Store.Read().Contains(item.Key); }
            // Never silently overwrite a resource when its preferences cannot be read.
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return true; }
        }
    }

    public static bool Toggle(string path) => Change([path], null);

    public static void SetLocked(IEnumerable<string> paths, bool locked) => Change(paths, locked);

    // A selection belongs to one instance. Validate the entire batch before a single atomic write.
    private static bool Change(IEnumerable<string> paths, bool? requested) {
        lock (Gate) {
            Store? store = null;
            HashSet<string>? next = null;
            bool changed = false;
            foreach (string path in paths) {
                var item = Locate(path) ?? throw new IOException("该资源不支持锁定更新。");
                store ??= item.Store;
                if (store != item.Store) throw new IOException("请选择同一实例中的资源。");
                if (Replacing.Contains(item.Path)) throw new IOException("正在替换资源，请稍后再试。");
                if (!File.Exists(path)) throw new IOException("资源已移动或删除，请刷新列表。");
                next ??= new HashSet<string>(store.Read(), Names);
                requested ??= !next.Contains(item.Key);
                changed |= requested.Value ? next.Add(item.Key) : next.Remove(item.Key);
            }
            if (changed) store!.Write(next!);
            return requested == true;
        }
    }

    internal static void Rename(string source, string destination) => Rename(source,destination,File.Move);

    // Native hosts may need an exclusive, volume-aware rename primitive. Keep
    // the update-lock transaction and its rollback identical across platforms.
    public static void Rename(string source, string destination, Action<string,string> move) {
        ArgumentNullException.ThrowIfNull(move);
        lock (Gate) {
            if (Locate(source) is not { } item || !item.Store.Read().Contains(item.Key)) {
                move(source, destination);
                return;
            }
            var target = Locate(destination) ?? throw new IOException("无法保留资源锁定。");
            var next = new HashSet<string>(item.Store.Read(), Names);
            next.Remove(item.Key);
            next.Add(target.Key);
            move(source, destination);
            try { item.Store.Write(next); }
            catch { move(destination, source); throw; }
        }
    }

    public static void Check(string path) {
        if (IsLocked(path)) throw new IOException(LauncherText.Format("资源已锁定，请先解除锁定：{0}", Path.GetFileName(path)));
    }

    // Close the gap between the final check and a multi-file commit without holding
    // a monitor on the UI thread during hashing, disk operations or rollback.
    public static IDisposable BeginReplace(IEnumerable<string> paths) {
        var keys = paths.Select(Locate).Where(item => item.HasValue).Select(item => item!.Value.Path).Distinct(Names).ToArray();
        lock (Gate) {
            foreach (string key in keys) Check(key);
            if (Replacing.Overlaps(keys)) throw new IOException("正在替换资源，请稍后再试。");
            Replacing.UnionWith(keys);
            return new Lease(keys);
        }
    }

    private sealed class Lease(string[] keys) : IDisposable {
        public void Dispose() { lock (Gate) Replacing.ExceptWith(keys); }
    }
}

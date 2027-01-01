using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using MeloongCore;
using MeloongCore.Extensions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PCLCS;

// LF LocalResourceLoaders.vb at 50b028da5fcad2226d74d901a41d8c43a249bfb2; base matches
// PCL 5ef81e490ae46b1100d61e33d0183094c7a80ca8, LF LICENCE. Fixed CE stable
// 1a7653127d578efdb2a9388999a3fdc67d9e49d5 ModLocalComp.cs reviewed only:
// retain LF's two worker threads, Loader thread-identity cancellation and cache schema.
public static class LocalModCacheSync {
    internal sealed record Generation(string Path, Guid Id);
    internal static readonly Generation Unavailable = new("", Guid.Empty);

    // One lease per cache path, shared across launchers. The lease stays on a
    // separate file so replacing or deleting the JSON never releases the lock.
    private static FileStream? Acquire(string path, Func<bool>? canceled = null) {
        if (canceled?.Invoke() == true) return null;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        long deadline = Environment.TickCount64 + (SynchronizationContext.Current is null ? 1000 : 50);
        while (canceled?.Invoke() != true) {
            try { return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1); }
            catch (IOException ex) when ((!OperatingSystem.IsWindows() || (ex.HResult & 0xffff) == 32) &&
                Environment.TickCount64 < deadline) { Thread.Sleep(10); }
        }
        return null;
    }

    // Keep the generation even when Clear removes the last cached row. A delayed
    // lookup must not repopulate an empty cache, including in a different process.
    private static Guid ReadGeneration(FileStream lease, bool reset = false) {
        if ((File.GetAttributes(lease.Name) & FileAttributes.ReparsePoint) != 0 || lease.Length is not (0 or 16))
            throw new IOException("本地 Mod 信息缓存锁无效。");
        if (reset || lease.Length == 0) {
            Guid id = Guid.NewGuid();
            lease.Write(id.ToByteArray());
            lease.Flush(true);
            return id;
        }
        Span<byte> bytes = stackalloc byte[16];
        lease.ReadExactly(bytes);
        return new Guid(bytes);
    }

    internal static Generation Capture(string path, Func<bool> canceled) {
        path = Path.GetFullPath(path);
        using var lease = Acquire(path, canceled);
        return lease is null ? Unavailable : new(path, ReadGeneration(lease));
    }

    internal static FileStream OpenSnapshot(string path) {
        // ReplaceFile can briefly reject a new reader even when the reader allows
        // renames. Retry sharing violations only, without locking the whole read.
        for (int attempt = 0; ; attempt++) {
            try { return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
            catch (IOException ex) when (attempt < 4 && (ex.HResult & 0xffff) == 32) { Thread.Sleep(5); }
        }
    }

    internal static bool Merge(Generation generation, Func<bool> canceled, Func<string, JObject> read,
        JObject changes, HashSet<string> keys, Formatting formatting) {
        if (generation == Unavailable || canceled()) return false;
        string path = generation.Path;
        using var lease = Acquire(path, canceled);
        if (lease is null || ReadGeneration(lease) != generation.Id || canceled()) return false;
        var latest = read(path);
        foreach (string key in keys) latest[key] = changes[key];
        // Write beside the original and check cancellation after serialization.
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            using (var output = new StreamWriter(new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)))
            using (var writer = new JsonTextWriter(output) { Formatting = formatting })
                latest.WriteTo(writer);
            if (canceled()) return false;
            if (File.Exists(path)) File.Replace(temp, path, null, ignoreMetadataErrors: true);
            else File.Move(temp, path);
            return true;
        } finally { File.Delete(temp); }
    }

    public static void Clear(string path) {
        path = Path.GetFullPath(path);
        using var lease = Acquire(path)!;
        ReadGeneration(lease, reset: true);
        File.Delete(path);
    }
}

public sealed partial class LocalResourceLoaderEngine<TLocal, TProject, TVersion>
    where TLocal : LocalResourceFileData<TProject, TVersion>
    where TProject : ResourceProjectModelData where TVersion : ResourceVersionModelData {
    private readonly LocalResourceLoaderHost<TLocal, TProject, TVersion> host;
    public LocalResourceLoaderEngine(LocalResourceLoaderHost<TLocal, TProject, TVersion> host) { this.host = host; }
    private LocalModCacheSync.Generation CaptureCache(string path, Func<bool> canceled) {
        try { return LocalModCacheSync.Capture(path, canceled); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
            host.Warn(ex, "无法锁定本地 Mod 信息缓存，本次跳过写入");
            return LocalModCacheSync.Unavailable;
        }
    }

    private JObject ReadCache(string cachePath) {
        JObject cache = new();
        try {
            // An atomic replacement can proceed while another loader reads the old
            // snapshot. Never treat a transient read error as an empty merge base.
            using var input = LocalModCacheSync.OpenSnapshot(cachePath);
            using var reader = new StreamReader(input);
            string content = reader.ReadToEnd();
            if (!string.IsNullOrWhiteSpace(content)) {
                cache = content.DeserializeJson() as JObject ?? throw new FormatException("本地 Mod 信息缓存格式错误。");
                if (!cache.ContainsKey("version") || cache["version"]!.ToObject<int>() != host.CacheVersion()) {
                    host.Warning("本地 Mod 信息缓存版本已过期，将弃用这些缓存信息"); cache = new JObject();
                }
            }
        } catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (Exception ex) when (ex is JsonException or FormatException or OverflowException or InvalidCastException or ArgumentException) {
            host.Warn(ex, "读取本地 Mod 信息缓存失败，已重置");
            cache = new JObject();
        }
        cache["version"] = host.CacheVersion();
        return cache;
    }
    public void LoadFiles(LocalResourceFileTask<TLocal> task) {
        try {
            if (task.IsCanceled()) return;
            string folder = task.Input();
            var target = host.CurrentVersion();
            if (target is null) return;
            bool Stale() => task.IsCanceled() || !ReferenceEquals(target, host.CurrentVersion()) ||
                !PathUtils.IsSame(folder, task.Input());
            host.SetShowProgress(false);
            bool afterUpdate = host.IsUpdatingFolder(folder);
            if (afterUpdate) {
                host.Info($"等待 Mod 更新完成后才能继续加载 Mod 列表：{folder}");
                try {
                    host.SetLoadText("正在更新 Mod");
                    while (host.IsUpdatingFolder(folder)) {
                        if (Stale()) return;
                        Thread.Sleep(100);
                    }
                } finally { host.SetLoadText("正在加载 Mod 列表"); }
                if (Stale()) return;
                host.ReloadFolder();
            }
            if (Stale()) return;
            string? legacy = ModFileDiscovery.LegacyForgeVersion(target);
            void CheckCanceled() {
                if (task.IsCanceled()) throw new OperationCanceledException();
            }
            List<ModFileDiscovery.Folder> directories;
            try {
                directories = ModFileDiscovery.Enumerate(PathUtils.ForApi(folder), legacy, CheckCanceled).ToList();
            } catch (OperationCanceledException) { return; }
            List<TLocal> mods = new();
            foreach (var directory in directories) {
                if (Stale()) return;
                foreach (var file in directory.Files) {
                    if (task.IsCanceled()) return;
                    mods.Add(host.CreateLocal(PathUtils.RemoveExtendedPrefix(file.FullName)));
                }
            }
            if (Stale()) return;
            string cachePath = host.TempPath() + @"Cache\LocalMod.json";
            var generation = CaptureCache(cachePath, task.IsCanceled);
            JObject cache;
            try { cache = ReadCache(cachePath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) {
                host.Warn(ex, "无法读取本地 Mod 信息缓存，本次继续联网查找");
                cache = new JObject();
            }
            cache.AddAnnotation(generation);
            host.Info($"共发现 {mods.Count} 个 Mod");
            mods = mods.OrderBy(m => m.File.Name).ToList();
            if (Stale()) return;
            LocalResourceCompatibilityContext? compatibility = host.ReadCompatibility();
            if (compatibility is not null) {
                if (!PathUtils.IsSame(folder, compatibility.Folder) || Stale()) return;
                try {
                    var token = task.CreateCancellationToken();
                    var identities = compatibility.ReadIdsWithUpdate?.Invoke(folder, token, afterUpdate)
                        ?? compatibility.ReadIds?.Invoke(folder, token);
                    if (identities is null) compatibility.Inspect(folder, token);
                    else {
                        foreach (var mod in mods) {
                            if (task.IsCanceled()) return;
                            if (identities.TryGetValue(mod.StorageKey, out var ids)) mod.DeclaredModIds = ids;
                        }
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { host.Warn(ex, "检查 Mod 列表的加载器兼容性失败，仍显示本地文件"); }
            }
            if (Stale()) return;
            // Keep the current list visible until its replacement has the local metadata.
            // Otherwise CanUpdate briefly sees no rows and unloads every active control.
            if (afterUpdate) {
                try {
                    var pending = RestoreCache(mods, cache, target, task.IsCanceled, task.CreateCancellationToken?.Invoke() ?? default);
                    cache.AddAnnotation(new PendingLookup(pending));
                } catch (OperationCanceledException) { throw; }
                catch (System.Threading.ThreadInterruptedException) { throw; }
                catch (Exception ex) {
                    host.Warn(ex, "更新后预读 Mod 缓存失败，仍显示本地文件");
                }
                if (Stale()) return;
            }
            // UI toggles and removals mutate the published list. Keep the worker's
            // enumeration stable while both sides still update the same row objects.
            task.SetOutput(new List<TLocal>(mods));
            if (Stale()) return;
            host.StartOnline(mods, cache, target);
        } catch (Exception ex) { host.Warn(ex, "Mod 列表加载失败"); throw; }
    }
    private readonly record struct PendingMod(TLocal Entry, string Hash);
    private sealed record PendingLookup(List<PendingMod> Entries);

    private List<PendingMod> RestoreCache(List<TLocal> entries, JObject cache, McVersion target, Func<bool> canceled, CancellationToken token) {
        List<PendingMod> mods = new();
        var batch = new LocalResourceHashBatch();
        ModLoaders loaders = target.ModLoaders;
        foreach (TLocal entry in entries) {
            if (canceled()) return mods;
            token.ThrowIfCancellationRequested();
            string hash;
            try {
                hash = entry.BeginOnlineLookup(batch);
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or ThreadInterruptedException)) {
                entry.ClearOnlineMetadata();
                host.Warn(ex, $"读取本地 Mod 哈希失败，已跳过此文件：{entry.File.Name}");
                continue;
            }
            string prefix = hash + target.VanillaName;
            string key = prefix + ((int)loaders).ToString(CultureInfo.InvariantCulture);
            JToken? cached = cache[key] ?? cache[prefix + loaders];
            if (cached is not null) {
                try {
                    // VB '& enum' persisted its numeric value. Also preserve caches
                    // written by the early C# migration using enum names.
                    if (cache[key] is null) cache[key] = cached.DeepClone();
                    entry.FromJson((JObject)cached);
                    if (entry.OnlineDataLoaded && DateTime.Now - cached["Project"]!["CacheTime"]!.ToObject<DateTime>() < new TimeSpan(6, 0, 0)) continue;
                } catch (Exception ex) when (ex is not (OperationCanceledException or ThreadInterruptedException)) {
                    entry.ClearOnlineMetadata(hash);
                    host.Warn(ex, $"忽略损坏的本地 Mod 信息缓存项：{entry.File.Name}");
                }
            }
            mods.Add(new PendingMod(entry, hash));
        }
        batch.Commit(canceled, token, host.Warn);
        return mods;
    }

    public void LoadOnline(LocalResourceOnlineTask<TLocal> task) {
        var (entries, cache, target) = task.Input();
        bool CacheCanceled() => task.Cancellation.IsCancellationRequested || task.IsCanceled();
        // Direct callers can supply an in-memory snapshot. Capture before hashing:
        // a clear during a long fingerprint pass also invalidates this lookup.
        var generation = cache.Annotation<LocalModCacheSync.Generation>() ?? (host.TempPath is null
            ? LocalModCacheSync.Unavailable
            : CaptureCache(host.TempPath() + @"Cache\LocalMod.json", CacheCanceled));
        var mods = cache.Annotation<PendingLookup>()?.Entries ?? RestoreCache(entries, cache, target, task.IsCanceled, task.Cancellation);
        if (task.IsCanceled()) return;
        if (task.OwnsSnapshot) {
            // The shared loader retains its last input. Once rows have their typed
            // metadata, release the full LocalMod.json graph, even on a cache hit.
            cache.RemoveAnnotations<PendingLookup>();
            cache.RemoveAll();
            // Only changed records are needed until the locked merge with the latest file.
            cache = new JObject();
        }
        ModLoaders loaders = target.ModLoaders;
        int newMods = mods.Count(m => m.Entry.Project is null);
        host.Info($"有 {newMods} 个 Mod 需要联网获取信息，{mods.Count - newMods} 个 Mod 需要更新信息");
        if (!mods.Any()) return;
        string vanillaVersion = target.VanillaName;
        host.Info($"正在检查 Mod 信息的版本：{vanillaVersion}，加载器 {loaders}");
        int endedThreadCount = 0;
        // 每个工作线程独立收集候选，两个查询结束后再一次性发布更新。
        Dictionary<TLocal, (TVersion File, string Log)> modrinth = new(), curseForge = new();
        HashSet<TLocal> fingerprintFailures = new();
        bool modrinthFailed = false, curseForgeFailed = false, fingerprintCanceled = false;
        Thread currentTaskThread = Thread.CurrentThread;
        host.StartThread(() => {
            try { LoadModrinth(mods, vanillaVersion, loaders, task, currentTaskThread, modrinth); }
            catch (Exception ex) { host.Warn(ex, "从 Modrinth 获取本地 Mod 信息失败"); modrinthFailed = true; }
            finally { Interlocked.Increment(ref endedThreadCount); }
        }, "Mod List Detail Loader Modrinth");
        host.StartThread(() => {
            try { LoadCurseForge(mods, vanillaVersion, loaders, task, currentTaskThread, curseForge, fingerprintFailures); }
            catch (Exception ex) when (ex is ThreadInterruptedException ||
                ex is OperationCanceledException && (task.Cancellation.IsCancellationRequested || task.IsCanceledWithThread(currentTaskThread))) { fingerprintCanceled = true; }
            catch (Exception ex) { host.Warn(ex, "从 CurseForge 获取本地 Mod 信息失败"); curseForgeFailed = true; }
            finally { Interlocked.Increment(ref endedThreadCount); }
        }, "Mod List Detail Loader CurseForge");
        // 取消时不等待网络线程返回。
        while (Volatile.Read(ref endedThreadCount) != 2) { Thread.Sleep(10); if (task.IsCanceled()) return; }
        if (fingerprintCanceled || task.IsCanceled()) return;
        foreach (var failed in fingerprintFailures) failed.OnlineDataLoaded = false;
        HashSet<string> changedKeys = new(StringComparer.Ordinal);
        foreach (var (entry, hash) in mods) {
            if (task.IsCanceled()) return;
            // A partially restored row can still offer an update without its project.
            if (entry.Project is null && entry.UpdateFile is null && entry.ProjectVersion is null) continue;
            try { entry.VerifyModrinthHash(hash); }
            catch (Exception ex) when (ex is not (OperationCanceledException or ThreadInterruptedException)) {
                entry.ClearOnlineMetadata();
                host.Warn(ex, $"联网查询期间本地 Mod 已变化或无法读取，已跳过此文件：{entry.File.Name}");
                continue;
            }
            if (entry.Project is null) continue;
            bool cfUnavailable = curseForgeFailed || fingerprintFailures.Contains(entry);
            entry.OnlineDataLoaded = !modrinthFailed && !cfUnavailable;
            modrinth.TryGetValue(entry, out var mr);
            curseForge.TryGetValue(entry, out var cf);
            var best = mr.File is null || (cf.File is not null && cf.File.ReleaseDate > mr.File.ReleaseDate) ? cf : mr;
            // 查询失败不能证明该来源的旧更新已撤回。另一平台成功时仍可提供更新的版本。
            bool keepCached = !entry.OnlineDataLoaded && entry.UpdateFile is { } cached &&
                (best.File is null || best.File.ReleaseDate < cached.ReleaseDate) &&
                (entry.ChangelogUrls.Count == 0 ||
                 (modrinthFailed && entry.ChangelogUrls.Any(url => url.StartsWith("https://modrinth.com/", StringComparison.OrdinalIgnoreCase))) ||
                 (cfUnavailable && entry.ChangelogUrls.Any(url => url.StartsWith("https://www.curseforge.com/", StringComparison.OrdinalIgnoreCase))));
            if (!keepCached) {
                if (mr.File is not null && cf.File is not null && !string.IsNullOrEmpty(mr.File.Hash) &&
                    string.Equals(mr.File.Hash, cf.File.Hash, StringComparison.OrdinalIgnoreCase)) {
                    best.File!.DownloadUrls = mr.File.DownloadUrls!.Concat(cf.File.DownloadUrls!).Distinct().ToList();
                    entry.ChangelogUrls = new List<string> { mr.Log, cf.Log };
                } else {
                    entry.ChangelogUrls = best.File is null ? new() : new() { best.Log };
                }
                if (entry.UpdateFile != best.File) entry.UpdateFile = best.File;
            }
            string key = hash + vanillaVersion + ((int)loaders).ToString(CultureInfo.InvariantCulture);
            // Multiple paths can share a cache key. Prefer a complete lookup from
            // this batch only, never a stale result from an earlier refresh.
            if (!changedKeys.Add(key) && !entry.OnlineDataLoaded && (bool?)cache[key]?["OnlineDataLoaded"] == true) continue;
            cache[key] = entry.ToJson();
        }
        host.Info($"联网获取本地 Mod 信息完成，为 {changedKeys.Count} 个 Mod 更新缓存");
        if (changedKeys.Count == 0 || CacheCanceled()) return;
        try {
            if (generation != LocalModCacheSync.Unavailable && !LocalModCacheSync.Merge(generation, CacheCanceled,
                ReadCache, cache, changedKeys, host.DebugMode() ? Formatting.Indented : Formatting.None)) return;
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) {
            host.Warn(ex, "写入本地 Mod 信息缓存失败，仍显示本次查找结果");
        }
        if (task.IsCanceled()) return;
        if (host.IsUpdateFilter()) host.RefreshUi(); else host.RefreshBars();
    }
    private static ModLoaders UpdateLoaders(ModLoaders target,ModLoaders installed) => target==ModLoaders.None ? installed : target & ModLoaders.All;
    private static bool SupportsUpdateLoader(ModLoaders candidate,ModLoaders target,ModLoaders installed) {
        ModLoaders expected=UpdateLoaders(target,installed);
        return expected==ModLoaders.None ? candidate==ModLoaders.None : (candidate & expected)!=0;
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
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
    internal static readonly object Gate = new();
    internal sealed class Generation { }
    internal static Generation Current { get; private set; } = new();
    public static void Clear(string path) {
        lock (Gate) {
            Current = new Generation();
            FileUtils.Delete(path);
        }
    }
}

public sealed partial class LocalResourceLoaderEngine<TLocal, TProject, TVersion>
    where TLocal : LocalResourceFileData<TProject, TVersion>
    where TProject : ResourceProjectModelData where TVersion : ResourceVersionModelData {
    private readonly LocalResourceLoaderHost<TLocal, TProject, TVersion> host;
    public LocalResourceLoaderEngine(LocalResourceLoaderHost<TLocal, TProject, TVersion> host) { this.host = host; }
    private JObject ReadCache(string cachePath) {
        JObject cache = new();
        try {
            string? content = FileUtils.TryReadAsString(cachePath);
            if (!string.IsNullOrWhiteSpace(content)) {
                cache = (JObject)content!.DeserializeJson()!;
                if (!cache.ContainsKey("version") || cache["version"]!.ToObject<int>() != host.CacheVersion()) {
                    host.Warning("本地 Mod 信息缓存版本已过期，将弃用这些缓存信息"); cache = new JObject();
                }
            }
        } catch (Exception ex) { host.Warn(ex, "读取本地 Mod 信息缓存失败，已重置"); cache = new JObject(); }
        cache["version"] = host.CacheVersion();
        cache.AddAnnotation(LocalModCacheSync.Current);
        return cache;
    }
    public void LoadFiles(LocalResourceFileTask<TLocal> task) {
        try {
            host.SetShowProgress(false);
            bool afterUpdate = host.IsUpdatingFolder(task.Input());
            if (afterUpdate) {
                host.Info($"等待 Mod 更新完成后才能继续加载 Mod 列表：{task.Input()}");
                try {
                    host.SetLoadText("正在更新 Mod");
                    while (host.IsUpdatingFolder(task.Input())) {
                        if (task.IsCanceled()) return;
                        Thread.Sleep(100);
                    }
                } finally { host.SetLoadText("正在加载 Mod 列表"); }
                host.ReloadFolder();
            }
            List<string> modFiles = new();
            if (DirectoryUtils.Exists(task.Input())) {
                foreach (string file in DirectoryUtils.EnumerateFiles(task.Input(), true)) {
                    if (!PathUtils.IsSame(PathUtils.RemoveLastPart(file), task.Input())) {
                        // Read the actual selected version only when testing a nested file, as LF did.
                        McVersion? version = host.CurrentVersion();
                        if (!(version is not null && version.ModLoaders.HasFlagF(ModLoaders.Forge) && version.Vanilla.Major < 13 &&
                            PathUtils.GetLastPart(PathUtils.RemoveLastPart(file)) == $"1.{version.Vanilla.Major}.{version.Vanilla.Build}")) continue;
                    }
                    if (IsModFile(file)) modFiles.Add(file);
                }
            }
            JObject cache;
            lock (LocalModCacheSync.Gate) cache = ReadCache(host.TempPath() + @"Cache\LocalMod.json");
            List<TLocal> mods = new();
            foreach (string file in modFiles) {
                if (task.IsCanceled()) return;
                TLocal entry = host.CreateLocal(file);
                mods.Add(entry);
            }
            host.Info($"共发现 {mods.Count} 个 Mod");
            mods = mods.OrderBy(m => m.File.Name).ToList();
            LocalResourceCompatibilityContext? compatibility = host.ReadCompatibility();
            if (compatibility is not null && PathUtils.IsSame(task.Input(), compatibility.Folder)) {
                try {
                    var token = task.CreateCancellationToken();
                    var identities = compatibility.ReadIdsWithUpdate?.Invoke(task.Input(), token, afterUpdate)
                        ?? compatibility.ReadIds?.Invoke(task.Input(), token);
                    if (identities is null) compatibility.Inspect(task.Input(), token);
                    else {
                        foreach (var mod in mods)
                            if (identities.TryGetValue(mod.StorageKey,out var ids)) mod.DeclaredModIds = ids;
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { host.Warn(ex, "检查 Mod 列表的加载器兼容性失败，仍显示本地文件"); }
            }
            if (task.IsCanceled()) return;
            var target = host.CurrentVersion() ?? throw new NullReferenceException();
            // Keep the current list visible until its replacement has the local metadata.
            // Otherwise CanUpdate briefly sees no rows and unloads every active control.
            if (afterUpdate) {
                try {
                    var pending = RestoreCache(mods, cache, target, task.IsCanceled);
                    cache.AddAnnotation(new PendingLookup(pending));
                } catch (OperationCanceledException) { throw; }
                catch (System.Threading.ThreadInterruptedException) { throw; }
                catch (Exception ex) {
                    host.Warn(ex, "更新后预读 Mod 缓存失败，仍显示本地文件");
                }
                if (task.IsCanceled()) return;
            }
            task.SetOutput(mods);
            host.StartOnline(mods, cache, target);
        } catch (Exception ex) { host.Warn(ex, "Mod 列表加载失败"); throw; }
    }
    private static bool IsModFile(string? fullName) {
        if (fullName is null) return false;
        if (new[] { "disabled", "old" }.Contains(PathUtils.GetExtension(fullName))) fullName = PathUtils.GetFileNameWithoutExtension(fullName);
        return new[] { "jar", "zip", "litemod" }.Contains(PathUtils.GetExtension(fullName));
    }
    private sealed record PendingLookup(List<TLocal> Entries);

    private List<TLocal> RestoreCache(List<TLocal> entries, JObject cache, McVersion target, Func<bool> canceled) {
        List<TLocal> mods = new();
        ModLoaders loaders = target.ModLoaders;
        foreach (TLocal entry in entries) {
            if (canceled()) break;
            string prefix;
            try {
                prefix = entry.ModrinthHash + target.VanillaName;
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or ThreadInterruptedException)) {
                entry.OnlineDataLoaded = false;
                host.Warn(ex, $"读取本地 Mod 哈希失败，已跳过此文件：{entry.File.Name}");
                continue;
            }
            string key = prefix + ((int)loaders).ToString(CultureInfo.InvariantCulture);
            JToken? cached = cache[key] ?? cache[prefix + loaders];
            if (cached is not null) {
                // VB '& enum' persisted its numeric value. Also preserve caches
                // written by the early C# migration using enum names.
                if (cache[key] is null) cache[key] = cached.DeepClone();
                entry.FromJson((JObject)cached);
                if (entry.OnlineDataLoaded && DateTime.Now - cached["Project"]!["CacheTime"]!.ToObject<DateTime>() < new TimeSpan(6, 0, 0)) continue;
            }
            mods.Add(entry);
        }
        return mods;
    }

    public void LoadOnline(LocalResourceOnlineTask<TLocal> task) {
        var (entries, cache, target) = task.Input();
        LocalModCacheSync.Generation generation;
        lock (LocalModCacheSync.Gate) generation = cache.Annotation<LocalModCacheSync.Generation>() ?? LocalModCacheSync.Current;
        var mods = cache.Annotation<PendingLookup>()?.Entries ?? RestoreCache(entries, cache, target, task.IsCanceled);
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
        host.Info($"有 {mods.Count(m => m.Project is null)} 个 Mod 需要联网获取信息，{mods.Count(m => m.Project is not null)} 个 Mod 需要更新信息");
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
                ex is OperationCanceledException && task.IsCanceledWithThread(currentTaskThread)) { fingerprintCanceled = true; }
            catch (Exception ex) { host.Warn(ex, "从 CurseForge 获取本地 Mod 信息失败"); curseForgeFailed = true; }
            finally { Interlocked.Increment(ref endedThreadCount); }
        }, "Mod List Detail Loader CurseForge");
        // 取消时不等待网络线程返回。
        while (Volatile.Read(ref endedThreadCount) != 2) { Thread.Sleep(10); if (task.IsCanceled()) return; }
        if (fingerprintCanceled || task.IsCanceled()) return;
        foreach (var failed in fingerprintFailures) failed.OnlineDataLoaded = false;
        mods = mods.Where(m => m.Project is not null).ToList();
        host.Info($"联网获取本地 Mod 信息完成，为 {mods.Count} 个 Mod 更新缓存");
        if (!mods.Any()) return;
        if (task.IsCanceled()) return;
        HashSet<string> changedKeys = new(StringComparer.Ordinal);
        foreach (TLocal entry in mods) {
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
            string key = entry.ModrinthHash + vanillaVersion + ((int)loaders).ToString(CultureInfo.InvariantCulture);
            // Multiple paths can share a cache key. Prefer a complete lookup from
            // this batch only, never a stale result from an earlier refresh.
            if (!changedKeys.Add(key) && !entry.OnlineDataLoaded && (bool?)cache[key]?["OnlineDataLoaded"] == true) continue;
            cache[key] = entry.ToJson();
        }
        string path = host.TempPath() + @"Cache\LocalMod.json";
        // 只覆盖本轮刷新的条目，保留其他文件夹在联网期间写入的缓存。
        lock (LocalModCacheSync.Gate) {
            // 等待写锁时，任务可能已被新任务取代，或者用户已主动清空缓存。
            if (task.IsCanceled() || generation != LocalModCacheSync.Current) return;
            JObject latest = ReadCache(path);
            foreach (string key in changedKeys) latest[key] = cache[key];
            FileUtils.Write(path, latest.ToString(host.DebugMode() ? Formatting.Indented : Formatting.None));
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

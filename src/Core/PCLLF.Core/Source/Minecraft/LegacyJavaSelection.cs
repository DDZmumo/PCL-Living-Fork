using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using MeloongCore;
using MeloongCore.Extensions;
using Microsoft.VisualBasic;
using Microsoft.VisualBasic.CompilerServices;
using Newtonsoft.Json.Linq;

namespace PCLCS;

public sealed partial class LegacyJavaService<TInstance> where TInstance : class {
    public Applications.JavaPreference CapturePreference(TInstance instance) {
        // Migration may have to probe an installed runtime. Keep it on the worker.
        if (!Configs.JavaMigrated.Get(host.Config(instance))) return new(-1, null);
        int mode = host.ReadInteger("VersionArgumentJavaV2", instance);
        return new(mode, mode == 3 ? Configs.JavaForced.Get(host.Config(instance))?.JavaExePath : null) {
            VersionRange = mode == 1 ? host.ReadString("VersionArgumentJavaRange", instance) ?? "" : null
        };
    }

    /// <summary>Select from the original LF list, then search/download under the original shared selection lock.</summary>
    public Java? SelectOrDownloadJava(OneOf<ValueRange<Version>, TInstance> target, bool tryFixOrHint,
                                     CancellationToken c = default, ProgressProvider? p = null, Applications.JavaPreference? preference = null) {
        JavaSelectionIssue? problem = null;
        bool changed = false;
        Java? runtime = SelectCore(target, tryFixOrHint, c, p, preference,
            issue => problem = issue, () => changed = true);
        // No callback or dialog may run while a download owns the search gate.
        if (changed) Changed(JavaCatalogChange.ListUpdated);
        if (problem != null && SelectionFailed is { } listeners) {
            var instance = target.Is<TInstance>() ? target.As<TInstance>() : null;
            foreach (Action<TInstance?, JavaSelectionIssue> listener in listeners.GetInvocationList()) {
                try { listener(instance, problem); }
                catch (Exception error) { Logger.Warn(error, "处理 Java 选择结果时出错"); }
            }
        }
        return runtime;
    }

    private Java? SelectCore(OneOf<ValueRange<Version>, TInstance> target, bool tryFixOrHint, CancellationToken c,
        ProgressProvider? p, Applications.JavaPreference? preference, Action<JavaSelectionIssue> failed, Action catalogChanged) {
        try {
            if (target.Is<TInstance>()) MigrateInstanceJavaSettings(target.As<TInstance>(), c, p?.SplitTo(0.2));
            TInstance? instance = target.Is<TInstance>() ? target.As<TInstance>() : null;
            bool? x86Supported = null;
            bool SupportsArchitecture(Java java) => !java.Is32Bit || instance is null ||
                (x86Supported ??= LegacyWindowsNatives.SupportsX86(host.JsonObject(instance)));
            int mode = preference is { Mode: >= 0 } ? preference.Mode : instance == null ? 0 : host.ReadInteger("VersionArgumentJavaV2", instance);
            switch (mode) {
                case 2:
                    Logger.Info($"版本设置要求使用版本文件夹中的 Java：{host.VersionPath(instance!)}");
                    Java? javaFound = JavaUtils.SearchFoldersAsync(true, [host.VersionPath(instance!)], c, p?.SplitTo(1), host.JavaDiscovery?.Invoke())
                        .Run().Where(SupportsArchitecture).OrderBy(java => java.Is32Bit).FirstOrDefault();
                    if (javaFound != null) {
                        Logger.Info($"已发现版本文件夹中的 Java：{javaFound}");
                        return javaFound;
                    }
                    if (tryFixOrHint) {
                        failed(new(JavaSelectionIssueKind.MissingInFolder, "未找到 Java", "该版本的版本设置选择了 “使用版本文件夹中的 Java”，但版本文件夹里没能找到 Java。\r\n请先修改实例管理中 Java 页的选择，或在版本文件夹中放一个 Java，然后再试。"));
                    }
                    return null;

                case 3:
                    Java? chosenJava = Configs.JavaForced.Get(host.Config(instance!));
                    Logger.Info($"版本设置中强制指定的 Java：{host.VersionPath(instance!)} → {chosenJava}");
                    if (preference is { Mode: 3 } && !PathUtils.IsSame(chosenJava?.JavaExePath, preference.Executable))
                        throw new IOException("指定的 Java 已发生变化，请重新启动。");
                    if (chosenJava == null) {
                        if (tryFixOrHint) {
                            failed(new(JavaSelectionIssueKind.Unspecified, "未选择 Java", "该版本的版本设置选择了 “使用指定的 Java”，但还没有指定任何 Java。\r\n请先选择你想使用的 Java，然后再试。"));
                        }
                        p?.Skip();
                        return null;
                    }
                    if (!Configs.JavaList.Get()!.Contains(chosenJava)) {
                        Configs.JavaForced.Reset(host.Config(instance!));
                        catalogChanged();
                        if (tryFixOrHint) {
                            failed(new(JavaSelectionIssueKind.Removed, "未找到 Java", "版本设置中指定的 Java 不在 Java 列表中，请重新选择一个 Java！"));
                        }
                        p?.Skip();
                        return null;
                    }
                    if (!chosenJava.CheckAsync(c).Run()) {
                        Configs.JavaForced.Reset(host.Config(instance!));
                        catalogChanged();
                        if (tryFixOrHint) {
                            failed(new(JavaSelectionIssueKind.NotUsable, "无法使用 Java", "版本设置中指定的 Java 已无法使用，请重新选择一个 Java，然后再试。"));
                        } else {
                            Changed(JavaCatalogChange.PreferenceReset);
                        }
                        p?.Finish();
                        return null;
                    }
                    if (!SupportsArchitecture(chosenJava)) {
                        if (tryFixOrHint) {
                            failed(new(JavaSelectionIssueKind.IncompatibleArchitecture, "需要 64 位 Java", "此实例的支持库需要 64 位 Java。请在实例的 Java 设置中选择 64 位版本。"));
                        }
                        p?.Skip();
                        return null;
                    }
                    p?.Finish();
                    return chosenJava;

                default:
                    var (range, recommendedComponent) = instance is not null
                        ? GetJavaRequirement(instance, managed: false, retireMinecraft: false, retireForge: false, admitted: preference)
                        : (target.As<ValueRange<Version>>(), (string?)null);
                    Logger.Info($"自动选择以下范围的 Java：{range} {recommendedComponent}");
                    if (range.IsEmpty()) throw new Exception("Java 版本需求存在冲突，导致没有任何可能适配的 Java，请查看 PCL 的日志了解详细信息！");
                    int? collector = preference?.GarbageCollector;
                    if (instance != null && collector == null) {
                        int local = host.ReadInteger("VersionAdvanceGC", instance);
                        collector = local > 0 ? local - 1 : host.ReadInteger("LaunchAdvanceGC", instance);
                    }
                    bool preferHotSpot = instance is not null && collector != 3;
                    ConcurrentList<Java>? checkedList = null;
                    List<Java>? checkedEntries = null;
                    Java? SelectJavaFromJavaList() {
                        var list = Configs.JavaList.Get()!;
                        // ConcurrentList copies under its own lock. Imports can mutate the list
                        // in place, and Java.Equals compares paths, not the verified objects.
                        List<Java> entries = list;
                        if (ReferenceEquals(list, checkedList) &&
                            entries.SequenceEqual(checkedEntries!, ReferenceEqualityComparer.Instance)) return null;
                        checkedList = list;
                        checkedEntries = entries;
                        Java? openJ9Fallback = null, x86Fallback = null, x86OpenJ9Fallback = null;
                        foreach (Java candidate in entries) {
                            if (instance is not null) {
                                c.ThrowIfCancellationRequested();
                                if (candidate.Version is { } known && !range.Contains(known) && candidate.MatchesDiscoveredVersion(known)) continue;
                            }
                            if (!candidate.CheckAsync(c).Run()) {
                                Logger.Warn($"Java 检查失败，将尝试列表中的下一个 Java：{candidate}");
                                continue;
                            }
                            if (candidate.Version == null || !range.Contains(candidate.Version) || !SupportsArchitecture(candidate)) continue;
                            if (candidate.Is32Bit) {
                                if (preferHotSpot && candidate.VirtualMachine == "OpenJ9") x86OpenJ9Fallback ??= candidate;
                                else x86Fallback ??= candidate;
                                continue;
                            }
                            if (preferHotSpot && candidate.VirtualMachine == "OpenJ9") {
                                openJ9Fallback ??= candidate;
                                continue;
                            }
                            Logger.Info($"已选定 Java：{candidate}");
                            return candidate;
                        }
                        Java? fallback = openJ9Fallback ?? x86Fallback ?? x86OpenJ9Fallback;
                        if (fallback is not null) Logger.Info($"已选定 Java：{fallback}");
                        return fallback;
                    }
                    p?.Set(0.25);
                    int previousSearches = Volatile.Read(ref selection.CompletedSearches);
                    var worker = host.RefreshWorker();
                    bool joining = worker.Running;
                    // LF's first range-only wait ignores cancellation and an empty lookup returns null.
                    worker.WaitIfRunning(cancellationToken: instance is null ? default : c);
                    bool canceledDuringWait = instance is null && !tryFixOrHint && c.IsCancellationRequested;
                    bool joinedSearch = joining && worker.LastSucceeded;
                    Java? result = SelectJavaFromJavaList();
                    if (result != null) { p?.Skip(); return result; }
                    if (canceledDuringWait) return null;

                    selection.Lookup.Wait(c);
                    try {
                        c.ThrowIfCancellationRequested();
                        result = SelectJavaFromJavaList();
                        if (result != null) { p?.Skip(); return result; }
                        // A successful global refresh covers concurrent misses, even for
                        // different ranges. A later, independent request can still rescan.
                        if (!joinedSearch && previousSearches == selection.CompletedSearches) {
                            worker = host.RefreshWorker();
                            // RedoableWorker.Start cancels an active scan. Check and start
                            // under its state lock, then wait outside the lock.
                            lock (worker) {
                                c.ThrowIfCancellationRequested();
                                if (!worker.Running) {
                                    Logger.Warn("既有列表中没有合适的 Java，重新触发搜索");
                                    worker.Start(c, p?.SplitTo(0.3));
                                }
                            }
                            worker.WaitIfRunning(cancellationToken: c);
                            if (worker.LastSucceeded) Interlocked.Increment(ref selection.CompletedSearches);
                            result = SelectJavaFromJavaList();
                            if (result != null) { p?.Skip(); return result; }
                        }
                        if (!tryFixOrHint) return null;

                        Logger.Warn("电脑中没有合适的 Java，开始获取 Mojang 提供的 Java 下载列表");
                        selection.Index ??= new RedoableWorker<List<LegacyJavaRuntime>>(DownloadRuntimeIndex);
                        if (!selection.Index.HasSucceeded) selection.Index.Start(c, p?.SplitTo(0.4));
                        selection.Index.WaitIfRunning(cancellationToken: c);
                        p?.Set(0.4, skiped: true);
                        List<LegacyJavaRuntime> components = selection.Index.LastResult;
                        // javaVersion.component names the manifest key, not the runtime's build number.
                        // A recommendation never overrides the effective loader / user version range.
                        var compatible = components.Where(component => range.Contains(component.JavaVersion))
                            .OrderByDescending(component => string.Equals(component.ComponentName, recommendedComponent, StringComparison.OrdinalIgnoreCase))
                            .ToList();
                        var removed = RemovedSnapshot();
                        LegacyJavaRuntime? javaToDownload = compatible.FirstOrDefault(component =>
                            !WasRemoved(Path.Combine(component.BaseDirectory, "bin"), removed, c, WindowsJavaDiscovery.ActualExecutable));
                        if (javaToDownload == null) {
                            if (compatible.Count > 0) {
                                var path = Path.Combine(compatible[0].BaseDirectory, "bin", "java.exe");
                                failed(new(JavaSelectionIssueKind.ManuallyRemoved, "需要手动安装 Java", $"符合要求的 Java 已从列表中手动移除。\r\n如需恢复，请在【设置 → Java】中导入 {path}，或下载其他符合要求的 Java。"));
                                p?.Skip();
                                return null;
                            }
                            Logger.Warn("Mojang 提供的 Java 列表中没有合适的 Java，无法自动下载");
                            failed(new(JavaSelectionIssueKind.NoCompatibleDownload, "需要手动安装 Java", $"PCL 没能找到合适的 Java。\r\n请在【设置 → Java】中下载或导入{DescribeRequirement(range)}。"));
                            return null;
                        }
                        var plan = CreateDownloadPlan(javaToDownload);
                        Java? UnableToUse(string reason) {
                            string message = $"{javaToDownload.ComponentName}：{reason}\r\n请在【设置 → Java】中下载或导入符合要求的 64 位 Java。需要{DescribeRequirement(range)}。";
                            Logger.Warn(message);
                            failed(new(JavaSelectionIssueKind.IncompleteInstallation, "无法使用自动安装的 Java", message));
                            p?.Skip();
                            return null;
                        }
                        if (!plan.IncludesExecutable)
                            return UnableToUse("下载清单中缺少 bin\\java.exe。");
                        LegacyJavaDownloadOperation javaLoader = host.CreateDownload(plan);
                        try {
                            javaLoader.Wait(c, p?.SplitTo(0.95));
                        } finally {
                            javaLoader.Cancel();
                        }
                        c.ThrowIfCancellationRequested();
                        var installed = plan.InstalledJava;
                        if (installed is null) return UnableToUse(File.Exists(plan.Executable)
                            ? "文件已下载，但运行 Java 检查失败。请查看启动器日志中的 Java 检查输出。"
                            : "文件已下载，但找不到 bin\\java.exe。请检查文件是否被隔离。");
                        if (installed.Version is null || !range.Contains(installed.Version))
                            return UnableToUse($"检测到的 Java 版本 {installed.Version} 不符合此实例要求。");
                        if (installed.Architecture != "x64")
                            return UnableToUse($"检测到的 Java 架构（{installed.Architecture ?? "未知"}）与下载目标 x64 不符。");
                        if (!RegisterDownloadedJava(installed, c, WindowsJavaDiscovery.ActualExecutable))
                            return UnableToUse("此 Java 已从列表中手动移除。");
                        catalogChanged();
                        Logger.Info($"已选定下载的 Java：{installed}");
                        p?.Finish();
                        return installed;
                    } finally {
                        selection.Lookup.Release();
                    }
            }
        } catch (Exception ex) {
            ex.ThrowIfCanceled();
            Logger.Error(ex, "选择 Java 时出现异常");
            p?.Skip();
            return null;
        }
    }

    private static string[] RemovedSnapshot() {
        lock (Configs.JavaList) return Configs.JavaRemovedList.Get()!.ToArray();
    }

    private static bool WasRemoved(string bin, string[] removed, CancellationToken token, Func<string, string> resolve) {
        token.ThrowIfCancellationRequested();
        if (removed.Length == 0) return false;
        if (removed.Any(folder => !string.IsNullOrWhiteSpace(folder) && PathUtils.IsSame(folder, bin))) return true;
        var identity = resolve(Path.Combine(bin, "java.exe"));
        foreach (string folder in removed) {
            token.ThrowIfCancellationRequested();
            if (!string.IsNullOrWhiteSpace(folder) &&
                string.Equals(identity, resolve(Path.Combine(folder, "java.exe")), StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    internal static bool RegisterDownloadedJava(Java java, CancellationToken token, Func<string, string> resolve) {
        while (true) {
            // Resolving aliases can open files on slow or disconnected drives.
            // Retry if an import or removal changed the exclusions in the meantime.
            var removed = RemovedSnapshot();
            bool excluded = WasRemoved(java.Folder, removed, token, resolve);
            lock (Configs.JavaList) {
                token.ThrowIfCancellationRequested();
                if (!removed.SequenceEqual(Configs.JavaRemovedList.Get()!)) continue;
                if (excluded) return false;
                // Preserve the user's ordering, replacing any stale discovery result.
                var entries = Configs.JavaList.Get()!.ToList();
                int index = entries.IndexOf(java);
                if (index < 0) entries.Add(java);
                else entries[index] = java;
                token.ThrowIfCancellationRequested();
                Configs.JavaList.Set([..entries]);
                return true;
            }
        }
    }

    private List<LegacyJavaRuntime> DownloadRuntimeIndex(CancellationToken? cancellationToken) {
        string indexFileStr = host.RequestJson(host.VersionListOrder(
            ["https://piston-meta.mojang.com/v1/products/java-runtime/2ec0cc96c44e5a76b9c8b7c39df7210883d12871/all.json"],
            ["https://bmclapi2.bangbang93.com/v1/products/java-runtime/2ec0cc96c44e5a76b9c8b7c39df7210883d12871/all.json"]));
        cancellationToken?.ThrowIfCancellationRequested();
        return ParseRuntimeIndex(indexFileStr, cancellationToken);
    }

    /// <summary>Read the original windows-x64 list; do not add platforms, components or version rules.</summary>
    public static List<LegacyJavaRuntime> ParseRuntimeIndex(string indexFileStr, CancellationToken? cancellationToken = null) =>
        ParseRuntimeComponents((JObject)indexFileStr.DeserializeJson<JObject>()!["windows-x64"]!, cancellationToken);

    /// <summary>Parse only the components of the platform explicitly selected by the host.</summary>
    public static List<LegacyJavaRuntime> ParseRuntimeComponents(JObject components, CancellationToken? cancellationToken = null) {
        List<LegacyJavaRuntime> results = [];
        foreach (JProperty prop in components.Properties()) {
            cancellationToken?.ThrowIfCancellationRequested();
            if (prop.Name == "minecraft-java-exe") continue;
            try {
                JObject? entry = (JObject?)prop.Value.FirstOrDefault();
                if (entry == null) continue;
                string javaName = entry["version"]!["name"]!.ToString();
                Version javaVersion;
                if (javaName.Contains(".")) {
                    string[] parts = javaName.Split('.');
                    javaVersion = new Version(ValInteger(parts[0]), ValInteger(parts[1]),
                        parts.Length >= 3 ? ValInteger(parts[2]) : 0, parts.Length >= 4 ? ValInteger(parts[3]) : 0);
                } else if (javaName.StartsWithF("8u51-")) {
                    javaVersion = new Version(8, 0, 51, 0);
                } else {
                    javaVersion = new Version(ValInteger(javaName.BeforeFirstOfAny(["u", "."])), 0, 0, 0);
                }
                results.Add(new LegacyJavaRuntime { ComponentName = prop.Name, Java = entry, JavaVersion = javaVersion });
            } catch (Exception ex) {
                Logger.Warn(ex, $"解析 Mojang 提供的 Java 列表项失败，已跳过（{prop.Name}）");
            }
        }
        return results;
    }

    private static int ValInteger(string value) => Conversions.ToInteger(Conversion.Val(value));

    private static string DescribeRequirement(ValueRange<Version> range) {
        bool hasPureLower = range.HasLower && range.IsLowerInclusive &&
            range.Lower!.Minor <= 0 && range.Lower.Build <= 0 && range.Lower.Revision <= 0;
        bool hasPureUpper = range.HasUpper && !range.IsUpperInclusive &&
            range.Upper!.Minor <= 0 && range.Upper.Build <= 0 && range.Upper.Revision <= 0;
        if (range.HasLower && range.HasUpper) {
            if (hasPureLower && hasPureUpper) {
                return range.Lower!.Major == range.Upper!.Major - 1
                    ? $" Java {range.Lower.Major}" : $" Java {range.Lower.Major} ~ {range.Upper.Major - 1}";
            }
            return $" Java {range}";
        }
        if (range.HasLower) {
            if (hasPureLower) return $" Java {range.Lower!.Major} 或更高版本的 Java";
            return range.IsLowerInclusive ? $" Java {range.Lower} 或更高版本的 Java" : $"版本高于 {range.Lower} 的 Java";
        }
        if (hasPureUpper) return $" Java {range.Upper!.Major - 1} 或更低版本的 Java";
        return range.IsUpperInclusive ? $" Java {range.Upper} 或更低版本的 Java" : $"版本低于 {range.Upper} 的 Java";
    }

    public LegacyJavaDownloadPlan CreateDownloadPlan(LegacyJavaRuntime target) {
        string address = (string)target.Java["manifest"]!["url"]!;
        Logger.Info($"准备下载 Java {target.Java["version"]!["name"]}（{target.ComponentName}）：{address}");
        string listFileStr = host.RequestJson(host.SourceOrder([address], [address.Replace("piston-meta.mojang.com", "bmclapi2.bangbang93.com")]));
        LegacyJavaDownloadPlan plan = new() { BaseDirectory = target.BaseDirectory };
        foreach (JProperty file in ((JObject)listFileStr.DeserializeJson()!)["files"]!) {
            JObject fileValue = (JObject)file.Value;
            if (fileValue["downloads"]?["raw"] == null) continue;
            JObject info = (JObject)fileValue["downloads"]!["raw"]!;
            long size = (long)info["size"]!;
            string hash = (string)info["sha1"]!;
            if (hash is "12976a6c2b227cbac58969c1455444596c894656" or "c80e4bab46e34d02826eab226a4441d0970f2aba" or "84d2102ad171863db04e7ee22a259d1f6c5de4a5") continue;
            string url = (string)info["url"]!;
            plan.Files.Add(new LegacyJavaDownloadFile {
                Sources = host.SourceOrder([url], [url.Replace("piston-data.mojang.com", "bmclapi2.bangbang93.com")]),
                Destination = plan.BaseDirectory + file.Name,
                ActualSize = size,
                Hash = hash
            });
        }
        Logger.Info($"该 Java 需要下载 {plan.Files.Count} 个文件，目标文件夹：{plan.BaseDirectory}");
        return plan;
    }
}

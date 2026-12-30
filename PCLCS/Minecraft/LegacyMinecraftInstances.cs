using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using MeloongCore;
using MeloongCore.Extensions;
using Microsoft.VisualBasic;
using Microsoft.VisualBasic.CompilerServices;

namespace PCLCS;

public sealed partial class LegacyMinecraftService<TInstance, TFolder, TLibrary, TNetFile, TState, TCard, TFolderKind>
    where TInstance : LegacyMcInstance<TInstance, TState, TCard>
    where TFolder : LegacyMinecraftFolder<TFolderKind>, new() where TLibrary : LegacyMinecraftLibrary, new()
    where TNetFile : class where TState : struct, Enum where TCard : struct, Enum where TFolderKind : struct, Enum {
    public void InitMcInstanceList(string pathMc, Func<bool> isCanceled) {
        if (isCanceled()) return;
        var scan = host.Selection?.BeginScan(pathMc);
        if (host.Selection != null && scan == null) return;
        bool Superseded() => isCanceled() || scan?.IsCurrent == false;
        void Publish(Action apply) {
            if (isCanceled()) return;
            if (scan == null) apply();
            else scan.Publish(apply);
        }
        var cancellation = new CatalogCancellation(default, Superseded);
        var elapsed = Stopwatch.StartNew();
        try {
            Dictionary<TCard, List<TInstance>> instances = new();
            List<string> folderList = [];
            if (DirectoryUtils.Exists(pathMc + "versions")) {
                try {
                    foreach (DirectoryInfo folder in LegacyMinecraftDirectoryScanner.GetDirectories(pathMc + "versions", cancellation))
                        folderList.Add(InstanceCatalogReader<TInstance, TState, TCard>.CacheEntry(folder.FullName));
                } catch (Exception ex) when (ex is not OperationCanceledException) {
                    throw new Exception("无法读取版本文件夹，可能是由于没有权限（" + pathMc + "versions）", ex);
                }
            }
            cancellation.Check();
            int CacheStamp() => (int)((Versions.McInstanceCacheVersion + "#visibility1#" + folderList.Join('#')).GetStableHashCode() % (int.MaxValue - 1));
            bool hadVersions = folderList.Count != 0, rebuilt = false;
            if (hadVersions) {
                Dictionary<TCard, List<TInstance>>? result = null;
                if (!host.ForceRefresh() && Conversion.Val(ReadIni(pathMc + "PCL.ini", "InstanceCache")) == CacheStamp())
                    result = ReadCachedCatalog(pathMc, cancellation);
                if (result != null) instances = result;
                else {
                    Logger.Info("文件夹列表变更，重载所有版本");
                    folderList.Clear();
                    instances = InstanceCatalogReader<TInstance, TState, TCard>.Read(pathMc, host.Instance, cancellation, folderList);
                    rebuilt = true;
                }
            }
            cancellation.Check();
            var selection = InstanceCatalogReader<TInstance, TState, TCard>.Select(pathMc, instances,
                () => ReadIni(Path.Combine(pathMc, "PCL.ini"), "Version"));
            // A later selection, folder change or shell handoff supersedes all of this scan's
            // publications, including the cache stamp and the persisted Version preference.
            Publish(() => {
                if (!hadVersions) WriteIni(pathMc + "PCL.ini", "InstanceCache", "");
                if (rebuilt) {
                    WriteCatalog(pathMc, instances);
                    WriteIni(pathMc + "PCL.ini", "InstanceCache", Conversions.ToString(CacheStamp()));
                    host.StoreForceRefresh(false);
                }
                if (hadVersions) host.StoreFirstLoad(false);
                host.StoreInstances(instances);
                SelectInstance(selection.Instance);
                if (selection.Instance is null) Logger.Info("未找到可用 Minecraft 版本");
            });
            if (ReadBoolean("SystemDebugDelay")) host.RandomDelay(200, 3000);
        } catch (Exception ex) {
            if (isCanceled() || ex.IsCanceled()) return;
            Publish(() => {
                host.StoreInstances(new Dictionary<TCard, List<TInstance>>());
                // A failed scan must not erase the folder's persisted selection.
                host.StoreSelectedInstance(null);
                host.RefreshRecentWorlds();
                WriteIni(pathMc + "PCL.ini", "InstanceCache", "");
            });
            Logger.Error(ex, "加载 .minecraft 版本列表失败");
        } finally {
            Logger.Info($"本地版本列表处理完成：{host.Instances().Values.Sum(items => items.Count)} 个版本，{elapsed.Elapsed.TotalMilliseconds:0} ms，已取消 {isCanceled()}");
        }
    }

    public Dictionary<TCard, List<TInstance>>? InitMcInstanceListWithCache(string folder) => ReadCachedCatalog(folder, default);

    private Dictionary<TCard, List<TInstance>>? ReadCachedCatalog(string folder, CatalogCancellation cancellation) {
        Dictionary<TCard, List<TInstance>> results = [];
        try {
            int cardCount = Conversions.ToInteger(ReadIni(folder + "PCL.ini", "CardCount", "-1"));
            if (cardCount == -1) return null;
            for (int i = 0; i < cardCount; i++) {
                cancellation.Check();
                TCard cardType = Card(Conversions.ToInteger(ReadIni(folder + "PCL.ini", "CardKey" + (i + 1), ":")));
                List<TInstance> instanceList = [];
                var folders = ReadIni(folder + "PCL.ini", "CardValue" + (i + 1), ":")!
                    .Split(':', StringSplitOptions.RemoveEmptyEntries).Select(name => $"{folder}versions{Path.DirectorySeparatorChar}{name}{Path.DirectorySeparatorChar}");
                foreach (var (_, instance, managed, values) in InstanceCatalogReader<TInstance, TState, TCard>.Prepare(folders, host.Instance, cached: true, cancellation)) {
                    if (managed) {
                        instanceList.Add(instance.Load());
                        continue;
                    }
                    try {
                        instanceList.Add(instance);
                        string setup = Path.Combine(instance.PathVersion, "PCL", "Setup.ini");
                        // Resolve the INI context once per row instead of resolving the physical
                        // instance directory again for every cached field. Never retain it across scans.
                        string? Field(string key, string? fallback = null) => values == null
                            ? ReadIni(setup, key, fallback) : values.TryGetValue(key, out var value) ? value : fallback;
                        instance.Info = Field("CustomInfo", "")!;
                        if (string.IsNullOrEmpty(instance.Info)) instance.Info = Field("Info", instance.Info)!;
                        if (values == null) instance.Logo = host.Instance.ReadVersionLogo(setup, instance.LogoForStorage);
                        instance.StateCode = Conversions.ToInteger(Field("State", Conversions.ToString(instance.StateCode)));
                        instance.IsStar = Conversions.ToBoolean(Field("IsStar", Conversions.ToString(false)));
                        // Preserve LF's existing root-level DisplayType cache read.
                        instance.CardCode = Conversions.ToInteger(ReadIni(folder + "PCL\\Setup.ini", "DisplayType", "0"));
                        McInstallManifest? manifest = instance.StateCode == 0 ? null : Configs.McInstallManifest.Get(instance.Config);
                        if (manifest != null && manifest.SchemaVersion <= Versions.McInstallManifestVersion && manifest.ManagedFiles.Any(file => file.Component != null)) {
                            McInstallManifest latestManifest = manifest.RefreshModComponents(instance.PathIndie);
                            if (!ReferenceEquals(latestManifest, manifest)) {
                                manifest = latestManifest;
                                Configs.McInstallManifest.Set(manifest, instance.Config);
                                instance.Config.Save();
                            }
                        }
                        string? cachedVanillaName = Field("VersionVanillaName", "Unknown");
                        if (instance.StateCode != 0 && (manifest != null || cachedVanillaName != "Unknown")) {
                            McVersion version;
                            if (manifest != null) {
                                version = new McVersion(manifest.Components) { OptiFineAsMod = manifest.ManagedFiles.Any(file => file.Component == "OptiFine") };
                            } else {
                                string? ReadCachedInfo(string key) {
                                    string? value = Field(key);
                                    return string.IsNullOrEmpty(value) ? null : value;
                                }
                                version = new McVersion(cachedVanillaName!) { OptiFine = ReadCachedInfo("VersionOptiFine") };
                                foreach (ModLoaders loader in new[] { ModLoaders.Fabric, ModLoaders.Forge, ModLoaders.NeoForge }) {
                                    string? cachedVersion = ReadCachedInfo($"Version{loader}");
                                    if (cachedVersion != null) version.ModLoaderVersions[loader] = cachedVersion;
                                }
                                if (Conversions.ToBoolean(Field("VersionLiteLoader", Conversions.ToString(false))))
                                    version.ModLoaderVersions[ModLoaders.LiteLoader] = "未知版本";
                            }
                            version.ReleaseTime = Conversions.ToDate(Field("ReleaseTime", Conversions.ToString(new DateTime(1970, 1, 1, 15, 0, 0))));
                            version.IsFool = version.IsFool || instance.StateCode == 3;
                            version.IsSnapshot = version.IsSnapshot || instance.StateCode == 2 || instance.Name.ContainsIgnoreCase("combat");
                            instance.Version = version;
                            if (manifest != null) instance.RefreshInfo();
                        } else {
                            instance.Load();
                        }
                        if (instance.StateCode == 0) {
                            string oldDescription = instance.Info;
                            instance.StateCode = 1;
                            instance.Check();
                            string? customInfo = ReadIni(setup, "CustomInfo");
                            if (instance.StateCode == 1 || (string.IsNullOrEmpty(customInfo) && Operators.CompareString(oldDescription, instance.Info, false) != 0)) {
                                Logger.Info($"版本 {instance.Name} 的错误状态已变更，新的状态为：{instance.Info}");
                                return null;
                            }
                        }
                        if (string.IsNullOrEmpty(instance.Logo)) {
                            Logger.Info($"版本 {instance.Name} 未被加载");
                            return null;
                        }
                    } catch (Exception ex) {
                        Logger.Warn(ex, $"读取版本加载缓存失败（{instance.Name}）");
                        return null;
                    }
                }
                if (instanceList.Any()) results.Add(cardType, instanceList);
            }
            return results;
        } catch (Exception ex) when (ex is not OperationCanceledException) {
            Logger.Warn(ex, "读取版本缓存失败");
            return null;
        }
    }

    public Dictionary<TCard, List<TInstance>> InitMcInstanceListWithoutCache(string folder) {
        var results = InstanceCatalogReader<TInstance, TState, TCard>.Read(folder, host.Instance, default);
        WriteCatalog(folder, results);
        return results;
    }

    private void WriteCatalog(string folder, Dictionary<TCard, List<TInstance>> results) {
        WriteIni(folder + "PCL.ini", "CardCount", Conversions.ToString(results.Count));
        for (int i = 0; i < results.Count; i++) {
            WriteIni(folder + "PCL.ini", "CardKey" + (i + 1), Conversions.ToString(LegacyMinecraftCodes.Number(results.Keys.ElementAt(i))));
            string value = string.Join(":", results.Values.ElementAt(i).Select(instance => instance.Name)) + ":";
            WriteIni(folder + "PCL.ini", "CardValue" + (i + 1), value);
        }
    }
}

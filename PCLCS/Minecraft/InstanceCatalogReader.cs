// Extracted from LF LegacyMinecraftInstances.cs. Existing repository LICENCE applies.
using MeloongCore;
using MeloongCore.Extensions;
using PCLCS.Applications;
using Microsoft.VisualBasic.CompilerServices;

namespace PCLCS;

// A WPF loader checks its own supersession flag on its calling thread only.
// Headless can pass its token to workers without an active launcher session.
internal readonly record struct CatalogCancellation(CancellationToken Token, Func<bool>? Superseded = null) {
    internal void Check() {
        Token.ThrowIfCancellationRequested();
        if (Superseded?.Invoke() == true) throw new OperationCanceledException();
    }
}

// One product scanner for ordinary and managed version folders. The desktop adapter
// owns publication, persistent selection and cache writes; the CLI publishes none.
internal static class InstanceCatalogReader<TInstance, TState, TCard>
    where TInstance : LegacyMcInstance<TInstance, TState, TCard>
    where TState : struct, Enum where TCard : struct, Enum {
    private static TCard Card(int value) => LegacyMinecraftCodes.Value<TCard>(value);

    private static void CheckPath(string path) {
        // Shared interprets these as Windows path syntax even on Unix. Do not
        // misreport an existing game folder as empty or silently drop a version.
        if (!OperatingSystem.IsWindows() && path.IndexOfAny([':', '\\']) >= 0)
            throw new NotSupportedException("Unsupported path syntax for legacy instance metadata.");
    }

    internal static InstanceSelectionSnapshot<TInstance> Select(string folder, Dictionary<TCard, List<TInstance>> instances, Func<string?> readSaved) {
        bool Automatic(TCard card) => LegacyMinecraftCodes.Number(card) != 6;
        var candidates = instances.SelectMany(group => group.Value
            .Where(item => item.StateCode != 0)
            .Select(item => (item, item.Name, Automatic(group.Key))));
        return InstanceSelectionApplicationService<TInstance>.ResolveCatalog(folder,
            instances.Keys.Any(Automatic) ? readSaved() : null, candidates);
    }

    // Only the producer or recovery operation may remove an installation marker.
    // Give managed/incomplete roots to the MMC inspector before hiding ordinary ones.
    private static bool IsPending(string folder) => FileUtils.Exists(Path.Combine(folder, ".pclignore"));

    // A NUL cannot be part of a folder name, so an installation changes the stamp.
    internal static string CacheEntry(string folder, bool? pending = null) {
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        return (pending ?? IsPending(folder)) ? name + "\0" : name;
    }

    // Load in enumeration order even though model and INI lookups run in batches.
    internal static IEnumerable<(string Folder, TInstance Instance, bool Managed, IReadOnlyDictionary<string, string>? Setup)>
        Prepare(IEnumerable<string> folders, LegacyMinecraftInstanceHost<TInstance> host, bool cached,
            CatalogCancellation cancellation = default, List<string>? observed = null) {
        var options = new ParallelOptions { CancellationToken = cancellation.Token, MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 1, 4) };
        foreach (var batch in folders.Chunk(12)) {
            cancellation.Check();
            var ready = new (TInstance? Instance, bool Managed, IReadOnlyDictionary<string, string>? Setup, bool Pending)[batch.Length];
            void Prepare(int index) {
                string path = batch[index];
                if (!Directory.Exists(path)) return;
                if (cached && (MmcImportVisibility.IsPrivateReservation(path) || MmcInstanceLifecycleVisibility.IsCompletedQuarantine(path))) return;
                string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
                bool pending = IsPending(path);
                ready[index].Pending = pending;
                bool skipLegacy = pending ||
                    !cached && (name is "cache" or "BLClient" or "PCL") && !FileUtils.Exists(path + name + ".json") ||
                    !LegacyMinecraftDirectoryScanner.HasFiles(DirectoryUtils.GetInfo(path));
                if (skipLegacy) {
                    // Incomplete or managed directories must remain visible for recovery.
                    var inspection = MmcInstanceInspector.Read(path);
                    if (inspection.IsLegacy && inspection.Management.ObservationComplete) return;
                }
                if (!Directory.Exists(path)) return;
                var instance = host.CreateInstance(path);
                // The newly attached provider already probed this root. Only a complete
                // unmanaged observation may use cached fields. Load revalidates all others.
                bool managed = skipLegacy || instance.Config.ContextStamp.Kind != MmcConfigurationContextKind.Unmanaged;
                IReadOnlyDictionary<string, string>? setup = null;
                if (cached && !managed) {
                    string file = Path.Combine(instance.PathVersion, "PCL", "Setup.ini");
                    setup = host.ReadIniValues?.Invoke(file);
                    instance.Logo = host.ReadVersionLogo(file, instance.LogoForStorage);
                }
                ready[index] = (instance, managed, setup, pending);
            }
            if (batch.Length == 1) Prepare(0);
            else Parallel.For(0, batch.Length, options, Prepare);
            for (int i = 0; i < batch.Length; ++i) {
                cancellation.Check();
                var (instance, managed, setup, pending) = ready[i];
                if (instance != null && !managed) pending = IsPending(batch[i]);
                // Include skipped rows. Sampling markers after the scan can describe
                // a different catalog if an installation finished in the meantime.
                observed?.Add(CacheEntry(batch[i], pending));
                if (instance == null || (!managed && pending)) continue;
                yield return (batch[i], instance, managed, setup);
            }
        }
    }

    internal static Dictionary<TCard, List<TInstance>> Read(string folder, LegacyMinecraftInstanceHost<TInstance> host,
        CatalogCancellation cancellation = default, List<string>? observed = null) {
        List<TInstance> instanceList = [];
        cancellation.Check();
        CheckPath(folder);
        var folders = LegacyMinecraftDirectoryScanner.GetDirectories(Path.Combine(folder, "versions"), cancellation)
            .Select(entry => {
                CheckPath(entry.Name);
                return PathUtils.AddSlashSuffix(entry.FullName);
            });
        var entries = Prepare(folders, host, cached: false, cancellation, observed);
        if (host.CatalogOnly) {
            // The read-only host has no attached settings writer, dispatcher or
            // active WPF loader. Resolve each small batch concurrently but append
            // in enumeration order so classification and preferred selection agree.
            var options = new ParallelOptions { CancellationToken = cancellation.Token,
                MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 1, 4) };
            foreach (var batch in entries.Chunk(12)) {
                cancellation.Check();
                if (batch.Length == 1) batch[0].Instance.LoadForCatalog();
                else Parallel.For(0, batch.Length, options, i => batch[i].Instance.LoadForCatalog());
                foreach (var row in batch) instanceList.Add(row.Instance);
            }
        } else {
            foreach (var (_, instance, _, _) in entries) instanceList.Add(instance.Load());
        }
        cancellation.Check();
        Dictionary<TCard, List<TInstance>> results = [];
        try {
            Dictionary<TCard, List<TInstance>> original = [];
            List<TInstance> stars = [];
            foreach (TInstance instance in instanceList.ToList()) {
                if (!instance.IsStar || instance.CardCode == 1) continue;
                stars.Add(instance);
                instanceList.Remove(instance);
            }
            if (stars.Any()) original.Add(Card(-1), stars);
            Filter(ref instanceList, original, [0], 6);
            Filter(ref instanceList, original, [3], 5);
            Filter(ref instanceList, original, [6, 7, 8, 9], 2);
            List<TInstance> useful = [];
            List<TInstance> rubbish = [];
            Filter(ref instanceList, [5], rubbish);
            TInstance? largest = MeloongCore.Extensions.EnumerableExtensions.MaxBy(
                instanceList.Where(v => v.StateCode == 1 || v.StateCode == 2), v => v.ReleaseTime);
            if (largest != null && largest.StateCode == 2) {
                useful.Add(largest);
                instanceList.Remove(largest);
            }
            Filter(ref instanceList, [2], rubbish);
            Dictionary<string, TInstance> newer = [];
            List<int> drops = [];
            foreach (TInstance instance in instanceList) {
                if (!instance.Version.Valid) continue;
                if (!drops.Contains(instance.Version.Drop)) drops.Add(instance.Version.Drop);
                string key = instance.Version.Drop + "-" + instance.StateCode;
                if (!newer.ContainsKey(key)) {
                    newer.Add(key, instance);
                    continue;
                }
                if (instance.StateCode == 4) {
                    if (instance.Version.OptiFineCode > newer[key].Version.OptiFineCode) newer[key] = instance;
                } else if (instance.ReleaseTime > newer[key].ReleaseTime) newer[key] = instance;
            }
            foreach (int drop in drops) {
                string optifine = drop + "-4", vanilla = drop + "-1";
                if (newer.ContainsKey(optifine) && newer.ContainsKey(vanilla)) {
                    TInstance vanillaInstance = newer[vanilla];
                    TInstance optifineInstance = newer[optifine];
                    if (vanillaInstance.Version.Drop > optifineInstance.Version.Drop) {
                        useful.Add(vanillaInstance);
                        instanceList.Remove(vanillaInstance);
                    }
                    useful.Add(optifineInstance);
                    instanceList.Remove(optifineInstance);
                } else if (newer.ContainsKey(optifine)) {
                    useful.Add(newer[optifine]);
                    instanceList.Remove(newer[optifine]);
                } else if (newer.ContainsKey(vanilla)) {
                    useful.Add(newer[vanilla]);
                    instanceList.Remove(newer[vanilla]);
                }
            }
            rubbish.AddRange(instanceList);
            if (useful.Any()) original.Add(Card(3), useful);
            if (rubbish.Any()) original.Add(Card(4), rubbish);
            foreach (KeyValuePair<TCard, List<TInstance>> pair in original) {
                foreach (TInstance instance in pair.Value) {
                    TCard realType = instance.CardCode is < 1 or > 6 || LegacyMinecraftCodes.Number(pair.Key) == -1 ? pair.Key : instance.DisplayType;
                    if (!results.ContainsKey(realType)) results.Add(realType, []);
                    results[realType].Add(instance);
                }
            }
        } catch (Exception ex) when (!host.CatalogOnly && ex is not OperationCanceledException) {
            results.Clear();
            Logger.Error(ex, "分类版本列表失败");
        }
        Dictionary<TCard, List<TInstance>> sorted = [];
        foreach (int rule in new[] { -1, 2, 3, 4, 5, 6, 1 }) {
            if (results.ContainsKey(Card(rule))) sorted.Add(Card(rule), results[Card(rule)]);
        }
        results = sorted;
        foreach (int code in new[] { -1, 2, 3, 4, 5 }) {
            cancellation.Check();
            TCard cardType = Card(code);
            if (!results.ContainsKey(cardType)) continue;
            int ComponentCode(TInstance instance) {
                if (instance.Version.ForgelikeCode > 0) return instance.Version.ForgelikeCode;
                if (instance.Version.HasOptiFine) return instance.Version.OptiFineCode;
                return 0;
            }
            results[cardType] = LegacyMinecraftListOrder.SortByComparison(results[cardType], (left, right) => {
                cancellation.Token.ThrowIfCancellationRequested();
                if ((left.ReleaseTime.Year >= 2000 || right.ReleaseTime.Year >= 2000) && left.ReleaseTime != right.ReleaseTime)
                    return left.ReleaseTime > right.ReleaseTime;
                foreach (ModLoaders loader in new[] { ModLoaders.Fabric, ModLoaders.NeoForge, ModLoaders.Forge }) {
                    if (left.Version.ModLoaders.HasFlagF(loader) != right.Version.ModLoaders.HasFlagF(loader)) return left.Version.ModLoaders.HasFlagF(loader);
                }
                if (left.Version.HasOptiFine != right.Version.HasOptiFine) return left.Version.HasOptiFine;
                if (left.Version.ModLoaders.HasFlagF(ModLoaders.LiteLoader) != right.Version.ModLoaders.HasFlagF(ModLoaders.LiteLoader)) return left.Version.ModLoaders.HasFlagF(ModLoaders.LiteLoader);
                if (ComponentCode(left) != ComponentCode(right)) return ComponentCode(left) > ComponentCode(right);
                return Operators.CompareString(left.Name, right.Name, false) > 0;
            });
        }
        cancellation.Check();
        return results;
    }

    private static void Filter(ref List<TInstance> instances, Dictionary<TCard, List<TInstance>> target, int[] formula, int cardType) {
        List<TInstance> keep = instances.Where(v => formula.Contains(v.StateCode)).ToList();
        if (keep.Any()) {
            target.Add(Card(cardType), keep);
            instances = instances.Except(keep).ToList();
        }
    }
    private static void Filter(ref List<TInstance> instances, int[] formula, List<TInstance> keep) {
        keep.AddRange(instances.Where(v => formula.Contains(v.StateCode)));
        if (keep.Any()) instances = instances.Except(keep).ToList();
    }
}

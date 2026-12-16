// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PCLCS;

/// <summary>A platform project, never a filename, hash, slug or version ID.</summary>
public readonly record struct ResourceFavoriteIdentity(ResourcePlatforms Platform, string ProjectId) {
    public static bool TryCreate(ResourcePlatforms platform, string? projectId, out ResourceFavoriteIdentity identity) {
        identity = default;
        if (string.IsNullOrEmpty(projectId) || projectId != projectId!.Trim()) return false;
        if (platform == ResourcePlatforms.CurseForge) {
            if (!long.TryParse(projectId, NumberStyles.None, CultureInfo.InvariantCulture, out long number) || number <= 0) return false;
            projectId = number.ToString(CultureInfo.InvariantCulture);
        } else if (platform == ResourcePlatforms.Modrinth) {
            // Modrinth IDs use case-sensitive base62. Do not normalize their case.
            if (projectId.Length > 64 || projectId.Any(c => c is not (>= 'a' and <= 'z') and not (>= 'A' and <= 'Z') and not (>= '0' and <= '9'))) return false;
        } else return false;
        identity = new ResourceFavoriteIdentity(platform, projectId);
        return true;
    }
    public override string ToString() => ResourceProjectKey.Get(Platform, ProjectId);
}

/// <summary>Offline project metadata copied from an authoritative platform response/cache.</summary>
public sealed class ResourceFavorite {
    private readonly JObject project;
    public ResourceFavoriteIdentity Identity { get; }
    public ResourceTypes Types { get; }
    public string Name => (string?)project["FavoriteDisplayName"] ?? (string?)project["RawName"] ?? Identity.ProjectId;
    public string Description => (string?)project["Description"] ?? "";
    public DateTime SavedAt { get; }
    public IReadOnlyList<string> Tags { get; }
    public IReadOnlyList<string> KnownGameVersions { get; }
    public ModLoaders ModLoaders { get; }
    public IReadOnlyDictionary<string, ModLoaders> KnownVersionLoaders { get; }
    public bool KnownVersionLoadersPartial { get; }
    public JObject ProjectJson => (JObject)project.DeepClone();
    public const ResourceTypes SupportedTypes = ResourceTypes.Mod | ResourceTypes.ModPack | ResourceTypes.Map | ResourceTypes.DataPack | ResourceTypes.ResourcePack | ResourceTypes.Shader;

    internal bool SameSnapshotEntry(ResourceFavorite other) => Identity == other.Identity && SavedAt == other.SavedAt &&
        JToken.DeepEquals(project, other.project);

    private ResourceFavorite(ResourceFavoriteIdentity identity, ResourceTypes types, JObject metadata, DateTime savedAt) {
        Identity = identity; Types = types; project = (JObject)metadata.DeepClone(); SavedAt = savedAt;
        project["Id"] = identity.ProjectId;
        Tags = Array.AsReadOnly(((JArray)project["Tags"]!).Values<string>().Select(value => value!).ToArray());
        Dictionary<string, ModLoaders> versionLoaders = new(StringComparer.Ordinal);
        if (project["KnownVersionLoaders"] is JObject pairs) {
            foreach (JProperty pair in pairs.Properties()) {
                string label = pair.Name.Trim();
                ModLoaders loaders = (ModLoaders)pair.Value.ToObject<int>();
                if (ResourceFavoriteFilter.IsGameVersionLabel(label) && loaders != PCLCS.ModLoaders.None)
                    versionLoaders[label] = versionLoaders.TryGetValue(label, out ModLoaders existing) ? existing | loaders : loaders;
            }
        }
        KnownVersionLoaders = new ReadOnlyDictionary<string, ModLoaders>(versionLoaders);
        KnownVersionLoadersPartial = project["KnownVersionLoadersPartial"]?.Type == JTokenType.Boolean && project["KnownVersionLoadersPartial"]!.ToObject<bool>();
        KnownGameVersions = Array.AsReadOnly(((JArray?)project["KnownGameVersions"] ?? new JArray()).Values<string>()
            .Concat(versionLoaders.Keys)
            .Where(value => value is not null && ResourceFavoriteFilter.IsGameVersionLabel(value)).Select(value => value!).Distinct(StringComparer.Ordinal).ToArray());
        ModLoaders = versionLoaders.Values.Aggregate((ModLoaders?)project["ModLoaders"]?.ToObject<int>() ?? PCLCS.ModLoaders.None, (current, value) => current | value);
    }
    public static IReadOnlyDictionary<string, ModLoaders> BuildVersionLoaders(IEnumerable<ResourceVersionModelData> versions, bool requireDownloadAvailable = true) =>
        BuildVersionLoaders(versions, out _, requireDownloadAvailable);
    public static IReadOnlyDictionary<string, ModLoaders> BuildVersionLoaders(IEnumerable<ResourceVersionModelData> versions, out bool partial, bool requireDownloadAvailable = true) {
        Dictionary<string, ModLoaders> pairs = new(StringComparer.Ordinal);
        partial = false;
        foreach (ResourceVersionModelData version in versions) {
            if (version is null || (requireDownloadAvailable && !version.DownloadAvailable) ||
                (version.ResourceType & ResourceTypes.Mod) == 0)
                continue;
            IEnumerable<string>? gameVersions = version.ExactGameVersions is { Count: > 0 } exact ? exact : version.GameVersions;
            if (gameVersions is null) continue;
            if (version.ModLoaders == PCLCS.ModLoaders.None) {
                if (gameVersions.Any(raw => ResourceFavoriteFilter.IsGameVersionLabel(raw?.Trim() ?? "")))
                    partial = true;
                continue;
            }
            foreach (string raw in gameVersions) {
                string label = raw?.Trim() ?? "";
                if (!ResourceFavoriteFilter.IsGameVersionLabel(label)) continue;
                pairs[label] = pairs.TryGetValue(label, out ModLoaders existing) ? existing | version.ModLoaders : version.ModLoaders;
            }
        }
        return new ReadOnlyDictionary<string, ModLoaders>(pairs);
    }
    public static void WriteVersionLoaders(JObject metadata, IReadOnlyDictionary<string, ModLoaders> versionLoaders, bool partial = false) {
        JObject pairs = new();
        foreach (var pair in versionLoaders.OrderBy(item => item.Key, StringComparer.Ordinal)) {
            string label = pair.Key.Trim();
            ModLoaders loaders = pair.Value & PCLCS.ModLoaders.All;
            if (ResourceFavoriteFilter.IsGameVersionLabel(label) && loaders != PCLCS.ModLoaders.None)
                pairs[label] = (int)loaders;
        }
        if (pairs.Count == 0) metadata.Remove("KnownVersionLoaders");
        else metadata["KnownVersionLoaders"] = pairs;
        if (partial) metadata["KnownVersionLoadersPartial"] = true;
        else metadata.Remove("KnownVersionLoadersPartial");
    }
    private static int ReadLoaderMask(JToken token) {
        if (token.Type != JTokenType.Integer) throw new InvalidDataException("收藏项目的版本信息损坏。");
        long raw;
        try { raw = token.ToObject<long>(); }
        catch (Exception error) when (error is OverflowException or JsonException) { throw new InvalidDataException("收藏项目的加载器信息损坏。"); }
        if (raw < 0 || raw > int.MaxValue || (((int)raw) & ~(int)PCLCS.ModLoaders.All) != 0)
            throw new InvalidDataException("收藏项目的加载器信息损坏。");
        return (int)raw;
    }
    public static ResourceFavorite FromMetadata(JObject metadata, DateTime savedAt) {
        if (metadata["Platform"]?.Type != JTokenType.Integer || metadata["Types"]?.Type != JTokenType.Integer || metadata["Id"]?.Type != JTokenType.String ||
            !ResourceFavoriteIdentity.TryCreate((ResourcePlatforms)(int)metadata["Platform"]!, (string?)metadata["Id"], out var identity))
            throw new InvalidDataException("收藏缺少有效的平台项目身份。");
        var types = (ResourceTypes)(int)metadata["Types"]!;
        if ((types & SupportedTypes) == 0 || (types & ~SupportedTypes) != 0 || metadata["Tags"] is not JArray || metadata["Drops"] is not (null or JArray) ||
            metadata["LastUpdate"] is null || metadata["DownloadCount"]?.Type != JTokenType.Integer || metadata["RawName"]?.Type != JTokenType.String || string.IsNullOrWhiteSpace((string?)metadata["RawName"]) ||
            new[] { "Slug", "Description", "Website", "LogoUrl", "FavoriteDisplayName" }.Any(key => metadata[key] is { Type: not (JTokenType.String or JTokenType.Null) }) ||
            ((JArray)metadata["Tags"]!).Any(value => value.Type != JTokenType.String) ||
            metadata["ModLoaders"] is { Type: not JTokenType.Integer } || metadata["CurseForgeFileIds"] is not (null or JArray) ||
            metadata["KnownGameVersions"] is not (null or JArray) || metadata["KnownGameVersions"] is JArray known && known.Any(value => value.Type != JTokenType.String) ||
            metadata["KnownVersionLoaders"] is not (null or JObject) ||
            metadata["KnownVersionLoadersPartial"] is { Type: not (JTokenType.Boolean or JTokenType.Null) })
            throw new InvalidDataException("收藏项目的资源信息不完整。");
        _ = metadata["LastUpdate"]!.ToObject<DateTime>();
        _ = metadata["DownloadCount"]!.ToObject<int>();
        if (metadata["ModLoaders"] is not null) _ = ReadLoaderMask(metadata["ModLoaders"]!);
        foreach (string field in new[] { "Drops", "CurseForgeFileIds" }) {
            if (metadata[field] is not JArray numbers) continue;
            foreach (JToken number in numbers) {
                if (number.Type != JTokenType.Integer) throw new InvalidDataException("收藏项目的版本信息损坏。");
                _ = number.ToObject<int>();
            }
        }
        if (metadata["KnownVersionLoaders"] is JObject versionLoaders) {
            foreach (JProperty pair in versionLoaders.Properties()) {
                _ = ReadLoaderMask(pair.Value);
            }
        }
        return new ResourceFavorite(identity, types, metadata, savedAt);
    }
    public bool Matches(ResourceTypes? type, string? search) => (!type.HasValue || (Types & type.Value) != 0) &&
        (string.IsNullOrWhiteSpace(search) || (Name + "\n" + (string?)project["RawName"] + "\n" + Description + "\n" + (string?)project["Slug"] + "\n" + Identity.Platform)
            .IndexOf(search!.Trim(), StringComparison.OrdinalIgnoreCase) >= 0);
}

/// <summary>Compatibility confidence for a favorite under the active filter.</summary>
public enum ResourceFavoriteCompatibilityState {
    Mismatch = 0,
    Exact = 1,
    Unverified = 2
}

/// <summary>Project metadata filters; unknown compatibility never becomes an exact match.</summary>
public sealed class ResourceFavoriteFilter {
    public ResourceTypes? Category { get; init; }
    public string? Name { get; init; }
    public ResourcePlatforms Source { get; init; } = ResourcePlatforms.Any;
    public string? Tag { get; init; }
    public string? GameVersion { get; init; }
    public ModLoaders Loader { get; init; }
    public ResourceFavoriteCompatibilityState Evaluate(ResourceFavorite entry, bool ignoreCategory = false,
        IReadOnlyDictionary<string, ModLoaders>? verifiedVersionLoaders = null,
        bool verifiedVersionLoadersPartial = false) {
        if (!entry.Matches(ignoreCategory ? null : Category, Name) ||
            (Source & entry.Identity.Platform) == 0 ||
            (!string.IsNullOrEmpty(Tag) && !entry.Tags.Contains(Tag!, StringComparer.Ordinal)))
            return ResourceFavoriteCompatibilityState.Mismatch;
        string? version = string.IsNullOrWhiteSpace(GameVersion) ? null : GameVersion!.Trim();
        bool hasVersion = version is not null;
        bool hasLoader = Loader != ModLoaders.None;
        if (!hasVersion && !hasLoader) return ResourceFavoriteCompatibilityState.Exact;
        if (hasLoader && (entry.Types & ResourceTypes.Mod) == 0) return ResourceFavoriteCompatibilityState.Mismatch;
        if (hasVersion && !hasLoader) {
            bool known = entry.KnownGameVersions.Contains(version!, StringComparer.Ordinal) ||
                verifiedVersionLoaders is not null && verifiedVersionLoaders.ContainsKey(version!);
            return known ? ResourceFavoriteCompatibilityState.Exact : ResourceFavoriteCompatibilityState.Mismatch;
        }
        if (!hasVersion) {
            ModLoaders loaders = verifiedVersionLoaders is null
                ? entry.ModLoaders
                : verifiedVersionLoaders.Values.Aggregate(entry.ModLoaders, (current, value) => current | value);
            return (loaders & Loader) == Loader ? ResourceFavoriteCompatibilityState.Exact : ResourceFavoriteCompatibilityState.Mismatch;
        }
        // Both game version and Mod loader are specified: check file-level pairs whenever available.
        if (verifiedVersionLoaders is not null) {
            if (verifiedVersionLoaders.TryGetValue(version!, out ModLoaders verified) && (verified & Loader) == Loader)
                return ResourceFavoriteCompatibilityState.Exact;
            if (!verifiedVersionLoadersPartial)
                return ResourceFavoriteCompatibilityState.Mismatch;
            ModLoaders combinedLoaders = verifiedVersionLoaders.Values.Aggregate(entry.ModLoaders, (current, value) => current | value);
            bool versionKnown = entry.KnownGameVersions.Contains(version!, StringComparer.Ordinal) || verifiedVersionLoaders.ContainsKey(version!);
            return versionKnown && (combinedLoaders == ModLoaders.None || (combinedLoaders & Loader) == Loader)
                ? ResourceFavoriteCompatibilityState.Unverified
                : ResourceFavoriteCompatibilityState.Mismatch;
        }
        if (entry.KnownVersionLoaders.Count > 0) {
            if (entry.KnownVersionLoaders.TryGetValue(version!, out ModLoaders paired) && (paired & Loader) == Loader)
                return ResourceFavoriteCompatibilityState.Exact;
            if (!entry.KnownVersionLoadersPartial)
                return ResourceFavoriteCompatibilityState.Mismatch;
        }
        bool knownVersion = entry.KnownGameVersions.Contains(version!, StringComparer.Ordinal);
        bool possibleLoader = (entry.ModLoaders & Loader) == Loader ||
            (entry.KnownVersionLoadersPartial && entry.ModLoaders == ModLoaders.None);
        return knownVersion && possibleLoader
            ? ResourceFavoriteCompatibilityState.Unverified
            : ResourceFavoriteCompatibilityState.Mismatch;
    }
    public bool Matches(ResourceFavorite entry, bool ignoreCategory = false) =>
        Evaluate(entry, ignoreCategory) != ResourceFavoriteCompatibilityState.Mismatch;
    public bool Matches(ResourceFavorite entry, bool ignoreCategory, bool includeUnverified,
        IReadOnlyDictionary<string, ModLoaders>? verifiedVersionLoaders = null,
        bool verifiedVersionLoadersPartial = false) {
        var state = Evaluate(entry, ignoreCategory, verifiedVersionLoaders, verifiedVersionLoadersPartial);
        return state == ResourceFavoriteCompatibilityState.Exact || (includeUnverified && state == ResourceFavoriteCompatibilityState.Unverified);
    }
    // Dotted release/beta labels and weekly snapshots. Base62 version IDs lack either shape.
    public static bool IsGameVersionLabel(string value) => !string.IsNullOrWhiteSpace(value) &&
        (System.Text.RegularExpressions.Regex.IsMatch(value, @"^(?:[a-z]?\d+\.)\d+(?:[.a-z0-9_+\-]*)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ||
         System.Text.RegularExpressions.Regex.IsMatch(value, @"^\d{2}w\d{2}[a-z]$", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
}

/// <summary>
/// One launcher-wide JSON store. Reads are cached; a mutation re-reads under a process/file
/// lock and only publishes its snapshot after an atomic save. A corrupt file is never replaced.
/// </summary>
public sealed class ResourceFavoriteStore {
    public const int MaxCount = 2000;
    public const int MaxBytes = 8 * 1024 * 1024;
    private static readonly Lazy<ResourceFavoriteStore> LauncherStore = new(() =>
        new ResourceFavoriteStore(Path.Combine(MeloongCore.Paths.Base, "PCL", "ResourceFavorites.json")));
    private static readonly ConcurrentDictionary<string, object> Gates = new(StringComparer.OrdinalIgnoreCase);
    private readonly string path;
    private readonly object gate;
    private readonly object cacheGate = new();
    private readonly Action<string, string> write;
    private readonly ConcurrentDictionary<ResourceFavoriteIdentity, byte> pendingToggles = new();
    private int activeToggles;
    private IReadOnlyList<ResourceFavorite> snapshot = Array.Empty<ResourceFavorite>();
    private HashSet<ResourceFavoriteIdentity> identities = new();
    private bool loaded;
    public Exception? LoadError { get; private set; }
    public Exception? LastOperationError { get; private set; }
    public event EventHandler<EventArgs>? Changed;

    public ResourceFavoriteStore(string path, Action<string, string>? atomicWrite = null) {
        this.path = Path.GetFullPath(path); gate = Gates.GetOrAdd(this.path, _ => new object());
        write = atomicWrite ?? AtomicWrite;
    }
    public static ResourceFavoriteStore LauncherWide => LauncherStore.Value;
    public int PendingToggleCount => Volatile.Read(ref activeToggles);
    public bool IsTogglePending(ResourceFavoriteIdentity identity) => pendingToggles.ContainsKey(identity);

    public IDisposable? TryBeginToggle(ResourceFavoriteIdentity identity) {
        if (!pendingToggles.TryAdd(identity, 0)) return null;
        Interlocked.Increment(ref activeToggles);
        NotifyChanged();
        return new ToggleLease(this, identity);
    }

    public IReadOnlyList<ResourceFavorite> Snapshot { get { lock (cacheGate) { EnsureLoaded(); return snapshot; } } }
    public bool TryGetCachedSnapshot(out IReadOnlyList<ResourceFavorite> entries, out Exception? error) {
        lock (cacheGate) {
            entries = snapshot;
            error = LoadError ?? LastOperationError;
            return loaded;
        }
    }
    public bool Contains(ResourceFavoriteIdentity identity) { lock (cacheGate) { EnsureLoaded(); return identities.Contains(identity); } }
    public bool Reload() {
        bool success;
        lock (gate) {
            try {
                var entries = Read();
                IReadOnlyList<ResourceFavorite> previous;
                lock (cacheGate) previous = snapshot;
                bool unchanged = SameSnapshot(previous, entries);
                lock (cacheGate) {
                    if (!unchanged || !ReferenceEquals(snapshot, previous)) Publish(entries);
                    loaded = true;
                    LoadError = null;
                    LastOperationError = null;
                }
                success = true;
            } catch (Exception error) {
                lock (cacheGate) { loaded = true; LoadError = error; }
                success = false;
            }
        }
        NotifyChanged();
        return success;
    }
    private static bool SameSnapshot(IReadOnlyList<ResourceFavorite> previous, IReadOnlyList<ResourceFavorite> current) {
        if (previous.Count != current.Count) return false;
        for (int index = 0; index < current.Count; index++)
            if (!previous[index].SameSnapshotEntry(current[index])) return false;
        return true;
    }
    private void EnsureLoaded() {
        if (loaded) return;
        try { Publish(Read()); LoadError = null; }
        catch (Exception error) { LoadError = error; } // Preserve the last good in-memory view too.
        loaded = true;
    }
    public bool TryToggle(ResourceFavorite project, out bool favorited, out Exception? error) {
        lock (gate) {
            lock (cacheGate) { EnsureLoaded(); favorited = identities.Contains(project.Identity); }
            error = null;
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using FileStream lease = AcquireFileLock();
                // Never save over unrecognized/malformed data, including external edits.
                var current = Read().ToList();
                int index = current.FindIndex(value => value.Identity == project.Identity);
                bool next = index < 0;
                if (next) {
                    if (current.Count >= MaxCount) throw new InvalidDataException("收藏数量已达上限。");
                    current.Insert(0, project);
                } else current.RemoveAt(index);
                string serialized = Serialize(current);
                if (Encoding.UTF8.GetByteCount(serialized) > MaxBytes) throw new InvalidDataException("收藏数据已达上限。");
                write(path, serialized);
                lock (cacheGate) { Publish(current); loaded = true; LoadError = null; LastOperationError = null; }
                favorited = next;
            } catch (Exception failure) {
                error = failure;
                lock (cacheGate) { LastOperationError = failure; favorited = identities.Contains(project.Identity); }
                return false;
            }
        }
        NotifyChanged();
        return true;
    }

    /// <summary>Remove the selected identities in a single save, including concurrent on-disk changes.</summary>
    public bool TryRemove(IEnumerable<ResourceFavoriteIdentity> selection, out int removed, out Exception? error) {
        var selected = selection.ToHashSet();
        removed = 0;
        error = null;
        if (selected.Count == 0) return true;
        lock (gate) {
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using FileStream lease = AcquireFileLock();
                var current = Read();
                var remaining = current.Where(entry => !selected.Contains(entry.Identity)).ToArray();
                int count = current.Count - remaining.Length;
                if (count > 0) write(path, Serialize(remaining));
                lock (cacheGate) { Publish(remaining); loaded = true; LoadError = null; LastOperationError = null; }
                removed = count;
            } catch (Exception failure) {
                error = failure;
                lock (cacheGate) { LastOperationError = failure; }
            }
        }
        NotifyChanged();
        return error is null;
    }

    private void NotifyChanged() {
        // A stale/detached view must not turn an already committed save into failure.
        if (Changed is { } callbacks)
            foreach (EventHandler<EventArgs> callback in callbacks.GetInvocationList())
                try { callback(this, EventArgs.Empty); } catch { }
    }

    private sealed class ToggleLease(ResourceFavoriteStore owner, ResourceFavoriteIdentity identity) : IDisposable {
        private ResourceFavoriteStore? store = owner;
        public void Dispose() {
            var current = Interlocked.Exchange(ref store, null);
            if (current is null) return;
            current.pendingToggles.TryRemove(identity, out _);
            try { current.NotifyChanged(); }
            finally { Interlocked.Decrement(ref current.activeToggles); }
        }
    }
    private void Publish(IEnumerable<ResourceFavorite> entries) {
        ResourceFavorite[] items = entries.ToArray();
        snapshot = new ReadOnlyCollection<ResourceFavorite>(items);
        identities = new HashSet<ResourceFavoriteIdentity>(items.Select(value => value.Identity));
    }
    private IReadOnlyList<ResourceFavorite> Read() {
        if (!File.Exists(path)) return Array.Empty<ResourceFavorite>();
        if (new FileInfo(path).Length > MaxBytes) throw new InvalidDataException("收藏文件过大。");
        JObject root;
        using (var reader = new JsonTextReader(new StreamReader(path, Encoding.UTF8)) { DateParseHandling = DateParseHandling.DateTime }) {
            root = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if (reader.Read()) throw new InvalidDataException("收藏文件包含多余内容。");
        }
        if (root["Schema"]?.Type != JTokenType.Integer || (int)root["Schema"]! != 1 || root["Projects"] is not JArray projects || projects.Count > MaxCount)
            throw new InvalidDataException("无法识别收藏文件格式。");
        List<ResourceFavorite> result = new(); HashSet<ResourceFavoriteIdentity> seen = new();
        foreach (JToken item in projects) {
            if (item is not JObject value || value["Project"] is not JObject project || value["SavedAt"] is null) throw new InvalidDataException("收藏项目数据损坏。");
            ResourceFavorite entry = ResourceFavorite.FromMetadata(project, value["SavedAt"]!.ToObject<DateTime>());
            if (!seen.Add(entry.Identity)) throw new InvalidDataException("收藏文件包含重复项目。");
            result.Add(entry);
        }
        return result;
    }
    private static string Serialize(IEnumerable<ResourceFavorite> entries) => new JObject {
        ["Schema"] = 1,
        ["Projects"] = new JArray(entries.Select(entry => new JObject { ["SavedAt"] = entry.SavedAt, ["Project"] = entry.ProjectJson }))
    }.ToString(Formatting.Indented);
    private FileStream AcquireFileLock() {
        for (int attempt = 0; ; attempt++) {
            try { return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (attempt < 100) { Thread.Sleep(20); }
        }
    }
    private static void AtomicWrite(string path, string serialized) {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            using (FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                byte[] bytes = new UTF8Encoding(false).GetBytes(serialized); stream.Write(bytes, 0, bytes.Length); stream.Flush(true);
            }
            if (File.Exists(path)) File.Replace(temporary, path, null); else File.Move(temporary, path);
        } finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}

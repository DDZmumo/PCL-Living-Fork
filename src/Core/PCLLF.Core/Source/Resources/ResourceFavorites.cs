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
public sealed partial class ResourceFavorite {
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
    public static IReadOnlyDictionary<string, ModLoaders> BuildVersionLoaders(IEnumerable<ResourceVersionModelData> versions, out bool partial, bool requireDownloadAvailable = true) =>
        BuildVersionLoaders(versions, out partial, requireDownloadAvailable, includeUnattributed: false);

    internal static IReadOnlyDictionary<string, ModLoaders> BuildVersionLoaders(IEnumerable<ResourceVersionModelData> versions,
        out bool partial, bool requireDownloadAvailable, bool includeUnattributed) {
        Dictionary<string, ModLoaders> pairs = new(StringComparer.Ordinal);
        partial = false;
        foreach (ResourceVersionModelData version in versions) {
            if (version is null || (requireDownloadAvailable && !version.DownloadAvailable) ||
                (version.ResourceType & ResourceTypes.Mod) == 0)
                continue;
            IEnumerable<string>? gameVersions = version.ExactGameVersions is { Count: > 0 } exact ? exact : version.GameVersions;
            if (gameVersions is null) {
                partial = true;
                continue;
            }
            if (version.ModLoaders == PCLCS.ModLoaders.None) {
                partial = true;
                if (!includeUnattributed) continue;
            }
            bool addedLabel = false;
            foreach (string raw in gameVersions) {
                string label = raw?.Trim() ?? "";
                if (!ResourceFavoriteFilter.IsGameVersionLabel(label)) continue;
                addedLabel = true;
                pairs[label] = pairs.TryGetValue(label, out ModLoaders existing) ? existing | version.ModLoaders : version.ModLoaders;
            }
            if (!addedLabel) partial = true;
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
            metadata["CurseForgeFileIdsV2"] is not (null or JArray) ||
            metadata["KnownGameVersions"] is not (null or JArray) || metadata["KnownGameVersions"] is JArray known && known.Any(value => value.Type != JTokenType.String) ||
            metadata["KnownVersionLoaders"] is not (null or JObject) ||
            metadata["KnownVersionLoadersPartial"] is { Type: not (JTokenType.Boolean or JTokenType.Null) })
            throw new InvalidDataException("收藏项目的资源信息不完整。");
        _ = metadata["LastUpdate"]!.ToObject<DateTime>();
        _ = metadata["DownloadCount"]!.ToObject<int>();
        if (metadata["ModLoaders"] is not null) _ = ReadLoaderMask(metadata["ModLoaders"]!);
        foreach (string field in new[] { "Drops", "CurseForgeFileIds", "CurseForgeFileIdsV2" }) {
            if (metadata[field] is not JArray numbers) continue;
            foreach (JToken number in numbers) {
                if (number.Type != JTokenType.Integer) throw new InvalidDataException("收藏项目的版本信息损坏。");
                if (field == "Drops") _ = number.ToObject<int>();
                else _ = ResourceVersionRules.CurseForgeFileId(number.ToString());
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
    // Evaluate all rows against the same cache revision. OrderBy is stable, so neither
    // client reorders projects with equal compatibility confidence.
    public (ResourceFavorite Entry, ResourceFavoriteCompatibilityState State)[] Query<TVersion>(
        IEnumerable<ResourceFavorite> entries, ResourceVersionListCache<TVersion> versions,
        out long versionRevision) where TVersion : ResourceVersionModelData {
        var snapshot = versions.Snapshot(out versionRevision);
        return entries.Select(entry => (Entry: entry, State: EvaluateCached(entry, snapshot)))
            .Where(item => item.State != ResourceFavoriteCompatibilityState.Mismatch)
            .OrderBy(item => item.State == ResourceFavoriteCompatibilityState.Unverified)
            .ToArray();
    }

    public ResourceFavoriteCompatibilityState EvaluateCached<TVersion>(ResourceFavorite entry,
        IReadOnlyDictionary<string, List<TVersion>> snapshot) where TVersion : ResourceVersionModelData {
        string key = ResourceProjectKey.Get(entry.Identity.Platform, entry.Identity.ProjectId);
        if (!snapshot.TryGetValue(key, out var versions)) return Evaluate(entry);
        // A zero loader mask proves version presence only. Keep it out of persisted pairs.
        var pairs = ResourceFavorite.BuildVersionLoaders(versions, out bool partial, requireDownloadAvailable: true, includeUnattributed: true);
        return Evaluate(entry, verifiedVersionLoaders: pairs, verifiedVersionLoadersPartial: partial);
    }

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
            if ((loaders & Loader) == Loader) return ResourceFavoriteCompatibilityState.Exact;
            bool partial = verifiedVersionLoaders is null ? entry.KnownVersionLoadersPartial : verifiedVersionLoadersPartial;
            return partial ? ResourceFavoriteCompatibilityState.Unverified : ResourceFavoriteCompatibilityState.Mismatch;
        }
        // Both game version and Mod loader are specified: check file-level pairs whenever available.
        if (verifiedVersionLoaders is not null) {
            if (verifiedVersionLoaders.TryGetValue(version!, out ModLoaders verified) && (verified & Loader) == Loader)
                return ResourceFavoriteCompatibilityState.Exact;
            if (!verifiedVersionLoadersPartial)
                return ResourceFavoriteCompatibilityState.Mismatch;
            bool versionKnown = entry.KnownGameVersions.Contains(version!, StringComparer.Ordinal) || verifiedVersionLoaders.ContainsKey(version!);
            return versionKnown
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
        if (entry.KnownVersionLoadersPartial) {
            return knownVersion
                ? ResourceFavoriteCompatibilityState.Unverified
                : ResourceFavoriteCompatibilityState.Mismatch;
        }
        return knownVersion && (entry.ModLoaders & Loader) == Loader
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

/// <summary>A named, read-only collection of project identities. A project can appear in more than one group.</summary>
public sealed class ResourceFavoriteGroup {
    public string Name { get; }
    public IReadOnlyCollection<ResourceFavoriteIdentity> Members { get; }

    internal ResourceFavoriteGroup(string name, HashSet<ResourceFavoriteIdentity> members) {
        Name = name;
        Members = Array.AsReadOnly(members.ToArray());
    }
}

/// <summary>One immutable publication of projects and their overlapping folder memberships.</summary>
public sealed class ResourceFavoriteCatalog {
    private readonly HashSet<ResourceFavoriteIdentity> identities;
    private readonly Dictionary<string, HashSet<ResourceFavoriteIdentity>> groupIndex;
    private readonly HashSet<ResourceFavoriteIdentity> grouped;
    public IReadOnlyList<ResourceFavorite> Entries { get; }
    public IReadOnlyList<ResourceFavoriteGroup> Groups { get; }
    public int UngroupedCount => Entries.Count - grouped.Count;

    internal ResourceFavoriteCatalog(List<ResourceFavorite> entries, Dictionary<string, HashSet<ResourceFavoriteIdentity>> groups) {
        Entries = entries.AsReadOnly();
        identities = entries.Select(value => value.Identity).ToHashSet();
        groupIndex = groups;
        grouped = groups.Values.SelectMany(members => members).ToHashSet();
        Groups = Array.AsReadOnly(groups.Select(pair => new ResourceFavoriteGroup(pair.Key, pair.Value)).ToArray());
    }

    public bool Contains(ResourceFavoriteIdentity id) => identities.Contains(id);

    /// <summary>Null selects all favorites. The empty string selects favorites outside all named groups.</summary>
    public bool InGroup(string? name, ResourceFavoriteIdentity id) {
        if (!Contains(id)) return false;
        if (name is null) return true;
        if (name.Length == 0) return !grouped.Contains(id);
        return groupIndex.TryGetValue(name, out var members) && members.Contains(id);
    }

    public IReadOnlyList<ResourceFavorite> SelectGroup(string? name) =>
        name is null ? Entries : Entries.Where(item => InGroup(name, item.Identity)).ToArray();

    public string? ResolveGroup(string? name) => string.IsNullOrEmpty(name) ? name :
        Groups.FirstOrDefault(group => string.Equals(group.Name, name, StringComparison.OrdinalIgnoreCase))?.Name;
}

/// <summary>
/// One launcher-wide JSON store. Reads are cached; a mutation re-reads under a process/file
/// lock and only publishes its snapshot after an atomic save. A corrupt file is never replaced.
/// </summary>
public sealed partial class ResourceFavoriteStore {
    public const int MaxCount = 2000;
    public const int MaxBytes = 8 * 1024 * 1024;
    private static readonly ConcurrentDictionary<string, object> Gates = new(StringComparer.OrdinalIgnoreCase);
    private readonly string path;
    private readonly object gate;
    private readonly object cacheGate = new();
    private readonly Action<string, string> write;
    private readonly ConcurrentDictionary<ResourceFavoriteIdentity, byte> pendingToggles = new();
    private int activeToggles;
    private ResourceFavoriteCatalog catalog = new([], new(StringComparer.OrdinalIgnoreCase));
    private bool loaded;
    public Exception? LoadError { get; private set; }
    public Exception? LastOperationError { get; private set; }
    public event EventHandler<EventArgs>? Changed;

    public ResourceFavoriteStore(string path, Action<string, string>? atomicWrite = null) {
        this.path = Path.GetFullPath(path); gate = Gates.GetOrAdd(this.path, _ => new object());
        write = atomicWrite ?? AtomicWrite;
    }
    internal string FilePath => path;
    public int PendingToggleCount => Volatile.Read(ref activeToggles);
    public bool IsTogglePending(ResourceFavoriteIdentity identity) => pendingToggles.ContainsKey(identity);

    public IDisposable? TryBeginToggle(ResourceFavoriteIdentity identity) {
        if (!pendingToggles.TryAdd(identity, 0)) return null;
        Interlocked.Increment(ref activeToggles);
        NotifyChanged();
        return new ToggleLease(this, identity);
    }

    public ResourceFavoriteCatalog Catalog { get { lock (cacheGate) { EnsureLoaded(); return catalog; } } }
    public IReadOnlyList<ResourceFavorite> Snapshot => Catalog.Entries;
    public IReadOnlyList<ResourceFavoriteGroup> Groups => Catalog.Groups;
    public bool InGroup(string? name, ResourceFavoriteIdentity id) => Catalog.InGroup(name, id);
    public bool Contains(ResourceFavoriteIdentity identity) => Catalog.Contains(identity);

    public bool TryGetCachedCatalog(out ResourceFavoriteCatalog current, out Exception? error) {
        lock (cacheGate) {
            current = catalog;
            error = LoadError ?? LastOperationError;
            return loaded;
        }
    }

    public bool TryGetCachedSnapshot(out IReadOnlyList<ResourceFavorite> entries, out Exception? error) {
        bool available = TryGetCachedCatalog(out var current, out error);
        entries = current.Entries;
        return available;
    }

    public bool Reload() {
        bool success;
        lock (gate) {
            try {
                UpdateCache(Read(), changed: false);
                success = true;
            } catch (Exception error) {
                lock (cacheGate) { loaded = true; LoadError = error; }
                success = false;
            }
        }
        NotifyChanged();
        return success;
    }
    // Keep the view's snapshot stable when a reload or repeated import is a no-op.
    // Comparing immutable views outside cacheGate keeps UI reads independent of deep metadata comparison.
    private void UpdateCache(Document data, bool changed) {
        ResourceFavoriteCatalog previous;
        lock (cacheGate) previous = catalog;
        bool publish = changed || !SameSnapshot(previous.Entries, data.Projects) || !data.HasSameGroups(previous.Groups);
        lock (cacheGate) {
            if (publish || !ReferenceEquals(catalog, previous)) Publish(data);
            loaded = true;
            LoadError = null;
            LastOperationError = null;
        }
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
    private sealed class Document {
        public readonly List<ResourceFavorite> Projects = new();
        public readonly Dictionary<string, HashSet<ResourceFavoriteIdentity>> Groups = new(StringComparer.OrdinalIgnoreCase);

        public bool HasSameGroups(IReadOnlyList<ResourceFavoriteGroup> previous) {
            if (Groups.Count != previous.Count) return false;
            int i = 0;
            foreach (var pair in Groups) {
                var group = previous[i++];
                if (pair.Key != group.Name || !pair.Value.SetEquals(group.Members)) return false;
            }
            return true;
        }
        public HashSet<ResourceFavoriteIdentity> RequireGroup(string name) =>
            Groups.TryGetValue(name, out var members) ? members : throw new InvalidOperationException("收藏夹不存在。");

        public HashSet<ResourceFavoriteIdentity> AddGroup(string name) {
            if (Groups.ContainsKey(name)) throw new InvalidOperationException("收藏夹名称已存在。");
            if (Groups.Count >= MaxGroups) throw new InvalidOperationException("收藏夹数量已达上限。");
            var members = new HashSet<ResourceFavoriteIdentity>();
            Groups.Add(name, members);
            return members;
        }
    }

    public const int MaxGroups = 200;
    public const int MaxGroupNameLength = 64;
    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase) {
        "全部收藏", "默认收藏夹", "All favorites", "Default folder"
    };
    public static string ValidateGroupName(string name) {
        string value = name?.Trim() ?? "";
        if (value.Length == 0 || value.Length > MaxGroupNameLength || value.Any(char.IsControl))
            throw new ArgumentException("收藏夹名称应为 1 至 64 个字符，不能包含控制字符。");
        if (ReservedNames.Contains(value)) throw new ArgumentException("不能使用系统收藏夹的名称。");
        return value;
    }

    public void CreateGroup(string name) => CreateGroup(name, Array.Empty<ResourceFavoriteIdentity>());

    public void CreateGroup(string name, IEnumerable<ResourceFavoriteIdentity> ids) {
        name = ValidateGroupName(name);
        var selection = ids.ToHashSet();
        Change(data => {
            selection.IntersectWith(data.Projects.Select(project => project.Identity));
            data.AddGroup(name).UnionWith(selection);
            return true;
        });
    }

    public void RenameGroup(string name, string newName) {
        name = ValidateGroupName(name);
        newName = ValidateGroupName(newName);
        Change(data => {
            var members = data.RequireGroup(name);
            if (data.Groups.Keys.Contains(newName, StringComparer.Ordinal) && name.Equals(newName, StringComparison.OrdinalIgnoreCase)) return false;
            data.Groups.Remove(name);
            if (data.Groups.ContainsKey(newName)) throw new InvalidOperationException("收藏夹名称已存在。");
            data.Groups.Add(newName, members);
            return true;
        });
    }

    public void DeleteGroup(string name) {
        name = ValidateGroupName(name);
        Change(data => {
            if (!data.Groups.Remove(name)) throw new InvalidOperationException("收藏夹不存在。");
            return true;
        });
    }

    public void SetGroupMembers(string name, IEnumerable<ResourceFavoriteIdentity> ids, bool add) {
        name = ValidateGroupName(name);
        var selection = ids.ToHashSet();
        Change(data => {
            var members = data.RequireGroup(name);
            int before = members.Count;
            if (add) {
                // Recheck on disk: another launcher may have removed these favorites since selection.
                selection.IntersectWith(data.Projects.Select(project => project.Identity));
                members.UnionWith(selection);
            } else members.ExceptWith(selection);
            return before != members.Count;
        });
    }

    /// <summary>Merge without overwriting existing offline metadata, notes or unrelated memberships.</summary>
    public void ImportGroup(string name, IEnumerable<ResourceFavorite> entries) {
        if (name != "") name = ValidateGroupName(name);
        var imported = entries.ToArray();
        Change(data => {
            var known = data.Projects.Select(project => project.Identity).ToHashSet();
            var added = imported.Where(project => known.Add(project.Identity)).ToArray();
            data.Projects.InsertRange(0, added);
            if (name == "") return added.Length > 0;
            bool create = !data.Groups.TryGetValue(name, out var members);
            members ??= data.AddGroup(name);
            int before = members.Count;
            members.UnionWith(imported.Select(project => project.Identity));
            return create || before != members.Count;
        });
    }

    private bool Toggle(ResourceFavorite project, CancellationToken cancellation) {
        bool next = false;
        Change(data => {
            int index = data.Projects.FindIndex(value => value.Identity == project.Identity);
            next = index < 0;
            if (next) data.Projects.Insert(0, project);
            else {
                data.Projects.RemoveAt(index);
                foreach (var group in data.Groups.Values) group.Remove(project.Identity);
            }
            return true;
        }, cancellation);
        return next;
    }

    public bool TryToggle(ResourceFavorite project, out bool favorited, out Exception? error) {
        try {
            favorited = Toggle(project, default);
            error = null;
            return true;
        } catch (Exception failure) {
            error = failure;
            favorited = Contains(project.Identity);
            return false;
        }
    }

    /// <summary>Remove the selected identities in a single save, including concurrent on-disk changes.</summary>
    public bool TryRemove(IEnumerable<ResourceFavoriteIdentity> selection, out int removed, out Exception? error) {
        var selected = selection.ToHashSet();
        removed = 0;
        error = null;
        if (selected.Count == 0) return true;
        try {
            int count = 0;
            Change(data => {
                count = data.Projects.RemoveAll(entry => selected.Contains(entry.Identity));
                if (count == 0) return false;
                foreach (var group in data.Groups.Values) group.ExceptWith(selected);
                return true;
            });
            removed = count;
            return true;
        } catch (Exception failure) {
            error = failure;
            NotifyChanged();
            return false;
        }
    }

    // Mutate a private document. Never publish a partially updated project/group pair on failure.
    private void Change(Func<Document, bool> apply, CancellationToken cancellation = default) {
        lock (gate) {
            try {
                cancellation.ThrowIfCancellationRequested();
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using FileStream lease = AcquireFileLock(cancellation);
                var data = Read();
                bool changed = apply(data);
                if (changed) {
                    if (data.Projects.Count > MaxCount) throw new InvalidDataException("收藏数量已达上限。");
                    string serialized = Serialize(data);
                    if (Encoding.UTF8.GetByteCount(serialized) > MaxBytes) throw new InvalidDataException("收藏数据已达上限。");
                    cancellation.ThrowIfCancellationRequested();
                    write(path, serialized);
                }
                UpdateCache(data, changed);
            } catch (OperationCanceledException) when (cancellation.IsCancellationRequested) {
                throw;
            } catch (Exception failure) {
                lock (cacheGate) LastOperationError = failure;
                throw;
            }
        }
        NotifyChanged();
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
    private void Publish(Document data) => catalog = new(data.Projects, data.Groups);
    private Document Read() {
        var result = new Document();
        if (!File.Exists(path)) return result;
        if (new FileInfo(path).Length > MaxBytes) throw new InvalidDataException("收藏文件过大。");
        JObject root;
        using (var reader = new JsonTextReader(new StreamReader(path, Encoding.UTF8)) { DateParseHandling = DateParseHandling.DateTime }) {
            root = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if (reader.Read()) throw new InvalidDataException("收藏文件包含多余内容。");
        }
        int schema = root["Schema"]?.Type == JTokenType.Integer ? (int)root["Schema"]! : 0;
        if (schema is not (1 or 2) || root["Projects"] is not JArray projects || projects.Count > MaxCount ||
            (schema == 1 ? root["Groups"] is not null : root["Groups"] is not JObject))
            throw new InvalidDataException("无法识别收藏文件格式。");
        var known = new Dictionary<string, ResourceFavoriteIdentity>(StringComparer.Ordinal);
        foreach (JToken item in projects) {
            if (item is not JObject value || value["Project"] is not JObject project || value["SavedAt"] is null) throw new InvalidDataException("收藏项目数据损坏。");
            ResourceFavorite entry = ResourceFavorite.FromMetadata(project, value["SavedAt"]!.ToObject<DateTime>());
            string key = entry.Identity.ToString();
            if (known.ContainsKey(key)) throw new InvalidDataException("收藏文件包含重复项目。");
            known.Add(key, entry.Identity);
            result.Projects.Add(entry);
        }
        if (root["Groups"] is JObject savedGroups) {
            foreach (var group in savedGroups.Properties()) {
                if (ValidateGroupName(group.Name) != group.Name || group.Value is not JArray list || list.Count > MaxCount)
                    throw new InvalidDataException("收藏夹数据损坏。");
                var members = result.AddGroup(group.Name);
                foreach (var item in list) {
                    if (item.Type != JTokenType.String || !known.TryGetValue(item.ToString(), out var id) || !members.Add(id))
                        throw new InvalidDataException("收藏夹包含未知或重复的项目。");
                }
            }
        }
        return result;
    }
    private static string Serialize(Document data) {
        // Old writers must reject a grouped document rather than silently deleting its folders.
        var root = new JObject {
            ["Schema"] = data.Groups.Count == 0 ? 1 : 2,
            ["Projects"] = new JArray(data.Projects.Select(entry => new JObject { ["SavedAt"] = entry.SavedAt, ["Project"] = entry.ProjectJson }))
        };
        if (data.Groups.Count != 0)
            root["Groups"] = new JObject(data.Groups.Select(pair => new JProperty(pair.Key, new JArray(pair.Value.Select(id => id.ToString())))));
        return root.ToString(Formatting.Indented);
    }
    private FileStream AcquireFileLock(CancellationToken cancellation) {
        for (int attempt = 0; ; attempt++) {
            cancellation.ThrowIfCancellationRequested();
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

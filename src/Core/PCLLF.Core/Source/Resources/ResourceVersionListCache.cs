// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading;

namespace PCLCS;

/// <summary>Retains recently used project version lists within a shared entry budget.</summary>
public sealed class ResourceVersionListCache<TVersion> where TVersion : ResourceVersionModelData {
    private sealed record Entry(string Key, List<TVersion> Versions, int Weight);

    private readonly object gate = new();
    private readonly Dictionary<string, LinkedListNode<Entry>> entries = new(StringComparer.Ordinal);
    private sealed class FetchGroup {
        public int Active;
        public long Started, Published;
        public List<TVersion>? Latest;
    }
    private readonly Dictionary<string, FetchGroup> pending = new(StringComparer.Ordinal);
    private readonly LinkedList<Entry> recency = new();
    private readonly int maxProjects;
    private readonly int maxVersions;
    private int versionCount;
    private long revision;

    public long Revision => Volatile.Read(ref revision);
    public event Action? Changed;

    public ResourceVersionListCache(int maxProjects = 32, int maxVersions = 12_000) {
        if (maxProjects <= 0) throw new ArgumentOutOfRangeException(nameof(maxProjects));
        if (maxVersions <= 0) throw new ArgumentOutOfRangeException(nameof(maxVersions));
        this.maxProjects = maxProjects;
        this.maxVersions = maxVersions;
    }

    public bool TryGetValue(string key, [NotNullWhen(true)] out List<TVersion>? versions) {
        lock (gate) {
            if (entries.TryGetValue(key, out var node)) {
                recency.Remove(node);
                recency.AddFirst(node);
                versions = node.Value.Versions;
                return true;
            }
            versions = null;
            return false;
        }
    }

    // A failed request cannot supersede an earlier success. Only the most recent
    // successful request publishes. Invalidation detaches the entire group.
    public List<TVersion> GetOrFetch(string key, Func<List<TVersion>> fetch) {
        FetchGroup group;
        long ticket;
        lock (gate) {
            if (TryGetValue(key, out var cached)) return cached;
            if (!pending.TryGetValue(key, out group!)) pending[key] = group = new();
            group.Active++;
            ticket = ++group.Started;
        }
        try {
            var versions = fetch();
            lock (gate) {
                if (!pending.TryGetValue(key, out var current) || current != group) {
                    if (TryGetValue(key, out var newer)) return newer;
                    throw new OperationCanceledException("资源版本列表已失效，请刷新后重试。");
                }
                if (ticket < group.Published) return group.Latest!;
                group.Published = ticket;
                group.Latest = versions;
                if (!StoreLocked(key, versions)) return versions;
            }
            Changed?.Invoke();
            return versions;
        } finally {
            lock (gate) {
                if (--group.Active == 0 && pending.TryGetValue(key, out var current) && current == group)
                    pending.Remove(key);
            }
        }
    }

    public void Store(string key, List<TVersion> versions) {
        lock (gate) {
            pending.Remove(key);
            if (!StoreLocked(key, versions)) return;
        }
        Changed?.Invoke();
    }

    private bool StoreLocked(string key, List<TVersion> versions) {
        bool removed = Remove(key);
        int weight = versions.Count;
        if (weight <= maxVersions) {
            while (entries.Count >= maxProjects || versionCount > maxVersions - weight)
                Remove(recency.Last!.Value.Key);
            entries.Add(key, recency.AddFirst(new Entry(key, versions, weight)));
            versionCount += weight;
        } else if (!removed) return false;
        Interlocked.Increment(ref revision);
        return true;
    }

    public void InvalidateProject(string projectId) {
        lock (gate) {
            bool changed = false;
            foreach (var key in new[] { projectId, ResourceProjectKey.Get(ResourcePlatforms.CurseForge, projectId),
                ResourceProjectKey.Get(ResourcePlatforms.Modrinth, projectId) }) {
                pending.Remove(key);
                changed |= Remove(key);
            }
            if (!changed) return;
            Interlocked.Increment(ref revision);
        }
        Changed?.Invoke();
    }

    public void Clear() {
        lock (gate) {
            pending.Clear();
            if (entries.Count == 0) return;
            entries.Clear();
            recency.Clear();
            versionCount = 0;
            Interlocked.Increment(ref revision);
        }
        Changed?.Invoke();
    }

    public IReadOnlyDictionary<string, List<TVersion>> Snapshot(out long cacheRevision) {
        lock (gate) {
            cacheRevision = revision;
            return entries.ToDictionary(pair => pair.Key, pair => pair.Value.Value.Versions, StringComparer.Ordinal);
        }
    }

    /// <summary>Copies the current entries from oldest to newest.</summary>
    public KeyValuePair<string, List<TVersion>>[] Snapshot() {
        lock (gate)
            return recency.Reverse().Select(entry => new KeyValuePair<string, List<TVersion>>(entry.Key, entry.Versions)).ToArray();
    }

    private bool Remove(string key) {
        if (!entries.TryGetValue(key, out var node)) return false;
        entries.Remove(key);
        recency.Remove(node);
        versionCount -= node.Value.Weight;
        return true;
    }
}

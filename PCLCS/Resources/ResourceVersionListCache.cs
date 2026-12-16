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
    private readonly LinkedList<Entry> recency = new();
    private readonly int maxProjects;
    private readonly int maxVersions;
    private int versionCount;
    private long revision;

    public long Revision => Volatile.Read(ref revision);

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

    public void Store(string key, List<TVersion> versions) {
        lock (gate) {
            bool removed = Remove(key);
            int weight = versions.Count;
            if (weight > maxVersions) {
                if (removed) Interlocked.Increment(ref revision);
                return;
            }
            while (entries.Count >= maxProjects || versionCount > maxVersions - weight)
                Remove(recency.Last!.Value.Key);
            entries.Add(key, recency.AddFirst(new Entry(key, versions, weight)));
            versionCount += weight;
            Interlocked.Increment(ref revision);
        }
    }

    public void InvalidateProject(string projectId) {
        string curseForge = ResourceProjectKey.Get(ResourcePlatforms.CurseForge, projectId);
        string modrinth = ResourceProjectKey.Get(ResourcePlatforms.Modrinth, projectId);
        lock (gate) {
            bool changed = Remove(projectId); // Older callers may have stored unqualified keys.
            changed |= Remove(curseForge);
            changed |= Remove(modrinth);
            if (changed) Interlocked.Increment(ref revision);
        }
    }

    public void Clear() {
        lock (gate) {
            if (entries.Count == 0) return;
            entries.Clear();
            recency.Clear();
            versionCount = 0;
            Interlocked.Increment(ref revision);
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

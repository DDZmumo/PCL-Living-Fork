// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace PCLCS;

public class QuickPlaySessionData {
    public string Id = Guid.NewGuid().ToString("N");
    public string? VersionPath;
    public string? GameFolder;
    public string? LogFile;
}

public class RecentWorldData {
    public string? VersionPath;
    public string? GameFolder;
    public string? Identifier;
    public string? Name;
    public DateTime PlayedUtc;
}

/// <summary>原 LF 最近存档的历史、筛选与 Quick Play 日志读取；不接管进程和最终清理。</summary>
public sealed class QuickPlayHistory {
    private const string HistoryName = "recent-worlds.json";
    private const int MaxEntriesPerInstance = 40;
    private const int ReservedEntriesPerInstance = 5;
    private const int MaxTotalEntries = 400;
    private readonly LocalGameDataStore _data;
    private readonly object _gate;
    private readonly Func<bool> _enabled;
    private readonly Action<string, string> _ensureWithin;
    private readonly Func<string, string, bool> _samePath;
    private readonly Func<string, bool> _allowsVersion;
    private readonly Action<Exception, string> _warn;
    private readonly Func<RecentWorldData> _worldFactory;

    public QuickPlayHistory(LocalGameDataStore data, object gate, Func<bool> enabled,
        Action<string, string> ensureWithin, Func<string, string, bool> samePath,
        Func<string, bool> allowsVersion, Action<Exception, string> warn, Func<RecentWorldData> worldFactory) {
        _data = data;
        _gate = gate;
        _enabled = enabled;
        _ensureWithin = ensureWithin;
        _samePath = samePath;
        _allowsVersion = allowsVersion;
        _warn = warn;
        _worldFactory = worldFactory;
    }

    public List<RecentWorldData> ReadEntries() {
        JArray? values = _data.ReadJson(HistoryName)["worlds"] as JArray;
        List<RecentWorldData> result = new();
        foreach (JObject item in (values ?? new JArray()).OfType<JObject>()) {
            try {
                RecentWorldData world = _worldFactory();
                world.VersionPath = item["versionPath"]!.ToString();
                world.GameFolder = item["gameFolder"]!.ToString();
                world.Identifier = item["identifier"]!.ToString();
                world.Name = item["name"]!.ToString();
                world.PlayedUtc = item["playedUtc"]!.ToObject<DateTime>().ToUniversalTime();
                result.Add(world);
            } catch {
                // 单个旧记录无效时仍保留其他记录。
            }
        }
        return result;
    }

    public void Remember(RecentWorldData world) {
        // QuickPlayFlow can already hold this gate when importing a session log.
        lock (_gate) {
            WithCrossProcessLock(() => {
                List<RecentWorldData> current = ReadEntries();
                bool SameWorld(RecentWorldData item) => SameScope(item, world) && SameString(item.Identifier, world.Identifier);
                if (current.Any(item => SameWorld(item) &&
                    (item.PlayedUtc > world.PlayedUtc || (item.PlayedUtc == world.PlayedUtc && SameString(item.Name, world.Name))))) return;
                current.RemoveAll(SameWorld);
                current.Add(world);
                JArray values = new(PruneEntries(current).Select(item => new JObject(
                    new JProperty("versionPath", item.VersionPath), new JProperty("gameFolder", item.GameFolder),
                    new JProperty("identifier", item.Identifier), new JProperty("name", item.Name), new JProperty("playedUtc", item.PlayedUtc))));
                _data.WriteJson(HistoryName, new JObject(new JProperty("version", 1), new JProperty("worlds", values)));
            });
        }
    }

    public List<RecentWorldData> Recent() => Recent(filter: null, limit: 5);

    public List<RecentWorldData> Recent(string? versionPath, string? gameFolder, int limit = 5) {
        if (string.IsNullOrWhiteSpace(versionPath) || string.IsNullOrWhiteSpace(gameFolder)) return new List<RecentWorldData>();
        return Recent(world => !string.IsNullOrWhiteSpace(world.VersionPath) && !string.IsNullOrWhiteSpace(world.GameFolder) &&
            TrySamePath(world.VersionPath!, versionPath!) && TrySamePath(world.GameFolder!, gameFolder!), limit);
    }

    public List<RecentWorldData> Recent(Func<RecentWorldData, bool>? filter, int limit = 5) {
        List<RecentWorldData> result = new();
        if (limit <= 0 || !_enabled()) return result;
        List<RecentWorldData> snapshot;
        lock (_gate) {
            snapshot = ReadEntries().OrderByDescending(item => item.PlayedUtc).ToList();
        }
        foreach (RecentWorldData world in snapshot) {
            if (filter is not null && !filter(world)) continue;
            try {
                if (!Directory.Exists(world.VersionPath) || !_allowsVersion(world.VersionPath!)) continue;
                QuickPlayWorldRules.WorldPath(world.GameFolder!, world.Identifier, _ensureWithin);
                result.Add(world);
            } catch {
                // 删除或移动整合包后不报错，不创建缺失目录。
            }
            if (result.Count == limit) break;
        }
        return result;
    }

    public void ReadSessionLog(QuickPlaySessionData session) {
        if (!_enabled() || !File.Exists(session.LogFile)) return;
        _ensureWithin(_data.Address("quickplay-logs"), session.LogFile!);
        if (new FileInfo(session.LogFile!).Length > 1024 * 1024) throw new IOException("Quick Play 记录过大。");
        JToken json = JToken.Parse(File.ReadAllText(session.LogFile!));
        JContainer? container = json as JContainer;
        if (container is null) return;
        List<JObject> objects = container.Descendants().OfType<JObject>().ToList();
        if (container is JObject root) objects.Insert(0, root);
        foreach (JObject entry in objects.Where(item => string.Equals(item["type"]?.ToString(), "singleplayer", StringComparison.OrdinalIgnoreCase))) {
            string? identifier = entry["id"]?.ToString() ?? entry["identifier"]?.ToString();
            try {
                QuickPlayWorldRules.WorldPath(session.GameFolder!, identifier, _ensureWithin);
                DateTime played = File.GetLastWriteTimeUtc(session.LogFile!);
                if (DateTimeOffset.TryParse(entry["lastPlayedTime"]?.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset parsed)) played = parsed.UtcDateTime;
                RecentWorldData world = _worldFactory();
                world.VersionPath = session.VersionPath;
                world.GameFolder = session.GameFolder;
                world.Identifier = identifier;
                world.Name = entry["name"]?.ToString() ?? identifier;
                world.PlayedUtc = played;
                Remember(world);
            } catch (IOException error) {
                _warn(error, "忽略不可用的最近存档记录");
            }
        }
    }

    private List<RecentWorldData> PruneEntries(List<RecentWorldData> entries) {
        List<RecentWorldData> ordered = entries.OrderByDescending(item => item.PlayedUtc).ToList();
        List<RecentWorldData> scopes = new();
        List<int> counts = new();
        int[] ranks = new int[ordered.Count];
        int eligibleCount = 0;

        for (int index = 0; index < ordered.Count; index++) {
            RecentWorldData item = ordered[index];
            int scopeIndex = -1;
            for (int candidate = 0; candidate < scopes.Count; candidate++) {
                if (SameScope(scopes[candidate], item)) {
                    scopeIndex = candidate;
                    break;
                }
            }
            if (scopeIndex < 0) {
                scopeIndex = scopes.Count;
                scopes.Add(item);
                counts.Add(0);
            }
            int rank = counts[scopeIndex]++;
            ranks[index] = rank;
            if (rank < MaxEntriesPerInstance) eligibleCount++;
        }

        bool[] keep = new bool[ordered.Count];
        if (eligibleCount <= MaxTotalEntries) {
            for (int index = 0; index < ordered.Count; index++) {
                if (ranks[index] < MaxEntriesPerInstance) keep[index] = true;
            }
        } else {
            // The normal budget accommodates 80 full reservations. Above that, keep
            // the same five most recent worlds for every scope before sharing extras.
            int remaining = Math.Max(MaxTotalEntries, counts.Sum(n => Math.Min(n, ReservedEntriesPerInstance)));
            for (int rank = 0; rank < ReservedEntriesPerInstance && remaining > 0; rank++) {
                for (int index = 0; index < ordered.Count && remaining > 0; index++) {
                    if (ranks[index] == rank) {
                        keep[index] = true;
                        remaining--;
                    }
                }
            }
            for (int index = 0; index < ordered.Count && remaining > 0; index++) {
                if (!keep[index] && ranks[index] < MaxEntriesPerInstance) {
                    keep[index] = true;
                    remaining--;
                }
            }
        }

        List<RecentWorldData> retained = new(eligibleCount);
        for (int index = 0; index < ordered.Count; index++) {
            if (keep[index]) retained.Add(ordered[index]);
        }
        return retained;
    }

    private bool SameScope(RecentWorldData first, RecentWorldData second) =>
        SamePathOrText(first.VersionPath, second.VersionPath) && SamePathOrText(first.GameFolder, second.GameFolder);

    private bool SamePathOrText(string? first, string? second) {
        if (string.IsNullOrWhiteSpace(first) || string.IsNullOrWhiteSpace(second)) return SameString(first, second);
        try {
            return _samePath(first!, second!);
        } catch (Exception error) when (error is ArgumentException || error is NotSupportedException || error is PathTooLongException) {
            return SameString(first, second);
        }
    }

    private bool TrySamePath(string first, string second) {
        try {
            return _samePath(first, second);
        } catch (Exception error) when (error is ArgumentException || error is NotSupportedException || error is PathTooLongException) {
            return false;
        }
    }

    private void WithCrossProcessLock(Action action) {
        string normalized = Path.GetFullPath(_data.Address(HistoryName)).ToLowerInvariant();
        string hash;
        using (SHA256 sha = SHA256.Create()) {
            byte[] digest = sha.ComputeHash(Encoding.UTF8.GetBytes(normalized));
            hash = BitConverter.ToString(digest).Replace("-", "").ToLowerInvariant();
        }
        using Mutex mutex = new(false, @"Local\PCLLF-QPH-" + hash);
        bool acquired = false;
        try {
            try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(10)); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) throw new IOException("等待最近存档历史跨进程锁超时。");
            action();
        } finally {
            if (acquired) {
                try { mutex.ReleaseMutex(); } catch (ApplicationException) { }
            }
        }
    }

    private static bool SameString(string? first, string? second) => string.Equals(first ?? "", second ?? "", StringComparison.Ordinal);
}

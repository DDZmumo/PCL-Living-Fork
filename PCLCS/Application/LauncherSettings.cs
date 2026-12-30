// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
namespace PCLCS.Applications;

public sealed partial class LauncherSession {
    public LauncherSettings Settings { get; } = new();
}

/// <summary>One cache per persisted key and per immutable instance namespace. Callbacks stay in the writing adapter.</summary>
public sealed class LauncherSettings {
    private readonly ConcurrentDictionary<string, Slot> slots = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, object> instanceGates = new(StringComparer.Ordinal);
    private long generation;
    public long Generation => Interlocked.Read(ref generation);

    // Both legacy adapters must pass the same dictionary to atomic INI updates and MMC invalidation.
    [Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
    public ConcurrentDictionary<string, ConcurrentDictionary<string, string>> IniCache { get; } =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    public void Bind<T>(LegacySettingData<T> entry) where T : class {
        var slot = slots.GetOrAdd(entry.Key, _ => new(this));
        lock (slot) {
            if (entry.Shared == slot) return;
            if (entry.Shared != null) throw new InvalidOperationException("不能替换活动设置会话。");
            // Credentials stay in the existing local store. An enum such as LoginType
            // belongs to the Main that declared it, even if both names are identical.
            if (entry.Encrypted || !entry.Type.IsPrimitive && entry.Type != typeof(string))
                slot.Local.Add(new(entry.ValueCache));
            else entry.ValueCache = slot.Shared;
            entry.Shared = slot;
        }
    }

    internal sealed class Slot(LauncherSettings owner) {
        internal readonly ConcurrentDictionary<string, object> Shared = new(StringComparer.Ordinal);
        internal readonly List<WeakReference<ConcurrentDictionary<string, object>>> Local = [];

        // An old owner may still be completing a read at the same logical path.
        internal object InstanceGate(string scope) => owner.instanceGates.GetOrAdd(scope, static _ => new());

        internal void Committed(ConcurrentDictionary<string, object>? source = null) {
            lock (this) {
                if (source == null) Shared.Clear();
                for (int i = Local.Count - 1; i >= 0; --i) {
                    if (!Local[i].TryGetTarget(out var cache)) Local.RemoveAt(i);
                    else if (cache != source) cache.Clear();
                }
                Interlocked.Increment(ref owner.generation);
            }
        }
    }
}

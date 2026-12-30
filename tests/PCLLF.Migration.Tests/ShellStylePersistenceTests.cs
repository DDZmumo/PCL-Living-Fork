// SPDX-License-Identifier: MPL-2.0
using System.Collections;
using PCLCS;
using PCLCS.Applications;

internal static class ShellStylePersistenceTests {
    private const string Key = "UiShellStyle";

    internal static void Commit() {
        var session = new LauncherSession();
        var registry = new StyleStore();
        var modern = new Adapter(session, registry);
        var classic = new Adapter(session, registry);
        Check(modern.Engine.Get(Key) is 1 && registry.Raw == null, "unsaved default changed");
        Throws<ArgumentOutOfRangeException>(() => modern.Engine.SaveShellStyle(-1));
        Throws<ArgumentOutOfRangeException>(() => classic.Engine.SaveShellStyle(2));
        Check(registry.Opens == 0, "invalid shell opened storage");

        // Confirmation of the default still has to leave a durable first-run marker.
        modern.Engine.SaveShellStyle(1);
        Check(registry.Raw is "1" && registry.Kind == SettingValueKind.String && registry.Writes == 1,
            "explicit default was not persisted in the original format");
        bool inspected = false;
        registry.BeforeReadBack = () => {
            inspected = true;
            Check(modern.Entry.GetCache(null) is 1, "published an unverified style");
        };
        classic.Engine.SaveShellStyle(0);
        registry.BeforeReadBack = null;
        Check(inspected && modern.Engine.Get(Key) is 0 && registry.Raw is "0" && session.Settings.Generation == 2, "classic choice missed the peer");
        classic.Entry.ValueCache.Clear();
        Check(modern.Engine.Get(Key) is 0, "classic choice failed a cold read");
        modern.Engine.SaveShellStyle(1);
        Check(classic.Engine.Get(Key) is 1 && registry.Raw is "1", "modern choice missed the peer");
        Check(modern.Notifications == 0 && classic.Notifications == 0, "saving a shell preference recursively requested a switch");
    }

    internal static void Failures() {
        foreach (var (original, kind) in new (object?, SettingValueKind)[] {
            (null, SettingValueKind.Unknown), ("0", SettingValueKind.String), (0, SettingValueKind.DWord),
            ("%TEMP%/original", SettingValueKind.ExpandString), (new byte[] { 0, 1 }, SettingValueKind.Binary)
        }) {
            foreach (var fault in new[] { "open", "before write", "after write", "missing", "mismatch", "wrong kind", "read error" }) {
                var session = new LauncherSession();
                var registry = new StyleStore { Raw = original, Kind = kind, Fault = fault };
                var source = new Adapter(session, registry);
                var target = new Adapter(session, registry);
                source.Entry.Set(0, null);
                Throws<IOException>(() => target.Engine.SaveShellStyle(1));
                Check(StructuralComparisons.StructuralEqualityComparer.Equals(registry.Raw, original) &&
                    (original == null || registry.Kind == kind), $"lost previous registry data for {kind}/{fault}");
                Check(source.Entry.GetCache(null) is 0 && target.Notifications == 0 && session.Settings.Generation == 0,
                    $"published or notified after {fault}");
            }
        }

        var store = new StyleStore { Raw = "0", Kind = SettingValueKind.String, Fault = "rollback" };
        var adapter = new Adapter(new LauncherSession(), store);
        adapter.Entry.Set(0, null);
        var error = Throws<IOException>(() => adapter.Engine.SaveShellStyle(1));
        Check(error.InnerException is AggregateException { InnerExceptions.Count: 2 } &&
            adapter.Entry.GetCache(null) is 0 && adapter.Notifications == 0, "rollback failure hid the original error or published the style");
    }

    private static void Check(bool value, string message) {
        if (!value) throw new InvalidOperationException(message);
    }
    private static T Throws<T>(Action action) where T : Exception {
        try { action(); } catch (T error) { return error; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }

    private sealed class Entry(Action<object> changed) : LegacySettingData<object>("UiShellStyle", 1, false, changed, (error, _) => throw error) {
        public override LegacySettingSource GetSourceCode() => LegacySettingSource.Registry;
        protected override string GetInstancePath(object instance) => throw new InvalidOperationException();
        public override void Save(object? instance = null) => throw new InvalidOperationException("Ordinary settings cannot verify a handoff.");
    }

    private sealed class Adapter {
        internal readonly Entry Entry;
        internal readonly LegacySettingsEngine<object, Entry, LegacyAccountMigrationPlan> Engine;
        internal int Notifications;
        internal Adapter(LauncherSession session, StyleStore store) {
            Entry = new(_ => ++Notifications);
            session.Settings.Bind(Entry);
            Dictionary<string, Entry> entries = new() { [Key] = Entry };
            Engine = new(() => entries, () => session.Accounts.SyncRoot, () => new(), new() {
                Identify = () => "fixture",
                ReadRegistry = (_, name, fallback) => name == Key ? store.Raw?.ToString() ?? fallback : throw new InvalidOperationException(),
                OpenRegistry = (folder, writable, create) => {
                    Check(folder == LfRegistryStorage.Folder && writable && create, "unexpected registry destination");
                    ++store.Opens;
                    return store.Fault == "open" ? null : store;
                }
            });
        }
    }

    private sealed class StyleStore : ILegacySettingsStore {
        internal int Opens, Writes;
        internal object? Raw;
        internal SettingValueKind Kind;
        internal string? Fault;
        internal Action? BeforeReadBack;
        private bool verifying;
        public object? GetValue(string name, object? defaultValue = null, bool doNotExpandEnvironmentNames = false) {
            Check(name == Key && doNotExpandEnvironmentNames, "read expanded or unrelated registry data");
            if (verifying) {
                verifying = false;
                BeforeReadBack?.Invoke();
                switch (Fault) {
                    case "missing": return null;
                    case "mismatch": return "unexpected";
                    case "read error": throw new IOException(Fault);
                }
            }
            return Raw is byte[] bytes ? bytes.ToArray() : Raw ?? defaultValue;
        }
        public SettingValueKind GetValueKind(string name) {
            Check(name == Key && Raw != null, "missing registry kind");
            if (Writes == 1 && Fault == "wrong kind") return SettingValueKind.DWord;
            return Kind;
        }
        public void SetValue(string name, object value, SettingValueKind kind) {
            Check(name == Key, "wrong registry key");
            if (++Writes == 1) {
                Check(kind == SettingValueKind.String && value is "0" or "1", "wrong shell wire format");
                if (Fault == "before write") throw new IOException(Fault);
            } else if (Fault == "rollback") throw new IOException("restore failed");
            Raw = value;
            Kind = kind;
            verifying = Writes == 1 || Fault == null;
            if (Writes == 1 && Fault is "after write" or "rollback") throw new IOException("write failed");
        }
        public void DeleteValue(string name, bool throwOnMissingValue) {
            Check(name == Key, "wrong registry key");
            Raw = null;
        }
        public void Dispose() { }
    }
}

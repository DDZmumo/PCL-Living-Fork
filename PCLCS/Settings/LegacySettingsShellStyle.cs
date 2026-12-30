// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using System.Collections;

namespace PCLCS;

public sealed partial class LegacySettingsEngine<TInstance, TEntry, TPlan>
    where TInstance : class
    where TEntry : LegacySettingData<TInstance>
    where TPlan : LegacyAccountMigrationPlan {
    /// <summary>Commit the choice after the target renders. The caller owns handoff and rollback, never an OnChanged callback.</summary>
    public void SaveShellStyle(int style) {
        if (style is not (0 or 1)) throw new ArgumentOutOfRangeException(nameof(style));
        const string key = "UiShellStyle";
        var entry = Find(key);
        if (entry.Key != key || entry.GetSourceCode() != LegacySettingSource.Registry ||
            entry.Type != typeof(int) || entry.Encrypted) throw new InvalidOperationException("界面样式设置类型异常。");

        string name = RegistryValueName(entry);
        string value = style == 0 ? "0" : "1";
        lock (entry.StorageGate) {
            // The default style also needs a durable marker on first confirmation. Read
            // the physical value, including its kind, without expanding REG_EXPAND_SZ.
            using (var store = host.OpenRegistry(RegistryFolderFor(entry), true, true)
                ?? throw new IOException("无法打开界面样式设置。")) {
                object? previous = store.GetValue(name, null, true);
                var kind = previous == null ? SettingValueKind.Unknown : store.GetValueKind(name);
                bool Matches(object? expected, SettingValueKind expectedKind) =>
                    StructuralComparisons.StructuralEqualityComparer.Equals(expected, store.GetValue(name, null, true)) &&
                    (expected == null || store.GetValueKind(name) == expectedKind);
                try {
                    store.SetValue(name, value, SettingValueKind.String);
                    if (!Matches(value, SettingValueKind.String)) throw new IOException("界面样式设置未能通过读回校验。");
                } catch (Exception failure) {
                    try {
                        // A provider may throw after changing the physical value. Restore
                        // absence as absence, even when the previously displayed style was 1.
                        if (previous == null) store.DeleteValue(name, false);
                        else store.SetValue(name, previous, kind);
                        if (!Matches(previous, kind)) throw new IOException("原界面样式未能通过恢复校验。");
                    } catch (Exception recovery) {
                        throw new IOException("界面样式保存失败，原设置未能确认恢复。", new AggregateException(failure, recovery));
                    }
                    throw;
                }
            }
            entry.Set(style, null);
            entry.Committed();
        }
    }
}

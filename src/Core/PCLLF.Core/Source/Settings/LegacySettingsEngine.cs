using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Microsoft.VisualBasic;
using Microsoft.VisualBasic.CompilerServices;

namespace PCLCS;

/// <summary>Complete LF settings/cache/persistence lifecycle using the original records.</summary>
public sealed partial class LegacySettingsEngine<TInstance, TEntry, TPlan>
    where TInstance : class
    where TEntry : LegacySettingData<TInstance>
    where TPlan : LegacyAccountMigrationPlan {
    private readonly Func<Dictionary<string, TEntry>> entries;
    private readonly Func<object> accountSync;
    private readonly Func<TPlan> createPlan;
    private readonly LegacySettingsHost<TInstance> host;
    private readonly ConcurrentDictionary<string, byte> unreadableSettings = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, object> instanceGates = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, object> forcedSettings = new() {
        { "UiHiddenSetupLink", true }
    };

    public LegacySettingsEngine(Func<Dictionary<string, TEntry>> entries, Func<object> accountSync,
        Func<TPlan> createPlan, LegacySettingsHost<TInstance> host) {
        this.entries = entries;
        this.accountSync = accountSync;
        this.createPlan = createPlan;
        this.host = host;
    }

    private TEntry Find(string key) {
        if (!entries().TryGetValue(key, out TEntry? entry)) throw new KeyNotFoundException("未找到设置项：" + key);
        BindInstanceCache(entry);
        return entry;
    }
    private void BindInstanceCache(TEntry entry) {
        if (entry.GetSourceCode() == LegacySettingSource.Instance && host.InstanceCacheKey is not null) entry.InstanceCacheKey = host.InstanceCacheKey;
    }
    private (object Gate, string Scope) Access(TEntry entry, TInstance? instance) {
        if (entry.GetSourceCode() != LegacySettingSource.Instance) return (entry.StorageGate, "");
        // Scope includes the immutable MMC identity and attachment epoch. A transaction
        // on a newly installed owner must never wait for a retired owner at the same path.
        string scope = entry.GetInstanceCacheKey(instance!);
        return (entry.Shared?.InstanceGate(scope) ?? instanceGates.GetOrAdd(scope, static _ => new()), scope);
    }

    private static object Coerce(object? value, Type type) => Conversion.CTypeDynamic(value, type)!;
    private static string? VbString(object? value) => Conversions.ToString(value);
    private static bool VbEqual(object? left, object? right) => Operators.ConditionalCompareObjectEqual(left, right, false);
    private static bool VbStringEqual(string? left, string? right) => string.Equals(left ?? "", right ?? "", StringComparison.Ordinal);
    private void Log(Exception? error, string message, LegacySettingsLogLevel level, bool toast = false) => host.Log(error, message, level, toast);

    private static bool IsRetiredSetting(TEntry entry) =>
        entry.Key is "LoginPageType" or "VersionServerLogin" or "VersionServerNide" or
            "VersionServerAuthServer" or "VersionServerAuthName" or "VersionServerAuthRegister" ||
        entry.GetSourceCode() == LegacySettingSource.Registry &&
        (entry.Key is "LaunchSkinID" or "LaunchSkinType" or "LaunchSkinSlim" or "LoginRemember" ||
         entry.Key.StartsWith("LoginAuth", StringComparison.Ordinal) || entry.Key.StartsWith("CacheAuth", StringComparison.Ordinal) ||
         entry.Key.StartsWith("LoginNide", StringComparison.Ordinal) || entry.Key.StartsWith("CacheNide", StringComparison.Ordinal));

    public static bool IsAccountSetting(TEntry entry) {
        if (entry.GetSourceCode() != LegacySettingSource.Registry || IsRetiredSetting(entry)) return false;
        if (entry.Key == "LoginType" || entry.Key == "CacheMsV2Migrated") return true;
        return entry.Encrypted && (entry.Key.StartsWith("Login", StringComparison.Ordinal) ||
            entry.Key.StartsWith("CacheMs", StringComparison.Ordinal));
    }
    private static bool UsesAccountStore(TEntry entry) => IsAccountSetting(entry) ||
        entry.Encrypted && entry.GetSourceCode() == LegacySettingSource.Registry && entry.Key == "LfSkinSites";
    // LF main50 isolates Microsoft-client credentials while preserving logical setting names.
    public static bool IsMicrosoftAccountSetting(TEntry entry) => entry.GetSourceCode() == LegacySettingSource.Registry &&
        (entry.Key == "LoginMsJson" || entry.Key.StartsWith("CacheMs", StringComparison.Ordinal));
    public static string RegistryValueName(TEntry entry) =>
        entry.Key == "LoginType" ? LfRegistryStorage.LoginTypeName : entry.Key + (IsMicrosoftAccountSetting(entry) ? "_LF" : "");
    public static bool IsCompatibleSetting(TEntry entry) {
        if (entry.GetSourceCode() != LegacySettingSource.Registry || entry.Encrypted || IsRetiredSetting(entry)) return false;
        if (LfRegistryStorage.IsOwned(RegistryValueName(entry))) return false;
        if (entry.Key == "ToolLauncherUpdateIgnoredTag") return false;
        return entry.Key.StartsWith("Launch", StringComparison.Ordinal) || entry.Key.StartsWith("Tool", StringComparison.Ordinal) ||
            entry.Key.StartsWith("Ui", StringComparison.Ordinal) || entry.Key.StartsWith("SystemDebug", StringComparison.Ordinal) || entry.Key == "SystemSystemCache";
    }
    public string RegistryFolderFor(TEntry entry) => entry.GetSourceCode() == LegacySettingSource.Registry && LfRegistryStorage.IsOwned(RegistryValueName(entry))
        ? LfRegistryStorage.Folder
        : IsAccountSetting(entry) || entry.Key == "Identify" || IsCompatibleSetting(entry) ? "PCL" : host.RegistryFolder();
    public string? ReadRegistrySetting(TEntry entry, string? defaultValue) =>
        IsRetiredSetting(entry) ? defaultValue :
        host.ReadRegistry("HKEY_CURRENT_USER\\Software\\" + RegistryFolderFor(entry), RegistryValueName(entry), null) ?? defaultValue;

    // A restart prompt must only be offered for the value another process will actually read.
    public void SaveLanguage(string code) {
        if (code != LauncherText.Chinese && code != LauncherText.English)
            throw new ArgumentOutOfRangeException(nameof(code));
        var entry = Find(LauncherText.Setting);
        if (entry.GetSourceCode() != LegacySettingSource.Registry || entry.Encrypted || entry.Type != typeof(string))
            throw new InvalidOperationException("Invalid language setting.");
        lock (entry.StorageGate) {
            host.WriteRegistry("HKEY_CURRENT_USER\\Software\\" + RegistryFolderFor(entry), RegistryValueName(entry), code);
            if (ReadRegistrySetting(entry, null) != code)
                throw new System.IO.IOException("The launcher language could not be verified.");
            entry.Set(code, null);
            entry.Committed();
        }
        entry.OnChanged?.Invoke(code);
    }

    // Both colour pickers share this preference. Publish only after the registry
    // write succeeds so the caller can keep its original swatches on failure.
    public void SaveCustomColors(string value) {
        var entry = Find("UiGlassSidebarCustomColors");
        if (entry.GetSourceCode() != LegacySettingSource.Registry || entry.Encrypted || entry.Type != typeof(string))
            throw new InvalidOperationException("自定义颜色设置类型异常。");
        lock (entry.StorageGate) {
            host.WriteRegistry("HKEY_CURRENT_USER\\Software\\" + RegistryFolderFor(entry), RegistryValueName(entry), value);
            entry.Set(value, null);
            entry.Committed();
        }
        entry.OnChanged?.Invoke(value);
    }

    public void SaveEntry(TEntry entry, TInstance? instance = null) {
        if (IsRetiredSetting(entry)) return;
        BindInstanceCache(entry);
        if (entry.GetSourceCode() == LegacySettingSource.Instance && instance is not null) {
            host.ValidateInstanceConfiguration?.Invoke(instance); host.ValidateInstanceSettingWrite?.Invoke(instance, entry.Key);
        }
        string? value = VbString(entry.GetCache(instance));
        Log(null, $"保存设置：{entry.Key} {(entry.Encrypted || entry.Key == "Identify" ? "" : "= " + value)}{(instance is null ? "" : $"（实例：{host.InstancePath(instance)}）")}", LegacySettingsLogLevel.Trace);
        if (entry.Encrypted) {
            try { value = LegacySettingsCrypto.Encrypt(value ?? "", EncryptionKey(host.Identify())); }
            catch { throw new InvalidOperationException("加密设置失败：" + entry.Key); }
        }
        switch (entry.GetSourceCode()) {
            case LegacySettingSource.Normal:
                host.WriteIni("Setup", entry.Key, value);
                break;
            case LegacySettingSource.Registry:
                try { host.WriteRegistry("HKEY_CURRENT_USER\\Software\\" + RegistryFolderFor(entry), RegistryValueName(entry), value); }
                catch when (entry.Encrypted) { throw new InvalidOperationException("写入加密设置失败：" + entry.Key); }
                catch (Exception error) {
                    if (entry.Shared != null) throw;
                    Log(error, $"写入注册表失败（{entry.Key} → {value}）", LegacySettingsLogLevel.Warning, true);
                }
                break;
            case LegacySettingSource.Instance:
                if (instance is null) throw new Exception($"保存版本独立设置 {entry.Key} 时未提供目标版本");
                if (host.WriteInstanceIni is not null) host.WriteInstanceIni(instance, entry.Key, value);
                else host.WriteIni(host.InstancePath(instance) + "PCL\\Setup.ini", entry.Key, value);
                break;
        }
        entry.Committed();
    }

    private static string EncryptionKey(string? identify) => string.IsNullOrWhiteSpace(identify)
        ? throw new InvalidOperationException("无法获取加密所需的设备标识。") : "PCL" + identify;

    // Entry.Save reads the cache by design. Never unlock a shared entry with an
    // uncommitted value, even when persistence fails and another shell is reading.
    private static void Persist(TEntry entry, TInstance? instance, object value, Action save) {
        entry.Set(value, instance);
        try { save(); }
        catch {
            if (entry.Shared != null)
                entry.ValueCache.TryRemove(entry.GetSourceCode() == LegacySettingSource.Instance ? entry.GetInstanceCacheKey(instance!) : "", out _);
            throw;
        }
    }

    public void Set(string key, object? value, TInstance? instance = null) {
        if (entries().TryGetValue(key, out TEntry? entry) && UsesAccountStore(entry)) {
            try { WriteAccountValues(new Dictionary<string, object?> { { key, value } }); }
            catch { Log(null, "保存账号设置失败，原有数据已保留。", LegacySettingsLogLevel.Error, true); }
            return;
        }
        SetCore(key, value, instance);
    }
    public void SetCore(string key, object? value, TInstance? instance) {
        TEntry entry = Find(key);
        if (IsRetiredSetting(entry)) return;
        bool clearLocalCacheOnFailure = false;
        try {
            if (entry.GetSourceCode() == LegacySettingSource.Instance && instance is not null) {
                host.ValidateInstanceConfiguration?.Invoke(instance); host.ValidateInstanceSettingWrite?.Invoke(instance, key);
            }
            value = Coerce(value, entry.Type);
            if (key == VisualProfiles.LegacyKey) {
                if ((bool)value != (bool)Get(key)!)
                    SetCore(VisualProfiles.Key, (int)((bool)value ? VisualProfile.Performance : VisualProfiles.Default), null);
                return;
            }
            if (key == VisualProfiles.Key) value = (int)VisualProfiles.Normalize((int)value);
            var access = Access(entry, instance);
            lock (access.Gate) {
                if (!entry.ValueCache.ContainsKey(access.Scope)) ReadEntry(entry, access.Scope, key, instance, null, null);
                if (VbEqual(entry.GetCache(instance), value)) return;
                clearLocalCacheOnFailure = entry.Shared == null;
                Persist(entry, instance, value, () => entry.Save(instance));
            }
            // Persist before callbacks: VersionServerLogin and its peers read back here.
            entry.OnChanged?.Invoke(value);
        } catch (Exception error) {
            if (clearLocalCacheOnFailure && (entry.Encrypted || key == VisualProfiles.Key)) entry.ValueCache.Clear();
            else if (clearLocalCacheOnFailure && entry.GetSourceCode() == LegacySettingSource.Instance && instance is not null && host.InstanceCacheKey is not null)
                entry.ValueCache.TryRemove(entry.GetInstanceCacheKey(instance), out _);
            Log(entry.Encrypted ? null : error, $"设置设置项时出错（{key}）", LegacySettingsLogLevel.Error);
        }
    }
    /// <summary>
    /// Writes a global setting without its change callback: seeding one setting from another (an interface's own copy
    /// of a shared personalisation setting) must not run the side effects a user change would.
    /// </summary>
    public void SetQuietly(string key, object? value) {
        TEntry entry = Find(key);
        if (IsRetiredSetting(entry) || entry.GetSourceCode() == LegacySettingSource.Instance) return;
        lock (entry.StorageGate) {
            Persist(entry, null, Coerce(value, entry.Type), () => entry.Save(null));
        }
    }
    public void SetSafe(string key, object? value, TInstance? instance = null) {
        TEntry entry = Find(key);
        if (entry.Encrypted) throw new InvalidOperationException("禁止写入加密设置项：" + key);
        Set(key, value, instance);
    }
    public object? Get(string key, TInstance? instance = null) {
        if (entries().TryGetValue(key, out TEntry? entry) && UsesAccountStore(entry)) {
            lock (accountSync()) return GetCore(key, instance);
        }
        return GetCore(key, instance);
    }
    public object? GetCore(string key, TInstance? instance, Func<TEntry, string?>? readRaw = null, string? deviceIdentify = null) {
        TEntry entry = Find(key);
        if (IsRetiredSetting(entry)) return entry.DefaultValue;
        var access = Access(entry, instance);
        lock (access.Gate) return ReadEntry(entry, access.Scope, key, instance, readRaw, deviceIdentify);
    }
    private object? ReadEntry(TEntry entry, string scope, string key, TInstance? instance, Func<TEntry, string?>? readRaw, string? deviceIdentify) {
        if (key == VisualProfiles.LegacyKey && readRaw is null)
            return (int)Get(VisualProfiles.Key)! == (int)VisualProfile.Performance;
        if (entry.GetSourceCode() == LegacySettingSource.Instance && instance is not null) host.ValidateInstanceConfiguration?.Invoke(instance);
        if (entry.ValueCache.TryGetValue(scope, out object? value) && !IsAccountSetting(entry)) return value;
        if (forcedSettings.TryGetValue(key, out object? forcedSetting)) {
            entry.Set(forcedSetting, instance);
            return forcedSetting;
        }
        bool valueConversionFailed = false;
        try {
            if (key == VisualProfiles.Key && readRaw is null) {
                int mode = VisualProfiles.Read(host.ReadIni("Setup", key, null),
                    () => host.ReadIni("Setup", VisualProfiles.LegacyKey, null));
                entry.Set(mode, null);
                return mode;
            }
            string? gotValue = null;
            string encryptionIdentify = deviceIdentify ?? host.Identify();
            string? defaultValue = entry.Encrypted ? LegacySettingsCrypto.Encrypt(VbString(entry.DefaultValue)!, "PCL" + encryptionIdentify) : VbString(entry.DefaultValue);
            if (readRaw is not null) gotValue = readRaw(entry) ?? defaultValue;
            else {
                switch (entry.GetSourceCode()) {
                    case LegacySettingSource.Normal: gotValue = host.ReadIni("Setup", key, defaultValue); break;
                    case LegacySettingSource.Registry: gotValue = ReadRegistrySetting(entry, defaultValue); break;
                    case LegacySettingSource.Instance:
                        if (instance is null) throw new Exception($"读取版本设置 {key} 时未提供目标版本");
                        gotValue = host.ReadInstanceIni is not null ? host.ReadInstanceIni(instance, key, defaultValue) : host.ReadIni(host.InstancePath(instance) + "PCL\\Setup.ini", key, defaultValue);
                        break;
                }
            }
            if (entry.Encrypted) {
                try {
                    gotValue = VbStringEqual(gotValue, defaultValue) ? VbString(entry.DefaultValue)
                        : LegacySettingsCrypto.Decrypt(gotValue!, "PCL" + encryptionIdentify);
                    unreadableSettings.TryRemove(key, out _);
                } catch {
                    // Account reads poll the backing store. Report each failure once until a read succeeds.
                    if (unreadableSettings.TryAdd(key, 0))
                        Log(null, "解密设置失败，保留原始密文：" + key, LegacySettingsLogLevel.WarningLogOnly);
                    gotValue = VbString(entry.DefaultValue);
                }
            }
            object converted;
            try { converted = Coerce(gotValue, entry.Type); }
            catch (Exception error) when (error is FormatException or InvalidCastException or OverflowException) {
                valueConversionFailed = true; throw;
            }
            entry.Set(converted, instance);
        } catch (Exception error) {
            if (entry.GetSourceCode() == LegacySettingSource.Instance && host.InstanceCacheKey is not null) {
                // A successfully read but malformed ordinary preference retains LF's default fallback.
                // A failed read/gate never becomes a default, and a handoff during conversion is checked
                // again before logging or publishing even that default into the owner's fixed namespace.
                if (!valueConversionFailed) throw;
                if (instance is not null) host.ValidateInstanceConfiguration?.Invoke(instance);
            }
            Log(error, "读取设置失败：" + key, LegacySettingsLogLevel.Error, true);
            entry.Set(Coerce(entry.DefaultValue, entry.Type), instance);
        }
        return entry.GetCache(instance);
    }
    public object? GetSafe(string key, TInstance? instance = null) {
        TEntry entry = Find(key);
        if (entry.Encrypted) throw new InvalidOperationException("禁止读取加密设置项：" + key);
        return Get(key, instance);
    }
    public void Reset(string key, TInstance? instance = null) {
        if (entries().TryGetValue(key, out TEntry? entry) && UsesAccountStore(entry)) {
            WriteAccountValues(new Dictionary<string, object?> { { key, entry.DefaultValue } });
            return;
        }
        ResetCore(key, instance);
    }
    public void ResetCore(string key, TInstance? instance) => ResetCoreImpl(key, instance, keepSavedValue: false);

    public void ResetSavedPreference(string key) => ResetCoreImpl(key, null, keepSavedValue: true);

    private void ResetCoreImpl(string key, TInstance? instance, bool keepSavedValue) {
        // Reset must not resurrect an old UiPerformanceMode=True after the next shell switch.
        if (key == VisualProfiles.LegacyKey) key = VisualProfiles.Key;
        if (key == VisualProfiles.Key) keepSavedValue = true;
        TEntry entry = Find(key);
        if (IsRetiredSetting(entry)) return;
        bool clearLocalCacheOnFailure = false;
        try {
            if (entry.GetSourceCode() == LegacySettingSource.Instance && instance is not null) {
                host.ValidateInstanceConfiguration?.Invoke(instance); host.ValidateInstanceSettingWrite?.Invoke(instance, key);
            }
            var access = Access(entry, instance);
            lock (access.Gate) {
                if (!entry.ValueCache.ContainsKey(access.Scope)) ReadEntry(entry, access.Scope, key, instance, null, null);
                if (VbEqual(entry.GetCache(instance), entry.DefaultValue) && !keepSavedValue &&
                    !(entry.GetSourceCode() == LegacySettingSource.Registry && IsCompatibleSetting(entry))) return;
                clearLocalCacheOnFailure = entry.Shared == null;
                Persist(entry, instance, entry.DefaultValue!, () => {
                    if (keepSavedValue) entry.Save(instance);
                    else switch (entry.GetSourceCode()) {
                        case LegacySettingSource.Normal: host.DeleteIni("Setup", key); break;
                        case LegacySettingSource.Registry:
                            using (ILegacySettingsStore? store = host.OpenRegistry(RegistryFolderFor(entry), true, true)) ResetRegistryPreference(store!, entry);
                            break;
                        case LegacySettingSource.Instance:
                            if (instance is null) throw new Exception($"重置版本设置 {key} 时未提供目标版本");
                            if (host.DeleteInstanceIni is not null) host.DeleteInstanceIni(instance, key);
                            else host.DeleteIni(host.InstancePath(instance) + "PCL\\Setup.ini", key);
                            break;
                    }
                    if (!keepSavedValue) entry.Committed();
                });
            }
            entry.OnChanged?.Invoke(entry.DefaultValue!);
        } catch (Exception error) {
            if (entry.GetSourceCode() == LegacySettingSource.Instance && instance is not null && host.InstanceCacheKey is not null) {
                if (clearLocalCacheOnFailure) entry.ValueCache.TryRemove(entry.GetInstanceCacheKey(instance), out _);
            } else if (entry.Shared == null) entry.ValueCache.Clear();
            Log(error, $"重置设置项时出错（{key}）", LegacySettingsLogLevel.Error);
        }
    }
    public string? GetDefault(string key) => VbString(entries()[key].DefaultValue);
    public bool HasSaved(string key, TInstance? instance = null) {
        TEntry entry = entries()[key];
        if (IsRetiredSetting(entry)) return false;
        BindInstanceCache(entry);
        if (entry.GetSourceCode() == LegacySettingSource.Instance && instance is not null) host.ValidateInstanceConfiguration?.Invoke(instance);
        switch (entry.GetSourceCode()) {
            case LegacySettingSource.Normal: return host.HasIni("Setup", key);
            case LegacySettingSource.Registry:
                try {
                    if (host.HasRegistry("HKEY_CURRENT_USER\\Software\\" + RegistryFolderFor(entry), RegistryValueName(entry))) return true;
                    return ReadRegistrySetting(entry, null) is not null;
                } catch (Exception error) {
                    Log(error, $"判断注册表 {key} 是否存在时出错", LegacySettingsLogLevel.Warning);
                    return false;
                }
            default:
                if (instance is null) throw new Exception($"判断版本设置 {key} 是否存在时未提供目标版本");
                return host.HasInstanceIni is not null ? host.HasInstanceIni(instance, key) : host.HasIni(host.InstancePath(instance) + "PCL\\Setup.ini", key);
        }
    }
}

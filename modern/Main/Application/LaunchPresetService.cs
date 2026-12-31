// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using MeloongCore;

namespace PCL;

/// <summary>
/// Independent launch environments for one installed version. Values are captured from the launcher's existing
/// per-instance settings and mod enable state; no second launch argument interpreter is introduced. Before a launch
/// the selected preset is materialized back into those existing stores, where the unchanged PCL launch engine reads it.
/// </summary>
internal static class LaunchPresetService
{
    private const string StoreName = "launch-presets";
    private static readonly object Gate = new();
    private static readonly string[] LaunchKeys =
    [
        "VersionAdvanceJvm", "VersionAdvanceGame", "VersionAdvanceAssets", "VersionAdvanceAssetsV2", "VersionAdvanceRun",
        "VersionAdvanceRunWait", "VersionAdvanceDisableJLW", "VersionAdvanceDisableLUA", "VersionAdvanceDisableModUpdate", "VersionAdvanceGC",
        "VersionRamOptimize", "VersionArgumentTitle", "VersionArgumentInfo", "VersionArgumentIndie", "VersionArgumentIndieV2",
        "VersionArgumentJavaSelect", "VersionArgumentJavaV2", "VersionArgumentJavaRange", "VersionServerEnter"
    ];

    internal static string InstanceKey(ModMinecraft.McInstance instance) =>
        Path.GetFullPath(instance.PathVersion).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    internal static string ModsFolder(ModMinecraft.McInstance instance) => Path.Combine(instance.PathIndie, "mods");

    internal static IReadOnlyList<LaunchPreset> List(ModMinecraft.McInstance instance)
    {
        lock (Gate)
        {
            LaunchPresetDocument document = Load();
            return Normalize(document, instance);
        }
    }

    internal static string? ActiveId(ModMinecraft.McInstance instance)
    {
        lock (Gate) return Load().ActivePresets.GetValueOrDefault(InstanceKey(instance));
    }

    internal static string? DefaultId(ModMinecraft.McInstance instance)
    {
        lock (Gate) return Load().DefaultPresets.GetValueOrDefault(InstanceKey(instance));
    }

    internal static LaunchPreset CreateFromCurrent(ModMinecraft.McInstance instance, string name)
    {
        name = ValidateName(name);
        lock (Gate)
        {
            LaunchPresetDocument document = Load();
            List<LaunchPreset> presets = Normalize(document, instance);
            EnsureUniqueName(presets, name, null);
            var preset = new LaunchPreset { Name = name };
            Capture(instance, preset);
            presets.Add(preset);
            if (string.IsNullOrEmpty(DefaultId(document, instance))) document.DefaultPresets[InstanceKey(instance)] = preset.Id;
            document.ActivePresets[InstanceKey(instance)] = preset.Id;
            Save(document);
            return preset;
        }
    }

    internal static void UpdateFromCurrent(ModMinecraft.McInstance instance, string presetId)
    {
        lock (Gate)
        {
            LaunchPresetDocument document = Load();
            LaunchPreset preset = Find(document, instance, presetId);
            Capture(instance, preset);
            Save(document);
        }
    }

    internal static LaunchPreset Duplicate(ModMinecraft.McInstance instance, string presetId)
    {
        lock (Gate)
        {
            LaunchPresetDocument document = Load();
            List<LaunchPreset> presets = Normalize(document, instance);
            LaunchPreset source = presets.First(item => item.Id == presetId);
            LaunchPreset copy = source.Clone(UniqueName(presets, source.Name + " 副本"));
            ConfigPresetStorage.DuplicateBackup(instance, source.Name, copy.Name);
            presets.Add(copy);
            Save(document);
            return copy;
        }
    }

    internal static void Rename(ModMinecraft.McInstance instance, string presetId, string newName)
    {
        newName = ValidateName(newName);
        lock (Gate)
        {
            LaunchPresetDocument document = Load(); LaunchPreset target = Find(document, instance, presetId); EnsureUniqueName(Normalize(document, instance), newName, presetId);
            EnsureWritable();
            if (!string.Equals(target.Name, newName, StringComparison.Ordinal)) ConfigPresetStorage.RenameBackup(instance, target.Name, newName);
            target.Name = newName; target.UpdatedUtc = DateTime.UtcNow; Save(document);
        }
    }

    internal static void Edit(ModMinecraft.McInstance instance, LaunchPreset edited)
    {
        lock (Gate)
        {
            LaunchPresetDocument document = Load();
            List<LaunchPreset> presets = Normalize(document, instance);
            LaunchPreset target = presets.FirstOrDefault(item => item.Id == edited.Id)
                ?? throw new InvalidOperationException("要编辑的启动预设已经不存在。");
            string name = ValidateName(edited.Name);
            EnsureUniqueName(presets, name, edited.Id);
            if (edited.MemoryMb is < 128 or > 131072 && edited.MemoryMb.HasValue)
                throw new ArgumentOutOfRangeException(nameof(edited.MemoryMb), "内存必须在 128 MB 到 131072 MB 之间，或留空跟随当前设置。");
            if ((edited.JvmArguments?.Length ?? 0) > 4000 || edited.JvmArguments?.IndexOf('\0') >= 0)
                throw new ArgumentException("JVM 参数不能超过 4000 个字符，也不能包含空字符。");
            if (!string.Equals(target.Name, name, StringComparison.Ordinal)) ConfigPresetStorage.RenameBackup(instance, target.Name, name);
            target.Name = name;
            target.MemoryMb = edited.MemoryMb;
            target.JvmArguments = edited.JvmArguments ?? "";
            target.LaunchOptions = new Dictionary<string, string>(edited.LaunchOptions ?? new(), StringComparer.Ordinal);
            target.ModStates = new Dictionary<string, bool>(edited.ModStates ?? new(), StringComparer.OrdinalIgnoreCase);
            target.UpdatedUtc = DateTime.UtcNow;
            Save(document);
        }
    }

    internal static void SetDefault(ModMinecraft.McInstance instance, string presetId)
    {
        lock (Gate)
        {
            LaunchPresetDocument document = Load();
            _ = Find(document, instance, presetId);
            document.DefaultPresets[InstanceKey(instance)] = presetId;
            Save(document);
        }
    }

    internal static void SwitchTo(ModMinecraft.McInstance instance, string presetId)
    {
        lock (Gate)
        {
            LaunchPresetDocument document = Load();
            LaunchPreset target = Find(document, instance, presetId);
            EnsureWritable();
            LaunchPreset? previous = document.ActivePresets.TryGetValue(InstanceKey(instance), out string? previousId) ? FindOrNull(document, instance, previousId) : null;
            Apply(instance, target, previous?.Name);
            document.ActivePresets[InstanceKey(instance)] = target.Id;
            Save(document);
        }
    }

    internal static void Delete(ModMinecraft.McInstance instance, string presetId)
    {
        lock (Gate)
        {
            LaunchPresetDocument document = Load();
            List<LaunchPreset> presets = Normalize(document, instance);
            if (presets.Count <= 1) throw new InvalidOperationException("至少保留一个启动预设；可以编辑它，但不能删除最后一个。");
            LaunchPreset target = presets.FirstOrDefault(item => item.Id == presetId) ?? throw new InvalidOperationException("启动预设不存在。");
            EnsureWritable();
            string key = InstanceKey(instance);
            presets.Remove(target);
            if (document.ActivePresets.GetValueOrDefault(key) == presetId)
            {
                LaunchPreset next = document.DefaultPresets.GetValueOrDefault(key) == presetId
                    ? presets[0] : presets.FirstOrDefault(item => item.Id == document.DefaultPresets.GetValueOrDefault(key)) ?? presets[0];
                Apply(instance, next, target.Name);
                document.ActivePresets[key] = next.Id;
            }
            if (document.DefaultPresets.GetValueOrDefault(key) == presetId) document.DefaultPresets[key] = presets[0].Id;
            Save(document);
            ConfigPresetStorage.RetireBackup(instance, target.Name);
        }
    }

    /// <summary>Called immediately before the real launch engine starts; returns false only when it could not apply.</summary>
    internal static bool PrepareForLaunch(ModMinecraft.McInstance? instance)
    {
        if (instance is null) return true;
        lock (Gate)
        {
            LaunchPresetDocument document = Load();
            string key = InstanceKey(instance);
            List<LaunchPreset> presets = Normalize(document, instance);
            if (presets.Count == 0)
            {
                var initial = new LaunchPreset { Name = "默认" };
                Capture(instance, initial);
                presets.Add(initial);
                document.DefaultPresets[key] = document.ActivePresets[key] = initial.Id;
                Save(document);
                return true;
            }
            string wanted = document.ActivePresets.GetValueOrDefault(key) ?? document.DefaultPresets.GetValueOrDefault(key) ?? presets[0].Id;
            if (presets.Count > 1)
            {
                int? choice = ModBase.RunInUiWait(() => ModMain.SelectChoice(
                    presets.Select(item => new DialogChoice(item.Name, $"内存 {(item.MemoryMb is { } mb ? mb + " MB" : "跟随当前")} · Config config-{ConfigPresetStorage.SafeName(item.Name)}")),
                    "选择本次启动预设", "使用此预设", "取消"));
                if (choice is null || choice.Value < 0 || choice.Value >= presets.Count) return false;
                wanted = presets[choice.Value].Id;
            }
            LaunchPreset preset = presets.FirstOrDefault(item => item.Id == wanted) ?? presets[0];
            EnsureWritable();
            LaunchPreset? previous = document.ActivePresets.TryGetValue(key, out string? previousId) ? presets.FirstOrDefault(item => item.Id == previousId) : null;
            Apply(instance, preset, previous?.Name);
            document.ActivePresets[key] = preset.Id;
            Save(document);
            Logger.Info($"多预设启动：为 {instance.Name} 应用预设“{preset.Name}”。");
            return true;
        }
    }

    private static void EnsureWritable()
    {
        if (ModWatcher.HasRunningMinecraft) throw new InvalidOperationException("游戏正在运行，请先退出游戏再切换启动预设。");
        if (ModMinecraft.McInstanceLock.IsLocked(ModMinecraft.McInstanceSelected)) throw new InvalidOperationException("实例正在执行文件任务，请稍后再切换启动预设。");
    }

    private static void Apply(ModMinecraft.McInstance instance, LaunchPreset preset, string? previousPreset = null)
    {
        ConfigPresetStorage.Switch(instance, previousPreset, preset.Name);
        foreach ((string key, string raw) in preset.LaunchOptions)
        {
            if (!Settings.Entries.TryGetValue(key, out var entry)) continue;
            try { Settings.SetInstanceUserPreference(key, Parse(entry.Type, raw), instance); }
            catch (Exception error) when (error is FormatException or InvalidCastException or OverflowException)
            { Logger.Warn(error, "启动预设中的一个扩展参数无效，已跳过：" + key); }
        }
        if (preset.MemoryMb is { } memory)
        {
            Settings.SetInstanceUserPreference("VersionRamType", 1, instance);
            Settings.SetInstanceUserPreference("VersionRamCustom", Math.Max(1, (int)Math.Ceiling(memory / 1024d)), instance);
        }
        Settings.SetInstanceUserPreference("VersionAdvanceJvm", preset.JvmArguments ?? "", instance);
        ApplyModStates(instance, preset.ModStates);
    }

    private static void Capture(ModMinecraft.McInstance instance, LaunchPreset preset)
    {
        preset.GameVersion = instance.Version?.VanillaName ?? instance.Name;
        preset.Loader = instance.Version?.ModLoaderVersions is { Count: > 0 } loaders ? string.Join(" / ", loaders.Keys) : "Vanilla";
        preset.LaunchOptions = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string key in LaunchKeys)
        {
            if (!Settings.Entries.TryGetValue(key, out var entry)) continue;
            object? value = Settings.Get(key, instance);
            preset.LaunchOptions[key] = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
        }
        object ramType = Settings.Get("VersionRamType", instance);
        object ramGb = Settings.Get("VersionRamCustom", instance);
        preset.MemoryMb = Convert.ToInt32(ramType, CultureInfo.InvariantCulture) == 1
            ? Math.Max(128, Convert.ToInt32(ramGb, CultureInfo.InvariantCulture) * 1024) : null;
        preset.JvmArguments = Convert.ToString(Settings.Get("VersionAdvanceJvm", instance), CultureInfo.InvariantCulture) ?? "";
        preset.ModStates = ScanMods(instance);
        ConfigPresetStorage.Snapshot(instance, preset.Name);
        preset.UpdatedUtc = DateTime.UtcNow;
    }

    private static object Parse(Type type, string raw)
    {
        if (type == typeof(string)) return raw;
        if (type == typeof(bool)) return bool.Parse(raw);
        if (type == typeof(int)) return int.Parse(raw, CultureInfo.InvariantCulture);
        if (type == typeof(long)) return long.Parse(raw, CultureInfo.InvariantCulture);
        return Convert.ChangeType(raw, type, CultureInfo.InvariantCulture);
    }

    internal static Dictionary<string, bool> ScanMods(ModMinecraft.McInstance instance)
    {
        var states = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        string folder = ModsFolder(instance);
        if (!Directory.Exists(folder)) return states;
        try
        {
            foreach (string path in Directory.EnumerateFiles(folder, "*", SearchOption.TopDirectoryOnly))
            {
                string name = Path.GetFileName(path), baseName = ModBaseName(name);
                if (baseName.Length == 0) continue;
                bool enabled = !name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
                // If both variants exist, the enabled copy wins the display state; Apply avoids deleting either.
                states[baseName] = states.TryGetValue(baseName, out bool previous) ? previous || enabled : enabled;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { Logger.Warn(error, "无法扫描实例模组状态，启动预设将只保存可读取的模组。"); }
        return states;
    }

    private static string ModBaseName(string name) => name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) ? name[..^9] : name;

    private static void ApplyModStates(ModMinecraft.McInstance instance, IReadOnlyDictionary<string, bool> states)
    {
        if (states.Count == 0) return;
        string folder = ModsFolder(instance);
        if (!Directory.Exists(folder)) return;
        foreach ((string baseName, bool enabled) in states)
        {
            if (baseName.Length == 0 || baseName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || Path.GetFileName(baseName) != baseName) continue;
            string active = Path.Combine(folder, baseName), disabled = active + ".disabled";
            try
            {
                if (enabled && !File.Exists(active) && File.Exists(disabled)) File.Move(disabled, active);
                else if (!enabled && File.Exists(active) && !File.Exists(disabled)) File.Move(active, disabled);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { Logger.Warn(error, "无法切换预设中的模组状态：" + baseName); }
        }
    }

    private static LaunchPresetDocument Load() => LauncherFeatureStorage.Read(StoreName, () => new LaunchPresetDocument());
    private static void Save(LaunchPresetDocument document) => LauncherFeatureStorage.Write(StoreName, document);

    private static List<LaunchPreset> Normalize(LaunchPresetDocument document, ModMinecraft.McInstance instance) => NormalizeList(document, InstanceKey(instance));

    private static List<LaunchPreset> NormalizeList(LaunchPresetDocument document, string key)
    {
        document.Instances ??= new Dictionary<string, List<LaunchPreset>>(StringComparer.Ordinal);
        document.DefaultPresets ??= new Dictionary<string, string>(StringComparer.Ordinal);
        document.ActivePresets ??= new Dictionary<string, string>(StringComparer.Ordinal);
        if (!document.Instances.TryGetValue(key, out List<LaunchPreset>? presets) || presets is null) document.Instances[key] = presets = new();
        presets.RemoveAll(item => item is null);
        foreach (LaunchPreset preset in presets)
        {
            if (string.IsNullOrWhiteSpace(preset.Id)) preset.Id = Guid.NewGuid().ToString("N");
            preset.LaunchOptions ??= new Dictionary<string, string>(StringComparer.Ordinal);
            preset.ModStates ??= new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        }
        return presets;
    }

    private static LaunchPreset Find(LaunchPresetDocument document, ModMinecraft.McInstance instance, string id) =>
        Normalize(document, instance).FirstOrDefault(item => item.Id == id) ?? throw new InvalidOperationException("启动预设不存在或已被删除。");
    private static LaunchPreset? FindOrNull(LaunchPresetDocument document, ModMinecraft.McInstance instance, string? id) =>
        id is null ? null : Normalize(document, instance).FirstOrDefault(item => item.Id == id);
    private static string? DefaultId(LaunchPresetDocument document, ModMinecraft.McInstance instance) => document.DefaultPresets.GetValueOrDefault(InstanceKey(instance));

    private static string ValidateName(string? name)
    {
        name = (name ?? "").Trim();
        if (name.Length is < 1 or > 40 || name.IndexOfAny(['\r', '\n', '\0']) >= 0) throw new ArgumentException("预设名称需为 1 到 40 个字符，且不能包含换行。");
        return name;
    }

    private static void EnsureUniqueName(List<LaunchPreset> presets, string name, string? exceptId)
    {
        if (presets.Any(item => item.Id != exceptId && string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("同一版本下预设名称不能重复；Config 备份按预设名称保存。");
        if (presets.Any(item => item.Id != exceptId && string.Equals(ConfigPresetStorage.SafeName(item.Name), ConfigPresetStorage.SafeName(name), StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("预设名称清理非法路径字符后与现有预设冲突，请调整名称。");
    }

    private static string UniqueName(List<LaunchPreset> presets, string wanted)
    {
        if (presets.All(item => !string.Equals(item.Name, wanted, StringComparison.OrdinalIgnoreCase))) return wanted;
        for (int index = 2; index < 1000; index++)
        {
            string candidate = wanted + " " + index;
            if (presets.All(item => !string.Equals(item.Name, candidate, StringComparison.OrdinalIgnoreCase))) return candidate;
        }
        return wanted + " " + Guid.NewGuid().ToString("N")[..4];
    }
}

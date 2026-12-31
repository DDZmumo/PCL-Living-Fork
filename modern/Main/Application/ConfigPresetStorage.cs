// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
#nullable enable
using System;
using System.IO;
using System.Linq;
using MeloongCore;

namespace PCL;

/// <summary>
/// Keeps one normal config directory and one sibling config-&lt;preset&gt; snapshot per preset. Snapshot is always completed
/// before an active config is replaced; the previous active directory is moved aside until the target move succeeds.
/// </summary>
internal static class ConfigPresetStorage
{
    internal static string SafeName(string name)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        string safe = string.Concat((name ?? "").Trim().Select(character => invalid.Contains(character) || character is '/' or '\\' ? '_' : character)).TrimEnd('.', ' ');
        if (safe.Length == 0) safe = "preset";
        return safe.Length <= 60 ? safe : safe[..60];
    }

    internal static string BackupPath(ModMinecraft.McInstance instance, string presetName) => Path.Combine(instance.PathIndie, "config-" + SafeName(presetName));
    internal static string ActivePath(ModMinecraft.McInstance instance) => Path.Combine(instance.PathIndie, "config");
    internal const string MarkerFileName = "PCLLF.txt";

    internal static void WriteMarker(string configFolder, string presetName) { Directory.CreateDirectory(configFolder); File.WriteAllText(Path.Combine(configFolder, MarkerFileName), presetName, new System.Text.UTF8Encoding(false)); }
    internal static string? ReadMarker(string configFolder) { try { string file = Path.Combine(configFolder, MarkerFileName); return File.Exists(file) ? File.ReadAllText(file).Trim() : null; } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; } }
    internal static string? FindByMarker(ModMinecraft.McInstance instance, string presetName, bool includeActive = true)
    {
        if (!Directory.Exists(instance.PathIndie)) return null;
        return Directory.EnumerateDirectories(instance.PathIndie, "config*", SearchOption.TopDirectoryOnly)
            .Where(folder => includeActive || !Path.GetFileName(folder).Equals("config", StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault(folder => string.Equals(ReadMarker(folder), presetName, StringComparison.Ordinal));
    }

    internal static void Snapshot(ModMinecraft.McInstance instance, string presetName)
    {
        string source = ActivePath(instance); if (!Directory.Exists(source)) return;
        string target = BackupPath(instance, presetName); if (Path.GetFullPath(source).Equals(Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) return;
        WriteMarker(source, presetName);
        string stage = target + ".snapshot-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            CopyDirectory(source, stage);
            if (Directory.Exists(target))
            {
                string retired = target + ".old-" + Guid.NewGuid().ToString("N")[..8];
                Directory.Move(target, retired);
                try { Directory.Move(stage, target); }
                catch { if (!Directory.Exists(target) && Directory.Exists(retired)) Directory.Move(retired, target); throw; }
                TryDelete(retired);
            }
            else Directory.Move(stage, target);
        }
        finally { if (Directory.Exists(stage)) TryDelete(stage); }
    }

    internal static void Switch(ModMinecraft.McInstance instance, string? previousPreset, string targetPreset)
    {
        if (!string.IsNullOrEmpty(previousPreset) && string.Equals(previousPreset, targetPreset, StringComparison.Ordinal)) return;
        string active = ActivePath(instance);
        if (!string.IsNullOrEmpty(previousPreset)) Snapshot(instance, previousPreset!);
        string? found = FindByMarker(instance, targetPreset, includeActive: false);
        string target = found ?? BackupPath(instance, targetPreset);
        if (Path.GetFullPath(target).Equals(Path.GetFullPath(active), StringComparison.OrdinalIgnoreCase)) { WriteMarker(active, targetPreset); return; }
        if (!Directory.Exists(target))
        {
            // First activation of a newly-created environment: start it from the currently active config and snapshot
            // that baseline under the new preset name. Later edits are saved back before every switch.
            if (Directory.Exists(active)) CopyDirectory(active, target);
            else Directory.CreateDirectory(target);
            WriteMarker(target, targetPreset);
        }
        if (!Directory.Exists(active)) { Directory.Move(target, active); WriteMarker(active, targetPreset); return; }
        string swap = active + ".switch-" + Guid.NewGuid().ToString("N")[..8];
        Directory.Move(active, swap);
        try { Directory.Move(target, active); }
        catch { if (!Directory.Exists(active) && Directory.Exists(swap)) Directory.Move(swap, active); throw; }
        TryDelete(swap);
        WriteMarker(active, targetPreset);
        Logger.Info($"预设 Config 切换完成：{previousPreset ?? "(无)"} → {targetPreset}；非活动配置保存在 config-{SafeName(targetPreset)}。");
    }

    internal static void RenameBackup(ModMinecraft.McInstance instance, string oldName, string newName)
    {
        string oldPath = FindByMarker(instance, oldName, includeActive: false) ?? BackupPath(instance, oldName), newPath = BackupPath(instance, newName);
        if (string.Equals(ReadMarker(ActivePath(instance)), oldName, StringComparison.Ordinal)) WriteMarker(ActivePath(instance), newName);
        if (!Directory.Exists(oldPath) || Path.GetFullPath(oldPath).Equals(Path.GetFullPath(newPath), StringComparison.OrdinalIgnoreCase)) return;
        if (Directory.Exists(newPath)) throw new IOException("目标预设的 Config 备份已存在，拒绝覆盖。");
        Directory.Move(oldPath, newPath);
        WriteMarker(newPath, newName);
    }

    internal static void DuplicateBackup(ModMinecraft.McInstance instance, string sourceName, string copyName)
    {
        string source = FindByMarker(instance, sourceName, includeActive: false) ?? BackupPath(instance, sourceName); if (!Directory.Exists(source)) return;
        string target = BackupPath(instance, copyName); if (Directory.Exists(target)) throw new IOException("复制目标的 Config 备份已存在。");
        CopyDirectory(source, target); WriteMarker(target, copyName);
    }

    internal static void RetireBackup(ModMinecraft.McInstance instance, string presetName)
    {
        string source = FindByMarker(instance, presetName, includeActive: false) ?? BackupPath(instance, presetName); if (!Directory.Exists(source)) return;
        string retired = source + ".deleted-" + DateTime.Now.ToString("yyyyMMddHHmmss");
        Directory.Move(source, retired);
        Logger.Info("删除预设时保留 Config 备份：" + retired);
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.TopDirectoryOnly)) File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
        foreach (string child in Directory.EnumerateDirectories(source, "*", SearchOption.TopDirectoryOnly))
        {
            if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0) continue;
            CopyDirectory(child, Path.Combine(destination, Path.GetFileName(child)));
        }
    }

    private static void TryDelete(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Logger.Warn(error, "清理 Config 切换临时目录失败，保留供恢复：" + folder); }
    }
}

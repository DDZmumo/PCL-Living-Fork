// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.ComponentModel;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using PCLLF.Agent.Core.Bridges;
using PCLLF.Agent.Core.Security;
using PCLLF.Agent.Core.Settings;

namespace PCLLF.Agent.Core.Tools;

public sealed record SettingPatchInput(string Key, JsonElement Value);

/// <summary>
/// Curated, schema-validated launcher settings tools with ShellScopedSettings mapping,
/// L1/L2 approval gating, and batch undo snapshots.
/// </summary>
public sealed class LauncherSettingsTools
{
    private readonly ILauncherSettingsBridge _bridge;
    private readonly LauncherSettingsCatalog _catalog;
    private readonly IAgentApprovalGate _approvalGate;
    private readonly List<SettingsChangeBatch> _undoHistory = [];
    private readonly object _historyLock = new();

    public LauncherSettingsTools(
        ILauncherSettingsBridge bridge,
        IAgentApprovalGate approvalGate,
        LauncherSettingsCatalog? catalog = null)
    {
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        _approvalGate = approvalGate ?? throw new ArgumentNullException(nameof(approvalGate));
        _catalog = catalog ?? LauncherSettingsCatalog.Default;
    }

    public IReadOnlyList<SettingsChangeBatch> GetUndoHistory()
    {
        lock (_historyLock)
        {
            return _undoHistory.ToList();
        }
    }

    public IReadOnlyList<AITool> CreateTools() =>
    [
        AIFunctionFactory.Create(SearchSettingsAsync, "settings_search", "Search PCLLF launcher settings by Chinese/English keyword or category, returning allowed values, scope, and current values."),
        AIFunctionFactory.Create(GetSettingsAsync, "settings_get", "Read current values of specific whitelisted PCLLF settings."),
        AIFunctionFactory.Create(PatchSettingsAsync, "settings_patch", "Modify one or more whitelisted PCLLF launcher settings with validation, ShellScopedSettings mapping, approval, and an undoable snapshot."),
        AIFunctionFactory.Create(UndoSettingsBatchAsync, "settings_undo", "Undo a previous settings_patch batch by batchId (or the most recent batch if omitted).")
    ];

    public async Task<string> SearchSettingsAsync(
        [Description("Keyword or category, e.g. '内存', 'JVM', '下载', '模糊', '音乐', '备份', 'Glass'. Empty lists common settings.")] string? query = null,
        [Description("Optional scope filter: 'global' or 'instance'.")] string? scope = null,
        [Description("Optional instanceId when reading instance-scoped settings.")] string? instanceId = null,
        CancellationToken cancellationToken = default)
    {
        LauncherSettingScope? parsedScope = ParseScope(scope);
        IReadOnlyList<LauncherSettingDescriptor> hits = _catalog.Search(query, parsedScope, limit: 25);
        string? target = hits.Any(d => d.Scope == LauncherSettingScope.Instance)
            ? await _bridge.ResolveInstancePathAsync(instanceId, cancellationToken).ConfigureAwait(false) : null;
        LauncherShellKind shell = _bridge.ActiveShell;

        var items = new List<object>(hits.Count);
        foreach (LauncherSettingDescriptor desc in hits)
        {
            string physicalKey = LauncherSettingsCatalog.ResolvePhysicalKey(desc.Key, shell);
            bool needsInstance = desc.Scope == LauncherSettingScope.Instance && target is null;
            object? currentValue = needsInstance ? null : await _bridge.GetSettingAsync(
                physicalKey, desc.Scope == LauncherSettingScope.Instance ? target : null, cancellationToken).ConfigureAwait(false);

            items.Add(new
            {
                key = desc.Key,
                physicalKey,
                category = desc.Category,
                label = desc.LabelZh,
                description = desc.Description,
                type = desc.ValueKind.ToString(),
                scope = desc.Scope.ToString(),
                risk = desc.ApprovalTier.ToString(),
                min = desc.MinInt,
                max = desc.MaxInt,
                choices = desc.EnumChoices,
                needsInstance,
                currentValue
            });
        }

        return AgentJson.Serialize(new
        {
            activeShell = shell.ToString(),
            count = items.Count,
            settings = items
        });
    }

    public async Task<string> GetSettingsAsync(
        [Description("Setting keys to read.")] string[] keys,
        [Description("Optional instanceId for instance-scoped settings.")] string? instanceId = null,
        CancellationToken cancellationToken = default)
    {
        if (keys is null || keys.Length == 0)
        {
            return JsonError("Provide at least one setting key.");
        }

        LauncherShellKind shell = _bridge.ActiveShell;
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        var rejected = new List<string>();
        string? target = null;

        foreach (string rawKey in keys)
        {
            if (_catalog.IsHardBlocked(rawKey))
            {
                rejected.Add($"{rawKey}: blocked (credentials/internal keys must use dedicated account tools or are read-protected).");
                continue;
            }

            if (!_catalog.TryGetDescriptor(rawKey, out LauncherSettingDescriptor? desc) || desc is null)
            {
                rejected.Add($"{rawKey}: not in allowed settings catalog.");
                continue;
            }

            if (desc.Scope == LauncherSettingScope.Instance &&
                (target ??= await _bridge.ResolveInstancePathAsync(instanceId, cancellationToken).ConfigureAwait(false)) is null)
            {
                rejected.Add($"{rawKey}: select a game instance or provide a valid instanceId.");
                continue;
            }
            string physicalKey = LauncherSettingsCatalog.ResolvePhysicalKey(desc.Key, shell);
            object? val = await _bridge.GetSettingAsync(
                physicalKey, desc.Scope == LauncherSettingScope.Instance ? target : null, cancellationToken).ConfigureAwait(false);

            values[desc.Key] = val;
        }

        return AgentJson.Serialize(new
        {
            ok = rejected.Count == 0,
            activeShell = shell.ToString(),
            values,
            rejected
        });
    }

    public async Task<string> PatchSettingsAsync(
        [Description("JSON object mapping setting keys to new values, e.g. '{\"UiVisualProfile\": 2, \"ToolDownloadThread\": 64}'.")] string changesJson,
        [Description("Short explanation shown to the user in approval dialog and undo card.")] string reason,
        [Description("Optional instanceId when modifying instance-scoped Version* settings.")] string? instanceId = null,
        CancellationToken cancellationToken = default)
    {
        Dictionary<string, JsonElement>? rawChanges;
        try
        {
            rawChanges = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(changesJson);
        }
        catch (JsonException ex)
        {
            return JsonError($"Invalid changesJson: {ex.Message}");
        }

        if (rawChanges is null || rawChanges.Count == 0)
        {
            return JsonError("changesJson must be a non-empty JSON object.");
        }

        LauncherShellKind shell = _bridge.ActiveShell;
        var planned = new List<(LauncherSettingDescriptor Desc, string PhysicalKey, string? TargetInstanceId, object? OldValue, object? NewValue)>();
        AgentApprovalTier highestTier = AgentApprovalTier.L1ScopedWrite;
        string? target = null;

        foreach (KeyValuePair<string, JsonElement> kv in rawChanges)
        {
            if (_catalog.IsHardBlocked(kv.Key))
            {
                return JsonError($"Setting '{kv.Key}' is permanently blocked from raw settings access. Use dedicated account tools for account changes.");
            }

            if (!_catalog.TryGetDescriptor(kv.Key, out LauncherSettingDescriptor? desc) || desc is null)
            {
                return JsonError($"Unknown or non-whitelisted setting key '{kv.Key}'. Call settings_search first.");
            }

            if (!_catalog.TryCoerceAndValidate(desc, kv.Value, out object? typedValue, out string? validationError))
            {
                return JsonError(validationError!);
            }

            string physicalKey = LauncherSettingsCatalog.ResolvePhysicalKey(desc.Key, shell);
            if (desc.Scope == LauncherSettingScope.Instance &&
                (target ??= await _bridge.ResolveInstancePathAsync(instanceId, cancellationToken).ConfigureAwait(false)) is null)
                return JsonError("请先选择有效的游戏实例，再修改实例设置。");
            string? targetInstance = desc.Scope == LauncherSettingScope.Instance ? target : null;
            object? oldValue = await _bridge.GetSettingAsync(physicalKey, targetInstance, cancellationToken).ConfigureAwait(false);

            if (desc.ApprovalTier > highestTier)
            {
                highestTier = desc.ApprovalTier;
            }

            planned.Add((desc, physicalKey, targetInstance, oldValue, typedValue));
        }

        var detailSb = new StringBuilder();
        if (target is not null) detailSb.AppendLine($"实例目录：{target}");
        foreach (var item in planned)
        {
            detailSb.AppendLine($"- {item.Desc.LabelZh} ({item.PhysicalKey}): {FormatVal(item.OldValue)} -> {FormatVal(item.NewValue)}");
        }

        AgentApprovalDecision decision = await _approvalGate.RequestApprovalAsync(
            new AgentApprovalRequest(
                "settings_patch",
                highestTier,
                $"Modify {planned.Count} launcher setting(s): {reason}",
                detailSb.ToString().TrimEnd(),
                ScopeKey: highestTier == AgentApprovalTier.L1ScopedWrite ? "settings:L1" : null),
            cancellationToken).ConfigureAwait(false);

        if (!decision.IsApproved)
        {
            return JsonError(decision.Reason ?? "Settings change denied by user.");
        }

        var applied = new List<SettingsChangeItem>(planned.Count);
        foreach (var item in planned)
        {
            await _bridge.SetSettingAsync(item.PhysicalKey, item.NewValue, item.TargetInstanceId, cancellationToken).ConfigureAwait(false);
            applied.Add(new SettingsChangeItem(item.Desc.Key, item.PhysicalKey, item.TargetInstanceId, item.OldValue, item.NewValue));
        }

        var batch = new SettingsChangeBatch(
            Guid.NewGuid().ToString("N")[..10],
            DateTimeOffset.UtcNow,
            reason,
            applied);

        lock (_historyLock)
        {
            _undoHistory.Add(batch);
        }

        return AgentJson.Serialize(new
        {
            ok = true,
            batchId = batch.BatchId,
            activeShell = shell.ToString(),
            applied = applied.Select(c => new { c.LogicalKey, c.PhysicalKey, c.InstanceId, c.OldValue, c.NewValue })
        });
    }

    public async Task<string> UndoSettingsBatchAsync(
        [Description("Batch ID returned by settings_patch. Omit to undo the most recent settings batch.")] string? batchId = null,
        CancellationToken cancellationToken = default)
    {
        var target = await RestoreBatchAsync(batchId, cancellationToken).ConfigureAwait(false);
        if (target is null) return JsonError("No matching settings change batch available to undo.");
        return AgentJson.Serialize(new
        {
            ok = true,
            undoneBatchId = target.BatchId,
            restoredCount = target.Changes.Count
        });
    }

    private readonly SemaphoreSlim _undoGate = new(1, 1);

    internal async Task<SettingsChangeBatch?> RestoreBatchAsync(string? batchId, CancellationToken cancellationToken)
    {
        await _undoGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            SettingsChangeBatch? target;
            lock (_historyLock)
            {
                target = string.IsNullOrWhiteSpace(batchId)
                    ? _undoHistory.LastOrDefault()
                    : _undoHistory.FirstOrDefault(b => string.Equals(b.BatchId, batchId, StringComparison.OrdinalIgnoreCase));
            }
            if (target is null) return null;
            for (int i = target.Changes.Count - 1; i >= 0; i--)
            {
                SettingsChangeItem change = target.Changes[i];
                await _bridge.SetSettingAsync(change.PhysicalKey, change.OldValue, change.InstanceId, cancellationToken).ConfigureAwait(false);
            }
            lock (_historyLock) _undoHistory.Remove(target);
            return target;
        }
        finally { _undoGate.Release(); }
    }

    private static LauncherSettingScope? ParseScope(string? scope)
    {
        if (string.IsNullOrWhiteSpace(scope)) return null;
        if (scope.Equals("global", StringComparison.OrdinalIgnoreCase)) return LauncherSettingScope.Global;
        if (scope.Equals("instance", StringComparison.OrdinalIgnoreCase)) return LauncherSettingScope.Instance;
        return null;
    }

    private static string FormatVal(object? val) => val is null ? "<null>" : val.ToString() ?? "";

    private static string JsonError(string message) =>
        AgentJson.Serialize(new { ok = false, error = message });
}

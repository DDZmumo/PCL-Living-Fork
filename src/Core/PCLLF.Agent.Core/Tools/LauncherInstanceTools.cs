// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.ComponentModel;
using System.Text.Json;
using Microsoft.Extensions.AI;
using PCLLF.Agent.Core.Bridges;
using PCLLF.Agent.Core.Security;
using PCLLF.Agent.Core.Workspace;

namespace PCLLF.Agent.Core.Tools;

/// <summary>
/// Minecraft launcher domain tools: instance inspection (mods/config/kubejs/logs), ModDependencyInspector,
/// ModCrash + RecentEnvironmentChanges crash analysis, EnvironmentHistory restore points, and Modrinth/CurseForge search.
/// </summary>
public sealed class LauncherInstanceTools
{
    private readonly ILauncherDiagnosticsBridge _diagnostics;
    private readonly AgentWorkspaceGuard _guard;
    private readonly IAgentApprovalGate _approvalGate;

    public LauncherInstanceTools(
        ILauncherDiagnosticsBridge diagnostics,
        AgentWorkspaceGuard guard,
        IAgentApprovalGate approvalGate)
    {
        _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
        _guard = guard ?? throw new ArgumentNullException(nameof(guard));
        _approvalGate = approvalGate ?? throw new ArgumentNullException(nameof(approvalGate));
    }

    public IReadOnlyList<AITool> CreateTools() =>
    [
        AIFunctionFactory.Create(ListInstancesAsync, "instance_list", "List Minecraft instances across registered game directories, including selected instance, loader, and lock state."),
        AIFunctionFactory.Create(InspectInstanceLayoutAsync, "instance_inspect", "Inspect an instance's directory layout (mods/, config/, defaultconfigs/, kubejs/, logs/, crash-reports/, options.txt) and return quick file counts and recent crash/log paths."),
        AIFunctionFactory.Create(InspectModCandidatesAsync, "mod_inspect", "Inspect installed mods, missing dependencies, conflicts and local provider choices. Pass dependencyId for all versions, selection reasons and a read-only replacement simulation of one ID. Unknown is inconclusive; Excluded does not imply a safe replacement."),
        AIFunctionFactory.Create(AnalyzeCrashAsync, "crash_analyze", "Run PCLLF's crash analyzer (ModCrash + RecentEnvironmentChanges + latest crash/log excerpts) to diagnose why an instance failed to launch or crashed."),
        AIFunctionFactory.Create(ListRestorePointsAsync, "restore_point_list", "List EnvironmentHistory restore points for an instance."),
        AIFunctionFactory.Create(CreateRestorePointAsync, "restore_point_create", "Create an EnvironmentHistory restore point before modifying mods or configs."),
        AIFunctionFactory.Create(ToggleModAsync, "mod_toggle", "Enable or disable a mod in an instance (creates a restore point first)."),
        AIFunctionFactory.Create(SearchResourcesAsync, "mc_resource_search", "Search Minecraft mods, modpacks, shaders, or resource packs via PCLLF's Modrinth/CurseForge resource searcher.")
    ];

    public async Task<string> ListInstancesAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<LauncherInstanceSummary> instances = await _diagnostics.ListInstancesAsync(cancellationToken).ConfigureAwait(false);
        return AgentJson.Serialize(new { ok = true, count = instances.Count, instances });
    }

    public async Task<string> InspectInstanceLayoutAsync(
        [Description("Optional instance ID or name. Omit to inspect the currently selected instance.")] string? instanceId = null,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<LauncherInstanceSummary> instances = await _diagnostics.ListInstancesAsync(cancellationToken).ConfigureAwait(false);
        LauncherInstanceSummary? target = ResolveInstance(instances, instanceId);
        if (target is null)
        {
            return JsonError($"Instance '{instanceId ?? "(selected)"}' not found.");
        }

        string root = target.InstanceDirectory;
        WorkspacePathResolution resolved = _guard.Resolve(root);
        if (!resolved.IsInsideWorkspace)
        {
            return JsonError(resolved.DenialReason ?? "Instance directory is outside registered workspace roots.");
        }

        string dir = resolved.ResolvedPhysicalPath;
        static object SummarizeSubdir(string parent, string name)
        {
            string full = Path.Combine(parent, name);
            if (!Directory.Exists(full)) return new { exists = false, path = full, fileCount = 0, sample = Array.Empty<string>() };
            string[] files = Directory.EnumerateFiles(full, "*", SearchOption.TopDirectoryOnly)
                .Where(file => !AgentWorkspaceGuard.IsSensitivePath(file))
                .Select(Path.GetFileName)
                .Where(f => f is not null)
                .Select(f => f!)
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            return new { exists = true, path = full, fileCount = files.Length, sample = files.Take(20).ToArray() };
        }

        string[] recentCrashReports = Directory.Exists(Path.Combine(dir, "crash-reports"))
            ? Directory.EnumerateFiles(Path.Combine(dir, "crash-reports"), "*.txt")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .Take(5)
                .ToArray()
            : Array.Empty<string>();

        string latestLog = Path.Combine(dir, "logs", "latest.log");
        string debugLog = Path.Combine(dir, "logs", "debug.log");
        string optionsTxt = Path.Combine(dir, "options.txt");

        return AgentJson.Serialize(new
        {
            ok = true,
            instance = target,
            directories = new
            {
                mods = SummarizeSubdir(dir, "mods"),
                config = SummarizeSubdir(dir, "config"),
                defaultconfigs = SummarizeSubdir(dir, "defaultconfigs"),
                kubejs = SummarizeSubdir(dir, "kubejs"),
                shaderpacks = SummarizeSubdir(dir, "shaderpacks"),
                resourcepacks = SummarizeSubdir(dir, "resourcepacks"),
                logs = SummarizeSubdir(dir, "logs")
            },
            keyFiles = new
            {
                optionsTxt = File.Exists(optionsTxt) ? optionsTxt : null,
                latestLog = File.Exists(latestLog) ? latestLog : null,
                debugLog = File.Exists(debugLog) ? debugLog : null,
                recentCrashReports
            }
        });
    }

    public Task<string> InspectModsAsync(string? instanceId = null, CancellationToken cancellationToken = default) =>
        InspectModCandidatesAsync(instanceId, cancellationToken: cancellationToken);

    private async Task<string> InspectModCandidatesAsync(
        [Description("Optional instance ID or name. Omit for the selected instance.")] string? instanceId = null,
        [Description("Optional loader mod ID or provided alias. Return its candidates, even if it has only one provider.")] string? dependencyId = null,
        [Description("Zero-based candidate offset. Continue with candidateSelection.nextOffset using the same dependencyId.")] int candidateOffset = 0,
        CancellationToken cancellationToken = default)
    {
        if (candidateOffset < 0) return AgentJson.Serialize(new { ok = false, error = "candidateOffset must be non-negative." });
        string? filter = string.IsNullOrWhiteSpace(dependencyId) ? null : dependencyId.Trim();
        var result = await (filter == null ? _diagnostics.InspectModsAsync(instanceId, cancellationToken)
            : _diagnostics.InspectModCandidatesAsync(filter, instanceId, cancellationToken)).ConfigureAwait(false);
        const int pageSize = 20;
        var page = new List<object>();
        int total = 0, returned = 0;
        foreach (var group in result.CandidateGroups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (filter != null ? !group.Id.Equals(filter, StringComparison.Ordinal)
                : group.Candidates.Count <= 1 && group.Candidates.All(c => !c.IsNested &&
                    c.Status != PCLCS.ModCandidateStatus.Unknown && group.Id == c.ModId)) continue;
            int start = Math.Max(0, candidateOffset - total);
            total += group.Candidates.Count;
            if (returned >= pageSize || start >= group.Candidates.Count &&
                !(filter != null && group.Candidates.Count == 0 && candidateOffset == 0)) continue;
            var candidates = group.Candidates.Skip(start).Take(pageSize - returned).Select(item => new {
                modId = item.ModId, name = item.Name, version = item.Version, providedVersion = item.ProvidedVersion,
                loader = item.Loader, file = item.FileName, entry = item.MetadataPath, parentId = item.ParentId,
                nested = item.IsNested, enabled = item.Enabled, status = item.Status.ToString(),
                cause = item.Cause.ToString(), reason = item.Reason
            }).ToArray();
            page.Add(new {
                id = group.Id, count = group.Candidates.Count, requirementCount = group.Requirements.Count,
                requirements = group.Requirements.Take(12), candidates
            });
            returned += candidates.Length;
        }
        var selection = new {
            dependencyId = filter, scope = filter == null ? "alternatives, nested, aliases and unknown" : "one loader ID",
            total, offset = candidateOffset, returned,
            nextOffset = (long)candidateOffset + returned < total ? candidateOffset + returned : (int?)null,
            replacement = result.Replacement is { } trial ? new {
                status = trial.Status.ToString(), removedFile = trial.RemovedFile, replacementFile = trial.ReplacementFile,
                version = trial.Version, modId = trial.ModId, entry = trial.MetadataPath, message = trial.Message
            } : null,
            groups = page
        };
        // A focused query must not send the entire inventory repeatedly for each page.
        if (filter != null || candidateOffset > 0)
            return AgentJson.Serialize(new { ok = true, result.InstanceName, metadataIncomplete = result.MetadataIncomplete, candidateSelection = selection });
        return AgentJson.Serialize(new
        {
            ok = true,
            result.InstanceName,
            result.ModsDirectory,
            totalMods = result.Mods.Count,
            enabledMods = result.Mods.Count(m => m.IsEnabled),
            disabledMods = result.Mods.Count(m => !m.IsEnabled),
            issueCount = result.Issues.Count,
            issues = result.Issues,
            mods = result.Mods,
            metadataIncomplete = result.MetadataIncomplete,
            candidateSelection = selection
        });
    }

    public async Task<string> AnalyzeCrashAsync(
        [Description("Optional instance ID or name. Omit for currently selected instance.")] string? instanceId = null,
        CancellationToken cancellationToken = default)
    {
        LauncherCrashAnalysisResult report = await _diagnostics.AnalyzeCrashAsync(instanceId, cancellationToken).ConfigureAwait(false);
        return AgentJson.Serialize(new { ok = true, report });
    }

    public async Task<string> ListRestorePointsAsync(
        [Description("Optional instance ID or name.")] string? instanceId = null,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<LauncherRestorePointInfo> points = await _diagnostics.ListRestorePointsAsync(instanceId, cancellationToken).ConfigureAwait(false);
        return AgentJson.Serialize(new { ok = true, count = points.Count, restorePoints = points });
    }

    public async Task<string> CreateRestorePointAsync(
        [Description("Reason label for the restore point.")] string reason,
        [Description("Optional instance ID or name.")] string? instanceId = null,
        CancellationToken cancellationToken = default)
    {
        LauncherRestorePointInfo created = await _diagnostics.CreateRestorePointAsync(reason, instanceId, cancellationToken).ConfigureAwait(false);
        return AgentJson.Serialize(new { ok = true, restorePoint = created });
    }

    public async Task<string> ToggleModAsync(
        [Description("Mod filename (e.g. 'sodium-0.6.jar') or Mod ID.")] string fileNameOrModId,
        [Description("true to enable, false to disable.")] bool enable,
        [Description("Reason for toggling this mod.")] string reason,
        [Description("Optional instance ID or name.")] string? instanceId = null,
        CancellationToken cancellationToken = default)
    {
        AgentApprovalDecision decision = await _approvalGate.RequestApprovalAsync(
            new AgentApprovalRequest(
                "mod_toggle",
                AgentApprovalTier.L1ScopedWrite,
                $"{(enable ? "Enable" : "Disable")} mod '{fileNameOrModId}': {reason}",
                ScopeKey: $"mod_toggle:{instanceId ?? "active"}"),
            cancellationToken).ConfigureAwait(false);

        if (!decision.IsApproved)
        {
            return JsonError(decision.Reason ?? "Mod toggle denied.");
        }

        LauncherRestorePointInfo rp = await _diagnostics.CreateRestorePointAsync(
            $"AI {(enable ? "enable" : "disable")} mod {fileNameOrModId}: {reason}",
            instanceId,
            cancellationToken).ConfigureAwait(false);

        string message = await _diagnostics.ToggleModAsync(fileNameOrModId, enable, instanceId, cancellationToken).ConfigureAwait(false);
        return AgentJson.Serialize(new { ok = true, message, restorePointId = rp.Id });
    }

    public async Task<string> SearchResourcesAsync(
        [Description("Search query, e.g. mod name or missing dependency ID.")] string query,
        [Description("Resource type: 'mod', 'modpack', 'shader', or 'resourcepack'.")] string resourceType = "mod",
        [Description("Optional Minecraft version filter, e.g. '1.21.1'.")] string? minecraftVersion = null,
        [Description("Optional loader filter, e.g. 'fabric', 'neoforge', 'forge'.")] string? loader = null,
        [Description("Max results (1-20).")] int limit = 8,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<LauncherResourceSearchHit> hits = await _diagnostics.SearchResourcesAsync(
            query, resourceType, minecraftVersion, loader, Math.Clamp(limit, 1, 20), cancellationToken).ConfigureAwait(false);

        return AgentJson.Serialize(new { ok = true, count = hits.Count, hits });
    }

    private static LauncherInstanceSummary? ResolveInstance(IReadOnlyList<LauncherInstanceSummary> instances, string? instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
        {
            return instances.FirstOrDefault(i => i.IsSelected) ?? instances.FirstOrDefault();
        }

        return instances.FirstOrDefault(i =>
            string.Equals(i.Id, instanceId, StringComparison.OrdinalIgnoreCase)
            || string.Equals(i.Name, instanceId, StringComparison.OrdinalIgnoreCase));
    }

    private static string JsonError(string message) =>
        AgentJson.Serialize(new { ok = false, error = message });
}

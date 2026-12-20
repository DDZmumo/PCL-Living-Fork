// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLLF.Agent.Core.Bridges;
using PCLLF.Agent.Core.Tools;

namespace PCL;

/// <summary>
/// Bridges PCLLF's real ModDependencyInspector, CrashAnalyzer, RecentEnvironmentChanges,
/// EnvironmentHistory, and ResourceSearcher into PCLLF.Agent.Core.
/// </summary>
internal sealed class LauncherAgentDiagnosticsBridge : ILauncherDiagnosticsBridge
{
    public Task<IReadOnlyList<LauncherInstanceSummary>> ListInstancesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ModMinecraft.McInstance? selected = ModMinecraft.McInstanceSelected;
        IReadOnlyList<ModMinecraft.McInstance> all = LauncherAgentWorkspaceBridge.EnumerateLoadedInstances();

        var list = all.Select(inst =>
        {
            string? loaders = inst.Version?.ModLoaderVersions is { Count: > 0 } lv
                ? string.Join(", ", lv.Select(kv => $"{kv.Key} {kv.Value}"))
                : null;

            return new LauncherInstanceSummary(
                Id: inst.Name,
                Name: inst.Name,
                GameRoot: ModMinecraft.McFolderSelected ?? string.Empty,
                InstanceDirectory: inst.PathIndie,
                MinecraftVersion: inst.Version?.VanillaName,
                LoaderSummary: loaders,
                IsSelected: selected is not null && selected.Equals(inst),
                IsIsolated: !string.Equals(inst.PathIndie.TrimEnd('\\'), (ModMinecraft.McFolderSelected ?? string.Empty).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase),
                IsLocked: ModMinecraft.McInstanceLock.IsLocked(inst));
        }).ToList();

        return Task.FromResult<IReadOnlyList<LauncherInstanceSummary>>(list);
    }

    public Task<LauncherModInspectionResult> InspectModsAsync(string? instanceId = null, CancellationToken cancellationToken = default) =>
        ReadModsAsync(instanceId, null, cancellationToken);

    public Task<LauncherModInspectionResult> InspectModCandidatesAsync(string dependencyId, string? instanceId = null,
        CancellationToken cancellationToken = default) => ReadModsAsync(instanceId, dependencyId, cancellationToken);

    private static Task<LauncherModInspectionResult> ReadModsAsync(string? instanceId, string? dependencyId, CancellationToken cancellationToken)
    {
        ModMinecraft.McInstance instance = LauncherAgentWorkspaceBridge.ResolveInstance(instanceId)
            ?? throw new InvalidOperationException($"未找到实例：{instanceId ?? "(当前选中)"}");

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            string modsDir = Path.Combine(instance.PathIndie, "mods");
            if (!Directory.Exists(modsDir))
            {
                return new LauncherModInspectionResult(
                    instance.Name,
                    modsDir,
                    Array.Empty<LauncherModEntry>(),
                    Array.Empty<LauncherModIssue>());
            }

            ModDependencyInspector.InspectionContext context = ModDependencyInspector.ContextForInstance(instance);
            ModDependencyInspector.InspectionReport report = ModDependencyInspector.Inspect(modsDir, context, cancellationToken);

            return DescribeMods(instance.Name, modsDir, report, cancellationToken, dependencyId);
        }, cancellationToken);
    }

    internal static LauncherModInspectionResult DescribeMods(string instanceName, string modsDir,
        ModDependencyInspector.InspectionReport report, CancellationToken cancellationToken, string? dependencyId = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var mods = report.Mods
            .Where(m => !m.IsBuiltin && !m.IsNested)
            .Select(m => new LauncherModEntry(
                FileName: Path.GetFileName(m.RootPath),
                FullPath: m.RootPath,
                ModId: m.Id,
                DisplayName: m.Name,
                Version: m.Version,
                Loader: m.Format,
                IsEnabled: m.Enabled))
            .OrderBy(m => m.FileName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var issues = report.Issues
            .Select(i => new LauncherModIssue(
                Severity: i.IsError ? "Error" : "Warning",
                Kind: i.KindValue.ToString(),
                ModId: i.Owner?.Id ?? string.Empty,
                Message: i.Message,
                Suggestion: i.Requirement?.Display))
            .ToList();

        var groups = ModDependencyInspector.CandidateGroups(report, null, cancellationToken, dependencyId);
        return new LauncherModInspectionResult(instanceName, modsDir, mods, issues) {
            CandidateGroups = groups,
            Replacement = !string.IsNullOrWhiteSpace(dependencyId) && groups.Count == 1 && groups[0].Candidates.Count > 1
                ? ModDependencyInspector.PreviewReplacement(report, groups[0].Id, cancellationToken) : null,
            MetadataIncomplete = report.MetadataIncomplete
        };
    }

    public Task<LauncherCrashAnalysisResult> AnalyzeCrashAsync(string? instanceId = null, CancellationToken cancellationToken = default)
    {
        ModMinecraft.McInstance instance = LauncherAgentWorkspaceBridge.ResolveInstance(instanceId)
            ?? throw new InvalidOperationException($"未找到实例：{instanceId ?? "(当前选中)"}");

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            // 1. Run PCLLF's real CrashAnalyzer silently (without popping modal dialog)
            string? ruleSummary = null;
            try
            {
                var analyzer = new CrashAnalyzer(instance);
                analyzer.Collect(instance.PathIndie);
                if (analyzer.Prepare())
                {
                    analyzer.Analyze();
                    ruleSummary = analyzer.GetAnalysisSummary(IsManualAnalyze: true);
                }
            }
            catch (Exception ex)
            {
                ruleSummary = $"规则引擎分析异常：{ex.Message}";
            }

            // 2. Build RecentEnvironmentChanges report against last healthy launch
            var changes = new List<LauncherEnvironmentChangeItem>();
            try
            {
                RecentEnvironmentChangesReport envReport = RecentEnvironmentChanges.BuildInstance(instance, cancellationToken);
                if (envReport?.Changes is not null)
                {
                    foreach (RecentEnvironmentChange ch in envReport.Changes.Take(50))
                    {
                        string detail = string.Join(" ", new[] { ch.BeforeVersion, "->", ch.AfterVersion, ch.BeforeState, ch.AfterState }
                            .Where(s => !string.IsNullOrWhiteSpace(s)));
                        changes.Add(new LauncherEnvironmentChangeItem(
                            ch.Kind ?? ch.Category ?? "Changed",
                            ch.Relative ?? ch.PreviousRelative ?? string.Empty,
                            string.IsNullOrWhiteSpace(detail) ? null : detail));
                    }
                }
            }
            catch { }

            // 3. Locate latest crash report and latest.log and extract sanitized bounded excerpts
            string crashDir = Path.Combine(instance.PathIndie, "crash-reports");
            string? latestCrashPath = Directory.Exists(crashDir)
                ? Directory.EnumerateFiles(crashDir, "*.txt").OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault()
                : null;

            string latestLogPath = Path.Combine(instance.PathIndie, "logs", "latest.log");
            string? existingLogPath = File.Exists(latestLogPath) ? latestLogPath : null;

            var excerptSb = new StringBuilder();
            if (latestCrashPath is not null)
            {
                excerptSb.AppendLine($"=== Crash Report: {Path.GetFileName(latestCrashPath)} ===");
                excerptSb.AppendLine(ReadSanitizedBounded(latestCrashPath, 8_000));
            }

            if (existingLogPath is not null)
            {
                excerptSb.AppendLine("=== logs/latest.log (head+tail excerpt) ===");
                excerptSb.AppendLine(ReadSanitizedBounded(existingLogPath, 8_000));
            }

            return new LauncherCrashAnalysisResult(
                InstanceName: instance.Name,
                CrashReportPath: latestCrashPath,
                LatestLogPath: existingLogPath,
                RuleEngineSummary: ruleSummary,
                RecentChanges: changes,
                KeyLogExcerpts: excerptSb.Length > 0 ? excerptSb.ToString() : null);
        }, cancellationToken);
    }

    public Task<IReadOnlyList<LauncherRestorePointInfo>> ListRestorePointsAsync(string? instanceId = null, CancellationToken cancellationToken = default)
    {
        ModMinecraft.McInstance instance = LauncherAgentWorkspaceBridge.ResolveInstance(instanceId)
            ?? throw new InvalidOperationException($"未找到实例：{instanceId ?? "(当前选中)"}");

        return Task.Run<IReadOnlyList<LauncherRestorePointInfo>>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            List<JObject> points = EnvironmentHistory.Points(instance.PathVersion);
            return points.Select(p =>
            {
                string id = p["id"]?.ToString() ?? p["Id"]?.ToString() ?? string.Empty;
                string label = p["label"]?.ToString() ?? p["Label"]?.ToString() ?? string.Empty;
                string? rawTime = p["createdUtc"]?.ToString() ?? p["CreatedUtc"]?.ToString() ?? p["time"]?.ToString();
                DateTimeOffset created = DateTimeOffset.TryParse(rawTime, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset dt)
                    ? dt
                    : DateTimeOffset.MinValue;
                return new LauncherRestorePointInfo(id, created, label, instance.Name);
            }).ToList();
        }, cancellationToken);
    }

    public Task<LauncherRestorePointInfo> CreateRestorePointAsync(string reason, string? instanceId = null, CancellationToken cancellationToken = default)
    {
        ModMinecraft.McInstance instance = LauncherAgentWorkspaceBridge.ResolveInstance(instanceId)
            ?? throw new InvalidOperationException($"未找到实例：{instanceId ?? "(当前选中)"}");

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            string id = EnvironmentHistory.CaptureInstance(instance, reason, cancellationToken);
            return new LauncherRestorePointInfo(id, DateTimeOffset.UtcNow, reason, instance.Name);
        }, cancellationToken);
    }

    public Task<string> ToggleModAsync(string fileNameOrModId, bool enable, string? instanceId = null, CancellationToken cancellationToken = default)
    {
        ModMinecraft.McInstance instance = LauncherAgentWorkspaceBridge.ResolveInstance(instanceId)
            ?? throw new InvalidOperationException($"未找到实例：{instanceId ?? "(当前选中)"}");

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            string modsDir = Path.Combine(instance.PathIndie, "mods");
            if (!Directory.Exists(modsDir))
            {
                throw new DirectoryNotFoundException($"实例未找到 mods 目录：{modsDir}");
            }

            string? targetFile = Directory.EnumerateFiles(modsDir)
                .FirstOrDefault(f => string.Equals(Path.GetFileName(f), fileNameOrModId, StringComparison.OrdinalIgnoreCase));

            if (targetFile is null)
            {
                ModDependencyInspector.InspectionContext ctx = ModDependencyInspector.ContextForInstance(instance);
                ModDependencyInspector.InspectionReport report = ModDependencyInspector.Inspect(modsDir, ctx, cancellationToken);
                targetFile = report.Mods
                    .FirstOrDefault(m => !m.IsNested && !m.IsBuiltin
                        && (string.Equals(m.Id, fileNameOrModId, StringComparison.OrdinalIgnoreCase)
                            || string.Equals(m.Name, fileNameOrModId, StringComparison.OrdinalIgnoreCase)))
                    ?.RootPath;
            }

            if (string.IsNullOrWhiteSpace(targetFile) || !File.Exists(targetFile))
            {
                throw new FileNotFoundException($"在实例 '{instance.Name}' 中未找到匹配 Mod：{fileNameOrModId}");
            }

            string newPath = targetFile;
            ModDependencyInspector.WithUpdateLock(instance, () =>
            {
                bool isDisabled = targetFile.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)
                    || targetFile.EndsWith(".old", StringComparison.OrdinalIgnoreCase);

                if (enable && isDisabled)
                {
                    newPath = targetFile.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)
                        ? targetFile[..^".disabled".Length]
                        : targetFile[..^".old".Length];
                    File.Move(targetFile, newPath, overwrite: false);
                }
                else if (!enable && !isDisabled)
                {
                    newPath = targetFile + ".disabled";
                    File.Move(targetFile, newPath, overwrite: false);
                }
            });

            return $"Mod '{Path.GetFileName(targetFile)}' -> '{Path.GetFileName(newPath)}' (enabled={enable})";
        }, cancellationToken);
    }

    public async Task<IReadOnlyList<LauncherResourceSearchHit>> SearchResourcesAsync(
        string query,
        string resourceType = "mod",
        string? minecraftVersion = null,
        string? loader = null,
        int limit = 10,
        CancellationToken cancellationToken = default)
    {
        ResourceTypes type = resourceType.ToLowerInvariant() switch
        {
            "modpack" => ResourceTypes.ModPack,
            "shader" => ResourceTypes.Shader,
            "resourcepack" => ResourceTypes.ResourcePack,
            "datapack" => ResourceTypes.DataPack,
            _ => ResourceTypes.Mod
        };

        ModLoaders parsedLoader = (loader ?? string.Empty).ToLowerInvariant() switch
        {
            "fabric" => ModLoaders.Fabric,
            "neoforge" => ModLoaders.NeoForge,
            "forge" => ModLoaders.Forge,
            "liteloader" => ModLoaders.LiteLoader,
            _ => ModLoaders.None
        };

        var request = new ResourceSearcher.SearchRequest(type, new ResourceSearcher.SearchResult(), Math.Clamp(limit, 1, 20))
        {
            SearchText = query,
            GameVersion = string.IsNullOrWhiteSpace(minecraftVersion) ? null : minecraftVersion,
            ModLoaders = parsedLoader,
            Sources = ResourcePlatforms.Any
        };

        var loaderTask = ResourceSearcher.GetLoader(null, null);
        await Task.Run(() => loaderTask.WaitForExit(request), cancellationToken).ConfigureAwait(false);

        if (request.Storage?.Results is not { Count: > 0 } results)
        {
            return Array.Empty<LauncherResourceSearchHit>();
        }

        return results.Take(limit).Select(proj => new LauncherResourceSearchHit(
            Source: proj.Platform.ToString(),
            ProjectId: proj.Id ?? proj.Slug ?? string.Empty,
            Title: proj.TranslatedName ?? proj.RawName ?? proj.Slug ?? string.Empty,
            Summary: proj.Description ?? string.Empty,
            Url: proj.Website,
            SupportedLoaders: proj.ModLoaders == ModLoaders.None
                ? Array.Empty<string>()
                : proj.ModLoaders.ToString().Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))).ToList();
    }

    private static string ReadSanitizedBounded(string filePath, int maxChars)
    {
        try
        {
            var buf = new HeadTailTextBuffer(maxChars);
            var sanitizer = new PCLCS.LogExportBackend.LineSanitizer();
            using var reader = new StreamReader(filePath, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            while (reader.ReadLine() is { } line)
            {
                buf.AppendLine(sanitizer.Clean(line));
            }

            string raw = buf.ToString();
            raw = ModMinecraft.FilterAccessToken(raw, '*');
            raw = ModMinecraft.FilterUserName(raw, '*');
            return raw;
        }
        catch (Exception ex)
        {
            return $"[读取失败: {ex.Message}]";
        }
    }
}

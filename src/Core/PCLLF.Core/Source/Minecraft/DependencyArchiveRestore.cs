// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PCLCS;

public sealed partial class ModDependencyAutoFillEngine<TContext, TMod, TDependency, TEdge, TIssue, TImpact, TReport, TOnlineProject, TOnlineDependency, TOnlineFile, TVersion, TNetFile, TItem, TPlan, TActivation, TOptions, TCache> {
    // A deleted author file is not a request for the latest release. Offer only the exact
    // original, and only after its own loader declarations resolve a present requirement.
    public TPlan? PrepareMissingArchives(string root, TReport report, CancellationToken token,
        Func<PackDependencyFile, string?> findOriginal, TOptions? transport = null) {
        if (host.ApplyTransaction is null || report.PackOrigin is not { IsPack: true } origin ||
            !SameFilePath(root, Path.Combine(origin.GameRoot, "mods"))) return null;

        bool Missing(TIssue issue) => issue.KindValue == ModDependencyIssueKind.MissingRequired &&
            issue.Owner.Enabled && !issue.Owner.IsCandidate && issue.Requirement is {
                KindValue: ModDependencyKind.Required, IsUnknown: false, Children.Count: 0
            };
        if (!report.Issues.Any(issue => Missing(issue) && origin.IsOriginalConsumer(issue.Owner.RootPath))) return null;
        var absent = origin.Files.Where(origin.CanRestoreMissing).ToArray();
        if (absent.Length == 0) return null;

        var candidates = new Dictionary<string, (DependencyRestoreFile File, TReport Metadata)>(StringComparer.OrdinalIgnoreCase);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(8));
        int requests = 0;
        foreach (var file in absent) {
            token.ThrowIfCancellationRequested();
            string destination = origin.FullPathForLaunch(file.Relative);
            try {
                host.EnsureWithin(root, destination);
                if (File.Exists(destination) || Directory.Exists(destination)) continue;
                var restore = new DependencyRestoreFile { Relative = file.Relative, ExpectedHash = file.ExpectedHash!,
                    Archive = origin.VerifiedOriginalForLaunch(file, findOriginal, token) };
                if (restore.Archive == null) {
                    if (budget.IsCancellationRequested || requests >= 4 || file.Identity == null) continue;
                    requests++;
                    restore.VerifiedBytes = FetchOriginal(file, report.Context, transport, budget.Token);
                    if (restore.VerifiedBytes == null) continue;
                }
                using Stream input = restore.Archive is string path ? File.OpenRead(path) : new MemoryStream(restore.VerifiedBytes!, false);
                var metadata = ModDependencyInspection<TContext,TMod,TDependency,TEdge,TIssue,TImpact,TReport,TOnlineProject,TOnlineDependency,TOnlineFile>
                    .ReadArchiveDeclarations(input, destination, report.Context, token);
                var top = metadata.Mods.Where(mod => !mod.IsNested && !mod.IsMetadataOnly).ToArray();
                if (metadata.MetadataIncomplete || top.Length == 0 || top.Any(mod => mod.IncompatibleLoader ||
                    report.Mods.Any(local => !local.IsNested && local.Id == mod.Id))) continue;
                restore.Name = top[0].Name ?? top[0].Id;
                candidates.Add(destination, (restore, metadata));
            } catch (OperationCanceledException) { token.ThrowIfCancellationRequested(); }
              catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException or
                    InvalidDataException or ModDependencyHttpFailure or JsonException or FormatException or ArgumentException or
                    InvalidOperationException or OverflowException or TimeoutException) {
                host.Info("原包前置核验失败：" + Path.GetFileName(destination) + "（" + error.GetType().Name + "）");
            }
        }
        if (candidates.Count == 0) return null;

        var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        TReport current = report;
        // Include prerequisites of the restored jars, but never unrelated missing pack files.
        while (true) {
            int prior = selected.Count;
            foreach (var issue in current.Issues.Where(issue => Missing(issue) &&
                         (selected.Contains(issue.Owner.RootPath) || origin.IsOriginalConsumer(issue.Owner.RootPath)))) {
                var matches = candidates.Where(pair => FileSatisfiesDependency(pair.Value.Metadata, pair.Key, issue.Requirement))
                    .Take(2).ToArray();
                if (matches.Length != 1) continue;
                var match = matches[0];
                selected.Add(match.Key);
                var item = match.Value.File;
                if (!item.RequiredBy.Contains(issue.Owner.Name)) item.RequiredBy.Add(issue.Owner.Name);
                item.ResolvedIssues.Add(IssueKey(issue));
            }
            if (prior == selected.Count) break;
            current = new TReport { Context = report.Context, Builtins = report.Builtins, MetadataIncomplete = report.MetadataIncomplete };
            current.Mods.AddRange(report.Mods.Concat(selected.SelectMany(path => candidates[path].Metadata.Mods))
                .Select(mod => mod.CopyWithEnabled(mod.Enabled)));
            BuildReport(current, token);
        }
        if (selected.Count == 0 || current.Edges.Any(edge => selected.Contains(edge.Owner.RootPath) &&
            edge.Requirement.KindValue == ModDependencyKind.Required &&
            (edge.Requirement.IsUnknown || edge.Evaluated && edge.StateValue != ModDependencyMatchState.Satisfied))) return null;
        var previous = report.Issues.Where(issue => issue.IsError).Select(IssueKey).ToHashSet(StringComparer.Ordinal);
        if (current.Issues.Any(issue => issue.IsError && !previous.Contains(IssueKey(issue)))) return null;
        var plan = new TPlan { Root = Path.GetFullPath(root), Report = report, Stamp = Fingerprint(report), RestoreBaseline = true };
        plan.Restores.AddRange(selected.Select(path => candidates[path].File));
        return plan;
    }

    private byte[]? FetchOriginal(PackDependencyFile file, TContext context, TOptions? transport, CancellationToken token) {
        string sha1 = file.ExpectedHash!["sha1:".Length..];
        string[] identity = file.Identity!.Split(':');
        if (identity.Length != 2) return null;
        var request = transport?.Request ?? host.DefaultRequest;
        JObject? version;
        string platform;
        if (identity[0].Equals("modrinth", StringComparison.OrdinalIgnoreCase) && ValidId("Modrinth", identity[1])) {
            platform = "Modrinth";
            string body = new JObject { ["algorithm"] = "sha1", ["hashes"] = new JArray(sha1) }.ToString(Formatting.None);
            version = request("https://api.modrinth.com/v2/version_files", HttpMethod.Post, body, token)?[sha1] as JObject;
            if (version == null || S(version["project_id"]) != identity[1]) return null;
            var exact = A(version["files"]).OfType<JObject>().FirstOrDefault(f =>
                string.Equals(S(f["hashes"]?["sha1"]), sha1, StringComparison.OrdinalIgnoreCase));
            if (exact == null) return null;
            version = (JObject)version.DeepClone();
            version["files"] = new JArray(exact.DeepClone());
        } else if (identity[0].Equals("curseforge", StringComparison.OrdinalIgnoreCase) && ValidId("CurseForge", identity[1])) {
            platform = "CurseForge";
            string[] pin = (file.FileIdentity ?? "").Split(':');
            string endpoint = "https://api.curseforge.com/v1/mods/" + identity[1] + "/files";
            if (pin.Length == 2 && pin[0].Equals("curseforge", StringComparison.OrdinalIgnoreCase) && ValidId(platform, pin[1]))
                version = request(endpoint + "/" + pin[1], HttpMethod.Get, null, token)?["data"] as JObject;
            else
                version = A(request(endpoint + "?gameVersion=" + Uri.EscapeDataString(context.MinecraftVersion ?? "") +
                    "&pageSize=50", HttpMethod.Get, null, token)?["data"]).OfType<JObject>().FirstOrDefault(v =>
                        A(v["hashes"]).Any(h => S(h["algo"]) == "1" && string.Equals(S(h["value"]), sha1, StringComparison.OrdinalIgnoreCase)));
            if (version == null || S(version["modId"]) != identity[1]) return null;
        } else return null;

        if (!string.IsNullOrEmpty(file.FileIdentity) && file.FileIdentity != identity[0] + ":" + S(version["id"])) return null;
        var artifact = ParseVersion(version, platform);
        if (!Compatible(artifact, context) || !SameText(host.Hash(artifact!), sha1)) return null;
        var url = host.DownloadUrls(artifact!).FirstOrDefault(ModDependencyTransport.IsAllowedArchive);
        long size = host.Size(artifact!);
        if (url == null || size > 4L * 1024 * 1024) return null;
        var read = transport?.ArchiveRequest ?? (transport?.Request == null ? ModDependencyTransport.ReadArchive : null);
        byte[]? bytes = read?.Invoke(url, size, token);
        return bytes?.LongLength == size && Convert.ToHexString(SHA1.HashData(bytes)).Equals(sha1, StringComparison.OrdinalIgnoreCase)
            ? bytes : null;
    }
}

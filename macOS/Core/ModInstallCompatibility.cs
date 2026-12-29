// SPDX-License-Identifier: MPL-2.0
using PCLCS;
using Inspector = PCLCS.ModDependencyInspection<
    PCLLF.Mac.MacDependency.Context,PCLLF.Mac.MacDependency.Mod,PCLLF.Mac.MacDependency.Requirement,PCLLF.Mac.MacDependency.Edge,
    PCLLF.Mac.MacDependency.Issue,PCLLF.Mac.MacDependency.Impact,PCLLF.Mac.MacDependency.Report,
    PCLLF.Mac.MacDependency.Project,PCLLF.Mac.MacDependency.OnlineRequirement,PCLLF.Mac.MacDependency.OnlineFile>;

namespace PCLLF.Mac;

internal static partial class Host {
    private static void PreviewModCompatibility(InstallReview plan,MacDependency.Report before,string folder,
        ReviewCandidate[] candidates,CancellationToken token) {
        var declarations = new MacDependency.Report?[candidates.Length];
        // LF's range reader validates Content-Range, the total and entity tags.
        // A CDN without byte ranges is reported as unverified; publication still
        // requires inspecting the exact, digest-checked download.
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(20));
        Parallel.For(0,candidates.Length,new ParallelOptions {MaxDegreeOfParallelism=TransferParallelism(4),CancellationToken=token},i=>{
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
            deadline.CancelAfter(TimeSpan.FromSeconds(6));
            var candidate = candidates[i];
            var url = ReviewedSource(candidate.Platform,candidate.Release);
            try {
                using var stream = new ModArchiveRangeStream(Net,url.AbsoluteUri,candidate.Info.size,deadline.Token);
                var report = Inspector.ReadArchiveDeclarations(stream,Under(folder,candidate.Info.file),before.Context,deadline.Token);
                if (!report.MetadataIncomplete && report.Mods.Any(m=>!m.IsNested)) declarations[i] = report;
            } catch (OperationCanceledException) when (!token.IsCancellationRequested) {}
            catch (Exception e) when (e is IOException or HttpRequestException or InvalidDataException or FormatException or
                                       ArgumentException or InvalidOperationException or OverflowException or Newtonsoft.Json.JsonException) {}
        });
        for (int i=0;i<declarations.Length;i++) if (declarations[i]==null) plan.Unverified.Add(candidates[i].Info.project);
        static bool Conflict(MacDependency.Issue issue) => issue.IsError ||
            issue.KindValue is ModDependencyIssueKind.DuplicateId or ModDependencyIssueKind.Incompatible;
        static string Identity(MacDependency.Issue issue) =>
            issue.KindValue+"|"+issue.Owner.Key+"|"+issue.Requirement?.Display+"|"+
            string.Join("|",issue.RelatedMods.Select(m=>m.Key).Order(StringComparer.Ordinal));
        var known = before.Issues.Where(Conflict).Select(Identity).ToHashSet(StringComparer.Ordinal);
        var enabledOrDisabled = before.Mods.Where(m=>!m.IsNested && !m.IsMetadataOnly).ToLookup(m=>m.Id,StringComparer.Ordinal);
        void Inspect(bool primaryOnly,List<string> warnings) {
            var combined = new MacDependency.Report {Context=before.Context,Builtins=before.Builtins,
                MetadataIncomplete=before.MetadataIncomplete || plan.Unverified.Count>0};
            combined.Mods.AddRange(before.Mods.Select(m=>m.CopyWithEnabled(m.Enabled)));
            for (int i=0;i<candidates.Length;i++) {
                if (primaryOnly && !candidates[i].Info.primary || declarations[i] is not { } report) continue;
                foreach (var mod in report.Mods) {
                    if (!mod.IsNested && enabledOrDisabled[mod.Id].FirstOrDefault() is { } previous)
                        warnings.Add($"{mod.Display} 已由 {Path.GetFileName(previous.RootPath)} 提供，请先核对重复版本。");
                    combined.Mods.Add(mod.CopyWithEnabled(true));
                }
            }
            Inspector.BuildReport(combined,token);
            foreach (var issue in combined.Issues.Where(Conflict)) {
                if (known.Contains(Identity(issue))) continue;
                if (issue.KindValue == ModDependencyIssueKind.MissingRequired &&
                    (primaryOnly || plan.Unverified.Count>0)) continue;
                warnings.Add(issue.Message.ReplaceLineEndings(" · "));
            }
        }
        Inspect(false,plan.Conflicts);
        Inspect(true,plan.PrimaryConflicts);
    }
}

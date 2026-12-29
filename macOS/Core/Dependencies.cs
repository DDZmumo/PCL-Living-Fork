// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

using Inspector = PCLCS.ModDependencyInspection<
    MacDependency.Context, MacDependency.Mod, MacDependency.Requirement, MacDependency.Edge,
    MacDependency.Issue, MacDependency.Impact, MacDependency.Report,
    MacDependency.Project, MacDependency.OnlineRequirement, MacDependency.OnlineFile>;

// Bind the shared inspector's generic contracts. All archive parsing, nested provider
// selection, version matching and error severity decisions stay in PCLCS.
file static class MacDependency {
    internal sealed class Context : Inspector.ContextData { }
    internal sealed class Mod : Inspector.ModData { }
    internal sealed class Requirement : Inspector.DependencyData {
        public override ModDependencyKind KindValue { get; set; }
    }
    internal sealed class Edge : Inspector.EdgeData {
        public override ModDependencyMatchState StateValue { get; set; }
    }
    internal sealed class Issue : Inspector.IssueData {
        public override ModDependencyIssueKind KindValue { get; set; }
    }
    internal sealed class Impact : Inspector.ImpactData { }
    internal sealed class Report : Inspector.ReportData { }
    internal sealed class Project : Inspector.OnlineProjectData { }
    internal sealed class OnlineRequirement : Inspector.OnlineDependencyData { }
    internal sealed class OnlineFile : Inspector.OnlineFileData { }
}

internal static partial class Host {
    static object Dependencies(JObject input, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        string directory = InstanceDirectory(input);
        string mods = Under(directory, "mods");
        var profile = ReadProfile(Root(input), Path.GetFileName(directory));
        var context = Inspector.ContextForInstance(profile, new ModDependencyInstanceHost<MacProfile> {
            Reliable = p => p.Game.Reliable,
            VanillaName = p => p.Game.VanillaName,
            ModLoaderVersions = p => p.Game.ModLoaderVersions.Select(item =>
                new KeyValuePair<string, string?>(item.Key.ToString(), item.Value)),
            JsonObject = p => p.Json,
            HasOptiFine = p => p.Game.HasOptiFine,
            OptiFine = p => p.Game.OptiFine,
            OptiFineAsMod = p => p.Game.OptiFineAsMod
        });
        // The version's minimum Java is not necessarily the user's selected runtime.
        context.IgnoreJavaRequirements = true;
        if (profile.Fabric != null)
            context.FabricDependencyOverridesContents = FabricDependencyOverrideFile.Read(
                Under(directory, FabricDependencyOverrideFile.RelativePath));

        // ScanRaw skips linked archives, preserves disabled providers for diagnostics
        // and resolves all top-level files as one graph without writing an index.
        var report = Inspector.ScanRaw(mods, context, token, ForceFresh: true);
        token.ThrowIfCancellationRequested();
        int count = report.Mods.Where(m => m.Enabled && !m.IsNested)
            .Select(m => m.RootPath).Distinct(StringComparer.Ordinal).Count();
        var errors = report.Issues.Where(i => i.IsError).Select(i => i.Message);
        var warnings = report.Issues.Where(i => !i.IsError).Select(i => i.Message).Concat(report.Notices);
        if (report.MetadataIncomplete) warnings = warnings.Prepend("部分模组的元数据不完整，缺少依赖的提示需要手动核对。");
        return new { count, errors = Summarize(errors), warnings = Summarize(warnings) };

        static string[] Summarize(IEnumerable<string> messages) {
            const int limit = 24, length = 240;
            var lines = messages.Where(text => !string.IsNullOrWhiteSpace(text))
                .Distinct(StringComparer.Ordinal).Take(limit + 1).Select(text => {
                    if (text.Length > length)
                        text = text[..(char.IsHighSurrogate(text[length - 2]) ? length - 2 : length - 1)] + "…";
                    return text.ReplaceLineEndings(" ").Trim();
                }).ToArray();
            if (lines.Length > limit) {
                lines[limit - 1] = "还有更多项目，请处理后重新检查。";
                return lines[..limit];
            }
            return lines;
        }
    }
}

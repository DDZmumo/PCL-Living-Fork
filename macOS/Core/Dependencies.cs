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
internal static class MacDependency {
    internal sealed class Context : Inspector.ContextData { }
    internal sealed class Mod : Inspector.ModData { }
    // PCLCS marks the virtual properties JsonIgnore. Keep LF's public backing
    // fields so an index hit preserves enum values, including optional edges.
    internal sealed class Requirement : Inspector.DependencyData {
        public ModDependencyKind Kind;
        public override ModDependencyKind KindValue { get => Kind; set => Kind=value; }
    }
    internal sealed class Edge : Inspector.EdgeData {
        public ModDependencyMatchState State;
        public override ModDependencyMatchState StateValue { get => State; set => State=value; }
    }
    internal sealed class Issue : Inspector.IssueData {
        public ModDependencyIssueKind Kind;
        public override ModDependencyIssueKind KindValue { get => Kind; set => Kind=value; }
    }
    internal sealed class Impact : Inspector.ImpactData { }
    internal sealed class Report : Inspector.ReportData { }
    internal sealed class Project : Inspector.OnlineProjectData { }
    internal sealed class OnlineRequirement : Inspector.OnlineDependencyData { }
    internal sealed class OnlineFile : Inspector.OnlineFileData { }
}

internal static partial class Host {
    static MacDependency.Context DependencyContext(string directory,MacProfile profile) {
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

        return context;
    }

    static object Dependencies(JObject input, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        string root = Root(input);
        string directory = InstanceDirectory(input);
        string mods = Under(directory,"mods");
        var context = DependencyContext(directory,ReadProfile(root,Path.GetFileName(directory)));
        bool rebuild = input.Value<bool>("rebuild");
        string? file = input.Value<string>("file");
        bool graph = rebuild || file != null || input.Value<bool>("graph");
        MacDependency.Report report;
        if (graph) {
            // LF's index key folds case. Give every instance its own physical
            // namespace so two distinct APFS volumes/names never share a tree.
            Inspector.Index.CacheDirectory = Under(root,".workbench",Path.GetFileName(directory),"dependency-index");
            if (rebuild) Report("更新依赖索引",0.05);
            try {
                report = rebuild ? Inspector.RebuildIndex(mods,context,token) : Inspector.Inspect(mods,context,token);
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException) {
                report = Inspector.ScanRaw(mods,context,token,ForceFresh:true);
                report.Notices.Add("无法写入依赖索引，本次改用实时扫描。");
            }
        } else {
            // Launch validation must not trust mtime-only index snapshots.
            report = Inspector.ScanRaw(mods,context,token,ForceFresh:true);
        }
        token.ThrowIfCancellationRequested();
        int count = report.Mods.Where(m => m.Enabled && !m.IsNested)
            .Select(m => m.RootPath).Distinct(StringComparer.Ordinal).Count();
        var errors = report.Issues.Where(i => i.IsError).Select(i => i.Message);
        var warnings = report.Issues.Where(i => !i.IsError).Select(i => i.Message).Concat(report.Notices);
        if (report.MetadataIncomplete) warnings = warnings.Prepend("部分模组的元数据不完整，缺少依赖的提示需要手动核对。");
        if (!graph) return new { count, errors = Summarize(errors), warnings = Summarize(warnings) };
        var rows = DependencyRows(mods,report,file,token);
        if (rebuild) Report("依赖索引已更新",1);
        return new {count,errors=Summarize(errors),warnings=Summarize(warnings),mods=rows,
            indexHit=report.IndexHit,indexPersisted=report.IndexPersisted,archivesRead=report.IndexArchivesRead};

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

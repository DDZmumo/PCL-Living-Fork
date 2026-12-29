// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS;
using Local = PCLCS.ModDependencyInspection<PCLLF.Mac.Context,PCLLF.Mac.Mod,PCLLF.Mac.Dependency,PCLLF.Mac.Edge,PCLLF.Mac.Issue,PCLLF.Mac.Impact,PCLLF.Mac.Report,PCLLF.Mac.Project,PCLLF.Mac.Requirement,PCLLF.Mac.Archive>;

namespace PCLLF.Mac;

internal sealed class Context : Local.ContextData {}
internal sealed class Mod : Local.ModData {}
internal sealed class Dependency : Local.DependencyData { public override ModDependencyKind KindValue { get; set; } }
internal sealed class Edge : Local.EdgeData { public override ModDependencyMatchState StateValue { get; set; } }
internal sealed class Issue : Local.IssueData { public override ModDependencyIssueKind KindValue { get; set; } }
internal sealed class Impact : Local.ImpactData {}
internal sealed class Report : Local.ReportData {}
internal sealed class Project : Local.OnlineProjectData {}
internal sealed class Requirement : Local.OnlineDependencyData {}
internal sealed class Archive : Local.OnlineFileData {}

internal static partial class Program {
    static object CheckDependencies(JObject request) {
        var context = new Context {
            MinecraftVersion = request.Value<string>("minecraft"), JavaVersion = request.Value<string>("java"),
            Side = "client", LoaderKnown = true
        };
        var loader = request.Value<string>("loader") switch {
            "fabric" => "fabricloader", "quilt" => "quilt_loader", "forge" => "forge", "neoforge" => "neoforge", _ => ""
        };
        string? version = request.Value<string>("loaderVersion");
        if (loader != "") context.LoaderVersions[loader] = string.IsNullOrWhiteSpace(version) ? null : version;
        if (loader == "quilt_loader") context.LoaderVersions["fabricloader"] = null;
        if (loader == "neoforge" && context.MinecraftVersion == "1.20.1") context.LoaderVersions["forge"] = version;
        var path = Absolute(request, "folder");
        if (Path.GetFileName(path) != "mods") throw new IOException("请选择模组文件夹。");
        var adjustments = Path.Combine(Path.GetDirectoryName(path)!, "config", "fabric_loader_dependencies.json");
        if (File.Exists(adjustments) && (File.GetAttributes(adjustments) & FileAttributes.ReparsePoint) == 0)
            context.FabricDependencyOverridesPath = adjustments;
        using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        Report report = Local.ScanRaw(path, context, cancel.Token, true);
        return new {
            report.HasErrors, report.MetadataIncomplete, summary = report.ToSummary(30),
            count = report.Mods.Count(m => m.Enabled && !m.IsNested && !m.IsBuiltin),
            issues = report.Issues.Take(300).Select(issue => new {
                issue.IsError, issue.Message, kind = issue.KindValue.ToString(), owner = issue.Owner?.Name,
                id = issue.Requirement?.Id, source = Path.GetFileName(issue.Owner?.RootPath)
            }).ToArray(),
            notes = report.Notices.Take(60).ToArray()
        };
    }
}

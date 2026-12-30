// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS;
using Local = PCLCS.ModDependencyInspection<PCLLF.Desktop.Backend.Context,PCLLF.Desktop.Backend.Mod,PCLLF.Desktop.Backend.Dependency,PCLLF.Desktop.Backend.Edge,PCLLF.Desktop.Backend.Issue,PCLLF.Desktop.Backend.Impact,PCLLF.Desktop.Backend.Report,PCLLF.Desktop.Backend.Project,PCLLF.Desktop.Backend.Requirement,PCLLF.Desktop.Backend.Archive>;

namespace PCLLF.Desktop.Backend;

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

public static class Dependencies
{
    public static string Inspect(Instance game, CancellationToken token, bool fail = false)
    {
        var folder = Path.Combine(game.Data, "mods");
        if (!Directory.Exists(folder) || !Directory.EnumerateFiles(folder, "*.jar").Any()) return "未发现启用的模组。";
        var context = new Context { MinecraftVersion = game.Version, JavaVersion = game.Java.ToString(), LoaderKnown = true };
        if (game.Fabric != null) context.LoaderVersions["fabricloader"] = game.Fabric;
        Report report = Local.ScanRaw(folder, context, token, true);
        var summary = report.ToSummary(30);
        if (report.HasErrors && fail) throw new InvalidDataException("模组依赖检查未通过。" + summary);
        return string.IsNullOrWhiteSpace(summary) ? "模组依赖检查完成。" : summary;
    }
}

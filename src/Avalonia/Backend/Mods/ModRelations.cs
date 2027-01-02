// SPDX-License-Identifier: MPL-2.0
global using ModRelationInspector = PCLCS.ModDependencyInspection<
    PCLLF.Desktop.Backend.ModRelations.Context, PCLLF.Desktop.Backend.ModRelations.Mod,
    PCLLF.Desktop.Backend.ModRelations.Requirement, PCLLF.Desktop.Backend.ModRelations.Edge,
    PCLLF.Desktop.Backend.ModRelations.Issue, PCLLF.Desktop.Backend.ModRelations.Impact,
    PCLLF.Desktop.Backend.ModRelations.Report, PCLLF.Desktop.Backend.ModRelations.Project,
    PCLLF.Desktop.Backend.ModRelations.OnlineDependency, PCLLF.Desktop.Backend.ModRelations.OnlineFile>;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;

namespace PCLLF.Desktop.Backend;

/// <summary>One read-only inventory for the local graph, candidate browser and replacement preview.</summary>
public sealed class ModRelations
{
    public static void TrimIdleMemory() => ModRelationInspector.Index.TrimIdleMemory();
    internal sealed class Context : ModRelationInspector.ContextData;
    internal sealed class Mod : ModRelationInspector.ModData;
    // Persist the same enum names as the WPF index. The generic *Value accessors are ignored by JSON.
    internal sealed class Requirement : ModRelationInspector.DependencyData
    {
        public ModDependencyKind Kind;
        public override ModDependencyKind KindValue { get => Kind; set => Kind = value; }
    }
    internal sealed class Edge : ModRelationInspector.EdgeData
    {
        public ModDependencyMatchState State;
        public override ModDependencyMatchState StateValue { get => State; set => State = value; }
    }
    internal sealed class Issue : ModRelationInspector.IssueData
    {
        public ModDependencyIssueKind Kind;
        public override ModDependencyIssueKind KindValue { get => Kind; set => Kind = value; }
    }
    internal sealed class Impact : ModRelationInspector.ImpactData;
    internal sealed class Report : ModRelationInspector.ReportData;
    internal sealed class Project : ModRelationInspector.OnlineProjectData;
    internal sealed class OnlineDependency : ModRelationInspector.OnlineDependencyData;
    internal sealed class OnlineFile : ModRelationInspector.OnlineFileData;

    public sealed record Row(string Name, string Detail, string? DependencyId = null, bool Warning = false);
    public ModStarNetwork Stars { get; }
    public bool Local => report != null;
    public bool Incomplete => report is { MetadataIncomplete: true } or { IndexReadFailed: true };
    public IReadOnlyList<Row> Contents { get; } = [];
    public IReadOnlyList<Row> Required { get; } = [];
    public IReadOnlyList<Row> Dependents { get; } = [];
    public IReadOnlyList<Row> Issues { get; } = [];
    private readonly Report? report;
    private readonly string? path;
    private readonly Instance? game;

    internal static Context ContextFor(Instance game, JavaRuntime? runtime = null)
    {
        var context = new Context
        {
            MinecraftVersion = game.Version, LoaderKnown = game.HasLoader,
            JavaVersion = runtime?.ProbedVersion?.ToString() ?? (runtime?.Major ?? game.Java).ToString()
        };
        if (game.LoaderKey is { } key)
        {
            string id = key switch { "fabric" => "fabricloader", "quilt" => "quilt_loader", _ => key };
            context.LoaderVersions[id] = game.LoaderVersion!;
        }
        if (game.LiteLoader != null) context.LoaderVersions["liteloader"] = game.LiteLoader;
        return context;
    }

    public static ModRelations ForLocal(Instance game, string path, CancellationToken token, JavaRuntime? runtime = null)
    {
        token.ThrowIfCancellationRequested();
        LocalMods.Validate(game, path);
        path = Path.GetFullPath(path);
        string folder = Path.Combine(game.Data, "mods");
        // The shared inspector normalises Windows paths. Never combine two distinct archives on Unix.
        if (!OperatingSystem.IsWindows())
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles())
            {
                token.ThrowIfCancellationRequested();
                string ext = Path.GetExtension(ModFileNames.EnabledPath(file.Name));
                if (ext.ToLowerInvariant() is not (".jar" or ".litemod" or ".zip") ||
                    (file.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                if (!seen.Add(file.Name))
                    throw new IOException("有多个模组文件名仅大小写不同，无法可靠区分依赖关系。");
            }
        }
        var context = ContextFor(game, runtime);
        if (game.Fabric != null) context.FabricDependencyOverridesContents = DependencyReview.ReadFabricOverrides(folder, token);
        var result = ModRelationInspector.InspectForImpact(folder, context, token);
        token.ThrowIfCancellationRequested();
        return new(game, result, path, token);
    }

    public byte[]? Icon(ModStarNetwork.Node node, CancellationToken token)
    {
        if (game == null || node.Archive == null || string.IsNullOrWhiteSpace(node.Entry)) return null;
        return LocalMods.ReadIcon(game, node.Archive, node.Entry, token);
    }

    private ModRelations(Instance game, Report source, string file, CancellationToken token)
    {
        this.game = game;
        report = source;
        path = file;
        Stars = source.Stars(file);
        token.ThrowIfCancellationRequested();
        bool Here(Mod? mod) => mod != null && !mod.IsBuiltin && !string.IsNullOrEmpty(mod.RootPath)
            && ModRelationInspector.SameFilePath(mod.RootPath, file);
        var focus = source.Mods.Where(Here).OrderBy(m => m.IsNested).ToArray();
        Contents = focus.Select(m => new Row(m.Display,
            $"{m.Version} · {m.Format}" + (m.Enabled ? "" : " · 已禁用") +
            (m.IsNested ? " · 内嵌\n" + m.MetadataPath : ""), m.Id)).ToArray();
        Issues = source.Issues.Where(i => Here(i.Owner) || i.RelatedMods.Any(Here))
            .OrderByDescending(i => i.IsError)
            .Select(i => new Row(i.IsError ? "依赖问题" : "提示", i.Message, i.Requirement?.Id, i.IsError)).ToArray();

        var incoming = new List<Row>();
        var needed = new List<Row>();
        var alternatives = ModRelationInspector.FabricGraphProviderAlternatives(source);
        foreach (var edge in source.Edges)
        {
            token.ThrowIfCancellationRequested();
            if (!edge.Evaluated || edge.ConditionBypassed || edge.Requirement.KindValue != ModDependencyKind.Required) continue;
            var providers = alternatives.GetValueOrDefault(edge) ?? edge.Providers;
            if (Here(edge.Owner))
            {
                string state = edge.StateValue switch
                {
                    ModDependencyMatchState.Satisfied => "已满足",
                    ModDependencyMatchState.Unsatisfied => "未满足",
                    _ => "待核实"
                };
                string Identify(Mod m) => m.IsBuiltin ? m.Display + " " + m.Version :
                    $"{m.Display} {m.Version} · {Path.GetFileName(m.RootPath)}" + (m.IsNested ? " · 内嵌" : "");
                string detail = edge.Owner.Id + " · " + state;
                if (alternatives.ContainsKey(edge)) detail += " · 多个等效候选";
                foreach (var value in providers.Take(3)) detail += "\n" + Identify(value);
                if (providers.Count > 3) detail += $"\n另有 {providers.Count - 3} 个候选";
                needed.Add(new(edge.Requirement.Display, detail, providers.Any(m => m.IsBuiltin) ? null : edge.Requirement.Id,
                    edge.StateValue != ModDependencyMatchState.Satisfied));
            }
            else if (providers.Any(Here))
            {
                var kind = ModRelationInspector.GraphFileProviderRelation(source, edge, file, alternatives);
                if (kind == ModDependencyFileProviderKind.None) continue;
                string relation = kind == ModDependencyFileProviderKind.Possible ? "候选" : "必需";
                incoming.Add(new(edge.Owner.Display, $"{Path.GetFileName(edge.Owner.RootPath)}\n{relation} · {edge.Requirement.Display}",
                    edge.Requirement.Id));
            }
        }
        // Disabled archives and filtered embedded candidates retain declarations but have no live edges.
        var evaluated = source.Edges.Select(e => e.Owner).ToHashSet();
        foreach (var mod in focus.Where(m => !evaluated.Contains(m) &&
            !(m.Enabled && m.FabricSchema >= 0 && source.Context.FabricDependencyOverridesContents != null)))
        {
            token.ThrowIfCancellationRequested();
            foreach (var dep in mod.Dependencies.Where(d => d.KindValue == ModDependencyKind.Required))
                needed.Add(new(dep.Display, mod.Id + " · 仅声明，未参与解析", dep.Id));
        }
        Required = needed;
        Dependents = incoming;
    }

    private Report LocalReport => report ?? throw new InvalidOperationException("请先选择本地模组。");

    public IReadOnlyList<ModCandidateGroup> Candidates(CancellationToken token) =>
        ModRelationInspector.GetCandidateGroups(LocalReport, path, token: token);

    public ModReplacementEvidence Preview(string id, CancellationToken token) =>
        ModRelationInspector.PreviewReplacement(LocalReport, id, token);

    public string Details(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string text = LocalReport.DescribeFile(path!);
        token.ThrowIfCancellationRequested();
        return text;
    }

    private ModRelations(ModStarNetwork network) => Stars = network;

    // The catalog already has the selected file. Keep project IDs and version-only pins separate.
    public static ModRelations ForProject(Favorite project, CatalogFile file, IReadOnlyList<Favorite>? known = null)
    {
        if (project.Type != "mod" || string.IsNullOrWhiteSpace(project.Id) ||
            !string.IsNullOrEmpty(file.ProjectId) && file.ProjectKey != project.Id)
            throw new InvalidDataException("所选文件不属于当前模组。");
        static ResourceProjectModel Model(Favorite item) => new(new JObject
        {
            ["Id"] = CatalogIdentity.Parse(item.Id).ProjectId, ["Platform"] = (int)CatalogIdentity.Parse(item.Id).Platform,
            ["Types"] = (int)ResourceTypes.Mod, ["RawName"] = item.Title, ["Description"] = item.Description,
            ["LogoUrl"] = item.IconUrl, ["DownloadCount"] = Math.Clamp(item.Downloads, 0, int.MaxValue),
            ["LastUpdate"] = item.Updated?.UtcDateTime ?? DateTime.MinValue, ["Tags"] = new JArray()
        }, new ResourceProjectServices { StoreCache = _ => { } });
        var names = (known ?? []).Where(item => item.Type == "mod" && !string.IsNullOrWhiteSpace(item.Id))
            .DistinctBy(item => item.Id, StringComparer.Ordinal).ToDictionary(item => item.Id, StringComparer.Ordinal);
        var version = new ResourceVersionModel(new ResourceVersionServices())
        {
            Id = file.VersionId, ProjectId = CatalogIdentity.Parse(project.Id).ProjectId, FileName = file.Name, Display = file.Title,
            ResourceType = ResourceTypes.Mod, Version = file.Version, Dependencies = [.. file.Required],
            RequiredDependencyReferences = file.Dependencies.Length == 0 ? null : [.. file.Dependencies]
        };
        return new(ModStarNetwork.ForVersion(Model(project), version,
            id => names.TryGetValue(CatalogIdentity.Key(file.Platform, id), out var item) ? Model(item) : null));
    }
}

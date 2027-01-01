// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using Inspector = PCLCS.ModDependencyInspection<PCLCS.Applications.DependencyReview.Context,
    PCLCS.Applications.DependencyReview.Mod, PCLCS.Applications.DependencyReview.Dependency,
    PCLCS.Applications.DependencyReview.Edge, PCLCS.Applications.DependencyReview.Issue,
    PCLCS.Applications.DependencyReview.Impact, PCLCS.Applications.DependencyReview.Report,
    PCLCS.Applications.DependencyReview.Project, PCLCS.Applications.DependencyReview.OnlineDependency,
    PCLCS.Applications.DependencyReview.OnlineFile>;

namespace PCLCS.Applications;

public enum DependencyAction { NeedsInput, Repair, Cancel, Continue, Manage }
public sealed record DependencyDecision(DependencyAction Action, IReadOnlyList<string> Selected) {
    public static DependencyDecision Required { get; } = new(DependencyAction.NeedsInput, []);
    public static DependencyDecision FromDialog(int choice, LegacyLaunchDependencyPlan? plan) {
        if (choice == 2) return new(DependencyAction.Cancel, []);
        if (choice == 3) return new(DependencyAction.Continue, []);
        if (choice != 1 || plan == null || !(plan.HasDisableOptions || plan.ItemsCount > 0 || plan.EnablesCount > 0))
            return new(DependencyAction.Manage, []);
        var selected = Selection(plan);
        return selected.Length == 0 ? Required : new(DependencyAction.Repair, Array.AsReadOnly(selected));
    }

    private static string[] Selection(LegacyLaunchDependencyPlan plan) {
        if (!plan.HasDisableOptions) return plan.RepairIds.Distinct(StringComparer.Ordinal).ToArray();
        var selected = plan.ReadDisableId?.Invoke();
        return !string.IsNullOrEmpty(selected) && plan.RepairIds.Contains(selected, StringComparer.Ordinal)
            ? [selected] : [];
    }
    public bool Matches(LegacyLaunchDependencyPlan plan) =>
        Action == DependencyAction.Repair && Selected.Count > 0 && Selection(plan).SequenceEqual(Selected, StringComparer.Ordinal);
}

public sealed class DependencyInputRequiredException() : InvalidOperationException("启动前需要确认模组依赖。");

public sealed record DependencyIssue(string Kind, bool Error, string? Owner, string? Requirement, string Message);
public sealed record InspectedMod(string Id, string? Version, bool Enabled);
public sealed record DependencyReport(IReadOnlyList<InspectedMod> Mods, IReadOnlyList<DependencyIssue> Issues, bool Incomplete) {
    public bool NeedsDecision => Incomplete || Issues.Any(issue => issue.Error);
}

/// <summary>Uses the product's read-only inventory path, including JAR-in-JAR resolution and loader rules.</summary>
public static class DependencyReview {
    public static void TrimIdleMemory() => Inspector.Index.TrimIdleMemory();
    internal sealed class Context : Inspector.ContextData;
    internal sealed class Mod : Inspector.ModData;
    // Persist the same enum names as the WPF index. The generic *Value accessors are ignored by JSON.
    internal sealed class Dependency : Inspector.DependencyData
    {
        public ModDependencyKind Kind;
        public override ModDependencyKind KindValue { get => Kind; set => Kind = value; }
    }
    internal sealed class Edge : Inspector.EdgeData
    {
        public ModDependencyMatchState State;
        public override ModDependencyMatchState StateValue { get => State; set => State = value; }
    }
    internal sealed class Issue : Inspector.IssueData
    {
        public ModDependencyIssueKind Kind;
        public override ModDependencyIssueKind KindValue { get => Kind; set => Kind = value; }
    }
    internal sealed class Impact : Inspector.ImpactData;
    internal sealed class Report : Inspector.ReportData;
    internal sealed class Project : Inspector.OnlineProjectData;
    internal sealed class OnlineDependency : Inspector.OnlineDependencyData;
    internal sealed class OnlineFile : Inspector.OnlineFileData;

    /// <summary>Read the optional Fabric override once, before computing the inspection cache key.
    /// As in FabricDependencyOverrideFile, null means absent and an empty string means unreadable.</summary>
    public static string? ReadFabricOverrides(string modsFolder, CancellationToken token = default) {
        token.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(modsFolder);
        string mods = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modsFolder));
        if (Path.GetDirectoryName(mods) is not { } game) return null;
        try {
            // Respect aliases above the game folder (e.g. macOS /var), never follow a linked
            // mods/config directory or file. Check the directory before probing its child.
            if ((File.GetAttributes(game) & FileAttributes.ReparsePoint) != 0 ||
                (File.GetAttributes(mods) & FileAttributes.ReparsePoint) != 0) return "";
            string path = Path.GetFullPath(FabricDependencyOverrideFile.PathIn(DirectoryBinding.Resolve(game)));
            if (MmcInstancePaths.Attributes(Path.GetDirectoryName(path)!) is not { } config) return null;
            if ((config & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != FileAttributes.Directory) return "";
            if (MmcInstancePaths.Attributes(path) is not { } file) return null;
            if ((file & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device)) != 0) return "";
            MmcInstancePaths.EnsureNoLinks(path);
            token.ThrowIfCancellationRequested();
            // Unix uses a no-follow, nonblocking regular-file handle. On Windows also check
            // the pinned target before reading, so a path swap cannot redirect the read.
            using var stream = LauncherWorkspace.OpenRegularFile(path);
            if (OperatingSystem.IsWindows() &&
                !string.Equals(MmcCanonicalPaths.ForHandle(stream.SafeFileHandle), path, StringComparison.OrdinalIgnoreCase))
                return "";
            long length = stream.Length;
            if (length > 256 * 1024) return "";
            byte[] bytes = new byte[(int)length];
            stream.ReadExactly(bytes);
            token.ThrowIfCancellationRequested();
            return stream.ReadByte() == -1 ? FabricDependencyOverrideFile.Decode(bytes) : "";
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException) {
            return "";
        }
    }

    public static DependencyReport Inspect(string modsFolder, string? loader, string? loaderVersion, string? minecraft,
        string? java, CancellationToken token = default) {
        token.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(modsFolder);
        if (!Directory.Exists(modsFolder)) throw new DirectoryNotFoundException();
        var context = new Context { MinecraftVersion = minecraft, JavaVersion = java, LoaderKnown = loader != null };
        if (loader != null) {
            string id = loader switch { "fabric" => "fabricloader", "quilt" => "quilt_loader", _ => loader };
            context.LoaderVersions[id] = loaderVersion;
            if (id == "forge" && ModFileDiscovery.IsLegacyVersion(minecraft)) context.LegacyForgeVersionFolder = minecraft;
            if (id == "fabricloader") context.FabricDependencyOverridesContents = ReadFabricOverrides(modsFolder, token);
        }
        var report = Inspector.InspectForImpact(modsFolder, context, token);
        token.ThrowIfCancellationRequested();
        return new(report.Mods.Select(m => new InspectedMod(m.Id, m.Version, m.Enabled)).ToList().AsReadOnly(),
            report.Issues.Select(i => new DependencyIssue(i.KindValue.ToString(), i.IsError, i.Owner?.Id, i.Requirement?.Id,
                i.Message)).ToList().AsReadOnly(), report.MetadataIncomplete || report.IndexReadFailed);
    }
}

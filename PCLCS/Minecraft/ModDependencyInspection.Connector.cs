// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.IO.Compression;
using System.Linq;
using System.Threading;

namespace PCLCS;

public sealed partial class ModDependencyInspection<TContext, TMod, TDependency, TEdge, TIssue, TImpact, TReport, TOnlineProject, TOnlineDependency, TOnlineFile> {
    // Connector 1.x and 2.x are loader services with a separate embedded mod descriptor.
    // Newer distributions can put the descriptor at the root. Never infer a bridge from
    // a filename, Connector Extras, Forgified Fabric API or an arbitrary "connector" ID.
    private static Dictionary<string, string>? ConnectorHeaders(ZipArchive archive, TContext context) {
        if (!UsesModernFml(context)) return null;
        string spi = context.LoaderVersions.ContainsKey("forge") ? "net.minecraftforge.forgespi" : "net.neoforged.neoforgespi";
        var locator = archive.GetEntry($"META-INF/services/{spi}.locating.IDependencyLocator");
        if (locator is not { Length: > 0 and <= 16384 } ||
            archive.GetEntry("org/sinytra/connector/locator/ConnectorLocator.class") == null) return null;
        var headers = ReadManifestHeaders(archive);
        if (headers.GetValueOrDefault("Automatic-Module-Name") != "org.sinytra.connector" ||
            !ReadText(locator).Split('\n').Any(line => line.Split('#')[0].Trim() == "org.sinytra.connector.locator.ConnectorLocator"))
            return null;
        return headers;
    }

    private static void MarkConnector(TMod mod, Dictionary<string, string> manifest) {
        mod.SinytraConnector = true;
        mod.ConnectorLoaderVersion = manifest.GetValueOrDefault("Fabric-Loader-Version");
        if (manifest.TryGetValue("Implementation-Version", out var version)) mod.Version = version;
    }

    private static bool ReadConnectorService(ZipArchive archive, string root, bool enabled, TReport report,
        ReadBudget budget, CancellationToken token) {
        if (ConnectorHeaders(archive, report.Context) is not { } headers) return false;
        string? path = headers.GetValueOrDefault("Embedded-Dependencies-Mod");
        if (path == null) {
            var paths = archive.Entries.Where(entry => entry.FullName.StartsWith("META-INF/jarjar/org.sinytra.connector-", StringComparison.Ordinal)
                && entry.FullName.EndsWith("-mod.jar", StringComparison.Ordinal)).Take(2).ToArray();
            if (paths.Length != 1) return false;
            path = paths[0].FullName;
        }
        if (!path.StartsWith("META-INF/jarjar/", StringComparison.Ordinal) || !path.EndsWith(".jar", StringComparison.Ordinal)) return false;
        var inner = new TReport { Context = report.Context };
        ReadNestedArchives(archive, [path], root, "", enabled, 0, inner, budget, token, fromFmlJarJar: true);
        var bridge = inner.Mods.FirstOrDefault(mod => mod.Id is ("connectormod" or "connector") &&
            mod.MetadataPath is not null && (mod.MetadataPath == path + "!META-INF/mods.toml" ||
            mod.MetadataPath == path + "!META-INF/neoforge.mods.toml"));
        if (bridge == null) return false;
        bridge.IsNested = false;
        bridge.JarJarArchive = "";
        if (!string.IsNullOrEmpty(bridge.IconPath)) bridge.IconPath = path + "!" + bridge.IconPath;
        MarkConnector(bridge, headers);
        report.Mods.Add(bridge);
        return true;
    }

    private static void ApplyConnector(TReport report) {
        foreach (var mod in report.Mods) {
            mod.ConnectorActive = false;
            if (!mod.ViaConnector) continue;
            mod.ViaConnector = false;
            mod.IncompatibleLoader = !LoaderAccepts("fabric.mod.json", report.Context);
        }
        if (!UsesModernFml(report.Context)) return;
        bool Available(TMod bridge) {
            if (!bridge.SinytraConnector || !bridge.Enabled || bridge.IsNested || bridge.IsMetadataOnly ||
                bridge.IncompatibleLoader || !SideApplies(bridge.Side, report.Context)) return false;
            foreach (var dep in bridge.Dependencies.Where(d => d.KindValue == ModDependencyKind.Required &&
                d.Id is ("minecraft" or "forge" or "neoforge") && SideApplies(d.Side, report.Context))) {
                var builtin = report.Builtins.FirstOrDefault(item => item.Id == dep.Id);
                if (builtin == null || MatchProviderVersion(builtin, dep, report.Context) == ModDependencyMatchState.Unsatisfied) return false;
            }
            return true;
        }
        if (!report.Mods.Any(Available)) return;
        var native = report.Mods.Where(mod => mod.Enabled && !mod.IsNested && !mod.IsMetadataOnly &&
            !mod.IncompatibleLoader && SideApplies(mod.Side, report.Context)).Select(mod => mod.Id).ToHashSet(StringComparer.Ordinal);
        var parents = new HashSet<string>(StringComparer.Ordinal);
        // Archives are emitted parent first. Only follow Fabric's declared nested jars,
        // never arbitrary foreign metadata inside a native Forge mod.
        foreach (var mod in report.Mods) {
            if (!mod.Enabled || mod.IsMetadataOnly) continue;
            if (!mod.IncompatibleLoader) {
                mod.ConnectorActive = mod.SinytraConnector ? Available(mod) :
                    mod.Format is ("Forge" or "NeoForge") && (mod.ConnectorProvides is { Length: > 0 } || mod.Id.Contains('_'));
                continue;
            }
            if (mod.FabricSchema is not (0 or 1) || mod.Id == "fabric-api" || mod.Id == "fabric_api" ||
                native.Contains(mod.Id.Replace('-', '_')) ||
                mod.IsNested && (mod.FabricParentKey == null || !parents.Contains(mod.FabricParentKey))) continue;
            mod.IncompatibleLoader = false;
            mod.ViaConnector = mod.ConnectorActive = true;
            parents.Add(mod.Key);
        }
    }

    // Connector's FMLModMetadata.getProvides() uses the explicit list first. Only
    // in its absence does it translate FML underscores to Fabric hyphens.
    public static bool ConnectorFallbackAlias(TMod mod, string id) =>
        mod.ConnectorActive && !mod.ViaConnector && !mod.SinytraConnector &&
        mod.ConnectorProvides is not { Length: > 0 } && mod.Id.Contains('_') && mod.Id.Replace('_', '-') == id;
}

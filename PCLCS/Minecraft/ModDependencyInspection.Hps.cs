// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace PCLCS;

public sealed partial class ModDependencyInspection<TContext, TMod, TDependency, TEdge, TIssue, TImpact, TReport, TOnlineProject, TOnlineDependency, TOnlineFile> {
    // The v1 dependency-only protocol documented in hp3081925122/HPSlib's
    // DependencyBootstrap.md. Do not infer a relaxation from a filename or log.
    internal sealed record HpsDependencyRule(string Target, string Marker, string[] Dependencies);
    private const string HpsRulesPath = "META-INF/hpslib/v1/1.21.1-neoforge/rules.properties";
    private const string HpsProviderPath = "META-INF/hpslib/runtime/v1/1.21.1-neoforge/org/hp/hpslib/bootstrap/";

    private static bool SupportsHps(TContext context) => context.LoaderKnown && context.MinecraftVersion == "1.21.1" &&
        context.LoaderVersions.ContainsKey("neoforge");

    private static bool HasHpsRuntime(ZipArchive archive, TContext context) => SupportsHps(context) &&
        HasClassHeader(archive, HpsProviderPath + "RuntimeProvider.class") &&
        HasClassHeader(archive, HpsProviderPath + "DependencyBootstrap.class");

    private static bool ValidHpsId(string id) => id is not (null or "minecraft" or "neoforge" or "forge" or "hpslib") &&
        Regex.IsMatch(id, @"\A[a-z][a-z0-9_]{1,63}\z");

    private static bool ValidHpsMarker(string marker) => marker is { Length: <= 512 } &&
        Regex.IsMatch(marker, @"\A(?:[a-zA-Z_$][a-zA-Z0-9_$]*/)*[a-zA-Z_$][a-zA-Z0-9_$]*\.class\z");

    private static bool ValidHpsRule(string owner, HpsDependencyRule rule) => ValidHpsId(owner) &&
        ValidHpsId(rule.Target) && rule.Target != owner && ValidHpsMarker(rule.Marker) &&
        rule.Dependencies is { Length: > 0 and <= 64 } &&
        rule.Dependencies.All(id => ValidHpsId(id) && id != owner && id != rule.Target) &&
        rule.Dependencies.Distinct(StringComparer.Ordinal).Count() == rule.Dependencies.Length;

    private static bool ReadHpsAddon(ZipArchive archive, string root, bool enabled, TReport report,
        ReadBudget budget, CancellationToken token) {
        if (!SupportsHps(report.Context) || !IsModLauncherJar(root) ||
            archive.GetEntry(HpsRulesPath) is not { Length: > 0 and <= 16384 } rules) return false;

        // Accept only the unambiguous subset emitted by the dependency bootstrap
        // generator. Archive exclusions, escaped and duplicate keys need runtime handling.
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string line in ReadText(rules).ReplaceLineEndings("\n").Split('\n')) {
            if (line.Length == 0 || line[0] is '#' or '!') continue;
            int separator = line.IndexOf('=');
            if (separator <= 0 || line.Contains('\\') || !values.TryAdd(line[..separator], line[(separator + 1)..])) return false;
        }
        if (!values.TryGetValue("owner", out var owner) || !values.TryGetValue("target", out var target) ||
            !values.TryGetValue("marker", out var marker) ||
            !values.TryGetValue("dependencies", out var ids) || values.GetValueOrDefault("count") != "0" ||
            values.Keys.Any(key => key is not ("owner" or "ownerDisplayName" or "target" or "marker" or "dependencies" or "count"))) return false;
        var rule = new HpsDependencyRule(target, marker, ids.Split(','));
        if (!ValidHpsRule(owner, rule)) return false;

        string ns = "org.hp.hpslib.bootstrap.addon_" + owner + ".";
        bool Service(string spi, string implementation) =>
            archive.GetEntry("META-INF/services/net.neoforged.neoforgespi.locating." + spi) is { Length: > 0 and <= 512 } entry &&
            ReadText(entry).Trim() == ns + implementation && HasEntrypointClass(archive, ns + implementation);
        if (!Service("IModFileCandidateLocator", "ArchiveLocator") || !Service("IDependencyLocator", "AddonLocator") ||
            !HasEntrypointClass(archive, ns + "RuntimeLink")) return false;

        string path = "META-INF/hpslib/" + owner + "/game.jar";
        var inner = new TReport { Context = report.Context };
        ReadNestedArchives(archive, [path], root, "", enabled, 0, inner, budget, token, fromFmlJarJar: true);
        if (inner.MetadataIncomplete || inner.Mods.Count != 1) return false;
        var addon = inner.Mods[0];
        if (addon.Id != owner || addon.IncompatibleLoader || addon.MetadataPath != path + "!META-INF/neoforge.mods.toml" ||
            addon.JarJarDeclarations is { Count: > 0 } || !addon.Dependencies.Any(dep => dep.Id == "hpslib" &&
                dep.KindValue == ModDependencyKind.Required && SideApplies(dep.Side, report.Context))) return false;
        addon.IsNested = false;
        addon.JarJarArchive = "";
        addon.IsMetadataOnly = true;
        addon.HpsAddon = rule;
        if (!string.IsNullOrEmpty(addon.IconPath)) addon.IconPath = path + "!" + addon.IconPath;
        report.Mods.Add(addon);
        return true;
    }

    // The marker is named by another archive. Capture just that fact at scan
    // time. Removal previews and re-evaluation must never open a target file.
    internal static void CaptureHpsMarkers(TReport report, CancellationToken token) {
        if (!SupportsHps(report.Context) || !report.Mods.Any(mod => mod.HpsAddon != null)) return;
        var requests = report.Mods.Where(mod => mod.HpsAddon != null)
            .ToLookup(mod => mod.HpsAddon!.Target, mod => mod.HpsAddon!.Marker, StringComparer.Ordinal);
        foreach (var target in report.Mods.Where(mod => !mod.IsNested && mod.MetadataPath == "META-INF/neoforge.mods.toml" &&
                     requests.Contains(mod.Id))) {
            token.ThrowIfCancellationRequested();
            string[] markers = requests[target.Id].Distinct(StringComparer.Ordinal).Take(65).ToArray();
            if (markers.Length > 64 || markers.All(marker => target.HpsTargetMarkers?.Contains(marker) == true)) continue;
            try {
                if ((File.GetAttributes(target.RootPath) & FileAttributes.ReparsePoint) != 0) continue;
                using var stream = new FileStream(target.RootPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var jar = new ZipArchive(stream, ZipArchiveMode.Read);
                target.HpsTargetMarkers = markers.Where(marker => HasClassHeader(jar, marker)).ToArray();
            } catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) {
                target.HpsTargetMarkers = null;
                report.IndexReadFailed = true;
            }
        }
    }

    private static Dictionary<(TMod Owner, string Id), string>? ApplyHpsRules(TReport report, CancellationToken token) {
        if (!SupportsHps(report.Context) || !report.Mods.Any(mod => mod.Enabled && mod.HpsAddon != null)) return null;
        var active = ActiveMods(report);
        var byId = active.Concat(report.Builtins).ToLookup(mod => mod.Id, StringComparer.Ordinal);
        if (byId["hpslib"].ToArray() is not [{ HpsRuntime: true, IsNested: false } runtime] ||
            ModDependencyVersions.MatchVersion(runtime.Version, "[1.11.0,)", "maven") != ModDependencyMatchState.Satisfied) return null;
        bool Satisfied(TDependency dep) {
            if (dep.IsUnknown || dep.Children.Count != 0 || dep.Unless != null ||
                byId[dep.Id].ToArray() is not [var provider] || provider.IsNested) return false;
            var state = MatchProviderVersion(provider, dep, report.Context);
            // In a launch snapshot the built-in language provider can be known
            // without its version. A known incompatible provider still vetoes the rule.
            return state == ModDependencyMatchState.Satisfied ||
                (state == ModDependencyMatchState.Unknown && provider.IsBuiltin && provider.Id == "javafml" &&
                 string.IsNullOrEmpty(provider.Version));
        }
        bool Supported(TMod mod) => mod.Dependencies.Where(dep => dep.KindValue == ModDependencyKind.Required &&
            SideApplies(dep.Side, report.Context)).All(Satisfied);
        if (!Supported(runtime)) return null;
        var optional = new Dictionary<(TMod, string), string>();
        var addons = report.Mods.Where(mod => mod.Enabled && mod.HpsAddon != null && !mod.IncompatibleLoader &&
            SideApplies(mod.Side, report.Context)).ToArray();
        var byOwner = addons.ToLookup(addon => addon.Id, StringComparer.Ordinal);
        var byTarget = addons.ToLookup(addon => addon.HpsAddon!.Target, StringComparer.Ordinal);
        foreach (var addon in addons) {
            token.ThrowIfCancellationRequested();
            var rule = addon.HpsAddon!;
            if (byId.Contains(addon.Id) || byOwner[addon.Id].Count() != 1 || byTarget[rule.Target].Count() != 1 ||
                byId[rule.Target].ToArray() is not [{ IsNested: false, MetadataPath: "META-INF/neoforge.mods.toml" } target] ||
                !Supported(addon) || target.HpsTargetMarkers?.Contains(rule.Marker) != true) continue;
            foreach (var dep in target.Dependencies.Where(dep => dep.KindValue == ModDependencyKind.Required &&
                !dep.IsUnknown && dep.Children.Count == 0 && dep.Unless == null && rule.Dependencies.Contains(dep.Id, StringComparer.Ordinal))) {
                addon.IsMetadataOnly = false;
                optional[(target, dep.Id)] = addon.Id;
            }
        }
        return optional;
    }
}

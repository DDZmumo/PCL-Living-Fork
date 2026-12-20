// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using Newtonsoft.Json.Linq;
using PCLCS;
using Inspector = PCLCS.ModDependencyInspection<ModDependencyInspectorPipelineTests.Context, ModDependencyInspectorPipelineTests.Mod, ModDependencyInspectorPipelineTests.Dependency, ModDependencyInspectorPipelineTests.Edge, ModDependencyInspectorPipelineTests.Issue, ModDependencyInspectorPipelineTests.Impact, ModDependencyInspectorPipelineTests.Report, ModDependencyInspectorPipelineTests.OnlineProject, ModDependencyInspectorPipelineTests.OnlineDependency, ModDependencyInspectorPipelineTests.OnlineFile>;

internal static partial class ModDependencyInspectorPipelineTests {
    private static IEnumerable<(string Name, Action Run)> RemovalCases() {
        yield return ("removal reselects a shadowed JarJar library without opening any archives", ShadowedJarJar);
        yield return ("a memory or disk index hit preserves the selected JarJar provider and hides the other copies", CachedJarJar);
        yield return ("removal discovers newly activated nested dependencies and conflicts while excluding old failures", ActivatedDependencies);
        yield return ("removal rechecks Quilt unless, distinguishes uncertain providers and ignores unchanged diagnoses", ConditionalRemoval);
        yield return ("cascade reselects alternatives at each changed root and handles a long single-provider chain", CascadeRemoval);
        yield return ("exact platform references respect a reselected local alternative but never silently clear a pinned file", PlatformFallback);
        yield return ("candidate diagnostics include every version, source and decision with stable aliases and no path leakage", CandidateReasons);
        yield return ("selection evidence separates shadowing, ambiguity and solver failure from confirmed exclusions", SelectionUncertainty);
        yield return ("cached effective Fabric overrides are validated against declarations without reading the source jars", OverrideCache);
        yield return ("an incremental disable keeps nested parent identity and later enable simulation", NestedRename);
        yield return ("a fallback is reported as usable only after a clean solve with the whole selected source removed", ReplacementProof);
        yield return ("candidate details respect the entire discovery chain rather than only the immediate parent", AncestorSelection);
        yield return ("focus shows exact platform links and missing local IDs without trusting search candidates", CandidateScope);
        yield return ("diagnostics distinguish the chosen provider from the caller's version compatibility", SelectedButInvalid);
    }

    private static Context FmlRemovalContext(bool neo) {
        var context = EnvironmentFor(neo ? "neoforge" : "forge", neo ? "21.1.216" : "47.4.0");
        context.MinecraftVersion = neo ? "1.21.1" : "1.20.1";
        context.AdditionalBuiltins["javafml"] = neo ? "4" : "47";
        return context;
    }

    private static (string Top, string Carrier) FmlRemovalFiles(Fixture fixture, string folder, bool neo,
        string fallback = "1.5", string needs = "", bool ambiguous = false) {
        string toml = neo ? "META-INF/neoforge.mods.toml" : "META-INF/mods.toml";
        byte[] Module(string id, string version, string dependency = "", string range = "*") {
            string body = $"modLoader='javafml'\nloaderVersion='*'\nlicense='MIT'\n[[mods]]\nmodId='{id}'\nversion='{version}'\n";
            if (dependency != "") body += $"[[dependencies.{id}]]\nmodId='{dependency}'\n" +
                (neo ? "type='required'\n" : "mandatory=true\n") + $"versionRange='{range}'\nside='BOTH'\n";
            return Utf8.GetBytes(body);
        }
        string Bundle(string owner, string version) {
            const string entry = "META-INF/jarjar/library.jar";
            using MemoryStream inner = new();
            WriteArchive(inner, new Dictionary<string, byte[]> { [toml] = Module("nested_lib", version, needs) });
            var library = new JObject {
                ["identifier"] = new JObject { ["group"] = "fixture", ["artifact"] = "library" },
                ["version"] = new JObject { ["range"] = "[1,3)", ["artifactVersion"] = version },
                ["path"] = entry, ["isObfuscated"] = false
            };
            return fixture.Jar(folder, owner + ".jar", new Dictionary<string, byte[]> {
                [toml] = Module(owner, "1"), [entry] = inner.ToArray(),
                ["META-INF/jarjar/metadata.json"] = Json(new JObject { ["jars"] = new JArray(library) })
            });
        }
        string top = fixture.Jar(folder, "independent.jar", new Dictionary<string, byte[]> { [toml] = Module("nested_lib", "1.8") });
        fixture.Jar(folder, "consumer.jar", new Dictionary<string, byte[]> { [toml] = Module("consumer", "1", "nested_lib", "[1,2)") });
        fixture.Jar(folder, "tail.jar", new Dictionary<string, byte[]> { [toml] = Module("tail", "1", "consumer") });
        if (ambiguous) Bundle("other", "1.7");
        return (top, Bundle("carrier", fallback));
    }

    private static void ShadowedJarJar() {
        using var fixture = new Fixture();
        foreach (bool neo in new[] { false, true }) {
            string folder = fixture.Folder(neo ? "neo" : "forge");
            var (top, carrier) = FmlRemovalFiles(fixture, folder, neo);
            Context context = FmlRemovalContext(neo);
            Report baseline = Inspector.InspectForImpact(folder, context);
            True(!baseline.HasErrors && !baseline.MetadataIncomplete && !baseline.IndexHit, "Expected a healthy, cold graph.");
            var chosen = baseline.Edges.Single(edge => edge.Owner.Id == "consumer" && edge.Requirement.Id == "nested_lib");
            Equal(top, chosen.Providers.Single().RootPath);
            var files = Snapshot(folder);
            var locked = files.Keys.Select(path => File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None)).ToArray();
            try {
                Equal(0, Inspector.GetImpacts(baseline, [top]).Count);
                Equal(0, Inspector.GetImpacts(baseline, [carrier]).Count);
                var both = Inspector.GetImpacts(baseline, [top, carrier]);
                Equal(2, both.Count);
                True(both.Single(item => item.IsDirect).Mod.Id == "consumer" && both.Single(item => !item.IsDirect).Mod.Id == "tail",
                    "Removing both copies must break the correct chain.");
                Equal(0, Inspector.GetImpacts(baseline, [top]).Count);
                Equal(top, chosen.Providers.Single().RootPath);
            } finally { foreach (var stream in locked) stream.Dispose(); }
            SameSnapshot(files, folder);
            File.Move(top, top + ".disabled");
            var after = Inspector.InspectForImpact(folder, context);
            True(!after.HasErrors && after.Edges.Single(e => e.Owner.Id == "consumer" &&
                e.Requirement.Id == "nested_lib").Providers.Single().IsNested, "Disabled-file rescan did not activate the bundle.");
        }
    }

    private static void CachedJarJar() {
        using Fixture fixture = new();
        foreach (bool neo in new[] { false, true }) {
            string folder = fixture.Folder(neo ? "cache-neo" : "cache-forge");
            var (top, _) = FmlRemovalFiles(fixture, folder, neo, fallback: "1.7", ambiguous: true);
            File.Move(top, top + ".disabled");
            Context context = FmlRemovalContext(neo);
            var dependency = new OnlineDependency { Kind = "required", VerifiedLoaderIds = ["nested_lib"] };
            string consumer = Path.Combine(folder, "consumer.jar");
            string Provider(Report report) =>
                Inspector.RuntimeProvidersForPlatformDependency(report, consumer, dependency).Single().RootPath;
            var initial = Inspector.InspectForImpact(folder, context);
            string chosen = Provider(initial);
            var again = Inspector.InspectForImpact(folder, context);
            True(again.IndexHit && again.IndexArchivesRead == 0, "Did not hit the impact index.");
            Equal(chosen, Provider(again));
            var persisted = Inspector.RebuildIndex(folder, context);
            True(persisted.IndexPersisted, "No disk reference was written.");
            Inspector.Index.ClearMemory();
            using var exclusive = File.Open(chosen, FileMode.Open, FileAccess.Read, FileShare.None);
            var disk = Inspector.InspectForImpact(folder, context);
            True(disk.IndexHit && disk.IndexArchivesRead == 0, "Disk index must not reopen an archive.");
            Equal(chosen, Provider(disk));

            // Existing v10 snapshots predate the selection flags. Upgrade from declarations,
            // including on the read-only path while the selected archive is locked.
            var old = JObject.Parse(File.ReadAllText(persisted.IndexFile!));
            foreach (var property in old.Descendants().OfType<JProperty>().Where(p =>
                         p.Name is "SelectionRevision" or "JarJarSelected" or "JarJarSuppressed" or "JarJarAmbiguous").ToArray())
                property.Remove();
            string oldJson = old.ToString();
            File.WriteAllText(persisted.IndexFile!, oldJson);
            Inspector.Index.ClearMemory();
            var upgraded = Inspector.InspectForImpact(folder, context);
            True(upgraded.IndexHit && upgraded.IndexReevaluated && upgraded.IndexArchivesRead == 0,
                "Old impact indexes must reuse declarations and recompute the missing flags.");
            Equal(chosen, Provider(upgraded));
            Equal(oldJson, File.ReadAllText(persisted.IndexFile!));
        }
    }

    private static void ActivatedDependencies() {
        using Fixture fixture = new();
        foreach (string variant in new[] { "healthy", "missing", "breaks", "wrong" }) {
            string folder = fixture.Folder("fabric-" + variant);
            string top = fixture.Fabric(folder, "standalone.jar", "shared_library", "3.0.0");
            fixture.Fabric(folder, "consumer.jar", "consumer", extra: new JObject {
                ["depends"] = new JObject { ["shared_library"] = ">=2" }
            });
            fixture.Fabric(folder, "tail.jar", "tail", extra: new JObject { ["depends"] = new JObject { ["consumer"] = "*" } });
            fixture.Fabric(folder, "old.jar", "previously_broken", extra: new JObject { ["depends"] = new JObject { ["unrelated"] = "*" } });
            var inner = variant switch {
                "missing" => new JObject { ["depends"] = new JObject { ["absent_api"] = "*" } },
                "breaks" => new JObject { ["breaks"] = new JObject { ["tail"] = "*" } },
                _ => new JObject()
            };
            const string path = "META-INF/jars/library.jar";
            string carrier = fixture.Jar(folder, "carrier.jar", new Dictionary<string, byte[]> {
                ["fabric.mod.json"] = Json(Fabric("carrier", extra: new JObject { ["jars"] = new JArray(new JObject { ["file"] = path }) })),
                [path] = JarBytes(Fabric("shared_library", variant == "wrong" ? "1.2.0" : "2.5.0", inner))
            });
            Report before = Inspector.InspectForImpact(folder, EnvironmentFor());
            var result = Inspector.AnalyzeRemoval(before, [top], CancellationToken.None);
            True(result.Impacts.All(i => i.Mod.Id != "previously_broken"), "An old failure was attributed to the requested action.");
            if (variant == "healthy") {
                Equal(0, result.Impacts.Count);
            } else if (variant == "wrong") {
                Equal("consumer", result.Impacts.Single(i => i.IsDirect).Mod.Id);
                Equal("tail", result.Impacts.Single(i => !i.IsDirect).Mod.Id);
            } else {
                var direct = result.Impacts.Single(i => i.IsDirect);
                True(direct.Mod.IsNested && direct.Mod.RootPath == carrier && direct.IsDefinite, "Wrong owner for activated nested declaration.");
                Equal(variant == "missing" ? "absent_api" : "tail", direct.Requirements.Single().Id);
                if (variant == "breaks") {
                    True(direct.Reason.Contains("不兼容") && result.Impacts.Count == 1,
                        "A hard conflict must be explained, not treated as removing a provider.");
                } else {
                    True(result.Impacts.Any(i => i.Mod.Id == "tail" && !i.IsDirect), "The failing bundle must propagate loss.");
                }
            }
            Equal(1, before.Issues.Count(i => i.IsError));
            True(before.Mods.Single(m => m.IsNested).IsCandidate, "The source report changed during the preview.");
            Equal(0, Inspector.GetImpacts(before, [carrier]).Count);
        }
    }

    private static void ConditionalRemoval() {
        using var fixture = new Fixture();
        foreach (bool conflict in new[] { false, true }) {
            string mods = fixture.Folder("quilt-" + conflict);
            string Write(string id, JObject? data = null) => fixture.Jar(mods, id + ".jar",
                new Dictionary<string, byte[]> { ["quilt.mod.json"] = Json(Quilt(id, data ?? new JObject())) });
            string bypass = Write("bypass");
            Write("other");
            Write("consumer", new JObject {
                [conflict ? "breaks" : "depends"] = new JArray(new JObject {
                    ["id"] = conflict ? "other" : "absent_api", ["versions"] = "*", ["unless"] = "bypass"
                })
            });
            Write("tail", new JObject { ["depends"] = new JArray("consumer") });
            var report = Inspector.InspectForImpact(mods, EnvironmentFor("quilt_loader", "0.28.0"));
            True(!report.HasErrors && report.Edges.Any(e => e.ConditionBypassed), "Test needs a bypassed rule.");
            var result = Inspector.GetImpacts(report, [bypass]);
            Equal("consumer", result.Single(item => item.IsDirect).Mod.Id);
            Equal(conflict ? 1 : 2, result.Count);
            Equal(0, Inspector.GetImpacts(report, [bypass, Path.Combine(mods, "consumer.jar"), Path.Combine(mods, "tail.jar")]).Count);
        }
        string folder = fixture.Folder("jarjar-unknown");
        var (top, carrier) = FmlRemovalFiles(fixture, folder, true, ambiguous: true);
        var baseline = Inspector.InspectForImpact(folder, FmlRemovalContext(true));
        Canceled(() => Inspector.AnalyzeRemoval(baseline, [top], new CancellationToken(true)));
        var impacts = Inspector.GetImpacts(baseline, [top]);
        True(impacts.Any(item => item.Mod.Id == "consumer") && impacts.All(item => !item.IsDefinite),
            "An undecidable replacement must flag the consumer for review without claiming a loss.");
        Equal(0, Inspector.GetImpacts(baseline, [carrier]).Count);
        var disabled = Inspector.AnalyzeRemoval(baseline, [top], CancellationToken.None).Remaining;
        Equal(0, Inspector.GetImpacts(disabled, [Path.Combine(folder, "tail.jar")]).Count);
    }

    private static void CascadeRemoval() {
        using var fixture = new Fixture();
        string folder = fixture.Folder("loss-of-host");
        var (top, carrier) = FmlRemovalFiles(fixture, folder, true);
        const string metadata = "META-INF/neoforge.mods.toml";
        byte[] Module(string id, string dep = "") => Utf8.GetBytes(
            $"modLoader='javafml'\nloaderVersion='*'\nlicense='MIT'\n[[mods]]\nmodId='{id}'\nversion='1.8'\n" +
            (dep.Length == 0 ? "" : $"[[dependencies.{id}]]\nmodId='{dep}'\ntype='required'\nversionRange='*'\n"));
        fixture.Jar(folder, Path.GetFileName(top), new Dictionary<string, byte[]> { [metadata] = Module("nested_lib", "core") });
        string core = fixture.Jar(folder, "core.jar", new Dictionary<string, byte[]> { [metadata] = Module("core") });
        var before = Inspector.InspectForImpact(folder, FmlRemovalContext(true));
        Equal(top, Inspector.GetImpacts(before, [core]).Single().Mod.RootPath);
        Equal(3, Inspector.GetImpacts(before, [core, carrier]).Count);

        var chain = new Report { Context = EnvironmentFor() };
        for (int i = 0; i < 384; ++i) {
            var mod = new Mod { Id = "lib_" + i, Version = "1.0", RootPath = Path.Combine(folder, $"lib_{i}.jar"),
                MetadataPath = "fabric.mod.json", Enabled = true, FabricSchema = 1 };
            if (i != 0) mod.Dependencies.Add(new Dependency { Id = "lib_" + (i - 1), Kind = ModDependencyKind.Required });
            chain.Mods.Add(mod);
        }
        // An unrelated conditional dependency must not turn every node into a
        // new full-graph solve.
        chain.Mods.Add(new Mod { Id = "unrelated", Enabled = true, Version = "1.0", RootPath = Path.Combine(folder, "unrelated.jar"),
            Dependencies = [new Dependency { Id = "absent", Unless = new Dependency { Id = "unrelated" } }] });
        Inspector.BuildReport(chain, CancellationToken.None);
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var losses = Inspector.GetImpacts(chain, [chain.Mods[0].RootPath]);
        var bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Equal(383, losses.Count);
        Equal(1, losses.Count(item => item.IsDirect));
        True(bytes < 64 * 1024 * 1024, $"A straight chain repeatedly rebuilt the graph ({bytes:N0} bytes).");
    }

    private static void PlatformFallback() {
        using var fixture = new Fixture();
        string folder = fixture.Folder("platform-alternative");
        var (top, carrier) = FmlRemovalFiles(fixture, folder, true);
        var report = Inspector.InspectForImpact(folder, FmlRemovalContext(true));
        string owner = Path.Combine(folder, "consumer.jar");
        var required = new OnlineDependency { Kind = "required", Platform = "Modrinth", ProjectId = "shared",
            ProjectName = "library", EnabledPaths = [top], MatchedPaths = [top] };
        report.OnlineAttempted = true;
        report.OnlineFiles.Add(new OnlineFile { Enabled = true, FullPath = owner, IsSupplementTarget = true, Matches = [
            new OnlineProject { IsExact = true, Platform = "Modrinth", Dependencies = [required] }
        ] });
        Equal(0, Inspector.RemovalEvidence(report, [top]).Count);
        Equal("", Inspector.DescribeImpacts(report, [top]));
        Equal("", report.DescribeOnlineImpacts([top]));
        required.VersionId = "exact-file";
        var pinned = Inspector.RemovalEvidence(report, [top]).Single();
        True(!pinned.IsDefinite && pinned.IsDirect && pinned.Platform == "Modrinth", "A platform version pin was ignored.");
        True(report.DescribeOnlineImpacts([top]).Contains("consumer.jar"), "The pinned platform warning vanished.");
        required.VersionId = "";
        True(Inspector.RemovalEvidence(report, [top, carrier]).Any(e => e.RootPath == owner && e.IsDefinite),
            "The local loss of both providers was hidden by the platform path.");
        Equal(0, Inspector.RemovalEvidence(report, [top, owner, Path.Combine(folder, "tail.jar")]).Count);
    }

    private static void CandidateReasons() {
        using var fixture = new Fixture();
        string folder = fixture.Folder("why");
        NestedParent(fixture, folder, "bundle", "2.5.0", ">=2");
        NestedParent(fixture, folder, "server_bundle", "3.5.0", "*", "server");
        fixture.Fabric(folder, "old.jar", "shared_library", "1.5.0");
        fixture.Fabric(folder, "alternate.jar.disabled", "shared_library", "4.0.0");
        fixture.Fabric(folder, "unrelated.jar", "unrelated");
        var context = EnvironmentFor();
        var report = Inspector.InspectForImpact(folder, context);
        var groups = Inspector.GetCandidateGroups(report, Path.Combine(folder, "bundle.jar"));
        True(groups.All(group => group.Id != "unrelated"), "The focused view must not leak unrelated providers.");
        var group = groups.Single(item => item.Id == "shared_library");
        Equal(4, group.Candidates.Count);
        var selected = group.Candidates.Single(item => item.Status == ModCandidateStatus.Selected);
        True(selected.IsNested && selected.Version == "2.5.0" && selected.FileName == "bundle.jar" &&
            selected.MetadataPath.Contains("shared.jar!") && selected.ParentId == "bundle", "No provenance for the selected JAR.");
        var old = group.Candidates.Single(item => item.Version == "1.5.0");
        True(old.Status == ModCandidateStatus.Excluded && old.Reason.Contains(">=2") && old.Reason.Contains("bundle"),
            "A rejected version must name the active constraint.");
        True(group.Candidates.Single(item => item.Version == "3.5.0") is { Status: ModCandidateStatus.Excluded } server &&
            server.Reason.Contains("父"), "An inaccessible parent cannot provide its child.");
        True(group.Candidates.Single(item => !item.Enabled).Reason.Contains("禁用"), "Missing disabled reason.");
        string snapshot = Newtonsoft.Json.JsonConvert.SerializeObject(groups);
        True(!snapshot.Contains("PclModInspector-"), "A diagnostic exposes the absolute root.");
        Equal(snapshot, Newtonsoft.Json.JsonConvert.SerializeObject(
            Inspector.GetCandidateGroups(Inspector.InspectForImpact(folder, context), Path.Combine(folder, "bundle.jar"))));
        Canceled(() => Inspector.GetCandidateGroups(report, token: new CancellationToken(true)));

        var aliases = fixture.Folder("alias");
        fixture.Fabric(aliases, "actual.jar", "actual", "2.1.0", new JObject { ["provides"] = new JArray("alias_api") });
        var owner = fixture.Fabric(aliases, "consumer.jar", "consumer", extra: new JObject { ["depends"] = new JObject { ["alias_api"] = ">=2" } });
        var alias = Inspector.GetCandidateGroups(Inspector.Inspect(aliases, context), owner, "alias_api").Single();
        True(alias.Candidates.Single() is { ModId: "actual", Status: ModCandidateStatus.Selected } &&
            alias.Requirements.Any(text => text.Contains("consumer") && text.Contains(">=2")), "Missing alias or requirement.");
    }

    private static void SelectionUncertainty() {
        using Fixture f = new();
        foreach (bool neo in new[] { false, true }) {
            var context = FmlRemovalContext(neo);
            string folder = f.Folder(neo ? "ambiguous-neo" : "ambiguous-forge");
            var (top, _) = FmlRemovalFiles(f, folder, neo, ambiguous: true);
            var report = Inspector.InspectForImpact(folder, context);
            var before = Inspector.GetCandidateGroups(report, dependencyId: "nested_lib").Single();
            Equal(3, before.Candidates.Count);
            True(before.Candidates.Where(c => c.IsNested).All(c => c.Cause == ModCandidateReason.Shadowed),
                "A source archive shadows both nested copies.");
            var after = Inspector.AnalyzeRemoval(report, [top], CancellationToken.None).Remaining;
            var candidates = Inspector.GetCandidateGroups(after, dependencyId: "nested_lib").Single();
            True(candidates.Candidates.Count == 2 && candidates.Candidates.All(c => c.Status == ModCandidateStatus.Unknown),
                "Ambiguous JarJar choices must stay undecided.");
            True(candidates.Requirements.Any(r => r.Contains("fixture:library") && r.Contains("[1,3)")),
                "JarJar coordinates and requested ranges are missing from the evidence.");
        }
        string fabric = f.Folder("conflicting");
        NestedParent(f, fabric, "first", "1.5.0", "<2");
        NestedParent(f, fabric, "second", "2.5.0", ">=2");
        var conflict = Inspector.GetCandidateGroups(Inspector.InspectForImpact(fabric, EnvironmentFor()), dependencyId: "shared_library").Single();
        True(conflict.Candidates.All(row => row is { Status: ModCandidateStatus.Unknown, Cause: ModCandidateReason.SelectionConflict }),
            "A failed joint selection cannot name a winning version.");
    }

    private static void OverrideCache() {
        using var fixture = new Fixture();
        var folder = fixture.Folder("override-cache");
        string app = fixture.Fabric(folder, "owner.jar", "owner", extra: new JObject {
            ["depends"] = new JObject { ["old_api"] = "*" }
        });
        string old = fixture.Fabric(folder, "old.jar", "old_api");
        string chosen = fixture.Fabric(folder, "new.jar", "new_api");
        Context context = EnvironmentFor();
        context.FabricDependencyOverridesContents = """{"version":1,"overrides":{"owner":{"depends":{"new_api":">=1"}}}}""";
        var first = Inspector.InspectForImpact(folder, context);
        Equal("new_api", first.Edges.Single().Requirement.Id);
        using var file = File.Open(app, FileMode.Open, FileAccess.Read, FileShare.None);
        var hit = Inspector.InspectForImpact(folder, context);
        True(hit.IndexHit && !hit.MetadataIncomplete && hit.IndexArchivesRead == 0, "The override invalidated a healthy cached graph.");
        Equal(0, Inspector.GetImpacts(hit, [old]).Count);
        Equal("owner", Inspector.GetImpacts(hit, [chosen]).Single().Mod.Id);
        var refreshed = Inspector.InspectForImpact(folder, EnvironmentFor());
        True(refreshed.IndexHit && refreshed.IndexReevaluated && refreshed.Edges.Single().Requirement.Id == "old_api",
            "An override removal must recalculate from declarations.");
    }

    private static void NestedRename() {
        using var fixture = new Fixture();
        string folder = fixture.Folder("renamed-bundle");
        NestedParent(fixture, folder, "bundle", "2.5.0", ">=2");
        string path = Path.Combine(folder, "bundle.jar");
        fixture.Fabric(folder, "app.jar", "app", extra: new JObject { ["depends"] = new JObject { ["shared_library"] = ">=2" } });
        Context context = EnvironmentFor();
        var first = Inspector.InspectForImpact(folder, context);
        True(!first.HasErrors, "Expected a valid enabled bundle.");
        string disabled = path + ".disabled";
        File.Move(path, disabled);
        var current = Inspector.InspectForImpact(folder, context);
        var row = Inspector.GetCandidateGroups(current, dependencyId: "shared_library").Single().Candidates.Single();
        True(row.ParentId == "bundle" && row.Cause == ModCandidateReason.Disabled && row.FileName == "bundle.jar.disabled",
            "The incremental rename lost a parent or retained the old filename.");
        var simulated = Inspector.WithEnabledFiles(current, [disabled], CancellationToken.None);
        True(!simulated.HasErrors && simulated.Edges.Where(e => e.Owner.Id == "app").All(e => e.StateValue == ModDependencyMatchState.Satisfied),
            "The renamed nested dependency must participate in a re-enable simulation.");
    }

    private static void ReplacementProof() {
        using var fixture = new Fixture();
        foreach (string test in new[] { "valid", "invalid", "broken", "uncertain", "pinned" }) {
            var folder = fixture.Folder("fallback-" + test);
            var (top, carrier) = FmlRemovalFiles(fixture, folder, false, test == "invalid" ? "2.5" : "1.5",
                test == "broken" ? "not_installed" : "", test == "uncertain");
            var report = Inspector.InspectForImpact(folder, FmlRemovalContext(false));
            if (test == "pinned") {
                report.OnlineAttempted = true;
                report.OnlineFiles.Add(new OnlineFile { FullPath = Path.Combine(folder, "consumer.jar"), IsSupplementTarget = true,
                    Enabled = true, Matches = [new OnlineProject { IsExact = true, Platform = "CurseForge", Dependencies = [
                        new OnlineDependency { Kind = "required", VersionId = "pinned", EnabledPaths = [top] }
                    ] }] });
            }
            using var locked = File.Open(carrier, FileMode.Open, FileAccess.Read, FileShare.None);
            var proof = Inspector.PreviewReplacement(report, "nested_lib");
            Equal("independent.jar", proof.RemovedFile);
            if (test == "valid") {
                Equal(ModReplacementStatus.Available, proof.Status);
                Equal("carrier.jar", proof.ReplacementFile);
                Equal("1.5", proof.Version);
            } else if (test is "uncertain" or "pinned") {
                Equal(ModReplacementStatus.Unknown, proof.Status);
            } else {
                Equal(ModReplacementStatus.Unavailable, proof.Status);
            }
            True(!proof.Message.Contains(folder) && report.Mods.All(mod => mod.Enabled), "The read-only preview changed the report or exposed the instance path.");
            Canceled(() => Inspector.PreviewReplacement(report, "nested_lib", new CancellationToken(true)));
        }
    }

    private static void AncestorSelection() {
        using var f = new Fixture();
        string folder = f.Folder("deep");
        const string inner = "nested/inner.jar";
        const string middle = "nested/middle.jar";
        JObject Parent(string id, string side, string entry) => Fabric(id, extra: new JObject {
            ["environment"] = side, ["jars"] = new JArray(new JObject { ["file"] = entry })
        });
        string root = f.Jar(folder, "outer.jar", new Dictionary<string, byte[]> {
            ["fabric.mod.json"] = Json(Parent("outer", "server", middle)),
            [middle] = JarBytes(Parent("middle", "*", inner),
                new Dictionary<string, byte[]> { [inner] = JarBytes(Fabric("leaf")) })
        });
        var report = Inspector.InspectForImpact(folder, EnvironmentFor());
        var leaf = Inspector.GetCandidateGroups(report, root, "leaf").Single().Candidates.Single();
        True(leaf is { ParentId: "middle", Status: ModCandidateStatus.Excluded, Cause: ModCandidateReason.ParentUnavailable } &&
            leaf.MetadataPath.Contains(middle) && leaf.MetadataPath.Contains(inner),
            "A client must not see the grandchild of a server-only root as selected.");
    }

    private static void CandidateScope() {
        using var fixture = new Fixture();
        string folder = fixture.Folder("scoped");
        string owner = fixture.Fabric(folder, "owner.jar", "owner", extra: new JObject {
            ["depends"] = new JObject { ["missing_api"] = ">=1", ["minecraft"] = "*" }
        });
        string mapped = fixture.Fabric(folder, "verified.jar", "verified");
        string other = fixture.Fabric(folder, "other.jar", "other");
        Report report = Inspector.InspectForImpact(folder, EnvironmentFor());
        report.OnlineFiles.Add(new OnlineFile { FullPath = owner, Enabled = true, IsSupplementTarget = true,
            Matches = [
                new OnlineProject { Platform = "Modrinth", IsExact = true, Dependencies = [
                    new OnlineDependency { Kind = "required", EnabledPaths = [mapped] }
                ] },
                new OnlineProject { Platform = "CurseForge", IsExact = false, Dependencies = [
                    new OnlineDependency { Kind = "required", EnabledPaths = [other] }
                ] }
            ] });
        var groups = Inspector.GetCandidateGroups(report, owner);
        True(groups.Any(group => group.Id == "verified" && group.Candidates.Count == 1) &&
            groups.All(group => group.Id is not ("other" or "minecraft")), "A mapped platform node must open the correct local group.");
        var missing = groups.Single(group => group.Id == "missing_api");
        True(missing.Candidates.Count == 0 && missing.Requirements.Single().Contains(">=1"),
            "Missing dependencies must still show the declaration, not a different ID.");
    }

    private static void SelectedButInvalid() {
        using var f = new Fixture();
        string path = f.Folder("selected-invalid");
        string library = f.Fabric(path, "lib.jar", "library", "1.5.0");
        f.Fabric(path, "app.jar", "consumer", extra: new JObject { ["depends"] = new JObject { ["library"] = ">=2" } });
        var report = Inspector.InspectForImpact(path, EnvironmentFor());
        var candidate = Inspector.GetCandidateGroups(report, library, "library").Single().Candidates.Single();
        True(candidate is { Status: ModCandidateStatus.Selected, Cause: ModCandidateReason.VersionMismatch } &&
            candidate.Reason.Contains("consumer") && candidate.Reason.Contains(">=2"),
            "A selected but incompatible library must explain the failed requirement.");
    }
}

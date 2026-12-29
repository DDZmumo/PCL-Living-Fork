// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS;
using Inspector = PCLCS.ModDependencyInspection<ModDependencyInspectorPipelineTests.Context, ModDependencyInspectorPipelineTests.Mod, ModDependencyInspectorPipelineTests.Dependency, ModDependencyInspectorPipelineTests.Edge, ModDependencyInspectorPipelineTests.Issue, ModDependencyInspectorPipelineTests.Impact, ModDependencyInspectorPipelineTests.Report, ModDependencyInspectorPipelineTests.OnlineProject, ModDependencyInspectorPipelineTests.OnlineDependency, ModDependencyInspectorPipelineTests.OnlineFile>;

internal static partial class ModDependencyInspectorPipelineTests {
    private const string NeoToml = "META-INF/neoforge.mods.toml";
    private const string JarJarMetadata = "META-INF/jarjar/metadata.json";
    private const string ManifestPath = "META-INF/MANIFEST.MF";

    private static Context NeoContext() {
        var context = EnvironmentFor("neoforge", "21.1.269");
        context.MinecraftVersion = "1.21.1";
        return context;
    }

    private static byte[] NeoMetadata(string id, string version, params (string Id, string Range)[] required) =>
        Utf8.GetBytes($"modLoader='javafml'\nloaderVersion='[4,)'\n[[mods]]\nmodId='{id}'\nversion='{version}'\n" +
            string.Concat(required.Select(dep => $"[[dependencies.{id}]]\nmodId='{dep.Id}'\ntype='required'\nversionRange='{dep.Range}'\n")));

    private static byte[] NeoArchive(byte[] metadata) {
        using var stream = new MemoryStream();
        WriteArchive(stream, new Dictionary<string, byte[]> { [NeoToml] = metadata });
        return stream.ToArray();
    }

    private static byte[] JarJarEntry(string path, string version, string range) => Json(new JObject {
        ["jars"] = new JArray(new JObject {
            ["identifier"] = new JObject { ["group"] = "fixture", ["artifact"] = "shared" },
            ["version"] = new JObject { ["range"] = range, ["artifactVersion"] = version },
            ["path"] = path
        })
    });

    private static void FmlSignedAndBundledProviders() {
        using var f = new Fixture();
        var ctx = NeoContext();
        var mods = f.Folder("providers");
        const string inner = "META-INF/jarjar/shared.jar";
        string carrier = f.Jar(mods, "standalone.jar", new Dictionary<string, byte[]> {
            [ManifestPath] = Utf8.GetBytes("Manifest-Version: 1.0\r\nFMLModType: GAMELIBRARY\r\n\r\n"),
            ["mcmod.info"] = Utf8.GetBytes("[{\"modid\":\"unrelated_old_id\"}]"),
            [JarJarMetadata] = JarJarEntry(inner, "0.7.6", "[0.7.6,)"),
            [inner] = NeoArchive(NeoMetadata("shared_config", "0.7.6"))
        });
        // Split CR/LF across the reader buffer. Per-entry attributes cannot
        // override the main version or count against the main section's budget.
        string header = "Manifest-Version: 1.0\r\nImplementation-Version: 1.0.\r\n 22\r\nX-Padding: ";
        // The JDK folds at 72 bytes even when byte 72 starts a multibyte character.
        byte[] title = Utf8.GetBytes("Implementation-Title: ".PadRight(71, 'b') + "中");
        byte[] signed = [
            .. Utf8.GetBytes(header.PadRight(4095, 'x') + "\r\n"),
            .. title[..72], .. "\r\n "u8, .. title[72..],
            .. Utf8.GetBytes("\r\n\r\nName: example.class\r\nImplementation-Version: 0\r\n" + new string('x', 1024 * 1024))
        ];
        f.Jar(mods, "signed.jar", new Dictionary<string, byte[]> {
            [ManifestPath] = signed, [NeoToml] = NeoMetadata("furniture", "${file.jarVersion}")
        });
        string consumer = f.Jar(mods, "consumer.jar", new Dictionary<string, byte[]> {
            [NeoToml] = NeoMetadata("consumer", "1", ("shared_config", "[0.6.10,1.0.0)"), ("furniture", "[1.0.16,)"))
        });
        f.Jar(mods, "gui.jar", new Dictionary<string, byte[]> {
            [NeoToml] = NeoMetadata("config_ui", "1", ("shared_config", "[0.6.3,)"))
        });
        var report = Inspector.Inspect(mods, ctx);
        Equal(false, report.MetadataIncomplete);
        Equal(0, report.Issues.Count);
        Equal("1.0.22", report.Mods.Single(mod => mod.Id == "furniture").Version);
        Equal(2, report.Edges.Count(edge => edge.Requirement.Id == "shared_config" &&
            edge.StateValue == ModDependencyMatchState.Satisfied && edge.Providers is [{ IsNested: true }]));
        True(!report.Mods.Any(mod => mod.Id == "unrelated_old_id"), "The legacy descriptor became a modern mod.");
        Inspector.Index.ClearMemory();
        var cached = Inspector.Inspect(mods, ctx);
        True(cached.IndexHit && !cached.MetadataIncomplete && cached.Issues.Count == 0, "Cached FML providers were lost.");
        ModDependencyOnlinePipelineTests.VerifyNeoProjectEvidence(report, mods, consumer, carrier, "shared_config", false);
        File.Move(carrier, carrier + ".disabled");
        var disabled = Inspector.Inspect(mods, ctx);
        Equal(2, disabled.Issues.Count(issue => issue.IsError && issue.Requirement.Id == "shared_config"));
        True(disabled.IndexArchivesReused > 0, "Disabling one bundle forced a full rescan.");
        var bad = f.Jar(f.Folder("oversize"), "huge.jar", new Dictionary<string, byte[]> {
            [ManifestPath] = Utf8.GetBytes("X-Header: " + new string('a', 1024 * 1024)), [NeoToml] = NeoMetadata("huge", "1")
        });
        True(Inspector.ReadSingleArchive(bad, ctx).MetadataIncomplete, "The manifest main section escaped its read limit.");
        string invalid = f.Jar(f.Folder("invalid"), "broken.jar", new Dictionary<string, byte[]> {
            [ManifestPath] = [.. title[..72], .. "\r\n x\r\n\r\n"u8], [NeoToml] = NeoMetadata("broken", "1")
        });
        True(Inspector.ReadSingleArchive(invalid, ctx).MetadataIncomplete, "An invalid UTF-8 sequence was accepted after unfolding.");
    }

    private static void FmlJarJarCopies() {
        using var f = new Fixture();
        var ctx = NeoContext();
        string mods = f.Folder("copies");
        void Add(string id, string version, string range, string loader, bool include = true) {
            string path = "META-INF/jarjar/" + id + ".jar";
            var entries = new Dictionary<string, byte[]> {
                [NeoToml] = NeoMetadata(id, "1", ("shared", "[1.0.6,2.0)")),
                [JarJarMetadata] = JarJarEntry(path, version, range)
            };
            if (include) entries[path] = NeoArchive(NeoMetadata("shared", version, ("neoforge", loader)));
            f.Jar(mods, id + ".jar", entries);
        }
        Add("first", "1.0.6", "[${unexpanded},)", "[21.1.219,)");
        Equal(0, Inspector.Inspect(mods, ctx).Issues.Count);
        Add("first", "1.0.6", "[1.0.6,2.0)", "[21.1.219,)");
        Add("second", "1.0.6", "[1.0.6,)", "[21.1.262,)");
        var report = Inspector.Inspect(mods, ctx);
        Equal(0, report.Issues.Count);
        Equal(2, report.Edges.Count(edge => edge.Requirement.Id == "shared" &&
            edge.StateValue == ModDependencyMatchState.Satisfied && edge.Providers.Count == 1));
        ctx.LoaderVersions["neoforge"] = "21.1.230";
        True(Inspector.Inspect(mods, ctx).Issues.Any(issue => issue.KindValue == ModDependencyIssueKind.DependencySelection),
            "One rejected loader version was treated as an interchangeable copy.");
        ctx.LoaderVersions["neoforge"] = "21.1.269";
        Add("second", "1.0.7", "[1.0.6,)", "[21.1.262,)");
        var alternatives = Inspector.Inspect(mods, ctx);
        Equal(0, alternatives.Issues.Count);
        Equal(2, alternatives.Edges.Count(edge => edge.Requirement.Id == "shared" &&
            edge.StateValue == ModDependencyMatchState.Satisfied));
        var group = Inspector.GetCandidateGroups(alternatives, dependencyId: "shared").Single();
        True(group.Candidates.Count == 2 && group.Candidates.All(entry => entry.Cause == ModCandidateReason.CompatibleAlternatives),
            "An exact runtime version was asserted for interchangeable copies.");
        string pin = f.Jar(mods, "pin.jar", new Dictionary<string, byte[]> {
            [NeoToml] = NeoMetadata("pinned", "1", ("shared", "[1.0.6]"))
        });
        True(Inspector.Inspect(mods, ctx).Issues.Any(issue => issue.KindValue == ModDependencyIssueKind.DependencySelection && !issue.IsError),
            "A version pin selecting just one of the viable copies lost its uncertainty.");
        File.Move(pin, pin + ".disabled");
        Add("second", "2.1", "[2.0,)", "[21.1,)");
        True(Inspector.Inspect(mods, ctx).Issues.Any(issue => issue.KindValue == ModDependencyIssueKind.DependencySelection && issue.IsError),
            "Disjoint version ranges were accepted.");
        mods = f.Folder("missing");
        Add("broken", "1.0.6", "[${unexpanded},)", "[21.1,)", false);
        var missing = Inspector.Inspect(mods, ctx);
        True(missing.MetadataIncomplete && missing.Issues.Any(issue => issue.KindValue == ModDependencyIssueKind.DependencySelection),
            "A descriptor without a real archive satisfied a requirement.");
    }

    private static void HpsDependencyBootstrap() {
        using var f = new Fixture();
        var ctx = NeoContext();
        var mods = f.Folder("hps");
        const string marker = "sample/Marker.class";
        const string prefix = "META-INF/hpslib/runtime/v1/1.21.1-neoforge/org/hp/hpslib/bootstrap/";
        const string service = "META-INF/services/net.neoforged.neoforgespi.locating.";
        const string ns = "org.hp.hpslib.bootstrap.addon_example_patch.";
        byte[] classHeader = [0xCA, 0xFE, 0xBA, 0xBE, 0, 0, 0, 65, 0, 1];
        string target = f.Jar(mods, "target.jar", new Dictionary<string, byte[]> {
            [NeoToml] = NeoMetadata("example_mod", "1.3", ("example_lib", "[3,)")), [marker] = classHeader
        });
        string runtime = f.Jar(mods, "runtime.jar", new Dictionary<string, byte[]> {
            [NeoToml] = NeoMetadata("hpslib", "1.12.0", ("neoforge", "[21.1,)")),
            [prefix + "DependencyBootstrap.class"] = classHeader, [prefix + "RuntimeProvider.class"] = classHeader
        });
        bool Missing(Report report) => report.Issues.Any(issue => issue.Owner.Id == "example_mod" &&
            issue.KindValue == ModDependencyIssueKind.MissingRequired && issue.Requirement.Id == "example_lib");
        True(Missing(Inspector.Inspect(mods, ctx)), "HPSlib alone relaxed the target.");
        string Addon(string name, string entry = marker, string count = "0", string owner = "example_patch", string targetRange = "[1,)") {
            var entries = new Dictionary<string, byte[]> {
                ["META-INF/hpslib/v1/1.21.1-neoforge/rules.properties"] =
                    Utf8.GetBytes($"owner=example_patch\ntarget=example_mod\nmarker={entry}\ndependencies=example_lib\ncount={count}\n"),
                [service + "IModFileCandidateLocator"] = Utf8.GetBytes(ns + "ArchiveLocator\n"),
                [service + "IDependencyLocator"] = Utf8.GetBytes(ns + "AddonLocator\n"),
                ["META-INF/hpslib/example_patch/game.jar"] = NeoArchive(NeoMetadata(owner, "1",
                    ("hpslib", "[1.11.0,)"), ("example_mod", targetRange), ("neoforge", "[21.1,)")))
            };
            foreach (string type in new[] { "ArchiveLocator", "AddonLocator", "RuntimeLink" })
                entries[(ns + type).Replace('.', '/') + ".class"] = classHeader;
            return f.Jar(mods, name, entries);
        }
        string addon = Addon("patch.jar");
        var current = Inspector.Inspect(mods, ctx);
        Equal(false, current.MetadataIncomplete);
        Equal(0, current.Issues.Count);
        var edge = current.Edges.Single(edge => edge.Requirement.Id == "example_lib");
        True(edge.ConditionBypassed && edge.StateValue == ModDependencyMatchState.Satisfied && edge.Providers.Count == 0 &&
            edge.Requirement.KindValue == ModDependencyKind.Required, "The runtime waiver invented a provider or altered source metadata.");
        True(current.LaunchLogDetails().Any(line => line.Contains("example_patch") && line.Contains("example_lib")),
            "The reason for the optional edge was not logged.");
        Inspector.Index.ClearMemory();
        var cached = Inspector.Inspect(mods, ctx);
        True(cached.IndexHit && !cached.HasErrors && cached.Edges.Any(e => e.ConditionBypassed), "Cached rule facts were lost.");
        string reference = f.Jar(f.Folder("reference"), "reference.jar", new Dictionary<string, byte[]> {
            [NeoToml] = NeoMetadata("example_lib", "3.1")
        });
        ModDependencyOnlinePipelineTests.VerifyNeoProjectEvidence(current, mods, target, reference, "example_lib", true);
        var remote = AddOnlineRequirement(cached, target);
        remote.VerifiedLoaderIds.Add("example_lib");
        Equal(0, cached.PlatformReviewNotes().Count);
        remote.VerifiedLoaderIds.Add("other_lib");
        Equal(1, cached.PlatformReviewNotes().Count);
        remote.VerifiedLoaderIds.Clear();
        remote.ProjectName = "example_lib";
        Equal(1, cached.PlatformReviewNotes().Count);
        cached.OnlineFiles.Clear();
        using (new FileStream(target, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) {
            True(!Inspector.AnalyzeRemoval(cached, [Path.Combine(mods, "unrelated.jar")], default).Remaining.HasErrors,
                "A read-only preview depended on reopening a locked marker class.");
            var preview = Inspector.WithEnabledFiles(cached, [], default);
            True(!preview.HasErrors && preview.Edges.Any(e => e.ConditionBypassed), "Re-evaluation reopened a locked target.");
        }
        foreach (string path in new[] { runtime, addon }) {
            var removal = Inspector.AnalyzeRemoval(cached, [path], default);
            True(removal.Impacts.Any(impact => impact.IsDirect && impact.Mod.Id == "example_mod"),
                "Removing a runtime component did not restore the required edge.");
        }
        True(!cached.HasErrors && cached.Edges.Any(e => e.ConditionBypassed), "A preview mutated the original report.");
        File.Move(addon, addon + ".disabled");
        var disabled = Inspector.Inspect(mods, ctx);
        True(Missing(disabled), "A disabled patch still relaxed a dependency.");
        True(!Missing(Inspector.WithEnabledFiles(disabled, [addon + ".disabled"], default)), "Re-enabling a patch did not reconsider the edge.");
        File.Move(addon + ".disabled", addon);
        string other = f.Jar(mods, "other.jar", new Dictionary<string, byte[]> {
            [NeoToml] = NeoMetadata("other_mod", "1", ("example_lib", "[3,)"))
        });
        var separate = Inspector.Inspect(mods, ctx);
        True(!Missing(separate) && separate.Issues.Any(issue => issue.Owner.Id == "other_mod" && issue.IsError),
            "A target-specific relaxation leaked to another mod.");
        File.Move(other, other + ".disabled");
        string library = f.Jar(mods, "library.jar", new Dictionary<string, byte[]> { [NeoToml] = NeoMetadata("example_lib", "1") });
        True(Inspector.Inspect(mods, ctx).Issues.Any(issue => issue.Owner.Id == "example_mod" &&
            issue.KindValue == ModDependencyIssueKind.VersionMismatch && issue.IsError), "An installed but wrong version was ignored.");
        File.Move(library, library + ".disabled");
        var withDisabled = Inspector.Inspect(mods, ctx);
        True(!Missing(withDisabled), "The disabled provider prevented the patch from applying.");
        var match = AddOnlineRequirement(withDisabled, target);
        match.MatchedPaths.Add(library + ".disabled");
        Equal(0, withDisabled.PlatformReviewNotes().Count);
        Addon("patch.jar", "sample/Absent.class");
        True(Missing(Inspector.ScanRaw(mods, ctx, default, true)), "The marker in the target must exist.");
        Addon("patch.jar", count: "1");
        True(Missing(Inspector.ScanRaw(mods, ctx, default, true)), "A partial archive-exclusion rule was trusted.");
        Addon("patch.jar", owner: "wrong_id");
        True(Missing(Inspector.ScanRaw(mods, ctx, default, true)), "A mismatched embedded game module was trusted.");
        Addon("patch.jar", targetRange: "[2,)");
        True(Missing(Inspector.ScanRaw(mods, ctx, default, true)), "An incompatible target version was trusted.");
        Addon("patch.jar");
        Addon("duplicate.jar");
        True(Missing(Inspector.ScanRaw(mods, ctx, default, true)), "Two addon owners were treated as unique.");
        using var exclusive = new FileStream(target, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    private static OnlineDependency AddOnlineRequirement(Report report, string path) {
        var need = new OnlineDependency { Kind = "required", Platform = "Modrinth", ProjectId = "unknown_project" };
        var project = new OnlineProject { IsExact = true, Platform = "Modrinth", VersionId = "file_version" };
        project.Dependencies.Add(need);
        var file = new OnlineFile { FullPath = path, Enabled = true, IsSupplementTarget = true };
        file.Matches.Add(project);
        report.OnlineFiles.Add(file);
        report.OnlineAttempted = true;
        return need;
    }

    private static void FmlPartialPlatformLookup() {
        using var f = new Fixture();
        var ctx = NeoContext();
        string mods = f.Folder("platform-timeout");
        string path = f.Jar(mods, "owner.jar", new Dictionary<string, byte[]> { [NeoToml] = NeoMetadata("consumer", "1") });
        var report = Inspector.Inspect(mods, ctx);
        var need = AddOnlineRequirement(report, path);
        Equal(1, report.PlatformReviewNotes().Count);
        report.OnlineTimedOut = report.OnlineIncomplete = true;
        Equal(0, report.PlatformReviewNotes().Count);
        report.OnlineTimedOut = false;
        report.OnlineBudgetExhausted = true;
        Equal(0, report.PlatformReviewNotes().Count);
        need.VersionId = "specific";
        Equal(1, report.PlatformReviewNotes().Count);
        need.VersionId = "";
        need.MatchedPaths.Add(Path.Combine(mods, "known.jar.disabled"));
        Equal(1, report.PlatformReviewNotes().Count);
        need.MatchedPaths.Clear();
        need.Kind = "incompatible";
        need.EnabledPaths.Add(Path.Combine(mods, "active.jar"));
        Equal(1, report.PlatformReviewNotes().Count);
        f.Jar(mods, "owner.jar", new Dictionary<string, byte[]> { [NeoToml] = NeoMetadata("consumer", "1", ("missing", "[1,)")) });
        report = Inspector.ScanRaw(mods, ctx, default, true);
        AddOnlineRequirement(report, path);
        report.OnlineTimedOut = report.OnlineIncomplete = true;
        True(report.HasErrors && report.PlatformReviewNotes().Count == 1, "A timed-out lookup suppressed a known missing prerequisite.");
    }
}

internal static partial class ModDependencyOnlinePipelineTests {
    internal static void VerifyNeoProjectEvidence(ModDependencyInspectorPipelineTests.Report report,
        string folder, string owner, string reference, string expectedId, bool optional) {
        Network network = new();
        network.Versions[Sha1(owner)] = MrVersion(owner, "OwnerId1", "OwnerV01",
            new JArray(new JObject { ["project_id"] = "Library1", ["dependency_type"] = "required" }));
        var artifact = MrVersion(reference, "Library1", "LibVer01");
        artifact["loaders"] = new JArray("neoforge");
        artifact["files"]![0]!["url"] = "https://cdn.modrinth.com/data/Library1/versions/LibVer01/reference.jar";
        network.Projects = new JArray(Project("OwnerId1"), Project("Library1"));
        network.Respond = (url, _, _, _) => url.Contains("/project/Library1/version?", StringComparison.Ordinal)
            ? new JArray(artifact) : network.Response(url);
        var options = network.CreateOptions();
        options.ComparePlatformDependencies = true;
        // After two identity batches there is only enough budget for a
        // reference file and its version, not the optional project labels.
        if (optional) options.MaxRequests = 4;
        int reads = 0;
        options.ArchiveRequest = (_, _, _) => { reads++; return File.ReadAllBytes(reference); };
        var enriched = Engine(network).Enrich(report, folder, options: options);
        network.Healthy();
        var need = OnlineFileInfo(enriched, owner).Matches.Single(match => match.IsExact).Dependencies.Single();
        Equal(expectedId, need.VerifiedLoaderIds.Single());
        Equal(0, enriched.PlatformReviewNotes().Count);
        Equal(optional, need.Status.Contains("HPSlib", StringComparison.Ordinal));
        Equal(optional ? 1 : 0, reads);
        if (optional) True(enriched.OnlineBudgetExhausted && enriched.OnlineRequests == 4,
            "The conditional loader check ignored or exceeded the normal request cap.");
    }
}

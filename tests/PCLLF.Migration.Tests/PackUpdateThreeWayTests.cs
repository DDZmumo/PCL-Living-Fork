using System.IO.Compression;
using System.Text;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;

// Real packages, loader metadata and transaction engine; the host substitutes only
// network transport and owned test paths. Every fixture stays below its own root.
internal static class PackUpdateThreeWayTests {
    internal static IEnumerable<(string Name, Action Run)> Cases() {
        yield return ("component changes journal the old client, JSON, tracked mods, resources and manifest together", ComponentTransactions);
        yield return ("pack installation publishes its verified author record before revealing the instance", InstallationRecord);
        yield return ("pack preview handoff transfers choices, refuses stale plans and drains both readers before commit", PreviewHandoff);
        yield return ("pack update shared NeoForge dependencies do not block AE2 or Applied Flux upgrades", SharedDependencies);
        yield return ("pack update Lithium pure rename follows the author hash algorithm and removes the actual old path", PureRename);
        yield return ("pack update default preservation and explicit author selection handle a player replacement", ModifiedVersionAndChoice);
        yield return ("pack update merges configuration keys and keeps the original author baseline for the next update", ConfigurationAcrossUpdates);
        yield return ("pack update can recover a verified old configuration and refuses stale choices", ConfigurationBaselineRecovery);
        yield return ("pack update preserves TOML and properties layout and rejects ambiguous configuration syntax", ConfigurationFormats);
        yield return ("pack update personal additions are visible, retained and excluded from author ownership", PersonalAdditions);
        yield return ("pack update disabled and deleted author files stay disabled or deleted", DisabledAndDeleted);
        yield return ("pack update duplicate author hash candidates and copied files need confirmation", AmbiguousCopies);
        yield return ("pack update one physical jar cannot satisfy two old author declarations with the same hash", SharedAuthorHash);
        yield return ("pack update two changed disabled variants are ambiguous and cannot be chosen automatically", AmbiguousDisabledVariants);
        yield return ("pack update explicit author selection upgrades disabled bytes without enabling the mod", UpgradeDisabledSelection);
        yield return ("pack update asks disabled author state independently and protects occupied enable destinations", DisabledEnableChoice);
        yield return ("pack update recognizes tracked local content already equal to the new author bytes", ConvergedAuthorContent);
        yield return ("pack update personal own-id conflicts are separate from solvable Fabric aliases and preserve additions", PersonalModAndAliasCollisions);
        yield return ("pack update no-project overrides use old and new loader contexts when associating an upgrade", LoaderContextTransition);
        yield return ("pack update multiple old or new files from one platform project are not paired arbitrarily", AmbiguousProjectVersions);
        yield return ("pack update author removals delete unchanged files and retain personal modifications", AuthorRemoval);
        yield return ("pack update absent optional selections survive recording and two updates", OptionalSelections);
        yield return ("pack update first recording preserves missing, modified and disabled author declarations", RecordAuthorDeclarations);
        yield return ("pack update hashes retain their algorithm and project identity is distinct from file version", HashAndIdentityContracts);
        yield return ("pack update retains project identities for historical Modrinth version-name URLs", LegacyVersionLinks);
        yield return ("pack update incomplete schema one records require a warning or the correct old package", LegacyBaseline);
        yield return ("pack update unknown metadata cannot alone establish a duplicate mod", UnknownMetadata);
        yield return ("pack update download failure, cancellation and corrupted payloads leave the instance intact", DownloadFailures);
        yield return ("pack update commit failure and cancellation roll back renamed files and the manifest", CommitRollback);
        yield return ("pack update rollback preserves external writes and leaves incomplete recovery pending", RollbackExternalWrites);
        yield return ("pack update replacement detects concurrent write during copy and preserves conflict copy", ReplaceConcurrentWriteDuringCopy);
        yield return ("pack update recovery isolates an interrupted copy and leaves unrelated staging names alone", StagingRecovery);
        yield return ("pack update crash recovery preserves swapped concurrent saves and blocks deletion under open writer", TransactionRecoveryAndSwappedPreservation);
        yield return ("manual modpack install never deletes user-selected modpack.zip or modpack.mrpack", ManualModpackSourcePreserved);
        yield return ("pack update rejects changed renamed files and new mods after preview", StalePreview);
        yield return ("pack update personal additions occupying an author target retain their provenance across updates", PersonalTargetAcrossUpdates);
        yield return ("pack update stages only changed selectable author files and skips unavailable unchanged or optional URLs", SelectiveDownloads);
        yield return ("pack update incoming conflicts and cascading retained-mod conflicts are visible before preview", IncomingAndCascadingConflicts);
        yield return ("pack update canceled planning and hashing preserve the instance and throw cancellation", PlanningCancellation);
    }

    private static void InstallationRecord() {
        using Context f = new();
        var file = new Spec("config/current.txt", "author"u8.ToArray());
        f.Package([file], overrides: true);
        f.Install(file);
        string manifest = f.ManifestPath;
        Directory.CreateDirectory(manifest);
        Throws<IOException>(() => f.Engine.RecordBeforePublish(f.LastArchive!, f.Game, null, () => f.Game));
        Require(Directory.Exists(manifest), "A blocked author record changed someone else's directory.");
        Directory.Delete(manifest);
        f.Engine.RecordBeforePublish(f.LastArchive!, f.Game, null, () => f.Game);
        Require(f.Engine.ReadManifest(f.Game)?["files"]?["config/current.txt"] != null, "The published author baseline cannot be read.");
    }

    private sealed class OtherFile : PackUpdateFileData { }
    private sealed class OtherPackage : PackUpdatePackageData<OtherFile> { }
    private sealed class OtherChange : PackUpdateChangeData<OtherFile> { }
    private sealed class OtherPlan : PackUpdatePlanData<OtherPackage, OtherChange> { }
    private static void PreviewHandoff() {
        using Context f = new();
        const string path = "config/controls.json";
        var old = new Spec(path, """{"limit":3,"player":"keep"}"""u8.ToArray());
        f.Package([old], overrides: true);
        f.Install(old);
        f.Engine.RecordBeforePublish(f.LastArchive!, f.Game, null, () => f.Game);
        var baseline = f.Engine.ReadManifest(f.Game);
        f.Text(path, """{"limit":4,"player":"custom"}""");
        var next = old with { Bytes = """{"limit":5,"player":"keep"}"""u8.ToArray() };
        var plan = f.Engine.Plan(f.Game, baseline, f.Package([next], overrides: true));
        f.Stage(plan);
        var change = Incoming(plan, path);
        var prior = change.Incoming!.Payload;
        var current = new McVersion("1.21.11", true);
        current.ModLoaderVersions[ModLoaders.Fabric] = "0.18.4";
        PackInstallationPreview Capture() => PackInstallationPreview.Capture<PackFile, Package, Change>(plan, current);
        var review = Capture();
        var session = new LauncherSession();
        session.InstallationInputRequired += () => { };
        var question = new InstallationQuestion(InstallationQuestionKind.PackPreview, "update") { Preview = review };
        var pending = session.RequestInstallationInputAsync(question, default);
        using var first = session.TakeInstallationInput(ShellKind.Modern)!;
        var canceledView = first.Question.Preview!.Open<PackFile, Package, Change, Plan>();
        Incoming(canceledView, path).AuthorConfigurationKeys!.Add("/limit");
        using (var transition = session.TrySwitch(ShellKind.Classic)!) transition.Commit();
        using var second = session.TakeInstallationInput(ShellKind.Classic)!;
        var view = second.Question.Preview!.Open<OtherFile, OtherPackage, OtherChange, OtherPlan>();
        var row = view.Changes.Single(item => item.Relative == path);
        Require(row.AuthorConfigurationKeys!.Count == 0 && change.AuthorConfigurationKeys!.Count == 0,
            "A canceled editor leaked its draft choices.");
        var typed = review.Open<PackFile, Package, Change, Plan>();
        Require(!f.Engine.ReviewPreview(typed).Dependencies.HasErrors, "The detached preview lost its staged files.");
        row.AuthorConfigurationKeys.Add("/limit");
        row.Incoming!.Payload = "must-not-reach-real-plan";
        var decisions = review.ReadChoices<OtherFile, OtherPackage, OtherChange>(view);
        Require(second.Answer(new(1, Choices: decisions)), "The current presenter could not submit its decisions.");
        second.Dispose();
        Require(!first.Answer(new(1)) && !pending.IsCompleted, "A previous presenter still owned input or released the file lease early.");
        first.Dispose();
        var accepted = pending.GetAwaiter().GetResult();
        Throws<IOException>(() => Capture().ApplyChoices<PackFile, Package, Change>(plan, accepted.Choices!));
        Require(File.ReadAllText(f.Path(path)).Contains("\"limit\":4"), "An answer bypassed the update transaction.");
        review.ApplyChoices<PackFile, Package, Change>(plan, accepted.Choices!);
        Require(change.Incoming.Payload == prior && change.AuthorConfigurationKeys!.SetEquals(["/limit"]),
            "The preview modified file descriptors or failed to transfer the selected keys.");
        using var stop = new CancellationTokenSource();
        var interrupted = session.RequestInstallationInputAsync(question, stop.Token);
        var reader = session.TakeInstallationInput(ShellKind.Classic)!;
        stop.Cancel();
        Require(!reader.Answer(new(1, Choices: decisions)) && !interrupted.IsCompleted, "Canceled readers were not drained.");
        reader.Dispose();
        Throws<OperationCanceledException>(() => interrupted.GetAwaiter().GetResult());
        f.Commit(plan);
        var final = JObject.Parse(File.ReadAllText(f.Path(path)));
        Require((int)final["limit"]! == 5 && (string?)final["player"] == "custom", "The committed merge ignored the reviewed choices.");
    }

    private static void ConfigurationAcrossUpdates() {
        using Context f = new();
        const string path = "config/example.json";
        Spec old = new(path, Encoding.UTF8.GetBytes("""{"hud":{"scale":1,"show":true},"cap":3,"stale":1,"rate":1e-120}"""));
        var original = f.Package([old], overrides: true);
        f.Install(old);
        f.Engine.RecordInstalled(f.LastArchive!, f.Game);
        JObject baseline = f.Engine.ReadManifest(f.Game)!;
        Require(baseline["files"]![path]!["originalConfiguration"]?.Value<string>() == Convert.ToBase64String(old.Bytes), "Archive author bytes were not stored at install.");
        f.Text(path, """{"hud":{"scale":2,"show":true},"cap":4,"stale":1,"rate":1e-120,"playerOnly":true}""");
        Spec next = old with { Bytes = Encoding.UTF8.GetBytes("""{"hud":{"scale":1,"show":false},"cap":5,"rate":1e-120,"new":null}""") };
        Plan plan = f.Engine.Plan(f.Game, baseline, f.Package([next], overrides: true));
        f.Stage(plan);
        Change change = Incoming(plan, path);
        Require(change.ApplyAuthor && change.ConfigurationMerge?.Conflicts.Select(value => value.Key).SequenceEqual(["/cap"]) == true,
            "Only the same-key edit should need a choice.");
        TweakChoice();
        f.Commit(plan);
        var current = JObject.Parse(File.ReadAllText(f.Path(path)));
        Require(current["hud"]!["scale"]!.Value<int>() == 2 && !current["hud"]!["show"]!.Value<bool>() && current["cap"]!.Value<int>() == 5 &&
            current["stale"] is null && current["new"]?.Type == JTokenType.Null && current["playerOnly"]!.Value<bool>() &&
            File.ReadAllText(f.Path(path)).Contains("1e-120"), "The file lost a personal edit, an author change, a deletion or numeric precision.");
        JObject manifest = f.Engine.ReadManifest(f.Game)!;
        Require(manifest["files"]![path]!["originalConfiguration"]?.Value<string>() == Convert.ToBase64String(next.Bytes) &&
            manifest["files"]![path]!["local"]!["hash"]?.Value<string>() == Digest(f.Path(path)),
            "Update confused the author configuration and the installed merge result.");
        Spec third = next with { Bytes = Encoding.UTF8.GetBytes("""{"hud":{"scale":3,"show":true},"cap":5,"rate":1e-120,"new":null}""") };
        Plan second = f.Engine.Plan(f.Game, manifest, f.Package([third], overrides: true));
        f.Stage(second);
        Require(Incoming(second, path).ConfigurationMerge?.Conflicts.Single().Key == "/hud/scale", "The second update did not use the last author version as its base.");
        f.Commit(second);
        current = JObject.Parse(File.ReadAllText(f.Path(path)));
        Require(current["hud"]!["scale"]!.Value<int>() == 2 && current["hud"]!["show"]!.Value<bool>(), "Default selection lost a personal value on a subsequent update.");

        void TweakChoice() {
            change.AuthorConfigurationKeys!.Add("/cap");
            var snapshot = f.Engine.SnapshotForPreview(plan);
            Incoming(snapshot, path).AuthorConfigurationKeys!.Clear();
            Require(change.AuthorConfigurationKeys.Contains("/cap"), "Background preview mutated live configuration choices.");
        }
    }

    private static void ConfigurationBaselineRecovery() {
        using Context f = new();
        const string path = "config/example.properties";
        Spec old = new(path, Encoding.UTF8.GetBytes("speed=1\nmode=easy\n"));
        Spec next = old with { Bytes = Encoding.UTF8.GetBytes("speed=1\nmode=hard\n") };
        var original = f.Package([old], overrides: true);
        JObject baseline = Manifest(original);
        baseline["files"]![path]!["originalConfiguration"] = Convert.ToBase64String(Encoding.UTF8.GetBytes("speed=2\nmode=easy\n"));
        f.Text(path, "speed=2\nmode=easy\n");
        var plan = f.Engine.Plan(f.Game, baseline, f.Package([next], overrides: true));
        f.Stage(plan);
        Require(Incoming(plan, path).ConfigurationMerge is null && f.Engine.NeedsOriginalConfigurations(plan, CancellationToken.None),
            "An invalid cached original was treated as author evidence.");
        PackUpdateEngine<PackFile, Package, Change, Plan, Download>.RecoverOriginalConfigurations(plan, original, CancellationToken.None);
        f.Engine.PrepareConfigurationMerges(plan, f.StagePath(), CancellationToken.None);
        Require(Incoming(plan, path).ConfigurationMerge?.Conflicts.Count == 0, "The verified archive original was not used.");
        f.Text(path, "speed=6\nmode=easy\n");
        Throws<IOException>(() => f.Commit(plan));
        Require(File.ReadAllText(f.Path(path)) == "speed=6\nmode=easy\n", "A stale configuration preview overwrote an external edit.");
    }

    private static void ConfigurationFormats() {
        byte[] Text(string value) => Encoding.UTF8.GetBytes(value);
        var toml = PackConfigMerge.TryCreate("config/settings.toml",
            Text("[client]\r\n\"显示 HUD\" = true\r\nrange = [1, 2]\r\n"),
            Text("[client]\r\n\"显示 HUD\" = false\r\nrange = [1, 2]\r\n[player]\r\nlimit = 8\r\n"),
            Text("# incoming\r\n[client]\r\n\"显示 HUD\" = true # keep comment\r\nrange = [3, 4]\r\n"));
        Require(toml?.Conflicts.Count == 0, "The valid UTF-8 TOML configuration was not merged.");
        string result = Encoding.UTF8.GetString(toml!.Render(new()));
        Require(result == "# incoming\r\n[client]\r\n\"显示 HUD\" = false # keep comment\r\nrange = [3, 4]\r\n[player]\r\nlimit = 8\r\n",
            "A TOML value, table, newline or author comment was lost.");
        var properties = PackConfigMerge.TryCreate("defaultconfigs/mod.properties", Text("color=blue\nn=4\n"),
            Text("color=green\nn=4\n"), Text("# incoming\ncolor=red\nn:7\n"));
        Require(properties?.Conflicts.Single().Key == "/color" &&
            Encoding.UTF8.GetString(properties.Render(new())) == "# incoming\ncolor=green\nn:7\n", "Properties merge did not retain the author layout and personal value.");
        Require(PackConfigMerge.TryCreate("config/invalid.json", Text("""{"n":1}"""), Text("""{"n":1,"n":2}"""), Text("""{"n":3}""")) is null &&
            PackConfigMerge.TryCreate("config/invalid.toml", Text("foo = 1"), Text("foo = 2"), Text("[foo]\nbar = 3")) is null,
            "An ambiguous configuration should stay in the file-level preview.");
    }

    private static void RollbackExternalWrites() {
        foreach (bool existed in new[] { false, true }) {
            using Context f = new();
            string first = f.Path("config/first.txt"), second = f.Path("config/second.txt");
            if (existed) f.Text("config/first.txt", "OLD_AUTHOR");
            f.Text("config/second.txt", "SECOND_OLD");
            string stage = f.StagePath(), firstPayload = System.IO.Path.Combine(stage, "first"), secondPayload = System.IO.Path.Combine(stage, "second");
            File.WriteAllText(firstPayload, "NEW_AUTHOR"); File.WriteAllText(secondPayload, "SECOND_NEW");
            var operations = new List<Tuple<string, string?, string?>> {
                Tuple.Create(first, (string?)firstPayload, (string?)Digest(first)),
                Tuple.Create(second, (string?)secondPayload, (string?)Digest(second))
            };
            IOException? error = null;
            try { f.Engine.ApplyTransaction(f.Game, f.Game, operations, CancellationToken.None, index => {
                if (index == 1) { File.WriteAllText(first, "EXTERNAL_PERSONAL_EDIT"); throw new IOException("injected"); }
            }); } catch (IOException failure) { error = failure; }
            Require(error?.Message.Contains("回滚未完成", StringComparison.Ordinal) == true, "Incomplete rollback was reported as ordinary failure.");
            Require(File.ReadAllText(first) == "EXTERNAL_PERSONAL_EDIT" && File.ReadAllText(second) == "SECOND_OLD", "Rollback overwrote external data or changed an unapplied file.");
            string journal = f.Engine.Pending(f.Game).Single(); JObject log = JObject.Parse(File.ReadAllText(journal));
            Require(log["complete"]!.Value<bool>() == false && log["rolledBack"]!.Value<bool>() == false && log["rollbackIncomplete"]!.Value<bool>(), "Incomplete rollback was falsely marked complete.");
            if (existed) {
                Require(File.ReadAllText(log["files"]![0]!["backup"]!.ToString()) == "OLD_AUTHOR", "Original backup was not retained.");
                string? rollbackConflict = log["files"]![0]!["rollbackConflictBackup"]?.ToString();
                Require(!string.IsNullOrEmpty(rollbackConflict) && File.Exists(rollbackConflict) && File.ReadAllText(rollbackConflict) == "EXTERNAL_PERSONAL_EDIT",
                    "Checked rollback did not preserve the concurrent edit into a rollback conflict backup.");
            }
            Throws<IOException>(() => f.Engine.Recover(f.Game, f.Game));
            Require(File.ReadAllText(first) == "EXTERNAL_PERSONAL_EDIT", "Recovery overwrote unresolved external content.");
        }

        // Deleted-file rollback must not overwrite a file concurrently recreated at the deleted path.
        using (Context f = new()) {
            string first = f.Path("config/deleted-then-recreated.txt"), second = f.Path("config/second.txt");
            f.Text("config/deleted-then-recreated.txt", "OLD_BEFORE_DELETE");
            f.Text("config/second.txt", "SECOND_OLD");
            string stage = f.StagePath(), secondPayload = System.IO.Path.Combine(stage, "second");
            File.WriteAllText(secondPayload, "SECOND_NEW");
            var operations = new List<Tuple<string, string?, string?>> {
                Tuple.Create(first, (string?)null, (string?)Digest(first)),
                Tuple.Create(second, (string?)secondPayload, (string?)Digest(second))
            };
            IOException? error = null;
            try {
                f.Engine.ApplyTransaction(f.Game, f.Game, operations, CancellationToken.None, index => {
                    if (index == 1) { File.WriteAllText(first, "RECREATED_CONCURRENT_SAVE"); throw new IOException("injected"); }
                });
            } catch (IOException failure) { error = failure; }
            Require(error?.Message.Contains("回滚未完成", StringComparison.Ordinal) == true, "Recreated-file rollback conflict was not reported as incomplete rollback.");
            Require(File.ReadAllText(first) == "RECREATED_CONCURRENT_SAVE", "Delete rollback overwrote a concurrently recreated file.");
            Require(File.ReadAllText(second) == "SECOND_OLD", "Unapplied second file was modified.");
        }
    }

    private static void ComponentTransactions() {
        using Context f = new();
        const string oldJson = """{"id":"game","type":"release","mainClass":"old"}""";
        const string newJson = """{"id":"game","type":"release","mainClass":"next"}""";
        f.Text("game.json", oldJson);
        f.Text("game.jar", "old-client");
        f.Text("mods/old.jar", "old-component");
        f.Text("mods/player.jar", "personal");
        f.Text("resources/a.txt", "old-resource");
        McInstallManifest.ManagedFile Entry(string root, string relative) {
            string path = Path.Combine(root, relative);
            return new(relative, Digest(path).Split(':')[1], File.GetLastWriteTimeUtc(path), "FabricApi");
        }
        var old = new McInstallManifest(1, new("1.19.4", []), DateTime.UtcNow, [Entry(f.Game, "mods/old.jar")]);
        f.Text("PCL/config.json", new JObject { ["MinecraftInstallManifest"] = JObject.FromObject(old), ["Personal"] = "keep" }.ToString());
        using var config = new InstanceConfigProvider(f.Game);
        McInstallManifest Read() => config.Read<McInstallManifest>("MinecraftInstallManifest", null, false)!;
        Require(Read().Components.MinecraftVersion == "1.19.4", "The old manifest was not loaded.");
        string stage = f.StagePath();
        Directory.CreateDirectory(Path.Combine(stage, "mods"));
        Directory.CreateDirectory(Path.Combine(stage, "resources"));
        File.WriteAllText(Path.Combine(stage, "game.json"), newJson);
        File.WriteAllText(Path.Combine(stage, "game.jar"), "new-client");
        File.WriteAllText(Path.Combine(stage, "mods/new.jar"), "new-component");
        File.WriteAllText(Path.Combine(stage, "resources/a.txt"), "new-resource");
        var next = new McInstallManifest(1, new("1.20.1", []), DateTime.UtcNow, [Entry(stage, "mods/new.jar")]);
        ComponentInstallation Prepare() => new(f.Game, f.Game, f.Path("game.json"), default);
        void Original() {
            Require(File.ReadAllText(f.Path("game.json")) == oldJson && File.ReadAllText(f.Path("game.jar")) == "old-client" &&
                File.ReadAllText(f.Path("mods/old.jar")) == "old-component" && !File.Exists(f.Path("mods/new.jar")) &&
                File.ReadAllText(f.Path("mods/player.jar")) == "personal" && File.ReadAllText(f.Path("resources/a.txt")) == "old-resource" &&
                Read().Components.MinecraftVersion == "1.19.4" && !f.Engine.Pending(f.Game).Any(), "A failed component change was not rolled back.");
        }
        var plan = Prepare();
        bool sawReplacement = false;
        Throws<IOException>(() => plan.Commit(f.Engine, next, stage, default, beforeApply: index => {
            if (index != 5) return;
            sawReplacement = File.ReadAllText(f.Path("game.json")) == newJson && File.ReadAllText(f.Path("game.jar")) == "new-client" &&
                !File.Exists(f.Path("mods/old.jar")) && File.ReadAllText(f.Path("resources/a.txt")) == "new-resource";
            throw new IOException("Manifest write failed");
        }));
        Require(sawReplacement, "The fault did not reach the real manifest publication boundary.");
        Original();
        using var stop = new CancellationTokenSource();
        Throws<OperationCanceledException>(() => Prepare().Commit(f.Engine, next, stage, stop.Token, beforeApply: index => {
            if (index == 3) stop.Cancel();
        }));
        Original();
        var stale = Prepare();
        f.Text("game.jar", "another-client");
        Throws<IOException>(() => stale.Commit(f.Engine, next, stage, default));
        Require(File.ReadAllText(f.Path("game.jar")) == "another-client", "Replaced a late client edit.");
        f.Text("game.jar", "old-client");
        Throws<IOException>(() => Prepare().Commit(f.Engine, next with {
            ManagedFiles = [next.ManagedFiles[0] with { RelativePath = "mods/../game.jar" }]
        }, stage, default));
        Original();
        config.Set("Extra", "late setting", false);
        config.Save();
        string backup = Prepare().Commit(f.Engine, next, stage, default);
        var final = Read();
        Require(File.Exists(Path.Combine(backup, "transaction.json")) && final.Components.MinecraftVersion == "1.20.1" &&
            ReferenceEquals(final, final.RefreshModComponents(f.Game)) && config.Read<string>("Personal", null, false) == "keep" &&
            config.Read<string>("Extra", null, false) == "late setting" && File.ReadAllText(f.Path("game.json")) == newJson &&
            File.ReadAllText(f.Path("game.jar")) == "new-client" && File.ReadAllText(f.Path("mods/new.jar")) == "new-component" &&
            !File.Exists(f.Path("mods/old.jar")) && File.ReadAllText(f.Path("mods/player.jar")) == "personal" &&
            File.ReadAllText(f.Path("resources/a.txt")) == "new-resource", "Component and configuration publication diverged.");
    }

    private static void ReplaceConcurrentWriteDuringCopy() {
        using Context f = new();
        string target = f.Path("config/sample.json");
        f.Text("config/sample.json", "original-data");
        string stage = f.StagePath();
        string incoming = System.IO.Path.Combine(stage, "incoming.json");
        string payloadC = new string('C', 384 * 1024);
        File.WriteAllText(incoming, payloadC);
        string markerB = "concurrent-save-B-" + Guid.NewGuid().ToString("N");
        var operations = new List<Tuple<string, string?, string?>> {
            Tuple.Create(target, (string?)incoming, (string?)Digest(target))
        };
        bool injected = false;
        bool writeSucceeded = false;
        IOException? error = null;
        try {
            f.Engine.ApplyTransactionWithProgress(f.Game, f.Game, operations, CancellationToken.None, p => {
                if (!injected && p >= 0.80) {
                    injected = true;
                    File.WriteAllText(target, markerB);
                    writeSucceeded = true;
                }
            });
        } catch (IOException ex) { error = ex; }
        Require(injected && writeSucceeded, "Progress hook did not complete concurrent write during copy.");
        Require(error is not null, "Concurrent write during copy did not fail with conflict IOException.");
        Require(File.ReadAllText(target) == markerB, "Concurrent save B was overwritten by incoming payload C.");
        string[] conflictCopies = Directory.GetFiles(System.IO.Path.Combine(f.Game, "PCL", "PackUpdateBackups"), "*.conflict.bak", SearchOption.AllDirectories);
        Require(conflictCopies.Length == 1 && File.ReadAllText(conflictCopies[0]) == markerB, "Conflict backup copy of B was not preserved.");

        // Deletion path: pre-delete digest stops cleanly, and DeleteChecked post-digest race preserves both file and conflict copy.
        string deleteTarget = f.Path("config/delete-race.json");
        f.Text("config/delete-race.json", "original-before-delete");
        string expectedDeleteDigest = Digest(deleteTarget);
        string markerDel = "concurrent-delete-edit-" + Guid.NewGuid().ToString("N");
        var deleteOps = new List<Tuple<string, string?, string?>> {
            Tuple.Create(deleteTarget, (string?)null, (string?)expectedDeleteDigest)
        };
        bool deleteInjected = false;
        IOException? deleteError = null;
        try {
            f.Engine.ApplyTransaction(f.Game, f.Game, deleteOps, CancellationToken.None, index => {
                if (!deleteInjected && index == 0) {
                    deleteInjected = true;
                    File.WriteAllText(deleteTarget, markerDel);
                }
            });
        } catch (IOException ex) { deleteError = ex; }
        Require(deleteInjected && deleteError is not null, "Concurrent modification before delete did not fail with conflict.");
        Require(File.Exists(deleteTarget) && File.ReadAllText(deleteTarget) == markerDel, "Concurrent edit was deleted instead of preserved.");

        string deleteConflictBackup = System.IO.Path.Combine(f.Game, "PCL", "PackUpdateBackups", "delete-checked.conflict.bak");
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(deleteConflictBackup)!);
        var deleteChecked = f.Engine.GetType().GetMethod("DeleteChecked", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        object result = deleteChecked.Invoke(null, new object?[] { deleteTarget, expectedDeleteDigest, deleteConflictBackup })!;
        string? conflictPath = (string?)result.GetType().GetProperty("ConflictPath")!.GetValue(result);
        bool unrestored = (bool)result.GetType().GetProperty("DestinationUnrestored")!.GetValue(result)!;
        Require(conflictPath == deleteConflictBackup && !unrestored, "DeleteChecked did not report restored conflict backup.");
        Require(File.Exists(deleteTarget) && File.ReadAllText(deleteTarget) == markerDel, "DeleteChecked failed to restore concurrently modified file.");
        Require(File.Exists(deleteConflictBackup) && File.ReadAllText(deleteConflictBackup) == markerDel, "Conflict backup copy for delete race was not preserved.");
    }

    private static void StagingRecovery() {
        using Context f = new();
        string target = f.Path("config/recover.json");
        f.Text("config/recover.json", "before");
        string incoming = Path.Combine(f.StagePath(), "incoming");
        File.WriteAllText(incoming, "after");
        string backup = f.Engine.ApplyTransaction(f.Game, f.Game,
            [new Tuple<string, string?, string?>(target, incoming, Digest(target))], default);
        string journal = Path.Combine(backup, "transaction.json");
        var log = JObject.Parse(File.ReadAllText(journal));
        string id = (string)log["stagingId"]!;
        Require(Guid.TryParseExact(id, "N", out _), "Transaction did not reserve a staging name.");
        string partial = target + ".pcl-update-" + id;
        string rollback = target + ".pcl-rollback-" + id;
        string unrelated = target + ".pcl-update-" + Guid.NewGuid().ToString("N");
        File.WriteAllText(partial, "aft");
        File.WriteAllText(rollback, "before");
        File.WriteAllText(unrelated, "after");
        log["complete"] = false;
        log["stagingId"] = "../invalid";
        File.WriteAllText(journal, log.ToString());
        Throws<IOException>(() => f.Engine.Recover(f.Game, f.Game));
        Require(File.ReadAllText(target) == "after" && File.Exists(partial), "Accepted a malformed staging identifier.");
        log["stagingId"] = id;
        File.WriteAllText(journal, log.ToString());
        f.Engine.Recover(f.Game, f.Game);
        Require(File.ReadAllText(target) == "before" && f.Engine.Pending(f.Game).Count == 0, "Transaction did not roll back.");
        Require(!File.Exists(partial) && !File.Exists(rollback), "The live directory still contains a staged file.");
        Require(File.ReadAllText(Path.Combine(backup, "0.update.partial.bak")) == "aft", "Partial data was lost.");
        Require(File.ReadAllText(unrelated) == "after", "Recovery touched a file outside its transaction.");
    }

    private static void TransactionRecoveryAndSwappedPreservation() {
        // Exercise both sides of the transaction lease, including a live updater
        // paused after publishing the journal and before its first replacement.
        using (Context f = new()) {
            string target = f.Path("config/active.json");
            f.Text("config/active.json", "old");
            string incoming = System.IO.Path.Combine(f.StagePath(), "incoming.json");
            File.WriteAllText(incoming, "new");
            bool checkedLease = false;
            f.Engine.ApplyTransaction(f.Game, f.Game,
                new List<Tuple<string, string?, string?>> { new(target, incoming, Digest(target)) },
                CancellationToken.None, _ => {
                    try {
                        f.Engine.ApplyTransaction(f.Game, f.Game, new(), CancellationToken.None);
                        throw new Exception("A second transaction acquired the same game root.");
                    } catch (IOException ex) when (ex.Message.Contains("占用此游戏目录")) { }
                    try {
                        f.Engine.Recover(f.Game, f.Game);
                        throw new Exception("Recovery entered an active game root.");
                    } catch (IOException ex) when (ex.Message.Contains("占用此游戏目录")) { }
                    Require(File.ReadAllText(target) == "old", "Recovery changed a live transaction");
                    checkedLease = true;
                });
            Require(checkedLease && File.ReadAllText(target) == "new", "The active update did not finish normally");
        }

        // 1. Crash right after File.Replace when swapped holds concurrent save B and destination holds newer save D:
        // Recover must preserve B to conflictBackup, leave D untouched at destination, mark rollbackIncomplete, and throw.
        using (Context f = new()) {
            string target = f.Path("config/crash-race.json");
            f.Text("config/crash-race.json", "baseline-A");
            string beforeDigest = Digest(target);
            string stage = f.StagePath();
            string incoming = System.IO.Path.Combine(stage, "incoming.json");
            File.WriteAllText(incoming, "incoming-C");
            string afterDigest = Digest(incoming);

            string txDir = System.IO.Path.Combine(f.Game, "PCL", "PackUpdateBackups", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(txDir);
            string backup = System.IO.Path.Combine(txDir, "0.bak");
            string conflictBackup = System.IO.Path.Combine(txDir, "0.conflict.bak");
            string swapped = target + ".pcl-swap-" + Guid.NewGuid().ToString("N");
            File.Copy(target, backup, overwrite: true);
            File.WriteAllText(swapped, "concurrent-B-before-crash");
            File.WriteAllText(target, "concurrent-D-at-dest");
            string logFile = System.IO.Path.Combine(txDir, "transaction.json");
            JObject log = new(
                new JProperty("complete", false),
                new JProperty("gameRoot", System.IO.Path.GetFullPath(f.Game)),
                new JProperty("files", new JArray(new JObject(
                    new JProperty("target", target),
                    new JProperty("backup", backup),
                    new JProperty("before", beforeDigest),
                    new JProperty("after", afterDigest),
                    new JProperty("swapped", swapped),
                    new JProperty("conflictBackup", conflictBackup)))));
            File.WriteAllText(logFile, log.ToString());

            Throws<IOException>(() => f.Engine.Recover(f.Game, f.Game));
            Require(File.ReadAllText(target) == "concurrent-D-at-dest", "Recover overwrote a concurrent save at destination.");
            Require(File.Exists(conflictBackup) && File.ReadAllText(conflictBackup) == "concurrent-B-before-crash", "Recover did not preserve displaced concurrent save B from swapped.");
            JObject afterLog = JObject.Parse(File.ReadAllText(logFile));
            Require(afterLog["complete"]!.Value<bool>() == false && afterLog["rollbackIncomplete"]!.Value<bool>(), "Recover did not mark swapped conflict as rollbackIncomplete.");
            // Subsequent Recover call must continue refusing to overwrite destination, and a newer artifact must not overwrite the existing conflict backup.
            File.WriteAllText(swapped, "newer-concurrent-B2");
            Throws<IOException>(() => f.Engine.Recover(f.Game, f.Game));
            Require(File.ReadAllText(target) == "concurrent-D-at-dest", "Repeated Recover overwrote destination after conflict detection.");
            Require(File.ReadAllText(conflictBackup) == "concurrent-B-before-crash", "Repeated Recover overwrote earlier conflict backup.");
            Require(Directory.GetFiles(txDir, "0.conflict.bak*").Any(path => File.ReadAllText(path) == "newer-concurrent-B2"),
                "Repeated Recover did not preserve newer conflict artifact separately.");

        }

        // 2. Crash right after File.Replace when swapped matches baseline A and backup is missing/corrupt:
        // Recover repairs backup from swapped instead of deleting the last valid copy, and cleanly rolls back destination to A.
        using (Context f = new()) {
            string target = f.Path("config/crash-clean.json");
            f.Text("config/crash-clean.json", "baseline-A");
            string beforeDigest = Digest(target);
            string stage = f.StagePath();
            string incoming = System.IO.Path.Combine(stage, "incoming.json");
            File.WriteAllText(incoming, "incoming-C");
            string afterDigest = Digest(incoming);

            string txDir = System.IO.Path.Combine(f.Game, "PCL", "PackUpdateBackups", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(txDir);
            string backup = System.IO.Path.Combine(txDir, "0.bak");
            string conflictBackup = System.IO.Path.Combine(txDir, "0.conflict.bak");
            string swapped = target + ".pcl-swap-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(backup, "corrupt-backup");
            File.Copy(target, swapped, overwrite: true);
            File.WriteAllText(target, "incoming-C");
            string logFile = System.IO.Path.Combine(txDir, "transaction.json");
            JObject log = new(
                new JProperty("complete", false),
                new JProperty("gameRoot", System.IO.Path.GetFullPath(f.Game)),
                new JProperty("files", new JArray(new JObject(
                    new JProperty("target", target),
                    new JProperty("backup", backup),
                    new JProperty("before", beforeDigest),
                    new JProperty("after", afterDigest),
                    new JProperty("swapped", swapped),
                    new JProperty("conflictBackup", conflictBackup)))));
            File.WriteAllText(logFile, log.ToString());

            using (new FileStream(System.IO.Path.Combine(txDir, "transaction.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)) {
                try {
                    f.Engine.Recover(f.Game, f.Game);
                    throw new Exception("Recovery ignored the transaction lock.");
                } catch (IOException ex) when (ex.Message.Contains("占用此事务目录")) { }
                Require(File.ReadAllText(target) == "incoming-C" && File.Exists(swapped), "Locked recovery modified files.");
            }
            f.Engine.Recover(f.Game, f.Game);
            string repaired = (string)JObject.Parse(File.ReadAllText(logFile))["files"]![0]!["backup"]!;
            Require(File.Exists(repaired) && Digest(repaired) == beforeDigest, "Journal must reference the repaired baseline backup.");
            Require(File.ReadAllText(target) == "baseline-A", "Clean crash recovery did not restore baseline A.");
            Require(!File.Exists(swapped), "Clean crash recovery did not remove verified swapped file.");
            Require(f.Engine.Pending(f.Game).Count == 0, "Clean crash recovery did not mark transaction complete.");
        }

        // 3. Open writable handle on swapped blocks deletion; a subsequent write through that handle is detected and preserved.
        using (Context f = new()) {
            string target = f.Path("config/crash-open-writer.json");
            f.Text("config/crash-open-writer.json", "baseline-A");
            string beforeDigest = Digest(target);
            string stage = f.StagePath();
            string incoming = System.IO.Path.Combine(stage, "incoming.json");
            File.WriteAllText(incoming, "incoming-C");
            string afterDigest = Digest(incoming);

            string txDir = System.IO.Path.Combine(f.Game, "PCL", "PackUpdateBackups", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(txDir);
            string backup = System.IO.Path.Combine(txDir, "0.bak");
            string conflictBackup = System.IO.Path.Combine(txDir, "0.conflict.bak");
            string swapped = target + ".pcl-swap-" + Guid.NewGuid().ToString("N");
            File.Copy(target, backup, overwrite: true);
            File.Copy(target, swapped, overwrite: true);
            File.WriteAllText(target, "incoming-C");
            string logFile = System.IO.Path.Combine(txDir, "transaction.json");
            JObject log = new(
                new JProperty("complete", false),
                new JProperty("gameRoot", System.IO.Path.GetFullPath(f.Game)),
                new JProperty("files", new JArray(new JObject(
                    new JProperty("target", target),
                    new JProperty("backup", backup),
                    new JProperty("before", beforeDigest),
                    new JProperty("after", afterDigest),
                    new JProperty("swapped", swapped),
                    new JProperty("conflictBackup", conflictBackup)))));
            File.WriteAllText(logFile, log.ToString());

            FileShare writerShare = OperatingSystem.IsWindows() ? FileShare.ReadWrite : FileShare.None;
            using (FileStream openWriter = new(swapped, FileMode.Open, FileAccess.ReadWrite, writerShare)) {
                Throws<IOException>(() => f.Engine.Recover(f.Game, f.Game));
                Require(File.Exists(swapped), "Locked swapped file was deleted while a writer still held a writable handle.");
                Require(f.Engine.Pending(f.Game).Count == 1, "Transaction was falsely marked complete while swapped remained locked.");
                byte[] lateBytes = Encoding.UTF8.GetBytes("late-write-through-open-handle");
                openWriter.SetLength(0);
                openWriter.Write(lateBytes, 0, lateBytes.Length);
                openWriter.Flush();
            }

            Throws<IOException>(() => f.Engine.Recover(f.Game, f.Game));
            Require(File.Exists(conflictBackup) && File.ReadAllText(conflictBackup) == "late-write-through-open-handle",
                "Late write flushed through an open writer handle on swapped was not preserved.");
            Require(File.ReadAllText(target) == "incoming-C", "Recover overwrote destination when swapped contained a late concurrent write.");
        }
    }

    private static void ManualModpackSourcePreserved() {
        string root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "pcllf-modpack-preserve-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            string mcDir = System.IO.Path.Combine(root, "mc") + System.IO.Path.DirectorySeparatorChar;
            Directory.CreateDirectory(mcDir);
            string launcherTargetDir = System.IO.Path.Combine(root, "launcher-out") + System.IO.Path.DirectorySeparatorChar;
            Directory.CreateDirectory(launcherTargetDir);

            byte[] cfManifestZip(string name) => Jar(("manifest.json", new JObject {
                ["minecraft"] = new JObject { ["version"] = "1.21.1", ["modLoaders"] = new JArray() },
                ["name"] = name,
                ["overrides"] = "",
                ["files"] = new JArray()
            }.ToString()));

            string userZip = System.IO.Path.Combine(root, "modpack.zip");
            File.WriteAllBytes(userZip, cfManifestZip("ManualZip"));

            string userMrpack = System.IO.Path.Combine(root, "modpack.mrpack");
            File.WriteAllBytes(userMrpack, Jar(("modrinth.index.json", new JObject {
                ["formatVersion"] = 1,
                ["game"] = "minecraft",
                ["versionId"] = "1.0.0",
                ["name"] = "ManualMrpack",
                ["dependencies"] = new JObject { ["minecraft"] = "1.21.1" },
                ["files"] = new JArray()
            }.ToString())));

            string launcherZip = System.IO.Path.Combine(root, "launcher-pack.zip");
            byte[] innerModpackBytes = cfManifestZip("LauncherInnerZip");
            using (ZipArchive outer = ZipFile.Open(launcherZip, ZipArchiveMode.Create)) {
                using Stream entry = outer.CreateEntry("modpack.zip").Open();
                entry.Write(innerModpackBytes, 0, innerModpackBytes.Length);
            }

            Queue<Action> scheduled = new();
            List<string> recordedFiles = new();
            List<string> sentinelFiles = new();
            string? selectedPackFile = null;
            int tempCounter = 0;

            var session = new LauncherSession();
            var host = new ModpackInstallHost<Action, object, ResourceVersionModelData, ResourceProjectModelData, InstanceCloneExportChoiceData, MinecraftOptiFineEntryData> {
                PackMode = () => false,
                BaseFolder = () => root + System.IO.Path.DirectorySeparatorChar,
                MinecraftFolder = () => mcDir,
                RequestTempFolder = () => {
                    string temp = System.IO.Path.Combine(root, "tmp-" + (++tempCounter)) + System.IO.Path.DirectorySeparatorChar;
                    Directory.CreateDirectory(temp);
                    return temp;
                },
                SelectPackFile = () => selectedPackFile,
                ConfirmDestination = () => DirectoryBinding.Capture(launcherTargetDir),
                Session = () => session,
                OfferLauncher = (_, _, _) => false,
                RunInThread = run => run(),
                Alert = (error, msg) => throw new Exception(msg, error),
                Hint = (_, _) => { },
                Message = _ => 1,
                NameValidator = _ => new ModpackNameValidator {
                    Validate = name => string.IsNullOrWhiteSpace(name) ? "empty" : "",
                    Prompt = () => "PromptedPack"
                },
                WriteIni = (_, _, _) => { },
                ClearIniCache = _ => { },
                ReadIsolation = (_, _) => null,
                GameFolder = (versionFolder, _, _) => versionFolder,
                SaveModrinthIsolation = (_, _, _) => { },
                InstallGame = (_, versionFolder, _, _) => new List<Action> { () => Directory.CreateDirectory(versionFolder) },
                PlanModrinthGame = (instanceName, versionFolder, _, _) => {
                    Action prepare = null!;
                    prepare = () => OrdinaryInstallCleanupProof.WriteMarker(prepare, versionFolder);
                    OrdinaryInstallCleanupProof.RegisterExclusive(prepare, versionFolder, instanceName);
                    Action finish = () => {
                        string ignore = System.IO.Path.Combine(versionFolder, ".pclignore");
                        if (File.Exists(ignore)) File.Delete(ignore);
                    };
                    return new MinecraftInstallPlan<Action>(prepare, new List<Action>(), finish);
                },
                TextIntTask = (_, run, _) => () => run(new ModpackInstallTask<string, int> {
                    Input = () => "", Output = _ => { }, Cancellation = () => CancellationToken.None,
                    ProgressProvider = _ => new ProgressProvider(), Progress = () => 0, SetProgress = _ => { }, Cancel = () => { }
                }),
                TextTextTask = (_, run, _) => () => run(new ModpackInstallTask<string, string> {
                    Input = () => "", Output = _ => { }, Cancellation = () => CancellationToken.None,
                    ProgressProvider = _ => new ProgressProvider(), Progress = () => 0, SetProgress = _ => { }, Cancel = () => { }
                }),
                TextCombo = (_, children, _) => () => { foreach (Action child in children) child(); },
                IntCombo = (_, children, _) => () => { foreach (Action child in children) child(); },
                Weight = _ => 1.0,
                TaskbarNames = () => Array.Empty<string>(),
                AttachInstallState = _ => { },
                RegisterInstaller = (_, _) => { },
                Start = (loader, _) => scheduled.Enqueue(loader),
                RecordInstalled = (file, versionFolder, _, _) => {
                    recordedFiles.Add(file);
                    Directory.CreateDirectory(versionFolder);
                    string sentinel = System.IO.Path.Combine(versionFolder, "原始整合包.zip");
                    File.WriteAllText(sentinel, "sentinel");
                    sentinelFiles.Add(sentinel);
                },
            };
            var engine = new ModpackInstallEngine<Action, object, ResourceVersionModelData, ResourceProjectModelData, InstanceCloneExportChoiceData, MinecraftOptiFineEntryData>(host);

            void DrainScheduled() {
                while (scheduled.Count > 0) scheduled.Dequeue()();
            }

            // 1. Normal manual import path (ModpackInstall() -> ModpackInstall(file) with default arguments) must preserve user-selected modpack.zip.
            selectedPackFile = userZip;
            engine.ModpackInstall();
            DrainScheduled();
            Require(recordedFiles.Any(file => string.Equals(file, userZip, StringComparison.OrdinalIgnoreCase)), "CurseForge ModpackInstall did not run through finalization.");
            Require(sentinelFiles.Count == 1 && !File.Exists(sentinelFiles[0]), "DeleteOriginalPacks did not execute during CurseForge ModpackInstall.");
            Require(File.Exists(userZip), "Manual ModpackInstall deleted user-selected modpack.zip.");

            // 2. Normal manual import path must also preserve user-selected modpack.mrpack (default deleteExtractedModpack: false).
            if (OperatingSystem.IsWindows()) {
                selectedPackFile = userMrpack;
                engine.ModpackInstall();
                DrainScheduled();
                Require(recordedFiles.Any(file => string.Equals(file, userMrpack, StringComparison.OrdinalIgnoreCase)), "Modrinth ModpackInstall did not run through finalization.");
                Require(sentinelFiles.Count == 2 && !File.Exists(sentinelFiles[1]), "DeleteOriginalPacks did not execute during Modrinth ModpackInstall.");
                Require(File.Exists(userMrpack), "Manual ModpackInstall deleted user-selected modpack.mrpack.");
            }

            // 3. Launcher-pack import extracts an inner modpack.zip and forwards deleteExtractedModpack: true, cleaning up the extracted inner archive while preserving the outer zip.
            engine.ModpackInstall(launcherZip);
            DrainScheduled();
            string extractedInner = System.IO.Path.Combine(launcherTargetDir, "modpack.zip");
            Require(recordedFiles.Any(file => string.Equals(System.IO.Path.GetFullPath(file), System.IO.Path.GetFullPath(extractedInner), StringComparison.OrdinalIgnoreCase)),
                "InstallPackLauncherPack did not invoke ModpackInstall on the extracted inner modpack.zip.");
            Require(!File.Exists(extractedInner), "Launcher-extracted inner modpack.zip was not cleaned up by InstallPackLauncherPack.");
            Require(File.Exists(launcherZip), "InstallPackLauncherPack deleted the user-selected outer launcher archive.");
            Require(session.TakeInstallation(ShellKind.Modern) is { Operation: InstallationOperation.AddFolder } result &&
                Path.TrimEndingDirectorySeparator(result.Path) == Path.Combine(launcherTargetDir, ".minecraft") &&
                session.TakeInstallation(ShellKind.Modern) == null,
                "An embedded pack did not report its pinned root exactly once.");

            string client = Path.Combine(root, "client.zip");
            File.WriteAllBytes(client, Jar(("pack/versions/example/example.json", """{"id":"example"}""")));
            var target = Directory.CreateDirectory(Path.Combine(root, "import"));
            host.ConfirmDestination = () => DirectoryBinding.Capture(target.FullName);
            engine.ModpackInstall(client);
            Directory.Move(target.FullName, target.FullName + "-retained");
            Directory.CreateDirectory(target.FullName);
            File.WriteAllText(Path.Combine(target.FullName, "keep"), "external");
            Throws<IOException>(DrainScheduled);
            Require(File.ReadAllText(Path.Combine(target.FullName, "keep")) == "external" &&
                session.TakeInstallation(ShellKind.Modern) is null, "A stale folder decision published a new game root.");
            target = Directory.CreateDirectory(Path.Combine(root, "approved"));
            string changed = Path.Combine(root, "changed.zip");
            File.Copy(client, changed);
            engine.ModpackInstall(changed);
            File.AppendAllText(changed, "changed after approval");
            Throws<IOException>(DrainScheduled);
            Require(!Directory.EnumerateFileSystemEntries(target.FullName).Any() && File.Exists(changed) &&
                session.TakeInstallation(ShellKind.Modern) == null, "A changed archive wrote into the approved folder.");
            engine.ModpackInstall(client);
            DrainScheduled();
            Require(session.TakeInstallation(ShellKind.Modern) is { Operation: InstallationOperation.ImportFolder } imported &&
                Path.TrimEndingDirectorySeparator(imported.Path) == Path.Combine(target.FullName, "pack") &&
                File.Exists(Path.Combine(imported.Path, "versions", "example", "example.json")) &&
                session.TakeInstallation(ShellKind.Modern) == null, "A plain ZIP did not publish exactly one validated game root.");
        } finally {
            try { Directory.Delete(root, true); } catch { }
        }
    }
    private static void DisabledEnableChoice() {
        foreach (bool occupied in new[] { false, true }) {
            using Context f = new();
            Spec old = new("mods/old.jar", Fabric("example", "1"), "project");
            Spec next = old with { Relative = "mods/new.jar", Bytes = Fabric("example", "2") };
            var baseline = f.Package([old]); f.Install(old);
            File.Move(f.Path(old.Relative), f.Path(old.Relative + ".disabled"));
            if (occupied) f.Install(next with { Bytes = Fabric("foreign", "personal") });
            Plan plan = f.Plan(baseline, f.Package([next])); f.Stage(plan);
            Change change = Incoming(plan, next.Relative);
            Require(change.ApplyAuthor && change.KeepDisabled, "Disabled author version should update with disabled selected by default.");
            change.KeepDisabled = false;
            if (occupied) {
                Throws<IOException>(() => f.Commit(plan));
                Require(File.Exists(f.Path(old.Relative + ".disabled")), "Rejected enable removed the previous disabled version.");
            } else {
                f.Commit(plan); f.Has(next); f.Absent(old.Relative + ".disabled"); f.Absent(next.Relative + ".disabled");
                Require(f.Engine.ReadManifest(f.Game)!["files"]![next.Relative]!["state"]!.ToString() == "installed", "Explicit enable did not record the actual enabled state.");
            }
        }
    }
    private static void ConvergedAuthorContent() {
        using Context f = new();
        Spec old = new("mods/same.jar", Fabric("same", "1"), "project");
        Spec incoming = old with { Bytes = Fabric("same", "2") };
        var baseline = f.Package([old]); f.Install(incoming);
        Plan plan = f.Plan(baseline, f.Package([incoming])); f.Stage(plan);
        Require(!plan.Changes.Any(change => change.Relative == incoming.Relative), "Tracked local bytes already matching N were called a conflict or unnecessarily rewritten.");
        f.Commit(plan); f.Has(incoming);
        Require(f.Engine.ReadManifest(f.Game)!["files"]![incoming.Relative]!["state"]!.ToString() == "installed", "Converged content was not recorded as the author version.");
    }
    private static void LegacyVersionLinks() {
        using Context f = new();
        Spec mod = new("mods/legacy.jar", Fabric("legacy", "1"), "oldproject");
        foreach (string segment in new[] { "1.1.1+1.17", "1.1.1%2B1.17", "OldId123" }) {
            f.Package([mod]);
            using (ZipArchive zip = ZipFile.Open(f.LastArchive!, ZipArchiveMode.Update)) {
                ZipArchiveEntry entry = zip.GetEntry("modrinth.index.json")!;
                JObject json;
                using (StreamReader input = new(entry.Open())) json = JObject.Parse(input.ReadToEnd());
                json["files"]![0]!["downloads"] = new JArray("https://cdn.modrinth.com/data/oldproject/versions/" + segment + "/legacy.jar");
                entry.Delete();
                using StreamWriter output = new(zip.CreateEntry("modrinth.index.json").Open()); output.Write(json.ToString());
            }
            var declared = f.Engine.ReadPackage(f.LastArchive!, f.StagePath(), CancellationToken.None).Files[mod.Relative];
            Require(declared.Identity == "modrinth:oldproject", "A historical version-name URL lost its independent project identity.");
            Require(declared.FileIdentity == (segment == "OldId123" ? "modrinth:OldId123" : null), "A version-name URL fabricated an exact platform file identity.");
        }
    }
    private static void SharedDependencies() {
        using Context f = new();
        Spec ae2 = new("mods/appliedenergistics2-19.2.17.jar", Neo("ae2", "19.2.17"), "ae2project");
        Spec flux = new("mods/AppliedFlux-1.21-1.5-neoforge.jar", Neo("appliedflux", "1.5"), "fluxproject");
        Spec decay = new("mods/accelerated-decay-neoforge-21.0.0.jar", Neo("accelerated_decay", "21.0.0"), "decayproject");
        var original = f.Package([ae2, flux, decay], ModLoaders.NeoForge, "21.1.264", "1.21.1"); f.Install(ae2, flux, decay);
        Spec newAe2 = ae2 with { Relative = "mods/appliedenergistics2-19.2.18.jar", Bytes = Neo("ae2", "19.2.18") };
        Spec newFlux = flux with { Relative = "mods/AppliedFlux-1.21-1.7-neoforge.jar", Bytes = Neo("appliedflux", "1.7") };
        var incoming = f.Package([newAe2, newFlux, decay], ModLoaders.NeoForge, "21.1.264", "1.21.1");
        Plan plan = f.Plan(original, incoming); f.Stage(plan);
        foreach (string path in new[] { newAe2.Relative, newFlux.Relative }) {
            Change change = Incoming(plan, path);
            Require(!change.Conflict && change.ApplyAuthor, "Shared minecraft/neoforge dependency was treated as a mod collision: " + change.Reason);
        }
        Require(!plan.Changes.Any(c => c.Relative == decay.Relative && c.Ownership == PackUpdateOwnership.PersonalAdded), "An unchanged author jar was described as a personal addition.");
        var graph = f.Engine.CheckDependencies(plan);
        Require(!graph.HasErrors && graph.HasUnknown && graph.Warnings.Any(text => text.Contains("javafml")), "NeoForge language-loader uncertainty must be explicit, not a duplicate-mod error or assumed compatibility.");
        Throws<IOException>(() => f.Commit(plan));
        f.Has(ae2); f.Has(flux); f.Has(decay); f.Absent(newAe2.Relative); f.Absent(newFlux.Relative);
        plan.AllowUnverifiedDependencies = true;
        f.Commit(plan);
        f.Has(newAe2); f.Has(newFlux); f.Has(decay); f.Absent(ae2.Relative); f.Absent(flux.Relative);
        Require(Directory.GetFiles(f.Path("mods"), "*.jar").Length == 3, "Upgrade left duplicate old versions.");
    }

    private static void PureRename() {
        foreach (string algorithm in new[] { "sha1", "md5", "sha256", "sha512" }) {
            using Context f = new();
            Spec old = new("mods/lithium-fabric-0.21.4+mc1.21.11.jar", Fabric("lithium", "0.21.4"), "lithiumproject");
            Spec next = old with { Relative = "mods/lithium-fabric-0.24.2+mc26.1.2.jar", Bytes = Fabric("lithium", "0.24.2") };
            var original = f.Package([old]); f.Install(old);
            original.Files[old.Relative].Hash = Digest(f.Path(old.Relative), algorithm);
            string renamed = "mods/[锂] lithium-fabric-0.21.4+mc1.21.11.jar";
            File.Move(f.Path(old.Relative), f.Path(renamed));
            Require(!File.Exists(f.Path(old.Relative)), "The pure-rename fixture accidentally contains two old jars.");
            var incoming = f.Package([next], minecraft: "26.1.2");
            Plan plan = f.Plan(original, incoming); f.Stage(plan);
            Change update = Incoming(plan, next.Relative);
            Require(update.LocalRelative == renamed && update.BaselineRelative == old.Relative, "The author origin was not linked to the actual renamed file using " + algorithm + ".");
            Require(!update.Conflict && update.ApplyAuthor, "A byte-identical pure rename was treated as a player version replacement.");
            f.Commit(plan); f.Has(next); f.Absent(old.Relative); f.Absent(renamed);
        }
    }

    private static void ModifiedVersionAndChoice() {
        foreach (bool useAuthor in new[] { false, true }) {
            using Context f = new();
            Spec old = new("mods/lithium-old.jar", Fabric("lithium", "1.0"), "lithiumproject");
            Spec personal = old with { Bytes = Fabric("lithium", "player-1.1") };
            Spec next = old with { Relative = "mods/lithium-new.jar", Bytes = Fabric("lithium", "2.0") };
            var original = f.Package([old]); f.Install(personal);
            var package = f.Package([next]); Plan plan = f.Plan(original, package); f.Stage(plan);
            Change change = Incoming(plan, next.Relative);
            Require(change.PersonalCompatible && !change.Conflict && change.CanChoose, "A usable personal modification must be retained with an independent author-version choice.");
            Require(!change.ApplyAuthor, "Personal replacement was not preserved by default.");
            if (useAuthor) change.Choice = PackUpdateChoice.UseAuthor;
            f.Commit(plan);
            JObject manifest = f.Engine.ReadManifest(f.Game) ?? throw new Exception("Committed author record missing.");
            Require(manifest["files"]?[next.Relative]?["hash"]?.ToString() == package.Files[next.Relative].Hash, "Expected author content was replaced with a player's local hash.");
            if (useAuthor) { f.Has(next); f.Absent(old.Relative); }
            else {
                f.Has(personal); f.Absent(next.Relative);
                Spec third = next with { Relative = "mods/lithium-third.jar", Bytes = Fabric("lithium", "3.0") };
                Plan repeated = f.Engine.Plan(f.Game, manifest, f.Package([third])); f.Stage(repeated);
                Require(Incoming(repeated, third.Relative).PersonalCompatible && !Incoming(repeated, third.Relative).ApplyAuthor, "The second update forgot a usable retained personal replacement.");
                f.Commit(repeated); f.Has(personal); f.Absent(third.Relative);
            }
        }
    }

    private static void PersonalAdditions() {
        using Context f = new();
        Spec stable = new("mods/stable.jar", Fabric("stable", "1.0"), "stableproject");
        Spec added = new("mods/player-extra.jar", Fabric("player_extra", "1.0"));
        var old = f.Package([stable]); f.Install(stable, added); f.Text("config/generated.toml", "runtime = true");
        Plan plan = f.Plan(old, f.Package([stable])); f.Stage(plan);
        Change row = plan.Changes.Single(c => c.Relative == added.Relative || c.LocalRelative == added.Relative);
        Require(row.Ownership == PackUpdateOwnership.PersonalAdded && row.DisplayOnly && !row.ApplyAuthor, "Player addition must have a retained display row, not a delete operation.");
        Require(!plan.Changes.Any(c => c.Relative == stable.Relative && c.Ownership == PackUpdateOwnership.PersonalAdded), "An unchanged author jar was called personal.");
        f.Commit(plan); f.Has(added); f.Has(stable);
        JObject manifest = f.Engine.ReadManifest(f.Game)!;
        Require(manifest["files"]?[added.Relative] is null && manifest["files"]?["config/generated.toml"] is null, "Local additions or generated configuration became author-owned.");
        Plan repeated = f.Engine.Plan(f.Game, manifest, f.Package([stable])); f.Stage(repeated); f.Commit(repeated);
        f.Has(added);
        Require(f.Engine.ReadManifest(f.Game)!["files"]?[added.Relative] is null, "Second update promoted a personal addition into the author baseline.");
    }

    private static void DisabledAndDeleted() {
        foreach (bool disabled in new[] { false, true }) {
            using Context f = new();
            Spec old = new("mods/example-old.jar", Fabric("example", "1.0"), "exampleproject");
            Spec next = old with { Relative = "mods/example-new.jar", Bytes = Fabric("example", "2.0") };
            var original = f.Package([old]); f.Install(old);
            if (disabled) File.Move(f.Path(old.Relative), f.Path(old.Relative + ".disabled")); else File.Delete(f.Path(old.Relative));
            Plan plan = f.Plan(original, f.Package([next])); f.Stage(plan);
            Change update = Incoming(plan, next.Relative);
            Require(disabled ? !update.Conflict && update.ApplyAuthor && update.KeepDisabled : update.Conflict && !update.ApplyAuthor,
                "Disabled author content must update without enabling; personal deletion must stay respected.");
            Require(update.Ownership == (disabled ? PackUpdateOwnership.Disabled : PackUpdateOwnership.Deleted), "Disabled/deleted states were conflated with a normal rename.");
            f.Commit(plan); f.Absent(old.Relative); f.Absent(next.Relative);
            if (disabled) {
                Require(!File.Exists(f.Path(old.Relative + ".disabled")) && File.ReadAllBytes(f.Path(next.Relative + ".disabled")).SequenceEqual(next.Bytes), "Disabled author content was not updated to the newer bytes.");
            }
        }
    }

    private static void AmbiguousCopies() {
        foreach (bool originalStillPresent in new[] { false, true }) {
            using Context f = new();
            Spec old = new("mods/example-old.jar", Fabric("example", "1.0"), "exampleproject");
            Spec next = old with { Relative = "mods/example-new.jar", Bytes = Fabric("example", "2.0") };
            var original = f.Package([old]); f.Install(old);
            string copy = "mods/copy-of-example.jar"; File.Copy(f.Path(old.Relative), f.Path(copy));
            if (!originalStillPresent) File.Move(f.Path(old.Relative), f.Path("mods/[renamed] example.jar"));
            Plan plan = f.Plan(original, f.Package([next])); f.Stage(plan);
            Change update = Incoming(plan, next.Relative);
            Require(update.Conflict && !update.AllowAuthor && !update.ApplyAuthor, "Multiple matching copies must not choose or delete a candidate automatically.");
            Require(plan.Changes.Any(c => c.Ownership == PackUpdateOwnership.Ambiguous), "Duplicate copies were not explicitly reported as ambiguous.");
            f.WriteManifest(Manifest(original));
            byte[] manifestBefore = File.ReadAllBytes(f.ManifestPath);
            var bytesBefore = Directory.GetFiles(f.Path("mods"), "*.jar").ToDictionary(path => path, File.ReadAllBytes);
            Require(f.Engine.CheckDependencies(plan).HasErrors, "Real duplicate active copies were reduced to unknown-only metadata.");
            plan.AllowUnverifiedDependencies = true;
            Throws<IOException>(() => f.Commit(plan));
            Require(File.ReadAllBytes(f.ManifestPath).SequenceEqual(manifestBefore), "Rejecting duplicate active copies changed the author manifest.");
            foreach (var before in bytesBefore) Require(File.ReadAllBytes(before.Key).SequenceEqual(before.Value), "Rejecting duplicate active copies changed local bytes: " + before.Key);
            f.Absent(next.Relative);
            Require(Directory.GetFiles(f.Path("mods"), "*.jar").Length == 2, "An ambiguous hash match deleted one of the user's copies.");
        }
    }

    private static void AuthorRemoval() {
        foreach (bool modified in new[] { false, true }) {
            using Context f = new();
            Spec old = new("mods/removed.jar", Fabric("removed", "1.0"), "removedproject");
            var original = f.Package([old]); Spec local = modified ? old with { Bytes = Fabric("removed", "personal") } : old;
            f.Install(local); Plan plan = f.Plan(original, f.Package([])); f.Stage(plan); f.Commit(plan);
            if (modified) f.Has(local); else f.Absent(old.Relative);
        }
    }

    private static void SharedAuthorHash() {
        using Context f = new();
        byte[] identical = Fabric("shared_content", "1.0");
        Spec oldA = new("mods/old-a.jar", identical, "projectA");
        Spec oldB = new("mods/old-b.jar", identical, "projectB");
        Spec nextA = oldA with { Relative = "mods/new-a.jar", Bytes = Fabric("module_a", "2.0") };
        Spec nextB = oldB with { Relative = "mods/new-b.jar", Bytes = Fabric("module_b", "2.0") };
        var original = f.Package([oldA, oldB]); f.Install(oldA, oldB);
        File.Delete(f.Path(oldA.Relative));
        Plan plan = f.Plan(original, f.Package([nextA, nextB])); f.Stage(plan);
        Require(plan.Changes.Count(c => c.LocalRelative == oldB.Relative) <= 1, "One physical file was assigned to two distinct old author declarations.");
        foreach (Spec next in new[] { nextA, nextB }) {
            Change change = Incoming(plan, next.Relative);
            Require(change.Ownership == PackUpdateOwnership.Ambiguous && change.Conflict && !change.AllowAuthor && !change.ApplyAuthor, "A shared old author hash selected a physical file automatically.");
            change.Choice = PackUpdateChoice.UseAuthor;
            Throws<IOException>(() => f.Engine.ValidateChoices(plan));
            change.Choice = PackUpdateChoice.PreservePersonal;
        }
        f.Commit(plan); f.Has(oldB); f.Absent(oldA.Relative); f.Absent(nextA.Relative); f.Absent(nextB.Relative);
    }

    private static void AmbiguousDisabledVariants() {
        using Context f = new();
        Spec old = new("mods/example-old.jar", Fabric("example", "1.0"), "exampleproject");
        Spec next = old with { Relative = "mods/example-new.jar", Bytes = Fabric("example", "2.0") };
        var original = f.Package([old]);
        Spec disabled = new(old.Relative + ".disabled", Fabric("example", "player-disabled"));
        Spec oldVariant = new(old.Relative + ".old", Fabric("example", "player-old"));
        f.Install(disabled, oldVariant);
        Plan plan = f.Plan(original, f.Package([next])); f.Stage(plan);
        Change change = Incoming(plan, next.Relative);
        Require(change.Ownership == PackUpdateOwnership.Ambiguous && change.Conflict && !change.AllowAuthor && !change.ApplyAuthor, "Two independently modified disabled variants were collapsed to the first suffix.");
        Require(change.Candidates.Contains(disabled.Relative) && change.Candidates.Contains(oldVariant.Relative), "The preview omitted a disabled ambiguity candidate.");
        change.Choice = PackUpdateChoice.UseAuthor; Throws<IOException>(() => f.Engine.ValidateChoices(plan));
        change.Choice = PackUpdateChoice.PreservePersonal; f.Commit(plan);
        f.Has(disabled); f.Has(oldVariant); f.Absent(old.Relative); f.Absent(next.Relative); f.Absent(next.Relative + ".disabled");
    }

    private static void UpgradeDisabledSelection() {
        using Context f = new();
        Spec old = new("mods/example-old.jar", Fabric("example", "1.0"), "exampleproject");
        Spec next = old with { Relative = "mods/example-new.jar", Bytes = Fabric("example", "2.0") };
        var original = f.Package([old]); f.Install(old);
        File.Move(f.Path(old.Relative), f.Path(old.Relative + ".disabled"));
        Plan plan = f.Plan(original, f.Package([next])); f.Stage(plan);
        Change change = Incoming(plan, next.Relative);
        Require(change.Ownership == PackUpdateOwnership.Disabled && change.AllowAuthor && change.ApplyAuthor && change.KeepDisabled, "The disabled author file did not default to updating while keeping its disabled state.");
        change.Choice = PackUpdateChoice.UseAuthor; f.Commit(plan);
        f.Has(next with { Relative = next.Relative + ".disabled" });
        f.Absent(old.Relative); f.Absent(old.Relative + ".disabled"); f.Absent(next.Relative);
        JObject manifest = f.Engine.ReadManifest(f.Game)!;
        Require(manifest["files"]?[next.Relative]?["state"]?.ToString() == "disabled" &&
            manifest["files"]?[next.Relative]?["local"]?["relative"]?.ToString() == next.Relative + ".disabled", "The author record lost the disabled destination after choosing the author's new bytes.");
    }

    private static void PersonalModAndAliasCollisions() {
        foreach (int kind in new[] { 0, 1, 2 }) {
            using Context f = new();
            string playerId = kind == 1 ? "personal_provider" : "shared_id";
            string authorId = kind == 2 ? "author_provider" : "shared_id";
            Spec extra = new("mods/personal-extra.jar", kind == 1 ? FabricAlias(playerId, "1.0", "shared_id") : Fabric(playerId, "1.0"));
            Spec incoming = new("mods/author-new.jar", kind == 2 ? FabricAlias(authorId, "2.0", "shared_id") : Fabric(authorId, "2.0"), "authorproject");
            var empty = f.Package([]); f.Install(extra);
            Plan plan = f.Plan(empty, f.Package([incoming])); f.Stage(plan);
            Change change = Incoming(plan, incoming.Relative);
            if (kind == 0) {
                Require(!change.Conflict && change.ApplyAuthor && change.LocalRelative == extra.Relative && change.Before is not null &&
                    change.CanChoose && plan.Changes.Count == 1 && change.Operation == PackUpdateOperation.AuthorChange,
                    "A uniquely matched local mod and new author version must be one selectable upgrade, not addition plus disabling.");
                f.Commit(plan); f.Has(incoming); f.Absent(extra.Relative); f.Absent(extra.Relative + ".disabled");
            } else {
                Require(!plan.Changes.Any(c => c.ApplyAuthor && c.LocalRelative == extra.Relative), "An unconfirmed alias provider was automatically disabled.");
                Require(!change.Conflict && change.ApplyAuthor, "A valid provided alias was flattened into a hard duplicate-own-ID conflict.");
                var graph = f.Engine.CheckDependencies(plan);
                Require(!graph.HasErrors && !graph.HasUnknown, "A satisfiable Fabric alias choice still required manual confirmation.");
                f.Commit(plan); f.Has(extra); f.Has(incoming);
            }
            JObject manifest = f.Engine.ReadManifest(f.Game)!;
            Require(manifest["files"]?[extra.Relative] is null, "A preserved personal addition became an author-owned file.");
            Require(manifest["files"]?[incoming.Relative]?["state"]?.ToString() == "installed", "The author record did not describe the actual installed curated file.");
        }
    }

    private static void LoaderContextTransition() {
        foreach (bool neoOldMetadata in new[] { false, true }) {
            using Context f = new();
            Spec old = new("mods/override-old.jar", Forge("same_mod", "1.0", neoOldMetadata ? "neoforge" : "forge"));
            Spec next = new("mods/override-new.jar", Neo("same_mod", "2.0"));
            var original = f.Package([old], neoOldMetadata ? ModLoaders.NeoForge : ModLoaders.Forge, neoOldMetadata ? "20.4.237" : "47.4.0", neoOldMetadata ? "1.20.4" : "1.20.1");
            f.Install(old);
            var package = f.Package([next], ModLoaders.NeoForge, "21.1.264", "1.21.1");
            Require(original.Files[old.Relative].Identity is null && package.Files[next.Relative].Identity is null, "The loader-transition fixture accidentally acquired a platform project identity.");
            Plan plan = f.Plan(original, package); f.Stage(plan);
            Change change = Incoming(plan, next.Relative);
            Require(change.BaselineRelative == old.Relative && change.LocalRelative == old.Relative && !change.Conflict && change.ApplyAuthor, "A proven old author override was not associated using the old loader context.");
            Require(!plan.Changes.Any(c => c.BaselineRelative == old.Relative && c.Incoming is null && !c.DisplayOnly), "Loader transition split the related upgrade into a separate removal and addition.");
            var graph = f.Engine.CheckDependencies(plan);
            Require(!graph.HasErrors && graph.HasUnknown && graph.Warnings.Any(text => text.Contains("javafml")), "NeoForge language-loader uncertainty must be explicit after correctly associating old and new metadata contexts.");
            Throws<IOException>(() => f.Commit(plan)); f.Has(old); f.Absent(next.Relative);
            plan.AllowUnverifiedDependencies = true;
            f.Commit(plan); f.Has(next); f.Absent(old.Relative);
        }
    }

    private static void AmbiguousProjectVersions() {
        foreach (bool multipleOld in new[] { false, true }) {
            using Context f = new();
            Spec oldA = new("mods/old-a.jar", Fabric("old_module_a", "1.0"), "multiproject");
            Spec oldB = new("mods/old-b.jar", Fabric("old_module_b", "1.0"), "multiproject");
            Spec nextA = new("mods/new-a.jar", Fabric("new_module_a", "2.0"), "multiproject");
            Spec nextB = new("mods/new-b.jar", Fabric("new_module_b", "2.0"), "multiproject");
            Spec[] old = multipleOld ? [oldA, oldB] : [oldA];
            Spec[] incoming = multipleOld ? [nextA] : [nextA, nextB];
            var original = f.Package(old); f.Install(old);
            Plan plan = f.Plan(original, f.Package(incoming)); f.Stage(plan);
            Require(plan.Changes.Any(c => c.Ownership == PackUpdateOwnership.Ambiguous), "Multiple files from one project were not reported as ambiguous.");
            Require(plan.Changes.Where(c => c.Incoming is not null).All(c => c.Conflict && !c.AllowAuthor && !c.ApplyAuthor), "A new candidate escaped the ambiguous project association and became an automatic addition.");
            Require(!plan.Changes.Any(c => c.Incoming is null && !c.DisplayOnly && c.ApplyAuthor), "An ambiguous old project candidate became an automatic deletion.");
            foreach (Spec item in incoming) {
                Change change = Incoming(plan, item.Relative); change.Choice = PackUpdateChoice.UseAuthor;
                Throws<IOException>(() => f.Engine.ValidateChoices(plan)); change.Choice = PackUpdateChoice.PreservePersonal;
            }
            f.Commit(plan); foreach (Spec item in old) f.Has(item); foreach (Spec item in incoming) f.Absent(item.Relative);
        }
    }

    private static void OptionalSelections() {
        using Context f = new();
        Spec optional = new("mods/optional-old.jar", Fabric("optional", "1.0"), "optionalproject", true);
        var original = f.Package([optional]);
        string archive = f.LastArchive!;
        f.Engine.RecordInstalled(archive, f.Game);
        JObject baseline = f.Engine.ReadManifest(f.Game)!;
        Require(baseline["files"]?[optional.Relative]?["hash"]?.ToString() == original.Files[optional.Relative].Hash, "Recording dropped a declared but unselected optional file.");
        for (int version = 2; version <= 3; version++) {
            Spec next = optional with { Relative = "mods/optional-" + version + ".jar", Bytes = Fabric("optional", version + ".0") };
            Plan plan = f.Engine.Plan(f.Game, baseline, f.Package([next])); f.Stage(plan);
            Require(!Incoming(plan, next.Relative).ApplyAuthor, "An unselected optional component became enabled during an update.");
            f.Commit(plan); f.Absent(next.Relative); baseline = f.Engine.ReadManifest(f.Game)!;
        }
        Require(!Directory.Exists(f.Path("mods")) || !Directory.EnumerateFiles(f.Path("mods")).Any(), "Optional planning installed a file.");
    }

    private static void LegacyBaseline() {
        using Context f = new();
        Spec old = new("mods/old.jar", Fabric("example", "1.0"), "exampleproject");
        Spec next = old with { Relative = "mods/new.jar", Bytes = Fabric("example", "2.0") };
        var original = f.Package([old]); f.Install(old);
        JObject legacy = Manifest(original); legacy["schema"] = 1; legacy.Remove("complete");
        ((JObject)legacy["files"]!).Remove(old.Relative); // What the old RecordInstalled actually lost.
        bool notified = false;
        try { Plan incomplete = f.Engine.Plan(f.Game, legacy, f.Package([next])); notified = incomplete.Warnings.Count > 0; }
        catch (IOException) { notified = true; }
        Require(notified, "Incomplete schema one baseline was silently assumed to be a complete author declaration.");
        f.Has(old); f.Absent(next.Relative);
        Plan repaired = f.Engine.Plan(f.Game, Manifest(original), f.Package([next])); f.Stage(repaired); f.Commit(repaired);
        f.Has(next); f.Absent(old.Relative);
    }

    private static void RecordAuthorDeclarations() {
        using Context f = new();
        Spec missing = new("mods/missing.jar", Fabric("missing", "1.0"), "missingproject");
        Spec modified = new("mods/modified.jar", Fabric("modified", "1.0"), "modifiedproject");
        Spec disabled = new("mods/disabled.jar", Fabric("disabled", "1.0"), "disabledproject");
        Spec optional = new("mods/optional.jar", Fabric("optional", "1.0"), "optionalproject", true);
        var package = f.Package([missing, modified, disabled, optional]);
        string archive = f.LastArchive!;
        f.Install(modified with { Bytes = Fabric("modified", "player") }, disabled);
        File.Move(f.Path(disabled.Relative), f.Path(disabled.Relative + ".disabled"));
        f.Install(new Spec("mods/player.jar", Fabric("player", "1.0")));
        f.Engine.RecordInstalled(archive, f.Game);
        JObject manifest = f.Engine.ReadManifest(f.Game)!;
        Require(manifest["schema"]?.Value<int>() == 2 && manifest["complete"]?.Value<bool>() == true, "A complete package declaration was not recorded as schema two.");
        foreach (Spec item in new[] { missing, modified, disabled, optional })
            Require(manifest["files"]?[item.Relative]?["hash"]?.ToString() == package.Files[item.Relative].Hash, "Original author hash was dropped or replaced: " + item.Relative);
        Require(manifest["files"]?[missing.Relative]?["state"]?.ToString() == "missing", "Missing required author file was not distinguished from optional absence.");
        Require(manifest["files"]?[modified.Relative]?["state"]?.ToString() == "modified", "A locally replaced author file was recorded as installed author content.");
        Require(manifest["files"]?[disabled.Relative]?["state"]?.ToString() == "disabled", "Disabled state was lost in the first record.");
        Require(manifest["files"]?[optional.Relative]?["state"]?.ToString() == "optional-absent", "An unselected optional component was not recorded separately.");
        Require(manifest["files"]?["mods/player.jar"] is null, "A player's extra jar was promoted into author ownership during recording.");
    }

    private static void HashAndIdentityContracts() {
        using Context f = new();
        Spec item = new("mods/example.jar", Fabric("example", "1.0"), "exampleproject"); f.Install(item);
        var package = f.Package([item], hashAlgorithm: "sha512");
        PackFile file = package.Files[item.Relative];
        Require(file.Hash == Digest(f.Path(item.Relative), "sha512"), "A sha512-only Modrinth declaration was not retained with its algorithm.");
        Require(file.Identity == "modrinth:exampleproject" && !string.IsNullOrEmpty(file.FileIdentity) && file.FileIdentity != file.Identity, "Platform project and platform file-version identity were conflated.");
        Require(PackUpdateEngine<PackFile, Package, Change, Plan, Download>.Matches(f.Path(item.Relative), file.Hash!.ToUpperInvariant()), "Valid case-insensitive recorded hashes failed normalization.");
        Throws<IOException>(() => Digest(f.Path(item.Relative), "crc32"));
        Throws<IOException>(() => PackUpdateEngine<PackFile, Package, Change, Plan, Download>.Matches(f.Path(item.Relative), "unknown:" + new string('a', 40)));
        JObject corrupt = Manifest(package); corrupt["files"]![item.Relative]!["hash"] = "sha512:abcd"; f.WriteManifest(corrupt);
        Throws<IOException>(() => f.Engine.ReadManifest(f.Game));
        f.Has(item);
    }

    private static void UnknownMetadata() {
        using Context f = new();
        Spec extra = new("mods/unknown-player.jar", Jar(("README.txt", "no supported loader metadata")));
        Spec next = new("mods/known-author.jar", Fabric("known_author", "1.0"), "knownproject");
        var empty = f.Package([]); f.Install(extra);
        Plan plan = f.Plan(empty, f.Package([next])); f.Stage(plan);
        Require(!Incoming(plan, next.Relative).Conflict, "Unknown metadata was used as positive duplicate evidence.");
        Require(plan.Warnings.Count > 0 || plan.RuntimeWarnings.Count > 0 || plan.Changes.Any(c => c.Relative == extra.Relative && (c.Ownership == PackUpdateOwnership.Unknown || c.Reason!.Contains("无法"))), "Unknown metadata was not made visible.");
        var graph = f.Engine.CheckDependencies(plan);
        Require(graph.HasUnknown && !graph.HasErrors, "Unrecognized metadata became either a proven duplicate or an assumed compatible file.");
        Throws<IOException>(() => f.Commit(plan)); f.Has(extra); f.Absent(next.Relative);
        plan.AllowUnverifiedDependencies = true;
        f.Commit(plan); f.Has(extra); f.Has(next);
    }

    private static void DownloadFailures() {
        foreach (string failure in new[] { "download", "cancel", "hash" }) {
            using Context f = new();
            Spec old = new("mods/old.jar", Fabric("example", "1.0"), "exampleproject");
            Spec next = old with { Relative = "mods/new.jar", Bytes = Fabric("example", "2.0") };
            var original = f.Package([old]); f.Install(old); Plan plan = f.Plan(original, f.Package([next]));
            using CancellationTokenSource canceled = new();
            f.DownloadOverride = (files, token) => {
                if (failure == "download") throw new IOException("injected download failure");
                if (failure == "cancel") { canceled.Cancel(); token.ThrowIfCancellationRequested(); }
                foreach (Download file in files) { Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file.Path)!); File.WriteAllText(file.Path, "corrupted payload"); }
            };
            if (failure == "cancel") Throws<OperationCanceledException>(() => f.Engine.DownloadChanges(plan, f.StagePath(), canceled.Token));
            else Throws<IOException>(() => f.Engine.DownloadChanges(plan, f.StagePath(), canceled.Token));
            f.Has(old); f.Absent(next.Relative);
            Require(!File.Exists(f.ManifestPath), "A failed staged download wrote the author baseline.");
        }
    }

    private static void CommitRollback() {
        foreach (bool canceled in new[] { false, true }) {
            using Context f = new();
            Spec old = new("mods/old.jar", Fabric("example", "1.0"), "exampleproject");
            Spec next = old with { Relative = "mods/new.jar", Bytes = Fabric("example", "2.0") };
            var original = f.Package([old]); f.Install(old); f.WriteManifest(Manifest(original));
            byte[] baselineBefore = File.ReadAllBytes(f.ManifestPath);
            Plan plan = f.Plan(original, f.Package([next])); f.Stage(plan); f.Engine.ValidateChoices(plan);
            using CancellationTokenSource cancel = new();
            Action commit = () => f.Engine.Commit(plan, f.Game, cancel.Token, beforeApply: index => {
                if (index != 1) return;
                if (canceled) { cancel.Cancel(); cancel.Token.ThrowIfCancellationRequested(); }
                throw new IOException("injected second operation failure");
            });
            if (canceled) Throws<OperationCanceledException>(commit); else Throws<IOException>(commit);
            f.Has(old); f.Absent(next.Relative);
            Require(File.ReadAllBytes(f.ManifestPath).SequenceEqual(baselineBefore), "Rollback failed to restore the previous author record.");
            Require(!Directory.EnumerateFiles(f.Game, "*.pcl-update-*", SearchOption.AllDirectories).Any(), "Failed commit left replacement files behind.");
            Require(f.Engine.Pending(f.Game).Count == 0, "Rolled-back transaction still appears pending.");
        }
    }

    private static void StalePreview() {
        foreach (bool newAddition in new[] { false, true }) {
            using Context f = new();
            Spec old = new("mods/old.jar", Fabric("example", "1.0"), "exampleproject");
            Spec next = old with { Relative = "mods/new.jar", Bytes = Fabric("example", "2.0") };
            var original = f.Package([old]); f.Install(old);
            string renamed = "mods/[renamed] old.jar"; File.Move(f.Path(old.Relative), f.Path(renamed));
            Plan plan = f.Plan(original, f.Package([next])); f.Stage(plan); f.Engine.ValidateChoices(plan);
            if (newAddition) f.Install(new Spec("mods/newly-added-copy.jar", Fabric("example", "player")));
            else File.WriteAllBytes(f.Path(renamed), Fabric("example", "edited-after-preview"));
            string before = Digest(f.Path(renamed));
            Throws<IOException>(() => f.Engine.Commit(plan, f.Game, CancellationToken.None));
            Require(Digest(f.Path(renamed)) == before, "A stale plan overwrote a post-preview local edit.");
            f.Absent(next.Relative);
            if (newAddition) Require(File.Exists(f.Path("mods/newly-added-copy.jar")), "Stale-plan rejection deleted a newly added personal file.");
        }
    }

    private static void PersonalTargetAcrossUpdates() {
        foreach (string secondKind in new[] { "removed", "upgraded", "same-bytes" }) {
            using Context f = new();
            Spec personal = new("mods/occupied.jar", Fabric("occupied", "personal"));
            Spec firstAuthor = new(personal.Relative, Fabric("occupied", "author-1"), "occupiedproject");
            var empty = f.Package([]); f.Install(personal);
            Plan first = f.Plan(empty, f.Package([firstAuthor])); f.Stage(first);
            Change occupied = Incoming(first, firstAuthor.Relative);
            Require(occupied.Ownership == PackUpdateOwnership.PersonalAdded && !occupied.AllowAuthor && !occupied.ApplyAuthor, "An existing personal file at a new author target was automatically adopted.");
            f.Commit(first); f.Has(personal);
            JObject baseline = f.Engine.ReadManifest(f.Game)!;
            Require(baseline["files"]?[personal.Relative]?["local"]?["ownership"]?.ToString() == "personal-added", "The first update lost the personal origin of an occupied author target.");
            Spec secondAuthor = firstAuthor with { Bytes = secondKind == "same-bytes" ? personal.Bytes : Fabric("occupied", "author-2") };
            Plan second = f.Engine.Plan(f.Game, baseline, f.Package(secondKind == "removed" ? [] : [secondAuthor])); f.Stage(second);
            Change retained = second.Changes.Single(c => c.LocalRelative == personal.Relative);
            Require(retained.Ownership == PackUpdateOwnership.PersonalAdded && !retained.AllowAuthor && !retained.ApplyAuthor, "The second update converted a personal addition into an author-owned replacement or deletion.");
            retained.Choice = PackUpdateChoice.UseAuthor; Throws<IOException>(() => f.Engine.ValidateChoices(second));
            retained.Choice = PackUpdateChoice.PreservePersonal; f.Commit(second); f.Has(personal);
            JObject after = f.Engine.ReadManifest(f.Game)!;
            if (secondKind == "removed") Require(after["files"]?[personal.Relative] is null, "A removed author declaration retained ownership of a personal addition.");
            else Require(after["files"]?[personal.Relative]?["local"]?["ownership"]?.ToString() == "personal-added" && after["files"]?[personal.Relative]?["state"]?.ToString() != "installed", "Coincidentally equal bytes erased a preserved personal addition's provenance.");
        }
    }

    private static void SelectiveDownloads() {
        foreach (bool changed in new[] { false, true }) {
            using Context f = new();
            Spec stable = new("mods/stable.jar", Fabric("stable", "1.0"), "stableproject");
            Spec optional = new("mods/optional-old.jar", Fabric("optional", "1.0"), "optionalproject", true);
            Spec old = new("mods/changed-old.jar", Fabric("changed", "1.0"), "changedproject");
            var original = f.Package(changed ? [stable, optional, old] : [stable, optional]);
            string originalArchive = f.LastArchive!;
            if (changed) f.Install(stable, old); else f.Install(stable);
            f.Engine.RecordInstalled(originalArchive, f.Game);
            JObject baseline = f.Engine.ReadManifest(f.Game)!;
            Spec nextOptional = optional with { Relative = "mods/optional-new.jar", Bytes = Fabric("optional", "2.0") };
            Spec next = old with { Relative = "mods/changed-new.jar", Bytes = Fabric("changed", "2.0") };
            var package = f.Package(changed ? [stable, nextOptional, next] : [stable, nextOptional]);
            // Valid HTTPS declarations with unavailable endpoints: transport would
            // fail if an unchanged file or an unselected component were requested.
            package.Files[stable.Relative].Urls = ["https://unavailable.invalid/unchanged.jar"];
            package.Files[nextOptional.Relative].Urls = ["https://unavailable.invalid/unselected-optional.jar"];
            int transports = 0;
            f.DownloadOverride = (files, token) => {
                transports++;
                Require(changed && files.Count == 1 && files[0].Urls.SequenceEqual(package.Files[next.Relative].Urls), "Unchanged or unselected optional files reached transport.");
                token.ThrowIfCancellationRequested();
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(files[0].Path)!); File.WriteAllBytes(files[0].Path, next.Bytes);
            };
            Plan plan = f.Engine.Plan(f.Game, baseline, package); f.Stage(plan);
            Require(transports == (changed ? 1 : 0), "Selective staging did not preserve the unchanged-file download contract.");
            f.Commit(plan); f.Has(stable); f.Absent(optional.Relative); f.Absent(nextOptional.Relative);
            if (changed) { f.Has(next); f.Absent(old.Relative); }
        }
    }

    private static void IncomingAndCascadingConflicts() {
        foreach (bool alias in new[] { false, true }) {
            using Context f = new();
            Spec first = new("mods/first-new.jar", Fabric("shared_id", "1.0"), "firstproject");
            Spec second = new("mods/second-new.jar", alias ? FabricAlias("other_mod", "1.0", "shared_id") : Fabric("shared_id", "2.0"), "secondproject");
            var empty = f.Package([]); Plan plan = f.Plan(empty, f.Package([first, second])); f.Stage(plan);
            Change a = Incoming(plan, first.Relative), b = Incoming(plan, second.Relative);
            if (!alias) {
                Require(a.Conflict && b.Conflict && !a.ApplyAuthor && !b.ApplyAuthor, "Conflicting new author own IDs were not both visible as conflicts before preview.");
                a.Choice = b.Choice = PackUpdateChoice.UseAuthor; Throws<IOException>(() => f.Engine.ValidateChoices(plan));
                b.Choice = PackUpdateChoice.PreservePersonal; f.Commit(plan); f.Has(first); f.Absent(second.Relative);
            } else {
                Require(!a.Conflict && !b.Conflict && a.ApplyAuthor && b.ApplyAuthor, "Provided aliases were treated as duplicate own IDs instead of separately evaluated loader behavior.");
                var graph = f.Engine.CheckDependencies(plan);
                Require(!graph.HasErrors && !graph.HasUnknown, "Fabric can select a provider for the two new author JARs.");
                f.Commit(plan); f.Has(first); f.Has(second);
            }
        }
        using (Context f = new()) {
            Spec oldA = new("mods/a-old.jar", Fabric("a_old", "1.0"), "projectA");
            Spec oldB = new("mods/b-old.jar", Fabric("b_old", "1.0"), "projectB");
            Spec personal = new("mods/player.jar", Fabric("personal", "1.0"));
            Spec nextA = new("mods/a-new.jar", Fabric("personal", "2.0"), "projectA");
            Spec nextB = new("mods/b-new.jar", Fabric("a_old", "2.0"), "projectB");
            Spec nextC = new("mods/c-new.jar", Fabric("b_old", "2.0"), "projectC");
            var original = f.Package([oldA, oldB]); f.Install(oldA, oldB, personal);
            Plan plan = f.Plan(original, f.Package([nextA, nextB, nextC])); f.Stage(plan);
            foreach (Spec next in new[] { nextA, nextB, nextC }) {
                Change change = Incoming(plan, next.Relative);
                Require(!change.Conflict && change.AllowAuthor && change.ApplyAuthor, "A personal duplicate caused unrelated curated upgrades to be retained: " + next.Relative);
            }
            Change disabled = plan.Changes.Single(change => change.LocalRelative == personal.Relative);
            Require(disabled.Operation == PackUpdateOperation.DisablePersonal && disabled.ApplyAuthor, "Personal duplicate was not prepared for reversible disabling.");
            f.Commit(plan); f.Absent(oldA.Relative); f.Absent(oldB.Relative); f.Absent(personal.Relative);
            f.Has(nextA); f.Has(nextB); f.Has(nextC); f.Has(personal with { Relative = disabled.DestinationRelative });
        }
    }

    private static void PlanningCancellation() {
        using Context f = new();
        Spec old = new("mods/old.jar", Fabric("example", "1.0"), "exampleproject");
        Spec next = old with { Relative = "mods/new.jar", Bytes = Fabric("example", "2.0") };
        var original = f.Package([old]); var package = f.Package([next]); f.Install(old);
        using CancellationTokenSource canceled = new(); canceled.Cancel();
        Throws<OperationCanceledException>(() => f.Engine.Plan(f.Game, Manifest(original), package, canceled.Token));
        Throws<OperationCanceledException>(() => PackUpdateEngine<PackFile, Package, Change, Plan, Download>.Digest(f.Path(old.Relative), token: canceled.Token));
        Throws<OperationCanceledException>(() => PackUpdateEngine<PackFile, Package, Change, Plan, Download>.Digest(f.Path("mods/missing.jar"), token: canceled.Token));
        Throws<OperationCanceledException>(() => PackUpdateEngine<PackFile, Package, Change, Plan, Download>.Matches(f.Path(old.Relative), original.Files[old.Relative].Hash, canceled.Token));
        f.Has(old); f.Absent(next.Relative);
        Require(!File.Exists(f.ManifestPath), "Canceled planning or hashing wrote a new author baseline.");
    }

    private static Change Incoming(Plan plan, string relative) => plan.Changes.Single(c => c.Incoming?.Relative == relative);
    private static string Digest(string path, string algorithm = "sha1") => PackUpdateEngine<PackFile, Package, Change, Plan, Download>.Digest(path, algorithm)!;
    private static JObject Manifest(Package pack) => PackUpdateEngine<PackFile, Package, Change, Plan, Download>.Manifest(pack);
    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static void Throws<T>(Action action) where T : Exception { try { action(); } catch (T) { return; } throw new Exception("Expected " + typeof(T).Name + "."); }
    private static byte[] Fabric(string id, string version) => Jar(("fabric.mod.json", new JObject { ["schemaVersion"] = 1, ["id"] = id, ["version"] = version, ["name"] = id, ["environment"] = "*", ["depends"] = new JObject { ["minecraft"] = "*", ["fabricloader"] = ">=0.16.0" } }.ToString()));
    private static byte[] FabricAlias(string id, string version, string alias) => Jar(("fabric.mod.json", new JObject { ["schemaVersion"] = 1, ["id"] = id, ["version"] = version, ["name"] = id, ["environment"] = "*", ["provides"] = new JArray(alias), ["depends"] = new JObject { ["minecraft"] = "*", ["fabricloader"] = ">=0.16.0" } }.ToString()));
    private static byte[] Forge(string id, string version, string platform) => Jar(("META-INF/mods.toml", $"modLoader=\"javafml\"\nloaderVersion=\"[1,)\"\nlicense=\"MIT\"\n[[mods]]\nmodId=\"{id}\"\nversion=\"{version}\"\ndisplayName=\"{id}\"\n[[dependencies.{id}]]\nmodId=\"minecraft\"\nmandatory=true\nversionRange=\"[1.20,1.21)\"\nside=\"BOTH\"\n[[dependencies.{id}]]\nmodId=\"{platform}\"\nmandatory=true\nversionRange=\"[1,)\"\nside=\"BOTH\"\n"));
    private static byte[] Neo(string id, string version) => Jar(("META-INF/neoforge.mods.toml", $"modLoader=\"javafml\"\nloaderVersion=\"[4,)\"\nlicense=\"MIT\"\n[[mods]]\nmodId=\"{id}\"\nversion=\"{version}\"\ndisplayName=\"{id}\"\n[[dependencies.{id}]]\nmodId=\"minecraft\"\ntype=\"required\"\nversionRange=\"[1.21.1,1.22)\"\nside=\"BOTH\"\n[[dependencies.{id}]]\nmodId=\"neoforge\"\ntype=\"required\"\nversionRange=\"[21.1,)\"\nside=\"BOTH\"\n"));
    private static byte[] Jar(params (string Path, string Text)[] entries) {
        using MemoryStream memory = new();
        using (ZipArchive archive = new(memory, ZipArchiveMode.Create, true)) {
            foreach (var item in entries) using (StreamWriter writer = new(archive.CreateEntry(item.Path).Open(), new UTF8Encoding(false))) writer.Write(item.Text);
        }
        return memory.ToArray();
    }
    private sealed record Spec(string Relative, byte[] Bytes, string? Project = null, bool Optional = false);
    private sealed class PackFile : PackUpdateFileData { }
    private sealed class Package : PackUpdatePackageData<PackFile> { }
    private sealed class Change : PackUpdateChangeData<PackFile> { }
    private sealed class Plan : PackUpdatePlanData<Package, Change> { }
    private sealed record Download(List<string> Urls, string Path);
    private sealed class Context : IDisposable {
        internal readonly string Root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "PclPackThreeWay-" + Guid.NewGuid().ToString("N"));
        internal string Game => System.IO.Path.Combine(Root, "game");
        internal string ManifestPath => Engine.Target(Game, PackUpdateEngine<PackFile, Package, Change, Plan, Download>.ManifestName);
        internal string? LastArchive;
        private readonly Dictionary<string, byte[]> downloads = new(StringComparer.Ordinal);
        internal Action<List<Download>, CancellationToken>? DownloadOverride;
        internal readonly PackUpdateEngine<PackFile, Package, Change, Plan, Download> Engine;
        private int counter;
        internal Context() {
            Directory.CreateDirectory(Game);
            Engine = new(new PackUpdateHost<PackFile, Package, Change, Plan, Download> {
                CreateFile = () => new(), CreatePackage = () => new(), CreateChange = () => new(), CreatePlan = () => new(),
                EnsureWithin = EnsureWithin,
                AtomicWrite = (path, bytes) => LocalGameDataStore.AtomicWrite(path, bytes, null, false),
                CreateDownload = (urls, path, _) => new Download(urls, path), Download = Download,
                TempFolder = StagePath, InstanceGameRoot = _ => Game,
                Warn = (error, message) => throw new Exception(message, error),
                Request = (_, _, _) => throw new Exception("Fixture unexpectedly attempted a real metadata request.")
            });
        }
        internal string Path(string relative) => System.IO.Path.Combine(Game, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));
        internal void Text(string relative, string text) { string target = Path(relative); Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!); File.WriteAllText(target, text, new UTF8Encoding(false)); }
        internal void Install(params Spec[] specs) { foreach (Spec spec in specs) { string target = Path(spec.Relative); Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!); File.WriteAllBytes(target, spec.Bytes); } }
        internal string StagePath() { string target = System.IO.Path.Combine(Root, "stage-" + (++counter)); Directory.CreateDirectory(target); return target; }
        internal Package Package(Spec[] specs, ModLoaders loader = ModLoaders.Fabric, string loaderVersion = "0.18.4", string minecraft = "1.21.11", string hashAlgorithm = "sha1", bool overrides = false) {
            string folder = StagePath(); JArray files = new();
            foreach (Spec spec in overrides ? Array.Empty<Spec>() : specs) {
                string payload = System.IO.Path.Combine(folder, "payload-" + files.Count); File.WriteAllBytes(payload, spec.Bytes);
                string project = spec.Project ?? "unmapped";
                string url = "https://cdn.modrinth.com/data/" + project + "/versions/fixture" + counter + "/" + files.Count + ".jar";
                downloads[url] = spec.Bytes;
                files.Add(new JObject { ["path"] = spec.Relative, ["hashes"] = new JObject { [hashAlgorithm] = Digest(payload, hashAlgorithm).Split(':')[1] }, ["downloads"] = new JArray(url), ["env"] = new JObject { ["client"] = spec.Optional ? "optional" : "required" } });
            }
            string loaderKey = loader == ModLoaders.NeoForge ? "neoforge" : loader == ModLoaders.Forge ? "forge" : "fabric-loader";
            JObject json = new() { ["formatVersion"] = 1, ["game"] = "minecraft", ["name"] = "Author fixture", ["versionId"] = "fixture-" + counter, ["dependencies"] = new JObject { ["minecraft"] = minecraft, [loaderKey] = loaderVersion }, ["files"] = files };
            string archivePath = System.IO.Path.Combine(folder, "package.mrpack");
            var entries = new[] { ("modrinth.index.json", json.ToString()) };
            if (overrides) entries = entries.Concat(specs.Select(spec => ("overrides/" + spec.Relative, Encoding.UTF8.GetString(spec.Bytes)))).ToArray();
            File.WriteAllBytes(archivePath, Jar(entries));
            LastArchive = archivePath;
            Package result = Engine.ReadPackage(archivePath, StagePath(), CancellationToken.None);
            foreach (Spec spec in specs.Where(s => s.Project is null)) result.Files[spec.Relative].Identity = null;
            return result;
        }
        internal Plan Plan(Package old, Package incoming) => Engine.Plan(Game, Manifest(old), incoming);
        internal void Stage(Plan plan) => Engine.DownloadChanges(plan, StagePath(), CancellationToken.None);
        internal void Commit(Plan plan) { Engine.ValidateChoices(plan); Engine.Commit(plan, Game, CancellationToken.None); }
        internal void WriteManifest(JObject manifest) => LocalGameDataStore.AtomicWrite(ManifestPath, Encoding.UTF8.GetBytes(manifest.ToString()), null, false);
        internal void Has(Spec spec) => Require(File.Exists(Path(spec.Relative)) && File.ReadAllBytes(Path(spec.Relative)).SequenceEqual(spec.Bytes), "Expected local bytes missing or changed: " + spec.Relative);
        internal void Absent(string relative) => Require(!File.Exists(Path(relative)), "Unexpected local file: " + relative);
        private void Download(List<Download> files, CancellationToken token) {
            if (DownloadOverride is not null) { DownloadOverride(files, token); return; }
            foreach (Download file in files) { token.ThrowIfCancellationRequested(); Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file.Path)!); File.WriteAllBytes(file.Path, downloads[file.Urls[0]]); }
        }
        private static void EnsureWithin(string root, string target) {
            string prefix = System.IO.Path.GetFullPath(root).TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar;
            if (!System.IO.Path.GetFullPath(target).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw new IOException("Fixture path escaped its owned root.");
        }
        public void Dispose() { if (Directory.Exists(Root)) Directory.Delete(Root, true); }
    }
}

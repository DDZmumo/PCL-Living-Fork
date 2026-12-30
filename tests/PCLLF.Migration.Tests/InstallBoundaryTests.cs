// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Security.Cryptography;
using System.Net;
using PCLCS;
using PCLCS.Applications;
using PCLCS.Network;

internal static class InstallBoundaryTests {
    internal static IEnumerable<(string Name, Action Run)> Cases() {
        yield return ("installation retries truncated data and refuses checksum mismatch without publishing", Download);
        yield return ("installation preserves prior releases on cancel, stale identity, occupied files, rollback and write failure", Publish);
        yield return ("installation refuses path escape, partial archives, duplicate files and simultaneous commits", Conflict);
        yield return ("install admission covers pending cleanup after taskbar retirement without a UI pump", Admission);
        yield return ("installation rejects changed input, destination, or extracted payload and rolls back a late cancellation", Revalidation);
        yield return ("replacement approval covers configuration, worlds, exact names and empty directories, and refuses links", ReplacementScope);
        yield return ("edits during replacement invalidate approval and stay in the live version even after backup", ReplacementRace);
        yield return ("installation rollback cannot replace a competing instance or adopt a substituted backup", RollbackConflict);
        yield return ("pack extraction rejects raced directories, CRC damage, bad names and linked entries", Archives);
        yield return ("install session retains temporary work and pack update ownership across shell transitions", Shared);
        yield return ("ordinary rename never replaces a competing directory and rolls back its metadata, JAR and natives", Rename);
        yield return ("resource page labels share work and ignore late results after cancellation without a dispatcher", SearchLabels);
        yield return ("download worker reservations survive owner cancellation until I/O drains and late releases cannot evict a successor", DownloadOwners);
        yield return ("real download publication retains the original on a failed write, canceled merge, stale target and transferred ownership", DownloadPublicationChecks);
        yield return ("installation results reach only the active shell after handoff or rollback and preserve later selections", Handoff);
        yield return ("pending installation input follows the active shell and rejects canceled, stale and unoffered decisions", Input);
    }
    private static void Check(bool result) { if (!result) throw new InvalidOperationException("Install invariant failed."); }
    private static void Fails<T>(Action run) where T : Exception {
        try { run(); } catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    private sealed class Fixture : IDisposable {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("lf-install-");
        public LauncherWorkspace Work { get; }
        public LauncherSession Session { get; } = new();
        public InstanceInstaller Installer { get; }
        public string Target => Work.Resolve("versions", "version");
        public string Archive => Path.Combine(directory.FullName, "input.zip");
        public string Read() => File.ReadAllText(Path.Combine(Target, "version.jar"));
        public Fixture() {
            Work = LauncherWorkspace.Create(Path.Combine(directory.FullName, "temporary"));
            Installer = new(Session, Work);
        }
        public string Pack(string version, string? extra = null) {
            using (var zip = ZipFile.Open(Archive, ZipArchiveMode.Create)) {
                void Add(string path, string value) {
                    using var output = new StreamWriter(zip.CreateEntry(path).Open());
                    output.Write(value);
                }
                Add("version.json", """{"id":"version","clientVersion":"1.20.1","mainClass":"example.Game","type":"release","libraries":[]}""");
                if (version != "") Add("version.jar", version);
                if (extra != null) Add(extra, "bad");
            }
            return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Archive)));
        }
        public InstallPlan Prepare(string version, string? extra = null) {
            if (File.Exists(Archive)) File.Delete(Archive);
            string hash = Pack(version, extra);
            return Installer.Prepare("version", Archive, hash, default);
        }
        public void Dispose() {
            Check(!Session.Instances.IsAnyLocked);
            Check(!Directory.EnumerateDirectories(Work.Root, ".pcl-install-*").Any());
            directory.Delete(true);
        }
    }
    private sealed class Http(byte[] bytes) : HttpMessageHandler {
        public int Count;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(++Count == 1 ? bytes[..8] : bytes) };
            response.Content.Headers.ContentLength = bytes.Length;
            return Task.FromResult(response);
        }
    }
    private static void Download() {
        using var f = new Fixture();
        string hash = f.Pack("correct");
        var handler = new Http(File.ReadAllBytes(f.Archive));
        using var client = new HttpClient(handler);
        var url = new Uri("http://127.0.0.1/fixture");
        Fails<InvalidDataException>(() => f.Installer.DownloadAsync(client, url, new string('A', 64), "invalid", default)
            .GetAwaiter().GetResult());
        Check(!File.Exists(f.Work.Resolve("downloads", "invalid")));
        handler.Count = 0;
        var result = f.Installer.DownloadAsync(client, url, hash, "download.zip", default).GetAwaiter().GetResult();
        Check(handler.Count == 2 && File.ReadAllBytes(result).SequenceEqual(File.ReadAllBytes(f.Archive)));
        f.Installer.Apply(f.Installer.Prepare("version", result, hash, default), false, default);
        Check(f.Read() == "correct");
    }
    private static void Publish() {
        using var f = new Fixture();
        var first = f.Prepare("old");
        f.Installer.Apply(first, false, default, step => {
            if (step == InstallStage.Validated) Check(!Directory.Exists(f.Target));
        });
        var next = f.Prepare("new");
        Check(next.ReplacesExisting);
        Fails<InstallDecisionRequiredException>(() => f.Installer.Apply(next, false, default));
        using var stop = new CancellationTokenSource();
        Fails<OperationCanceledException>(() => f.Installer.Apply(next, true, stop.Token, step => {
            if (step == InstallStage.Validated) stop.Cancel();
        }));
        Check(f.Read() == "old");
        Fails<IOException>(() => f.Installer.Apply(next, true, default, step => {
            if (step == InstallStage.BackedUp) throw new IOException("write fault");
        }));
        Check(f.Read() == "old");
        using (File.Open(f.Archive, FileMode.Open, FileAccess.Read, FileShare.None))
            Fails<IOException>(() => f.Installer.Apply(next, true, default));
        Check(f.Read() == "old");
        Directory.Move(f.Target, f.Target + "-moved");
        Directory.CreateDirectory(f.Target);
        Fails<IOException>(() => f.Installer.Apply(next, true, default));
        Check(!Directory.EnumerateFileSystemEntries(f.Target).Any());
        Directory.Delete(f.Target);
        Directory.Move(f.Target + "-moved", f.Target);
        var done = f.Installer.Apply(f.Prepare("new"), true, default);
        Check(done.Backup != null && File.ReadAllText(Path.Combine(done.Backup, "version.jar")) == "old" && f.Read() == "new");
        Check(InstanceCatalogService.Scan(f.Work.Root).Instances.Single().Name == "version");
    }
    private static void Conflict() {
        using var f = new Fixture();
        foreach (var bad in new[] { "../outside", "version.jar", "x/../../bad", "C:/escape", ".pclignore" })
            Fails<InvalidDataException>(() => f.Installer.Apply(f.Prepare("test", bad), false, default));
        Fails<InvalidDataException>(() => f.Installer.Apply(f.Prepare(""), false, default));
        Check(!Directory.Exists(f.Target));
        var plan = f.Prepare("current");
        f.Installer.Apply(plan, false, default, step => {
            if (step == InstallStage.Validated) Fails<IOException>(() => f.Installer.Apply(plan, false, default));
        });
        Check(f.Read() == "current");
    }
    private static void Admission() {
        using var f = new Fixture();
        var job = new object();
        bool active = true;
        var service = new TaskApplicationService<object>(_ => new(7, "install", ApplicationTaskState.CancellationRequested, 1, active),
            _ => {}, () => f.Session.Tasks);
        f.Session.StartInstallation(service, job, f.Target, () => {});
        Check(f.Session.Instances.IsLocked(f.Target));
        Fails<IOException>(() => f.Session.StartInstallation(service, new(), f.Target, () => {}));
        active = false;
        f.Session.Tasks.Refresh();
        Check(!f.Session.Instances.IsLocked(f.Target));
        Fails<IOException>(() => f.Session.StartInstallation(service, new(), f.Target, () => throw new IOException()));
    }
    private static void Revalidation() {
        using var f = new Fixture();
        f.Installer.Apply(f.Prepare("old"), false, default);
        var changed = f.Prepare("new");
        File.AppendAllText(f.Archive, "after-review");
        Fails<InvalidDataException>(() => f.Installer.Apply(changed, true, default));
        var plan = f.Prepare("next", "config/a.txt");
        string jar = Path.Combine(f.Target, "version.jar");
        File.WriteAllText(jar, "ext");
        Fails<IOException>(() => f.Installer.Apply(plan, true, default));
        Check(f.Read() == "ext");
        File.WriteAllText(jar, "old");
        string marker = Path.Combine(f.Target, ".pclignore");
        File.WriteAllText(marker, "another installer");
        Fails<IOException>(() => f.Installer.Apply(plan, true, default));
        Check(File.ReadAllText(marker) == "another installer");
        File.Delete(marker);
        using var stop = new CancellationTokenSource();
        Fails<OperationCanceledException>(() => f.Installer.Apply(plan, true, stop.Token, step => {
            if (step == InstallStage.BackedUp) stop.Cancel();
        }));
        Check(f.Read() == "old");
        foreach (string path in new[] { "version.jar", "config/a.txt", "added" }) {
            Fails<IOException>(() => f.Installer.Apply(plan, true, default, step => {
                if (step != InstallStage.BackedUp) return;
                string stage = Directory.EnumerateDirectories(f.Work.Root, ".pcl-install-*").Single();
                File.WriteAllText(Path.Combine(stage, "versions", "version", path), "new!");
            }));
            Check(f.Read() == "old");
        }
        Check(f.Installer.Apply(plan, true, default).Backup is not null && f.Read() == "next");
    }
    private static void ReplacementScope() {
        using var f = new Fixture();
        f.Installer.Apply(f.Prepare("old", "config/fixture.txt"), false, default);
        string config = Path.Combine(f.Target, "config", "fixture.txt");
        string world = Directory.CreateDirectory(Path.Combine(f.Target, "saves", "世界")).FullName;
        string level = Path.Combine(world, "level.dat");
        File.WriteAllText(level, "world");
        var approved = f.Prepare("next");
        InstallPlan Preview() => f.Installer.Prepare("version", f.Archive, approved.Sha256, default);
        void RejectEdit() {
            var changed = Preview();
            Check(changed.Confirmation != approved.Confirmation);
            Fails<InstallDecisionRequiredException>(() => f.Installer.Apply(changed, approved.Confirmation, default));
            Fails<IOException>(() => f.Installer.Apply(approved, true, default));
            Check(f.Read() == "old" && !Directory.Exists(f.Work.Resolve("install-backups")));
        }
        var previous = File.GetLastWriteTimeUtc(config);
        File.WriteAllText(config, "new");
        File.SetLastWriteTimeUtc(config, previous);
        RejectEdit();
        File.WriteAllText(config, "bad");
        File.Delete(level);
        RejectEdit();
        File.WriteAllText(level, "world");
        string extra = Path.Combine(world, ".extra");
        File.WriteAllText(extra, "");
        RejectEdit();
        var emptyFile = Preview();
        File.Delete(extra);
        Directory.CreateDirectory(extra);
        RejectEdit();
        Check(Preview().Confirmation != emptyFile.Confirmation);
        Directory.Delete(extra);
        string renamed = Path.Combine(world, "LEVEL.dat");
        if (!File.Exists(renamed)) {
            // On a case-sensitive volume both names can exist at once.
            File.WriteAllText(renamed, "world");
            RejectEdit();
            File.Delete(renamed);
        }
        File.Move(level, extra);
        File.Move(extra, renamed);
        RejectEdit();
        File.Move(renamed, extra);
        File.Move(extra, level);
        // The same logical contents in a new enumeration order must give the same approval.
        Check(Preview().Confirmation == approved.Confirmation);
        string outside = Directory.CreateDirectory(f.Work.Resolve("unrelated")).FullName;
        File.WriteAllText(Path.Combine(outside, "keep"), "safe");
        MmcInstancePathsTests.CreateDirectoryLink(extra, outside);
        try {
            Fails<IOException>(() => Preview());
            Fails<IOException>(() => f.Installer.Apply(approved, true, default));
        } finally { Directory.Delete(extra); }
        Check(File.ReadAllText(Path.Combine(outside, "keep")) == "safe" && f.Read() == "old");
    }

    private static void ReplacementRace() {
        foreach (var when in new[] { InstallStage.Validated, InstallStage.BackedUp }) {
            using var f = new Fixture();
            f.Installer.Apply(f.Prepare("old", "saves/world/level.dat"), false, default);
            var plan = f.Prepare("next");
            string backups = f.Work.Resolve("install-backups");
            string Level(string root) => Path.Combine(root, "saves", "world", "level.dat");
            bool moved = false;
            Fails<IOException>(() => f.Installer.Apply(plan, true, default, step => {
                if (step == InstallStage.BackedUp) moved = true;
                if (step != when) return;
                string root = moved ? Directory.EnumerateDirectories(backups).Single() : f.Target;
                File.WriteAllText(Level(root), "player edit");
            }));
            Check(moved == (when == InstallStage.BackedUp));
            Check(f.Read() == "old" && File.ReadAllText(Level(f.Target)) == "player edit");
            Check(!Directory.Exists(backups) || !Directory.EnumerateFileSystemEntries(backups).Any());
            var retry = f.Installer.Prepare("version", f.Archive, plan.Sha256, default);
            Check(retry.Confirmation != plan.Confirmation);
            var finished = f.Installer.Apply(retry, retry.Confirmation, default);
            Check(f.Read() == "next" && File.ReadAllText(Level(finished.Backup!)) == "player edit");
        }
    }
    private static void RollbackConflict() {
        foreach (bool swapBackup in new[] { false, true }) {
            using var f = new Fixture();
            f.Installer.Apply(f.Prepare("old"), false, default);
            string? saved = null;
            Exception? failure = null;
            try {
                f.Installer.Apply(f.Prepare("new"), true, default, step => {
                    if (step != InstallStage.BackedUp) return;
                    string backup = Directory.EnumerateDirectories(f.Work.Resolve("install-backups")).Single();
                    saved = backup;
                    if (swapBackup) {
                        saved += "-retained";
                        Directory.Move(backup, saved);
                        Directory.CreateDirectory(backup);
                    } else {
                        Directory.CreateDirectory(f.Target);
                        File.WriteAllText(Path.Combine(f.Target, "version.jar"), "someone else");
                    }
                    throw new IOException("Injected publication failure");
                });
            } catch (IOException error) { failure = error; }
            Check(failure?.InnerException is AggregateException { InnerExceptions.Count: 2 });
            Check(saved is not null && File.ReadAllText(Path.Combine(saved, "version.jar")) == "old");
            Check(swapBackup ? !Directory.Exists(f.Target) : f.Read() == "someone else");
        }
    }
    private static void Archives() {
        using var f = new Fixture();
        foreach (string name in new[] { "con.txt", "items/.bad./file", ".PCLIGNORE/more", "bin/plugin/" })
            Fails<InvalidDataException>(() => f.Installer.Apply(f.Prepare("client", name), false, default));
        var input = new MemoryStream();
        using (var writer = new ZipArchive(input, ZipArchiveMode.Create, true)) {
            using var output = writer.CreateEntry("inside", CompressionLevel.NoCompression).Open();
            output.Write("content"u8);
        }
        string folder = Directory.CreateDirectory(f.Work.Resolve("target")).FullName;
        string sentinel = Path.Combine(folder, "keep");
        File.WriteAllText(sentinel, "outside");
        byte[] raw = input.ToArray();
        using (var zip = new ZipArchive(new MemoryStream(raw), ZipArchiveMode.Read))
            Fails<IOException>(() => PackArchiveExtraction.Unpack(zip, folder, default));
        Check(File.ReadAllText(sentinel) == "outside");
        File.Delete(sentinel);
        raw[raw.AsSpan().IndexOf("content"u8)] ^= 1;
        using (var zip = new ZipArchive(new MemoryStream(raw), ZipArchiveMode.Read))
            Fails<InvalidDataException>(() => PackArchiveExtraction.Unpack(zip, folder, default));
        File.Delete(f.Archive);
        using (var writer = ZipFile.Open(f.Archive, ZipArchiveMode.Create))
            writer.CreateEntry("link").ExternalAttributes = unchecked((int)0xA1FF0000);
        using var linked = ZipFile.OpenRead(f.Archive);
        Fails<InvalidDataException>(() => PackArchiveExtraction.Unpack(linked, f.Work.Resolve("another"), default));
    }
    private static void Shared() {
        var session = new LauncherSession();
        var first = session.Installations;
        int clears = 0;
        Parallel.For(0, 12, _ => session.Installations.ClearTaskTempOnce(() => Interlocked.Increment(ref clears)));
        Check(clears == 1);
        object task = new();
        var stages = new PackUpdateStageProgress();
        first.BindUpdateStages(task, stages);
        var update = first.TryBeginPackUpdate() ?? throw new Exception();
        var next = session.Installations;
        Check(next.TryReadUpdateStages(task, out var current) && current == stages);
        Check(!next.TryReadUpdateStages(new(), out _) && next.IsUpdating && next.TryBeginPackUpdate() == null);
        update.Dispose();
        var second = next.TryBeginPackUpdate() ?? throw new Exception();
        update.Dispose();
        Check(first.IsUpdating && !new LauncherSession().Installations.IsUpdating);
        second.Dispose();
        Check(!first.IsUpdating);
    }
    private static void Rename() {
        using var f = new Fixture();
        f.Installer.Apply(f.Prepare("old"), false, default);
        string json = Path.Combine(f.Target, "version.json");
        byte[] old = File.ReadAllBytes(json);
        string ini = Path.Combine(Directory.CreateDirectory(Path.Combine(f.Target, "PCL")).FullName, "Setup.ini");
        File.WriteAllText(ini, "Path:" + f.Target + Path.DirectorySeparatorChar + "options.txt");
        Directory.CreateDirectory(Path.Combine(f.Target, "version-natives"));
        string other = f.Work.Resolve("versions", "other");
        string sentinel = Path.Combine(other, "keep");
        Fails<IOException>(() => OrdinaryInstanceRename.Move(f.Target, json, "../escape"));
        bool observed = false;
        Fails<IOException>(() => OrdinaryInstanceRename.Move(f.Target, json, "other", () => {
            observed = InstanceCatalogService.Scan(f.Work.Root).Instances.Count == 0;
            Directory.CreateDirectory(other);
            File.WriteAllText(sentinel, "external");
        }));
        Check(observed && File.ReadAllText(sentinel) == "external" && File.ReadAllBytes(json).SequenceEqual(old));
        Check(f.Read() == "old" && !File.Exists(Path.Combine(f.Target, ".pclignore")) &&
            File.ReadAllText(ini).Contains(f.Target, StringComparison.Ordinal) && Directory.Exists(Path.Combine(f.Target, "version-natives")));
        Fails<IOException>(() => OrdinaryInstanceRename.Move(f.Target, json, "other"));
        Check(File.ReadAllText(sentinel) == "external");
        string target = OrdinaryInstanceRename.Move(f.Target, json, "final");
        Check(!Directory.Exists(f.Target) && !Directory.EnumerateDirectories(f.Work.Resolve("versions"), ".pcl-rename-*").Any());
        Check(Directory.Exists(Path.Combine(target, "final-natives")) && File.ReadAllText(Path.Combine(target, "final.jar")) == "old");
        Check(File.ReadAllText(Path.Combine(target, "PCL", "Setup.ini")).Contains(target, StringComparison.Ordinal));
        Check(!File.Exists(Path.Combine(target, ".pclignore")) &&
            (string?)JObject.Parse(File.ReadAllText(Path.Combine(target, "final.json")))["id"] == "final");
        Check(InstanceCatalogService.Scan(f.Work.Root).Instances.Any(instance => instance.Name == "final" && instance.State != 0));
    }

    private static void SearchLabels() {
        ResourceProjectModel Project(string id) => new(new JObject {
            ["Platform"] = (int)ResourcePlatforms.Modrinth, ["Types"] = (int)ResourceTypes.Mod, ["Id"] = id, ["Slug"] = id,
            ["RawName"] = id, ["LastUpdate"] = DateTime.UtcNow, ["DownloadCount"] = 1, ["Tags"] = new JArray()
        }, new() { StoreCache = _ => { } });
        using var entered = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        int calls = 0;
        var service = new ResourceSearchEngine<ResourceProjectModel, ResourceSearchResultData<ResourceProjectModel>>(new() {
            Request = url => {
                if (Interlocked.Increment(ref calls) == 1) {
                    entered.Set();
                    if (!resume.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
                }
                Check(!url.Contains("other", StringComparison.Ordinal) && url.Contains("second", StringComparison.Ordinal));
                return JArray.Parse("""[{"project_id":"second","game_versions":["1.20.1"],"loaders":["fabric","forge"]}]""");
            },
            Warn = (e, _) => throw e
        });
        var query = new ResourceSearchRequestData<ResourceProjectModel, ResourceSearchResultData<ResourceProjectModel>>(
            ResourceTypes.Mod, new() { Results = [Project("other"), Project("second")] }, 2) {
            PresentationPageSize = 1, GameVersion = "1.20.1", Sources = ResourcePlatforms.Modrinth
        };
        var first = new ResourceSearchLabels();
        var pending = first.ReadAsync("second");
        var loading = first.LoadAsync(service, query, () => false);
        try {
            Check(entered.Wait(TimeSpan.FromSeconds(5)));
            first.Cancel();
            Check(pending.Wait(TimeSpan.FromSeconds(1)) && pending.Result is null && !loading.IsCompleted);
        } finally { resume.Set(); }
        loading.GetAwaiter().GetResult();
        var next = new ResourceSearchLabels();
        var preview = next.ReadAsync("second");
        Task.WhenAll(next.LoadAsync(service, query, () => false), next.LoadAsync(service, query, () => false)).GetAwaiter().GetResult();
        Check(preview.GetAwaiter().GetResult() == "Forge / Fabric" && next.ReadAsync("other").Result is null && calls == 2);
        next.Cancel();
        Check(next.ReadAsync("second").Result is null && first.ReadAsync("second").Result is null);
    }

    private static void DownloadOwners() {
        var shared = new LauncherSession().Installations;
        int cleared = 0;
        Parallel.For(0, 16, _ => shared.ClearDownloadCacheOnce(() => Interlocked.Increment(ref cleared)));
        Check(cleared == 1);
        var first = new LegacyNetworkIoCounter();
        var lease = shared.ClaimDownload("library.jar", first);
        var writer = first.Enter()!;
        first.Seal();
        Fails<IOException>(() => shared.ClaimDownload("LIBRARY.jar", new()));
        Check(first.Enter() is null && !first.WhenIdle().IsCompleted);
        writer.Dispose();
        var second = new LegacyNetworkIoCounter();
        using var next = shared.ClaimDownload("library.jar", second);
        lease.Dispose();
        Fails<IOException>(() => shared.ClaimDownload("library.jar", new()));
        second.Seal();
        next.Dispose();
        using var retry = shared.ClaimDownload("library.jar", new());
    }

    private static void DownloadPublicationChecks() {
        using var f = new Fixture();
        string parent = Directory.CreateDirectory(f.Work.Resolve("downloads")).FullName;
        string path = Path.Combine(parent, "client.jar");
        File.WriteAllText(path, "old-client");
        var destination = new DownloadPublication(path);
        Fails<IOException>(() => destination.Stage(stream => {
            stream.Write("part"u8);
            throw new IOException("Injected write fault");
        }));
        using (var candidate = destination.Stage(stream => stream.Write("bad"u8))) {
            Check(File.ReadAllText(path) == "old-client" && File.ReadAllText(candidate.Path) == "bad");
        }
        Check(File.ReadAllText(path) == "old-client" && Directory.GetFiles(parent).Length == 1);
        using (var pending = destination.Stage(stream => stream.Write("verified"u8))) {
            File.WriteAllText(path, "external edit");
            Fails<IOException>(pending.Publish);
        }
        Check(File.ReadAllText(path) == "external edit" && Directory.GetFiles(parent).Length == 1);
        using (var retry = new DownloadPublication(path).Stage(stream => stream.Write("verified"u8))) {
            retry.Publish();
            Fails<InvalidOperationException>(retry.Publish);
        }
        Check(File.ReadAllText(path) == "verified" && Directory.GetFiles(parent).Length == 1);
        var stale = new DownloadPublication(path);
        Directory.Move(parent, parent + "-old");
        Directory.CreateDirectory(parent);
        File.WriteAllText(path, "replacement");
        Fails<IOException>(() => stale.Stage(stream => stream.Write("never"u8)));
        Check(File.ReadAllText(path) == "replacement" && Directory.GetFiles(parent).Length == 1);
    }

    private static void Handoff() {
        using var fixture = new Fixture();
        var session = fixture.Session;
        string old = fixture.Target;
        string renamed = fixture.Work.Resolve("versions", "renamed");
        string unrelated = fixture.Work.Resolve("versions", "other");
        session.Selection.StoreFolder(fixture.Work.Root, remember: true);
        session.Selection.StoreInstance(new(old));
        int reports = 0;
        void Observe() => Interlocked.Increment(ref reports);
        session.InstallationCompleted += Observe;
        using (var transition = session.TrySwitch(ShellKind.Classic)!) {
            Task.Run(() => session.CompleteInstallation(new(InstallationOperation.Modify, "modify", renamed, InstallationState.Succeeded) {
                PreviousPath = old, Backup = "verified backup"
            }, new(renamed))).GetAwaiter().GetResult();
            Check(session.Selection.ReadSnapshot().InstancePath == renamed && session.LastInstallation?.SelectionRefreshed == true);
            Check(session.TakeInstallation(ShellKind.Modern) == null && session.TakeInstallation(ShellKind.Classic) == null);
            transition.Commit();
            Check(session.TakeInstallation(ShellKind.Classic) == null);
        }
        Check(session.TakeInstallation(ShellKind.Modern) == null &&
            session.TakeInstallation(ShellKind.Classic) is { Revision: 1, SelectionRefreshed: true, Backup: "verified backup" });
        Check(session.TakeInstallation(ShellKind.Classic) == null);
        session.InstallationCompleted -= Observe;
        using (session.TrySwitch(ShellKind.Modern)!) {
            session.Selection.StoreInstance(new(unrelated));
            session.CompleteInstallation(new(InstallationOperation.Update, "update", renamed, InstallationState.Succeeded) {
                PreviousPath = renamed
            }, new(renamed));
            session.CompleteInstallation(new(InstallationOperation.Install, "interrupted", old, InstallationState.Canceled));
            Check(session.TakeInstallation(ShellKind.Modern) == null);
        }
        Check(session.Selection.ReadSnapshot().InstancePath == unrelated && reports == 1);
        Check(session.TakeInstallation(ShellKind.Classic) is { Revision: 2, SelectionRefreshed: false } &&
            session.TakeInstallation(ShellKind.Classic) is { Revision: 3, State: InstallationState.Canceled } &&
            session.TakeInstallation(ShellKind.Classic) == null);
    }

    private static void Input() {
        using var fixture = new Fixture();
        var session = fixture.Session;
        var confirmation = new InstallationQuestion(InstallationQuestionKind.Confirmation, "install");
        Fails<InvalidOperationException>(() => session.RequestInstallationInputAsync(confirmation, default).GetAwaiter().GetResult());
        int signals = 0;
        void Observe() => Interlocked.Increment(ref signals);
        session.InstallationInputRequired += Observe;
        int writes = 0;
        async Task Commit() {
            var answer = await session.RequestInstallationInputAsync(confirmation, default).ConfigureAwait(false);
            if (answer.Button == 1) {
                Interlocked.Increment(ref writes);
                File.WriteAllText(fixture.Work.Resolve("approved"), "confirmed");
            }
        }
        var waiting = Commit();
        var previous = session.TakeInstallationInput(ShellKind.Modern)!;
        Check(signals == 1 && !waiting.IsCompleted && session.TakeInstallationInput(ShellKind.Modern) == null);
        using (var transition = session.TrySwitch(ShellKind.Classic)!) {
            Check(!previous.Answer(new(1)));
            Check(session.TakeInstallationInput(ShellKind.Modern) == null && session.TakeInstallationInput(ShellKind.Classic) == null);
            transition.Commit();
            Check(!File.Exists(fixture.Work.Resolve("approved")) && writes == 0 && !waiting.IsCompleted);
        }
        using (var current = session.TakeInstallationInput(ShellKind.Classic)!) {
            Check(!previous.Answer(new(1)) && current.Answer(new(1)) && !current.Answer(new(1)));
            waiting.GetAwaiter().GetResult();
            Check(writes == 1 && File.ReadAllText(fixture.Work.Resolve("approved")) == "confirmed");
        }
        using (session.TrySwitch(ShellKind.Modern)!) {
            waiting = Commit();
            Check(!waiting.IsCompleted && session.TakeInstallationInput(ShellKind.Modern) == null);
        }
        using (var recovered = session.TakeInstallationInput(ShellKind.Classic)!) {
            Check(recovered.Answer(new(2)));
            waiting.GetAwaiter().GetResult();
            Check(writes == 1);
        }
        using var stop = new CancellationTokenSource();
        var pending = session.RequestInstallationInputAsync(confirmation, stop.Token);
        using var canceled = session.TakeInstallationInput(ShellKind.Classic)!;
        stop.Cancel();
        Fails<OperationCanceledException>(() => pending.GetAwaiter().GetResult());
        Check(!canceled.Answer(new(1)) && session.TakeInstallationInput(ShellKind.Classic) == null);
        var options = new[] { new InstallationVersion("first", "First", DateTime.UnixEpoch, 1, ["1.20.1"], ModLoaders.Fabric) };
        var choice = session.RequestInstallationInputAsync(new(InstallationQuestionKind.Version, "pick") { Versions = options }, default);
        options[0] = options[0] with { Id = "second" };
        using var picked = session.TakeInstallationInput(ShellKind.Classic)!;
        Check(picked.Question.Versions[0].Id == "first");
        picked.Answer(new(Value: "second"));
        Fails<IOException>(() => choice.GetAwaiter().GetResult());
        var closing = session.RequestInstallationInputAsync(confirmation, default);
        session.InstallationInputRequired -= Observe;
        session.DetachInstallationInput(ShellKind.Classic);
        Fails<OperationCanceledException>(() => closing.GetAwaiter().GetResult());
    }
}

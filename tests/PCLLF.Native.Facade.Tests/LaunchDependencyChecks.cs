using System.Collections;
using System.Net.Http;
using System.Reflection;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using PCL;
using LaunchCore = PCLCS.LegacyLaunchEngine<PCL.ModMinecraft.McInstance, PCL.ModMinecraft.McInstance.McInstanceState, PCL.ModMinecraft.McInstanceCardType, PCL.ModLaunch.McLaunchOptions, PCL.ModLaunch.McLoginData, PCL.ModLaunch.McLoginServer, PCL.ModLaunch.McLoginMs, PCL.ModLaunch.McLoginLegacy, PCL.ModWatcher.Watcher>;

namespace PCLLF.Native.Facade.Tests;

// Close the existing fixture against the REAL Main nested DTOs. Local/Online
// cases stay separate and are never invoked from this launch-dependencies group.
internal static class LaunchDependencyChecks
{
    internal static void Run(FixtureEnvironment environment)
    {
        string[] names = ["InspectionContext", "ModInfo", "Dependency", "DependencyEdge", "InspectionIssue", "RemovalImpact", "InspectionReport", "OnlineProjectInfo", "OnlineDependency", "OnlineFileInfo"];
        Type[] types = names.Select(name => Native.Type("PCL.ModDependencyInspector+" + name))
            .Concat([Native.Type("PCL.ModDependencyOnline+LookupOptions"), Native.Type("PCL.ModDependencyOnline+LookupCache")]).ToArray();
        foreach (Type type in types) Native.Check(type.Assembly == Native.Main, "Launch fixture must use real Main DTOs: " + type);
        Native.Call(typeof(DependencyCases<,,,,,,,,,,,>).MakeGenericType(types), "Launch", null, environment);
        CheckRepairPrompts(environment);
        PackLaunchOriginChecks.Run(environment);
    }

    private static void CheckRepairPrompts(FixtureEnvironment environment)
    {
        var instance = BackupResourceChecks.Instance(Path.Combine(environment.Root, "recheck", "versions", "test"));
        instance.IsLoaded = true;
        instance.Version = new PCLCS.McVersion("1.20.1", true);
        instance.Version.ModLoaderVersions[PCLCS.ModLoaders.Fabric] = "0.16.1";
        foreach (bool repeat in new[] { false, true }) {
            int installed = 0;
            var prompts = new List<string>();
            var context = new PCLCS.LegacyLaunchDependencyContext {
                Inspect = _ => new PCLCS.LegacyLaunchDependencyReport {
                    WasAccepted = () => false,
                    ReadNeedsAttention = () => installed < 2,
                    BuildAutoFill = _ => {
                        var plan = new ModDependencyAutoFill.Plan { Root = Path.Combine(instance.PathIndie, "mods") };
                        plan.Items.Add(new() { Platform = "Modrinth", ProjectId = repeat || installed == 0 ? "first" : "second",
                            Version = (ResourceVersion)Activator.CreateInstance(typeof(ResourceVersion), true)! });
                        var port = (PCLCS.LegacyLaunchDependencyPlan)Native.Static("PCL.ModLaunch", "DependencyPlan", plan)!;
                        port.Install = _ => ++installed;
                        return port;
                    }
                }
            };
            var engine = new LaunchCore(new() {
                Options = () => new(), SelectedInstance = () => instance, SelectedJava = () => null!,
                FilterUserName = (value, _) => value, FilterAccessToken = (value, _) => value, Debug = () => false,
                ReadBoolean = (_, _) => true, DependencyContext = (_, _, _) => context,
                AcquireInstance = (_, _) => true, Hint = (_, _) => { },
                DecideDependencies = (_, plan, reviewOnly, _) => {
                    prompts.Add(reviewOnly ? "返回 Mod 管理" : plan!.ActionText);
                    Native.Check(prompts.Count <= 2, "A repeated repair was offered indefinitely.");
                    return PCLCS.Applications.DependencyDecision.FromDialog(reviewOnly ? 2 : 1, plan);
                }
            });
            var log = new PCLCS.MinecraftLaunchLog(recordForExport: true);
            Native.Set(engine, "launchLog", log);
            try {
                engine.McLaunchDependencyCheck(new() {
                    ReadCanceled = () => false, CanceledWithThread = _ => false, CreateCancellationToken = () => default
                });
            } catch (OperationCanceledException) when (repeat) { }
            string output = log.ReadBatch();
            string archive = Path.Combine(environment.Root, "dependency-trace-" + repeat + ".zip");
            var exported = log.ExportStackAsync(archive).GetAwaiter().GetResult();
            log.Close();
            Native.Check(exported.Success, "Dependency trace export failed: " + exported.Message);
            using var zip = System.IO.Compression.ZipFile.OpenRead(archive);
            using var reader = new StreamReader(zip.GetEntry("运行输出.log")!.Open());
            Native.Check(reader.ReadToEnd().Contains("[模组依赖]"), "Dependency trace missing from exported stack.");
            Native.Check(output.Contains("[模组依赖]") && output.Contains("开始检查") &&
                output.Contains(repeat ? "停止重复修复" : "修复后复查通过"), "Dependency check did not reach the launch log.");
            Native.Check(prompts.SequenceEqual(new[] { "补全并启动", repeat ? "返回 Mod 管理" : "补全并启动" }) &&
                installed == (repeat ? 1 : 2), "Launch recheck did not distinguish new and repeated repairs.");
        }
        Console.WriteLine("PASS new dependency offered after recheck and repeated repair stopped.");
    }
}

internal static partial class DependencyCases<TContext, TMod, TDependency, TEdge, TIssue, TImpact, TReport, TOnlineProject, TOnlineDependency, TOnlineFile, TOptions, TCache>
{
    private static readonly Type LaunchAutoFill = Native.Type("PCL.ModDependencyAutoFill"), LaunchSession = Native.Type("PCL.LaunchDependencyCheck");
    private static readonly HashSet<string> LaunchSeen = new(StringComparer.Ordinal);
    private static int launchAssertions;
    private static void LD(int line, bool value, string? detail = null) => LaunchAssert("launch", line, value, detail);
    private static void AD(int line, bool value, string? detail = null) => LaunchAssert("activation", line, value, detail);
    private static void TD(int line, bool value, string? detail = null) => LaunchAssert("toggles", line, value, detail);
    private static void LaunchAssert(string script, int line, bool value, string? detail = null)
    {
        string id = script + ":" + line;
        launchAssertions++; LaunchSeen.Add(id);
        Native.Check(value, id + " " + LaunchDependencyOriginalChecks.Assertions[id] + " " + detail);
    }
    private static void LaunchReject(string script, int line, Action action)
    {
        bool rejected = false;
        try { action(); } catch { rejected = true; }
        LaunchAssert(script, line, rejected);
    }
    private static IList PlanList(object plan, string name) => (IList)Native.Get(plan, name)!;
    private static string[] PlanNotes(object plan) => ((IEnumerable<string>)Native.Get(plan, "Notes")!).ToArray();
    private static TReport PlanReport(object plan) => (TReport)Native.Get(plan, "Report")!;
    private static ResourceVersion PlanVersion(object item) => (ResourceVersion)Native.Get(item, "Version")!;
    private static int LaunchInstall(object plan, CancellationToken token = default, Action<List<ModNet.NetFile>, CancellationToken>? download = null)
        => (int)Native.Call(LaunchAutoFill, "Install", null, plan, token, download)!;
    private static object LaunchNew(string name) => Activator.CreateInstance(Native.Type(name), true)!;
    private static object LaunchConstruct(string name, params object?[] args)
    {
        Type type = Native.Type(name);
        ConstructorInfo constructor = type.GetConstructors(Native.Flags).Single(ctor => ctor.GetParameters().Length == args.Length);
        return constructor.Invoke(args);
    }
    private static string LaunchFabric(string path, string id, JObject? dependencies = null, string version = "1.0.0", string? displayName = null)
        => Fabric(Path.GetDirectoryName(path)!, Path.GetFileName(path), id, version, new JObject { ["depends"] = dependencies ?? new JObject(), ["name"] = displayName ?? id });
    private static bool LaunchAccepted(string folder, TReport report) => (bool)Native.Call(LaunchSession, "WasAccepted", null, folder, report)!;
    private static object LaunchPlan(string root, TReport report, TOptions options)
        => Native.Call(LaunchAutoFill, "BuildPlan", null, root, report, CancellationToken.None, options)!;
    private static object ActivationPlan(string root, TReport report)
        => Native.Static("PCL.ModDependencyActivation", "Prepare", root, report, CancellationToken.None)!;

    private static void Launch(FixtureEnvironment environment)
    {
        LaunchSeen.Clear(); launchAssertions = 0;
        object previousCheck = Settings.Entries["LaunchModDependencyCheck"].ValueCache[""];
        object previousAutoFill = Settings.Entries["LaunchModDependencyAutoFill"].ValueCache[""];
        string name = "PclLaunchDependencies-" + Guid.NewGuid().ToString("N");
        Scope scope = new(environment, name);
        try
        {
            Native.Call(LaunchSession, "SettingsChanged", null);
            LaunchLoginPort();
            MixedCatalogRepair(scope.Root);
            DisableRepairs(scope.Root);
            CheckPartialPlatformLaunch(scope.Folder("platform-timeout"));
            if (Environment.GetEnvironmentVariable("PCLLF_TEST_PHOTON") is { Length: > 0 } dir)
            {
                string folder = scope.Folder("photon");
                string jar = "photon-neoforge-1.21.1-2.2.6.a-all.jar";
                string path = Path.Combine(folder, jar);
                File.Copy(Path.Combine(dir, jar), path);
                var neo = Context("neoforge", "21.1.217");
                neo.JavaVersion = "21";
                neo.AdditionalBuiltins["javafml"] = "4.0.42";
                var inspected = Scan(folder, neo);
                Native.Check(!inspected.MetadataIncomplete && inspected.Edges.Any(e => e.Owner.Id == "kilagraph" &&
                    e.Requirement.Id == "ldlib2"), "Quoted NeoForge dependency headers were not parsed.");
                var library = Path.Combine(dir, "ldlib2-neoforge-1.21.1-2.2.39-all.jar");
                var lib = LaunchFixture.Version(library, "B1CBVXHX", "70JJ9ObC");
                lib["loaders"] = new JArray("neoforge");
                var owner = LaunchFixture.Version(path, "gzevkJbM", "tetEnlBj", new JArray(LaunchFixture.Required("zZO0N3W6")));
                owner["loaders"] = new JArray("neoforge");
                TOptions options = new() { Cache = new TCache(), Fingerprint = _ => 123u, Request = (url, _, _, _) => {
                    if (url.Contains("/version_files")) return new JObject { [Hash(path)] = owner.DeepClone() };
                    if (url.Contains("/projects?")) return new JArray();
                    if (url.Contains("/project/B1CBVXHX/version?")) return new JArray(lib.DeepClone());
                    if (url.EndsWith("/project/B1CBVXHX")) return new JObject { ["id"] = "B1CBVXHX", ["project_type"] = "mod", ["title"] = "LDLib" };
                    return new JObject();
                }};
                var plan = LaunchPlan(folder, inspected, options);
                Native.Check(PlanList(plan, "Items").Count == 1 && PlanVersion(PlanList(plan,"Items")[0]!).Id == "70JJ9ObC",
                    "Expected only LDLib2. " + string.Join(", ", PlanNotes(plan)));
                Native.Check(LaunchInstall(plan, download: (files, _) => File.Copy(library, files.Single().LocalPath)) == 1,
                    "Local LDLib2 installation failed.");
                var after = Scan(folder, neo);
                var second = LaunchPlan(folder, after, options);
                Native.Check(!after.HasErrors && after.PlatformReviewNotes().Count == 0 && PlanList(second, "Items").Count == 0,
                    "Unexpected post-install findings: " + after.ToSummary());
                Console.WriteLine("PASS Photon + nested KilaGraph and LDLib2 from real archives, install and recheck.");
            }
            var exact = new LaunchFixture(Path.Combine(scope.Root, "reviewed-repair"));
            var approved = (PCL.ModDependencyAutoFill.Plan)exact.Plan();
            var proposal = LauncherRepairService.Target.DescribePlan(approved);
            Native.Check(proposal?.Edits.Count == 2 && proposal.Edits.All(edit => edit.Change.AfterSha1?.Length == 40),
                "The repair preview lost an exact transitive file.");
            int commits = 0;
            void Stage(IReadOnlyList<string> files) {
                Native.Check(files.Count == 2 && File.ReadAllBytes(files[0]).SequenceEqual(File.ReadAllBytes(exact.Library)) &&
                    File.ReadAllBytes(files[1]).SequenceEqual(File.ReadAllBytes(exact.Base)), "Wrong candidate content reached the reviewed commit.");
                commits++;
            }
            var approvedService = PCL.ModDependencyAutoFill.Service;
            int count = approvedService.InstallReviewed(approved, Stage, default, (files, _) => {
                File.Copy(exact.Library, files[0].LocalPath);
                File.Copy(exact.Base, files[1].LocalPath);
            });
            Native.Check(count == 2 && commits == 1 && Directory.EnumerateFiles(exact.Mods).Count() == 1,
                "The reviewed staging engine published files outside the approved transaction.");
            try {
                approvedService.InstallReviewed(approved, Stage, default, (files, _) => {
                    File.Copy(exact.Library, files[0].LocalPath);
                    File.Copy(exact.Library, files[1].LocalPath);
                });
                throw new InvalidOperationException("Stale download was accepted.");
            } catch (IOException) { }
            Native.Check(commits == 1 && Directory.EnumerateFiles(exact.Mods).Count() == 1,
                "Downloaded content differed from preview and still committed.");
            Console.WriteLine("PASS reviewed dependency downloads: exact two-file preview, transitive validation and changed-file rejection.");

            LaunchFixture fixture = new(scope.Root);
            object unavailable = LaunchRepair(fixture);
            LaunchViews(fixture, unavailable);
            LaunchActivation(scope.Root);
            LaunchPlatformActivation(scope.Root);
            LaunchToggles();
            environment.AssertNoForbiddenIo();
        }
        finally
        {
            Native.Call(LaunchSession, "SettingsChanged", null);
            Native.Cache("LaunchModDependencyCheck", previousCheck);
            Native.Cache("LaunchModDependencyAutoFill", previousAutoFill);
            LaunchDrainUi();
            scope.Dispose();
            string full = Path.GetFullPath(scope.Root), prefix = Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\') + "\\";
            LD(261, full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(Path.GetFileName(full), "\\APclLaunchDependencies-[a-f0-9]{32}\\z"));
            if (Directory.Exists(full)) Directory.Delete(full, true);
        }
        string[] missing = LaunchDependencyOriginalChecks.Assertions.Keys.Except(LaunchSeen).ToArray();
        Native.Check(missing.Length == 0, "Launch original observable IDs not reached: " + string.Join(", ", missing));
        Console.WriteLine("PASS native launch-dependencies: " + launchAssertions + " assertions across all " + LaunchSeen.Count + " original observable IDs; real Main login port, repair/activation/launch adapters and WPF controls. No game/authentication/HTTP started.");
        Console.WriteLine("PENDING activation:77,80: optional external real Fabric API JAR requires a pinned supplied artifact; nested synthetic real-ZIP/rename/recheck assertions all run here.");
    }

    private static void CheckPartialPlatformLaunch(string folder) {
        // Optional read-only local replay. No external mod binary is required in CI.
        if (Environment.GetEnvironmentVariable("PCLLF_TEST_NEO_PREFLIGHT") is { Length: > 0 } source) {
            foreach (string path in Directory.EnumerateFiles(source, "*.jar"))
                File.Copy(path, Path.Combine(folder, Path.GetFileName(path)));
        } else {
            Jar(folder, "owner.jar", Entries(("META-INF/neoforge.mods.toml",
                "modLoader='javafml'\nloaderVersion='[4,)'\n[[mods]]\nmodId='consumer'\nversion='1.0'\n")));
        }
        var neo = Context("neoforge", "21.1.269");
        neo.JavaVersion = "25.0.3";
        var report = Scan(folder, neo);
        Native.Check(!report.MetadataIncomplete && report.Issues.Count == 0, report.ToSummary());
        var need = new TOnlineDependency { Platform = "Modrinth", Kind = "required", ProjectId = "unmapped" };
        var exact = new TOnlineProject { IsExact = true, Platform = "Modrinth", VersionId = "source" };
        exact.Dependencies.Add(need);
        var file = new TOnlineFile { FullPath = report.Mods.First(m => m.Enabled && !m.IsNested && !m.IsMetadataOnly).RootPath,
            IsSupplementTarget = true, Enabled = true };
        file.Matches.Add(exact);
        report.OnlineFiles.Add(file);
        report.OnlineAttempted = report.OnlineTimedOut = report.OnlineIncomplete = true;
        report.OnlineIndexScope = "all";
        report.OnlineCheckedAtUtc = DateTime.UtcNow;
        var port = (PCLCS.LegacyLaunchDependencyReport)Native.Static("PCL.ModLaunch", "DependencyReport", folder, report, CancellationToken.None)!;
        Native.Check(!port.NeedsAttention, "An unverified, timed-out project lookup blocked a complete NeoForge scan.");
        var plan = port.BuildAutoFill(default);
        Native.Check(plan.ItemsCount == 0 && plan.EnablesCount == 0 && !plan.HasDisableOptions &&
            plan.ReadDetails!().Count() == 0, "The launch host retried or proposed a repair from partial evidence.");
        need.VersionId = "fixed";
        Native.Check(port.NeedsAttention, "An explicit file pin was lost after a timeout.");
        Console.WriteLine($"PASS NeoForge launch preflight, {Directory.GetFiles(folder, "*.jar").Length} files, " +
            $"{report.Mods.Count} declarations, no platform-only repair after timeout, file pin still reviewed.");
    }

    private sealed class LaunchFixture
    {
        internal readonly string Root, Mods, Source, Library, Base;
        internal readonly TContext Context = new() { MinecraftVersion = "1.21.1", LoaderKnown = true };
        internal readonly Dictionary<string, JObject> VersionMap = new(StringComparer.Ordinal);
        internal readonly List<string> Requests = new();
        internal JObject ParentData, LibraryData, BaseData;
        internal JObject? FallbackData;
        internal bool BadLoader, PinFixture, CurseForge, Mixed;
        internal LaunchFixture(string root)
        {
            Root = root; Mods = Path.Combine(root, "mods"); Source = Path.Combine(Mods, "consumer.jar");
            Library = Path.Combine(root, "packages/library.jar"); Base = Path.Combine(root, "packages/base.jar");
            LaunchFabric(Source, "consumer", new JObject { ["lib_core"] = ">=1.0.0" });
            LaunchFabric(Library, "lib_core", new JObject { ["base_core"] = ">=1.0.0" }); LaunchFabric(Base, "base_core");
            Context.LoaderVersions.Add("fabricloader", "0.16.10");
            ParentData = Version(Source, "parent01", "parentv1", new JArray(Required("libproj1"), new JObject { ["project_id"] = "optional", ["dependency_type"] = "optional" }));
            LibraryData = Version(Library, "libproj1", "libver01", new JArray(Required("basepr01")));
            BaseData = Version(Base, "basepr01", "basevr01");
            foreach (JObject data in new[] { ParentData, LibraryData, BaseData }) VersionMap[(string)data["files"]![0]!["hashes"]!["sha1"]!] = data;
        }
        internal TReport Scan() => DependencyCases<TContext, TMod, TDependency, TEdge, TIssue, TImpact, TReport, TOnlineProject, TOnlineDependency, TOnlineFile, TOptions, TCache>.Scan(Mods, Context);
        internal TOptions Options() => new() { Request = Request, Fingerprint = _ => 123u, Cache = new TCache() };
        internal object Plan() => LaunchPlan(Mods, Scan(), Options());
        internal static JObject Required(string project, string? version = null) => new() { ["project_id"] = project, ["version_id"] = version, ["dependency_type"] = "required" };
        internal static JObject Version(string path, string project, string version, JArray? dependencies = null) => new()
        {
            ["id"] = version, ["project_id"] = project, ["name"] = "1.0.0", ["version_number"] = "1.0.0", ["date_published"] = "2026-11-01T00:00:00Z",
            ["version_type"] = "release", ["downloads"] = 10, ["game_versions"] = new JArray("1.21.1"), ["loaders"] = new JArray("fabric"),
            ["dependencies"] = dependencies ?? new JArray(),
            ["files"] = new JArray(new JObject { ["primary"] = true, ["filename"] = project + ".jar", ["url"] = "https://cdn.modrinth.com/data/" + project + ".jar", ["size"] = new FileInfo(path).Length, ["hashes"] = new JObject { ["sha1"] = Hash(path) } })
        };
        private static JObject CfData(string path, int project, int id, params int[] required) => new()
        {
            ["gameId"] = 432, ["modId"] = project, ["id"] = id, ["displayName"] = "1.0.0", ["fileDate"] = "2026-11-01T00:00:00Z", ["releaseType"] = 1, ["downloadCount"] = 10,
            ["fileName"] = project + ".jar", ["fileLength"] = new FileInfo(path).Length, ["fileFingerprint"] = 123, ["isAvailable"] = true,
            ["downloadUrl"] = "https://edge.forgecdn.net/files/2000/" + id + "/" + project + ".jar", ["gameVersions"] = new JArray("1.21.1", "Fabric"),
            ["hashes"] = new JArray(new JObject { ["algo"] = 1, ["value"] = Hash(path) }),
            ["dependencies"] = new JArray(required.Select(value => new JObject { ["modId"] = value, ["relationType"] = 3 }))
        };
        private JToken Request(string url, HttpMethod method, string? body, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Requests.Add(url);
            if (CurseForge || Mixed && url.Contains("curseforge.com", StringComparison.Ordinal))
            {
                if (url.Contains("modrinth.com", StringComparison.Ordinal)) return new JObject();
                if (url.Contains("/fingerprints/", StringComparison.Ordinal)) return new JObject { ["data"] = new JObject { ["exactMatches"] = new JArray(new JObject { ["id"] = 1001, ["file"] = CfData(Source, 1001, 2000001, 1002) }) } };
                JArray projects = new(Enumerable.Range(1001, 3).Select(id => new JObject { ["id"] = id, ["gameId"] = 432, ["classId"] = 6, ["name"] = id == 1001 ? "Consumer" : id == 1002 ? "Core library" : "Base library" }));
                if (url == "https://api.curseforge.com/v1/mods") return new JObject { ["data"] = projects };
                Match match = Regex.Match(url, "/mods/(1002|1003)(/files\\?|$)");
                if (match.Success)
                {
                    int id = int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                    return new JObject { ["data"] = url.Contains("/files?", StringComparison.Ordinal) ? new JArray(id == 1002 ? CfData(Library, 1002, 2000002, 1003) : CfData(Base, 1003, 2000003)) : projects.OfType<JObject>().Single(item => (int)item["id"]! == id) };
                }
                throw new InvalidOperationException("Original launch:113 unexpected CurseForge fixture URL " + url);
            }
            if (url.Contains("curseforge.com", StringComparison.Ordinal)) return new JObject { ["data"] = new JObject { ["exactMatches"] = new JArray() } };
            if (url.Contains("/version_files", StringComparison.Ordinal))
            {
                JObject response = new();
                foreach (string? value in JObject.Parse(body!)["hashes"]!.Values<string>())
                {
                    string hash = value ?? throw new InvalidDataException("Fixture received a non-string hash.");
                    if (VersionMap.TryGetValue(hash, out JObject? data)) response[hash] = data.DeepClone();
                }
                return response;
            }
            if (url.Contains("/projects?", StringComparison.Ordinal)) return new JArray(new[] { ("parent01", "Consumer"), ("pinned01", "Pinned consumer"), ("libproj1", "Core library"), ("basepr01", "Base library") }.Select(pair => new JObject { ["id"] = pair.Item1, ["project_type"] = "mod", ["title"] = pair.Item2 }));
            if (url.EndsWith("/version/libver01", StringComparison.Ordinal)) return LibraryData.DeepClone();
            Match project = Regex.Match(url, "/project/(libproj1|basepr01)(/version\\?|$)");
            if (project.Success)
            {
                string id = project.Groups[1].Value;
                if (!url.Contains("/version?", StringComparison.Ordinal)) return new JObject { ["id"] = id, ["project_type"] = "mod", ["title"] = id == "libproj1" ? "Core library" : "Base library" };
                JObject data = (JObject)(id == "libproj1" ? LibraryData : BaseData).DeepClone();
                if (BadLoader) data["loaders"] = new JArray("forge");
                if (FallbackData is not null && id == "libproj1") return new JArray(FallbackData.DeepClone(), data);
                if (PinFixture && id == "libproj1") { JObject newer = (JObject)data.DeepClone(); newer["id"] = "libver02"; newer["date_published"] = "2026-11-02T00:00:00Z"; return new JArray(newer, data); }
                return new JArray(data);
            }
            throw new InvalidOperationException("Original launch:79 unexpected Modrinth fixture URL " + url);
        }
    }
}

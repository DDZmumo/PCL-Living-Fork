using System.Collections;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using Newtonsoft.Json.Linq;
using PCL;

namespace PCLLF.Native.Facade.Tests;

internal static partial class DependencyCases<TContext, TMod, TDependency, TEdge, TIssue, TImpact, TReport, TOnlineProject, TOnlineDependency, TOnlineFile, TOptions, TCache>
{
    private static void DisableRepairs(string parent)
    {
        string folder = Path.Combine(parent, "conflicting-addons");
        string first = Fabric(folder, "red.jar", "red_addon", "1.0", Obj("""{"breaks":{"blue_addon":"*"}}"""));
        string second = LaunchFabric(Path.Combine(folder, "blue.jar"), "blue_addon");
        PCLCS.LegacyLaunchDependencyPlan Choices(string mods, TReport? source = null) {
            var report = source ?? Scan(mods);
            var port = (PCLCS.LegacyLaunchDependencyReport)Native.Static("PCL.ModLaunch", "DependencyReport", mods, report, CancellationToken.None)!;
            return port.BuildActivation(default);
        }
        var plan = Choices(folder);
        var options = (ModDependencyAutoFill.Plan)plan.Source;
        var view = (GlassModDependencyCheckView)LaunchCheckView(Scan(folder), options);
        Native.Check(plan.ActionText == "选择其一并启动" && options.DisableOptions.Count == 2 && !view.CanConfirm,
            "Either conflicting file can be retained; a choice is required.");
        var buttons = LaunchElements(view).OfType<RadioButton>().ToArray();
        Native.Check(buttons.Length == 2, "Conflict options not shown.");
        buttons[options.DisableOptions.FindIndex(choice => choice.Keep == "red.jar")].IsChecked = true;
        Native.Check(view.CanConfirm && options.SelectedDisable?.Disable == "blue.jar", "Wrong file would be disabled.");
        try { plan.Install(default); throw new InvalidOperationException("Selection bypassed confirmation."); }
        catch (IOException) { }
        plan.ConfirmAuthorReplacement!.Invoke();
        string hash = Hash(second);
        Native.Check(plan.Install(default) == 1 && File.Exists(first) && !File.Exists(second) && Hash(second + ".disabled") == hash &&
            !Scan(folder).HasErrors, "Conflicting file was not disabled safely.");
        File.Move(second + ".disabled", second);
        LaunchFabric(Path.Combine(folder, "keep-red.jar"), "red_user", new JObject { ["red_addon"] = "*" });
        var only = Choices(folder);
        Native.Check(only.ActionText == "禁用并启动" && only.ReadDisableAction!()!.Contains("blue.jar"),
            "A required provider could be disabled.");
        LaunchFabric(Path.Combine(folder, "keep-blue.jar"), "blue_user", new JObject { ["blue_addon"] = "*" });
        Native.Check(!Choices(folder).HasDisableOptions, "Both providers have dependents, neither is safe to disable.");
        only.ConfirmAuthorReplacement!.Invoke();
        try { only.Install(default); throw new InvalidOperationException("Stale selection changed the folder."); }
        catch (IOException) { }
        string broken = Path.Combine(parent, "bad-archive");
        Directory.CreateDirectory(broken);
        File.WriteAllText(Path.Combine(broken, "broken.jar"), "bad archive");
        Native.Check(Choices(broken).ActionText == "禁用并启动", "Corrupt jar not handled.");
        string foreign = Path.Combine(parent, "wrong-loader");
        Jar(foreign, "wrong.jar", Entries(("META-INF/neoforge.mods.toml", NativeDependencyLocalData.Neo)));
        Native.Check(Choices(foreign).ActionText == "禁用并启动", "Wrong loader has no disable action.");
        string duplicates = Path.Combine(parent, "duplicate-versions");
        foreach (var v in new[] { "1", "2", "3" })
            Jar(duplicates, $"lib-{v}.jar", Entries(("META-INF/neoforge.mods.toml",
                $"modLoader='javafml'\nloaderVersion='*'\n[[mods]]\nmodId='shared_lib'\nversion='{v}'")));
        var neo = Context("neoforge", "21.1.217");
        var versions = Choices(duplicates, Scan(duplicates, neo));
        var duplicatePlan = (ModDependencyAutoFill.Plan)versions.Source;
        Native.Check(duplicatePlan.DisableOptions.Count == 3, "Expected three validated versions.");
        duplicatePlan.Choose(duplicatePlan.DisableOptions.FindIndex(choice => choice.Keep == "lib-2.jar"));
        versions.ConfirmAuthorReplacement!.Invoke();
        Native.Check(versions.Install(default) == 2 && Directory.GetFiles(duplicates, "*.jar").Single().EndsWith("lib-2.jar") &&
            !Scan(duplicates, neo).HasErrors, "Wrong duplicate version was retained.");
        string peers = Path.Combine(parent, "platform-conflict");
        string one = LaunchFabric(Path.Combine(peers, "a.jar"), "first_peer");
        string two = LaunchFabric(Path.Combine(peers, "b.jar"), "second_peer");
        var online = Scan(peers);
        online.OnlineFiles.Add(new() { FullPath = one, Enabled = true, IsSupplementTarget = true, Sha1 = Hash(one),
            Matches = [new() { Platform = "Modrinth", ProjectId = "first", IsExact = true, Dependencies = [
                new() { Platform = "Modrinth", ProjectId = "second", Kind = "incompatible", EnabledPaths = [two] }] }] });
        online.OnlineFiles.Add(new() { FullPath = two, Enabled = true, Sha1 = Hash(two),
            Matches = [new() { Platform = "Modrinth", ProjectId = "second", IsExact = true }] });
        Native.Check(!online.HasErrors && Choices(peers, online).ActionText == "选择其一并启动",
            "Exact platform conflict was ignored or classified as a loader error.");
        online.OnlineFiles[1].Sha1 = new string('0', 40);
        Native.Check(!Choices(peers, online).HasDisableOptions, "Outdated evidence offered a platform-only disable.");
        Console.WriteLine("PASS conflict choice, protected dependents, explicit confirmation, stale plans, damaged archive and loader mismatch.");
    }

    private static void MixedCatalogRepair(string parent)
    {
        CheckMissingChain(Path.Combine(parent, "missing-chain"));
        string quoted = Path.Combine(parent, "quoted-fml");
        Jar(quoted, "quoted.jar", Entries(("META-INF/neoforge.mods.toml",
            NativeDependencyLocalData.Neo.Replace("[[dependencies.neo]]", "[[dependencies.\"neo\"]]")
                .Replace("type=\"incompatible\"", "type=\"required\""))));
        var scanned = Scan(quoted, Context("neoforge", "21.1.217"));
        Native.Check(!scanned.MetadataIncomplete && scanned.Issues.Any(issue =>
            issue.IsError && issue.Requirement?.Id == "bad"), "Quoted TOML key lost a required dependency.");
        var f = new LaunchFixture(Path.Combine(parent, "dual-source")) { Mixed = true };
        object both = f.Plan();
        Native.Check(PlanList(both, "Items").Count == 2 &&
            !LaunchViewText(LaunchCheckView(PlanReport(both), both)).Any(text => text.Contains("平台声明待核对")),
            "An identical jar from two catalogs must be offered once without duplicate review.");
        var fault = f.Options();
        var request = fault.Request!;
        fault.Request = (url, method, body, token) => url.Contains("/mods/1002")
            ? throw new HttpRequestException("fixture") : request(url, method, body, token);
        Native.Check(PlanList(LaunchPlan(f.Mods, f.Scan(), fault), "Items").Count == 2,
            "Unreachable secondary catalog erased a working primary plan.");
        f.ParentData["dependencies"] = new JArray();
        object secondary = f.Plan();
        Native.Check(PlanList(secondary, "Items").Count == 2 &&
            PlanList(secondary, "Items").Cast<object>().All(i => (string)Native.Get(i, "Platform")! == "CurseForge"),
            "An empty Modrinth dependency list hid the exact CurseForge requirements.");
        Native.Check(LaunchInstall(secondary, download: (files, _) => {
            File.Copy(f.Library, files[0].LocalPath);
            File.Copy(f.Base, files[1].LocalPath);
        }) == 2 && !f.Scan().HasErrors, "Secondary-catalog install or local recheck failed.");
        var checkedPlan = f.Plan();
        Native.Check(PlanList(checkedPlan, "Items").Count == 0 && PlanReport(checkedPlan).PlatformReviewNotes().Count == 0,
            "Matching local file hashes did not resolve the secondary platform declaration.");
        Console.WriteLine("PASS quoted FML keys, secondary-only prerequisites, catalog outage, cross-catalog SHA-1 deduplication and repair recheck.");
    }

    private static void CheckMissingChain(string folder)
    {
        var f = new LaunchFixture(folder);
        JObject Record(string file, string project) => new() { ["hash"] = "sha1:" + Hash(file), ["identity"] = "modrinth:" + project };
        var document = new JObject {
            ["schema"] = 2, ["complete"] = true,
            ["files"] = new JObject {
                ["mods/consumer.jar"] = Record(f.Source, "parent01"),
                ["mods/original-lib.jar"] = Record(f.Library, "libproj1"),
                ["mods/original-base.jar"] = Record(f.Base, "basepr01")
            }
        };
        var report = (ModDependencyInspector.InspectionReport)(object)f.Scan();
        report.PackOrigin = PCLCS.PackDependencyOrigin.Read(folder, folder, false, _ => document,
            (path, _, _) => "sha1:" + Hash(path));
        var transport = (ModDependencyOnline.LookupOptions)(object)f.Options();
        bool corrupt = true;
        transport.ArchiveRequest = (url, _, _) => {
            var bytes = File.ReadAllBytes(url.Contains("libproj1") ? f.Library : f.Base);
            if (corrupt) bytes[^1] ^= 1;
            return bytes;
        };
        ModDependencyAutoFill.Plan? Plan() => ModDependencyAutoFill.Service.PrepareMissingArchives(f.Mods, report,
            default, _ => null, transport);
        Native.Check(Plan() == null, "Remote bytes with a different hash were accepted.");
        corrupt = false;
        var plan = Plan();
        Native.Check(plan?.Restores.Count == 2 && plan.Restores.All(item => item.SourceLabel == "原包下载源"),
            "Catalog fallback did not resolve the complete original chain.");
        var port = (PCLCS.LegacyLaunchDependencyPlan)Native.Static("PCL.ModLaunch", "DependencyPlan", plan)!;
        port.ConfirmAuthorReplacement!.Invoke();
        Native.Check(port.Install(default) == 2 && !f.Scan().HasErrors &&
            Hash(Path.Combine(f.Mods, "original-lib.jar")) == Hash(f.Library) &&
            Hash(Path.Combine(f.Mods, "original-base.jar")) == Hash(f.Base),
            "Original filenames, hashes or transitive requirements were not restored.");
        Console.WriteLine("PASS exact catalog recovery without a restore point, transitive dependencies and wrong hash refusal.");
    }

    private static void LaunchPlatformActivation(string parent)
    {
        LaunchFixture f = new(Path.Combine(parent, "platform-only-activation"));
        File.Delete(f.Source); File.Delete(f.Library);
        LaunchFabric(f.Source, "consumer");
        LaunchFabric(f.Library, "lib_core", new JObject { ["minecraft"] = ">=1.21", ["fabricloader"] = ">=0.16" });
        f.ParentData = LaunchFixture.Version(f.Source, "parent01", "parentv1", new JArray(LaunchFixture.Required("libproj1")));
        f.LibraryData = LaunchFixture.Version(f.Library, "libproj1", "libver01");
        f.VersionMap.Clear();
        f.VersionMap[Hash(f.Source)] = f.ParentData;
        f.VersionMap[Hash(f.Library)] = f.LibraryData;
        string disabled = Path.Combine(f.Mods, "library.jar.disabled"); File.Copy(f.Library, disabled);
        Native.Check(!f.Scan().HasErrors, "Platform-only fixture accidentally has an embedded missing dependency.");
        object plan = f.Plan();
        Native.Check(PlanList(plan, "Enables").Count == 1 && PlanList(plan, "Items").Count == 0,
            "Exact platform-required compatible disabled dependency has no enable action: " + string.Join("; ", PlanNotes(plan)));
        TReport evidence = PlanReport(plan);
        string[] captions = LaunchViewText(LaunchCheckView(evidence, plan)).ToArray();
        Native.Check(captions.Any(text => text.StartsWith("可启用", StringComparison.Ordinal)) &&
            !captions.Any(text => text.StartsWith("平台声明与本地状态", StringComparison.Ordinal)),
            "A safely repairable platform dependency is duplicated as manual review.");
        string duplicate = Path.Combine(f.Mods, "another-library.jar.disabled"); File.Copy(disabled, duplicate);
        Native.Check(PlanList(f.Plan(), "Enables").Count == 0, "Ambiguous disabled candidates were automatically enabled."); File.Delete(duplicate);
        File.AppendAllText(disabled, "changed-after-lookup");
        Native.Check(PlanList(ActivationPlan(f.Mods, evidence), "Enables").Count == 0, "Stale online identity authorized a changed disabled file.");
        File.Copy(f.Library, disabled, true);
        TOnlineDependency required = evidence.OnlineFiles.Single(file => file.Enabled).Matches.First(match => match.IsExact).Dependencies.Single();
        required.VersionId = "different-version";
        Native.Check(PlanList(ActivationPlan(f.Mods, evidence), "Enables").Count == 0, "A different pinned platform version was automatically enabled."); required.VersionId = "";
        plan = f.Plan();
        Native.Check(LaunchInstall(plan) == 1 && !File.Exists(disabled) && File.Exists(Path.Combine(f.Mods, "library.jar")),
            "Platform-only dependency was not enabled by the actual repair transaction.");
        Native.Check(PlanReport(f.Plan()).PlatformReviewNotes().Count == 0, "Enabled dependency still triggers platform review after a fresh check.");
        File.Delete(Path.Combine(f.Mods, "library.jar"));
        void RewriteLibrary(JObject dependencies) {
            File.Delete(f.Library); LaunchFabric(f.Library, "lib_core", dependencies);
            f.LibraryData = LaunchFixture.Version(f.Library, "libproj1", "libver01");
            f.VersionMap.Clear(); f.VersionMap[Hash(f.Source)] = f.ParentData; f.VersionMap[Hash(f.Library)] = f.LibraryData;
            File.Copy(f.Library, disabled, true);
        }
        RewriteLibrary(new JObject { ["minecraft"] = ">=1.22" });
        Native.Check(PlanList(f.Plan(), "Enables").Count == 0, "Platform metadata concealed an incompatible embedded Minecraft requirement.");
        RewriteLibrary(new JObject { ["fabricloader"] = ">=99.0" });
        Native.Check(PlanList(f.Plan(), "Enables").Count == 0, "Platform metadata concealed an incompatible loader requirement.");
        RewriteLibrary(new JObject { ["base_core"] = "*" });
        Native.Check(PlanList(f.Plan(), "Enables").Count == 0, "A disabled dependency with missing required children was automatically enabled.");
        RewriteLibrary(new JObject());
        ((JArray)f.ParentData["dependencies"]!).Add(new JObject { ["project_id"] = "libproj1", ["dependency_type"] = "incompatible" });
        Native.Check(PlanList(f.Plan(), "Enables").Count == 0, "A platform-declared incompatible disabled file was automatically enabled.");
        Console.WriteLine("PASS exact platform-only dependency: enable/transaction/recheck and no duplicate review; ambiguity, stale identity, fixed version, game/loader/child requirements and platform conflicts remain guarded.");
    }

    private static object LaunchRepair(LaunchFixture f)
    {
        TReport report = f.Scan(); LD(82, report.HasErrors);
        Native.Call(LaunchSession, "Accept", null, f.Mods, report);
        LD(84, LaunchAccepted(f.Mods, f.Scan()));
        f.Context.JavaVersion = "21.0.2"; LD(85, !LaunchAccepted(f.Mods, f.Scan())); f.Context.JavaVersion = null;
        Native.Call(LaunchSession, "SettingsChanged", null); LD(87, !LaunchAccepted(f.Mods, f.Scan()));
        LD(88, Native.Call(Inspector, "MatchVersion", null, "1.21.1", "[1.21.1,1.21.1]", "maven")!.ToString() == "Satisfied");
        foreach ((string version, string expected) in new[] { ("0.8.7", "Satisfied"), ("0.8.11", "Satisfied"), ("0.8.12", "Satisfied"), ("0.8.14", "Satisfied"), ("0.9.0", "Unsatisfied") })
            LD(89, Native.Call(Inspector, "MatchVersion", null, version, "0.8.x", "fabric")!.ToString() == expected, version);
        foreach ((string version, string expected) in new[] { ("1.21.1", "Satisfied"), ("1.21-beta.1", "Satisfied"), ("1.21.2-alpha.1", "Unsatisfied"), ("1.21.2", "Unsatisfied"), ("1.20.6", "Unsatisfied") })
            LD(90, Native.Call(Inspector, "MatchVersion", null, version, ">=1.21- <1.21.2-", "fabric")!.ToString() == expected, version);
        object plan = f.Plan(); LD(92, PlanList(plan, "Items").Count == 2, string.Join("; ", PlanNotes(plan)));
        LD(93, !f.Requests.Any(url => url.Contains("project/optional", StringComparison.Ordinal)));

        string pinned = LaunchFabric(Path.Combine(f.Mods, "pinned-consumer.jar"), "pinned_consumer", new JObject { ["lib_core"] = ">=1.0.0" });
        JObject pinnedData = LaunchFixture.Version(pinned, "pinned01", "pinnedv1", new JArray(LaunchFixture.Required("libproj1", "libver01")));
        string pinnedHash = Hash(pinned); f.VersionMap[pinnedHash] = pinnedData; f.PinFixture = true;
        object pinnedPlan = f.Plan();
        LD(98, PlanList(pinnedPlan, "Items").Count == 2 && PlanList(pinnedPlan, "Items").Cast<object>().Any(item => (string)Native.Get(item, "ProjectId")! == "libproj1" && PlanVersion(item).Id == "libver02"));
        f.ParentData["dependencies"]![0]!["version_id"] = "libver01"; pinnedPlan = f.Plan();
        LD(101, PlanList(pinnedPlan, "Items").Count == 2 && PlanList(pinnedPlan, "Items").Cast<object>().Any(item => (string)Native.Get(item, "ProjectId")! == "libproj1" && PlanVersion(item).Id == "libver02"));
        f.ParentData["dependencies"]![0]!["version_id"] = null;
        f.PinFixture = false; f.VersionMap.Remove(pinnedHash); File.Delete(pinned);
        f.CurseForge = true;
        object cfPlan = f.Plan();
        LD(116, PlanList(cfPlan, "Items").Count == 2 && PlanList(cfPlan, "Items").Cast<object>().All(item => (string)Native.Get(item, "Platform")! == "CurseForge"), string.Join("; ", PlanNotes(cfPlan)));
        f.CurseForge = false;

        Action<List<ModNet.NetFile>, CancellationToken> download = (files, token) =>
        {
            for (int i = 0; i < files.Count; i++) { token.ThrowIfCancellationRequested(); File.Copy(i == 0 ? f.Library : f.Base, files[i].LocalPath); }
        };
        string before = Hash(f.Source, "SHA256");
        Action<List<ModNet.NetFile>, CancellationToken> badDownload = (files, _) => { foreach (var file in files) File.WriteAllText(file.LocalPath, "bad"); };
        LaunchReject("launch", 122, () => LaunchInstall(plan, download: badDownload));
        using (CancellationTokenSource cancel = new())
        {
            cancel.Cancel(); LaunchReject("launch", 123, () => LaunchInstall(plan, cancel.Token, download));
        }
        string collision = Path.Combine(f.Mods, "basepr01.jar"); Directory.CreateDirectory(collision);
        LaunchReject("launch", 125, () => LaunchInstall(plan, download: download));
        LD(126, !File.Exists(Path.Combine(f.Mods, "libproj1.jar"))); Directory.Delete(collision);
        int count = LaunchInstall(plan, download: download);
        LD(128, count == 2 && !f.Scan().HasErrors && Hash(f.Source, "SHA256") == before);
        LD(129, PlanList(f.Plan(), "Items").Count == 0);
        File.Delete(Path.Combine(f.Mods, "libproj1.jar")); File.Delete(Path.Combine(f.Mods, "basepr01.jar"));
        f.BadLoader = true; object unavailable = f.Plan(); LD(131, PlanList(unavailable, "Items").Count == 0); f.BadLoader = false;

        byte[] sourceBytes = File.ReadAllBytes(f.Source); Dictionary<string, JObject> savedMap = new(f.VersionMap);
        File.Delete(f.Source); LaunchFabric(f.Source, "consumer", new JObject { ["lib_core"] = ">=2.0.0" });
        JObject incompatible = LaunchFixture.Version(f.Source, "parent01", "parentv1", new JArray(LaunchFixture.Required("libproj1")));
        f.VersionMap[Hash(f.Source)] = incompatible;
        object invalidPlan = f.Plan(); LaunchReject("launch", 137, () => LaunchInstall(invalidPlan, download: download));
        LD(138, !File.Exists(Path.Combine(f.Mods, "libproj1.jar")));
        File.WriteAllBytes(f.Source, sourceBytes); LaunchRestoreMap(f, savedMap);
        savedMap = new(f.VersionMap); File.Delete(f.Source); LaunchFabric(f.Source, "consumer", new JObject { ["lib_core"] = ">=1.0.0 <2.0.0" });
        JObject range = LaunchFixture.Version(f.Source, "parent01", "parentv1", new JArray(LaunchFixture.Required("libproj1")));
        f.VersionMap[Hash(f.Source)] = range;
        string newer = Jar(Path.Combine(f.Root, "packages"), "newer.jar", Entries(("fabric.mod.json", """{"schemaVersion":1,"id":"lib_core","name":"Core library","version":"2.0.0","depends":{"base_core":">=1.0.0"}}""")));
        f.FallbackData = LaunchFixture.Version(newer, "libproj1", "libver02", new JArray(LaunchFixture.Required("basepr01")));
        f.FallbackData["date_published"] = "2026-11-02T00:00:00Z"; f.FallbackData["files"]![0]!["filename"] = "lib-newer.jar";
        object fallbackPlan = f.Plan(); int fallbackAttempts = 0;
        Action<List<ModNet.NetFile>, CancellationToken> fallbackDownload = (files, token) =>
        {
            fallbackAttempts++;
            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                string source = file.LocalPath.EndsWith("-lib-newer.jar", StringComparison.Ordinal) ? newer : file.LocalPath.EndsWith("-basepr01.jar", StringComparison.Ordinal) ? f.Base : f.Library;
                File.Copy(source, file.LocalPath);
            }
        };
        LaunchInstall(fallbackPlan, download: fallbackDownload);
        LD(148, fallbackAttempts == 2 && !f.Scan().HasErrors && !File.Exists(Path.Combine(f.Mods, "lib-newer.jar")));
        File.Delete(Path.Combine(f.Mods, "libproj1.jar")); File.Delete(Path.Combine(f.Mods, "basepr01.jar"));
        File.WriteAllBytes(f.Source, sourceBytes); LaunchRestoreMap(f, savedMap); f.FallbackData = null;
        plan = f.Plan(); LaunchFabric(Path.Combine(f.Mods, "new.jar"), "new_mod");
        LaunchReject("launch", 150, () => LaunchInstall(plan, download: download)); File.Delete(Path.Combine(f.Mods, "new.jar"));
        string disabled = Path.Combine(f.Mods, "libproj1.jar.disabled"); File.Copy(f.Library, disabled);
        object disabledPlan = f.Plan(); LD(151, PlanNotes(disabledPlan).Any(note => note.Contains("已安装但被禁用", StringComparison.Ordinal)));
        LD(152, !string.Join(" ", PlanNotes(disabledPlan)).Contains("libproj1 已安装", StringComparison.Ordinal));
        File.Delete(disabled);
        Console.WriteLine("PASS launch original 39..152: real Main login/session and complete controlled Modrinth/CurseForge repair; real checksum/cancel/collision/rollback/range-fallback/stale/disabled cases, no HTTP.");
        return unavailable;
    }

    private static void LaunchRestoreMap(LaunchFixture fixture, Dictionary<string, JObject> saved)
    {
        fixture.VersionMap.Clear(); foreach (var item in saved) fixture.VersionMap.Add(item.Key, item.Value);
    }
}

using System.Net.Http;
using Newtonsoft.Json.Linq;
using PCLCS;
using Local = PCLCS.LocalResourceFileData<PCLCS.ResourceProjectModel,PCLCS.ResourceVersionModel>;

namespace PCLLF.Native.Facade.Tests;

internal static class LocalResourceUpdateDiscoveryChecks {
    private sealed class ShortReads(byte[] bytes, long? reportedLength = null) : MemoryStream(bytes, false) {
        public override long Length => reportedLength ?? base.Length;
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, 3));
    }
    private static void CheckFingerprint(string root) {
        var file = new FileInfo(Path.Combine(root, "fingerprint.JAR"));
        byte[] source = new byte[2 * 1024 * 1024 + 3];
        new Random(72).NextBytes(source);
        File.WriteAllBytes(file.FullName, source);
        byte[] original = source.ToArray();
        uint expected = Local.Fingerprint(source.Where(b => b is not (9 or 10 or 13 or 32)).ToArray());
        int opens = 0;
        var services = new LocalResourceFileServices<ResourceProjectModel, ResourceVersionModel> {
            ReadHashCache = _ => "", WriteHashCache = (_, _) => { },
            OpenFingerprintStream = path => { opens++; return MeloongCore.FileUtils.ReadAsStream(path); },
            ReadBytes = _ => source
        };
        var entry = new Local(file, services);
        long before = GC.GetAllocatedBytesForCurrentThread();
        uint actual = entry.CurseForgeHash;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Native.Check(entry.IsEnabled && actual == expected && entry.CurseForgeHash == expected && opens == 1,
            "Resource fingerprint changed or re-opened an unchanged JAR.");
        Native.Check(allocated < source.Length / 2, "Fingerprint allocated a JAR-sized buffer.");
        for (int tail = 0; tail < 4; tail++) {
            byte[] bytes = new byte[] { 9, 1, 13, 2, 32, 3, 10, 4, 5, 6, 7 }.Take(8 + tail).ToArray();
            services.OpenFingerprintStream = _ => new ShortReads(bytes);
            Native.Check(new Local(file, services).CurseForgeHash == Local.Fingerprint(bytes.Where(b => b is not (9 or 10 or 13 or 32)).ToArray()),
                "Short reads lost a partial fingerprint word.");
        }
        int checks = 0, writes = 0;
        services.WriteHashCache = (_, _) => writes++;
        services.OpenFingerprintStream = _ => new ShortReads(source);
        var interrupted = new Local(file, services);
        try {
            interrupted.GetCurseForgeHash(() => ++checks == 5);
            throw new InvalidOperationException("Hashing ignored cancellation.");
        } catch (OperationCanceledException) { }
        Native.Check(writes == 0, "Cancellation published a partial fingerprint.");
        services.OpenFingerprintStream = null;
        Native.Check(interrupted.CurseForgeHash == expected && writes == 1 && original.SequenceEqual(source),
            "The fallback reader mutated an injected byte array.");
        Console.WriteLine($"PASS resource fingerprint: {source.Length} input bytes, {allocated} thread-allocated bytes, {opens} file open.");
    }

    internal static void Run(string fixtureRoot) {
        ModFileDiscoveryChecks.Run(fixtureRoot);
        CheckFingerprint(fixtureRoot);
        foreach (string scenario in new[] { "mr-narrower", "mr-broader", "mr-wrong-loader", "mr-wrong-game", "mr-secondary-file", "cross-platform-dates", "cf-broader", "cf-wrong-loader", "cf-null-url", "cf-empty-url", "cf-whitespace-url", "cf-missing-url", "cf-unavailable", "cf-cached-null-url", "cf-cached-unavailable", "cf-cached-offline", "both-newest", "both-reversed", "both-identical", "cf-clear-cache", "cf-canceled-write" }) {
            string folder=Path.Combine(fixtureRoot,"mod-update-discovery",scenario); Directory.CreateDirectory(Path.Combine(folder,"Cache"));
            string file=Path.Combine(folder,"installed.jar"); File.WriteAllText(file,"owned update fixture");
            string installedHash=new('a',40), newHash=new('b',40);
            var versionServices=new ResourceVersionServices { MirrorUrl=url=>url,DebugMode=()=>false,ImageRoot=()=>"" };
            ResourceVersionModel ReadVersion(JObject raw,ResourceTypes kind)=>ResourceVersionRules.FromPlatformJson(raw,kind,()=>new ResourceVersionModel(versionServices));
            var projectServices=new ResourceProjectServices { StoreCache=_=>{},ReadVersion=(raw,kind)=>ReadVersion(raw,kind),AllDrops=()=>new List<int>() };
            var services=new LocalResourceFileServices<ResourceProjectModel,ResourceVersionModel> {
                ReadHashCache=key=>key.EndsWith("-C",StringComparison.Ordinal)?"17":installedHash,
                WriteHashCache=(_,_)=>{},ReadBytes=_=>new byte[] {1,2,3},Sha1=_=>installedHash,
                ReadProject=raw=>new ResourceProjectModel(raw,projectServices),ReadVersion=raw=>ResourceVersionRules.FromCacheJson<ResourceVersionModel,ResourceReleaseTypes>(raw,()=>new ResourceVersionModel(versionServices)),
                HideUpdates=()=>false,DisableInstanceUpdates=()=>false
            };
            var entry=new Local(new FileInfo(file),services);
            // The native cache API uses hashed keys, so pin the two computed content hashes only.
            Native.Set(entry,"_ModrinthHash",installedHash); Native.Set(entry,"_CurseForgeHash",(uint?)17);
            bool cfOnly=scenario.StartsWith("cf-",StringComparison.Ordinal);
            bool both = scenario.StartsWith("both-", StringComparison.Ordinal);
            bool offline = scenario == "cf-cached-offline";
            var oldLoaders=scenario=="mr-narrower"?new JArray("fabric","quilt"):new JArray("fabric");
            var newLoaders=scenario=="mr-broader"?new JArray("fabric","quilt"):scenario=="mr-wrong-loader"?new JArray("forge"):new JArray("fabric");
            JObject oldMr=Mr("old",oldLoaders,installedHash,"2026-10-01T00:00:00Z","1.20.1");
            if(scenario=="mr-secondary-file") {
                ((JArray)oldMr["files"]!).AddFirst(new JObject { ["filename"]="unrelated.jar",["url"]="https://example.invalid/unrelated.jar",["size"]=3,["hashes"]=new JObject { ["sha1"]=new string('c',40) } });
            }
            JObject nextMr=Mr("next",newLoaders,newHash,"2026-10-02T00:00:00Z",scenario=="mr-wrong-game"?"1.21.1":"1.20.1");
            JObject oldCf=Cf("100001",new JArray("1.20.1",cfOnly?"Forge":"Fabric"),installedHash,scenario=="cross-platform-dates"?"2026-10-03T00:00:00Z":"2026-10-01T00:00:00Z");
            string nextId = scenario == "cf-broader" ? "12345678901234567001" : "10406712";
            JObject nextCf=Cf(nextId,scenario=="cf-wrong-loader"?new JArray("1.20.1","NeoForge"):new JArray("1.20.1","Forge","NeoForge"),newHash,"2026-10-04T00:00:00Z");
            if (both) {
                nextCf["gameVersions"] = new JArray("1.20.1", "Fabric");
                if (scenario != "both-identical") nextMr["files"]![0]!["hashes"]!["sha1"] = new string('d', 40);
            }
            var cache = new JObject { ["version"] = Versions.LocalModCacheVersion };
            bool cachedUpdate = scenario.StartsWith("cf-cached-", StringComparison.Ordinal);
            string cachedLog = $"https://www.curseforge.com/minecraft/mc-mods/fixture/files/{nextId}";
            if (cachedUpdate) {
                entry.UpdateFile = ReadVersion(nextCf, ResourceTypes.Mod);
                entry.ChangelogUrls.Add(cachedLog);
            }
            if (scenario is "cf-null-url" or "cf-cached-null-url") nextCf["downloadUrl"] = null;
            if (scenario == "cf-empty-url") nextCf["downloadUrl"] = "";
            if (scenario == "cf-whitespace-url") nextCf["downloadUrl"] = "  \t";
            if (scenario == "cf-missing-url") nextCf.Remove("downloadUrl");
            if (scenario is "cf-unavailable" or "cf-cached-unavailable") nextCf["isAvailable"] = false;
            var target=new McVersion("1.20.1",true); target.ModLoaderVersions[cfOnly?ModLoaders.Forge:ModLoaders.Fabric]="fixture";
            string cacheKey = installedHash + target.VanillaName + (int)target.ModLoaders;
            if (cachedUpdate) {
                cache[cacheKey] = entry.ToJson();
                entry.UpdateFile = null;
                entry.ChangelogUrls.Clear();
            }
            string cachePath = Path.Combine(folder, @"Cache\LocalMod.json");
            if (cachedUpdate) MeloongCore.FileUtils.Write(cachePath, cache.ToString());
            if (scenario == "cf-broader") {
                // A different folder finished migrating the shared cache after this load took its snapshot.
                MeloongCore.FileUtils.Write(cachePath, new JObject { ["version"] = Versions.LocalModCacheVersion,
                    ["other-folder"] = new JObject { ["OnlineDataLoaded"] = true } }.ToString());
            }
            bool canceled = false;
            string GetTempPath() {
                if (scenario == "cf-canceled-write") canceled = true;
                return folder + Path.DirectorySeparatorChar;
            }
            var warnings=new List<Exception>(); var queued=new List<Action>(); var requests=new List<(string Url,string? Body)>();
            JToken Request(string url,HttpMethod? method,string? body,string? contentType) {
                requests.Add((url,body));
                if(url=="https://api.modrinth.com/v2/version_files")return cfOnly?new JObject():new JObject { [installedHash]=oldMr };
                if(url.StartsWith("https://api.modrinth.com/v2/projects?",StringComparison.Ordinal))return new JArray(new JObject {
                    ["id"]="fixture-project",["slug"]="fixture",["title"]="Fixture",["description"]="Fixture",["updated"]="2026-10-02T00:00:00Z",["downloads"]=1,
                    ["icon_url"]="",["project_type"]="mod",["categories"]=new JArray(),["game_versions"]=new JArray("1.20.1") });
                if(url=="https://api.modrinth.com/v2/version_files/update_individual")return new JObject { [installedHash]=nextMr };
                if(url=="https://api.curseforge.com/v1/fingerprints/432")return new JObject { ["data"]=new JObject { ["exactMatches"]=cfOnly||both||scenario=="cross-platform-dates"?new JArray(new JObject { ["id"]=123,["file"]=oldCf }):new JArray() } };
                if(url=="https://api.curseforge.com/v1/mods")return new JObject { ["data"]=new JArray(new JObject {
                    ["id"]=123,["slug"]="fixture",["name"]="Fixture",["summary"]="Fixture",["dateReleased"]="2026-10-03T00:00:00Z",["downloadCount"]=1,["logo"]=new JObject(),["categories"]=new JArray(),
                    ["links"]=new JObject { ["websiteUrl"]="https://www.curseforge.com/minecraft/mc-mods/fixture" },
                    ["latestFilesIndexes"]=cfOnly||both?new JArray(new JObject { ["gameVersion"]="1.20.1",["modLoader"]=both?4:1,["fileId"]=JToken.Parse(nextId) }):new JArray() }) };
                if (scenario == "cf-clear-cache" && url == "https://api.curseforge.com/v1/mods/files") {
                    MeloongCore.FileUtils.Write(cachePath, cache.ToString());
                    LocalModCacheSync.Clear(cachePath);
                }
                if (offline && url == "https://api.curseforge.com/v1/mods/files") throw new IOException("Simulated outage");
                if(url=="https://api.curseforge.com/v1/mods/files")return new JObject { ["data"]=new JArray(nextCf) };
                throw new InvalidOperationException("Unexpected update request: "+url);
            }
            var host=new LocalResourceLoaderHost<Local,ResourceProjectModel,ResourceVersionModel> {
                Request=Request,ProjectCache=()=>new(),CreateProject=raw=>new ResourceProjectModel(raw,projectServices),ReadVersion=ReadVersion,
                StartThread=(action,_)=> { queued.Add(action); if(queued.Count==2) { if(scenario is "cross-platform-dates" or "both-reversed") { queued[1]();queued[0](); } else { queued[0]();queued[1](); } } return Thread.CurrentThread; },
                TempPath=GetTempPath,DebugMode=()=>false,CacheVersion=()=>Versions.LocalModCacheVersion,
                Info=_=>{},Warning=_=>{},WarnQuiet=_=>{},Trace=_=>{},Warn=(error,_)=>warnings.Add(error),IsUpdateFilter=()=>false,RefreshBars=()=>{},RefreshUi=()=>{}
            };
            new LocalResourceLoaderEngine<Local,ResourceProjectModel,ResourceVersionModel>(host).LoadOnline(new LocalResourceOnlineTask<Local> {
                Input=()=>(new List<Local> {entry},cache,target),OwnsSnapshot=true,IsCanceled=()=>canceled,IsCanceledWithThread=_=>false });
            Native.Check(warnings.Count==(offline ? 1 : 0),"Update discovery failed for "+scenario+": "+string.Join(";",warnings.Select(error=>error.Message)));
            if (scenario is "cf-clear-cache" or "cf-canceled-write") {
                Native.Check(!File.Exists(cachePath), "An obsolete request repopulated the cache for " + scenario);
                continue;
            }
            bool expected=cfOnly ? offline || scenario=="cf-broader" : scenario is not ("mr-wrong-loader" or "mr-wrong-game");
            Native.Check(entry.HasUpdate==expected,"Update detection for "+scenario+" expected "+expected+" but found "+entry.HasUpdate);
            if (both) {
                int sources = scenario == "both-identical" ? 2 : 1;
                Native.Check(entry.UpdateFile?.Id == nextId && entry.ChangelogUrls.Count == sources &&
                    entry.UpdateFile.DownloadUrls!.Count == sources, "Incorrect platform selection for " + scenario);
            }
            if (cachedUpdate) {
                // The singleton loader no longer owns the whole document after restoring a row.
                Native.Check(!cache.HasValues, "The transient online snapshot was retained.");
                var saved = JObject.Parse(MeloongCore.FileUtils.TryReadAsString(cachePath)!);
                var restored = new Local(new FileInfo(file), services);
                restored.FromJson((JObject)saved[cacheKey]!);
                Native.Check(restored.Project?.Id == "123" && restored.OnlineDataLoaded == !offline,
                    "Refresh result was not persisted for " + scenario);
                if (offline) {
                    Native.Check(restored.UpdateFile?.Id == nextId && restored.UpdateFile.Hash == newHash &&
                        restored.ChangelogUrls.SequenceEqual(new[] { cachedLog }),
                        "Lookup failure removed the cached update or its changelog");
                } else {
                    Native.Check(!restored.HasUpdate && restored.ChangelogUrls.Count == 0,
                        "Stale update persisted for " + scenario);
                }
                Native.Check(entry.OnlineDataLoaded == restored.OnlineDataLoaded &&
                    entry.ChangelogUrls.SequenceEqual(restored.ChangelogUrls) && entry.UpdateFile?.Id == restored.UpdateFile?.Id,
                    "Update state differs after reloading " + scenario);
            }
            if (scenario == "cf-broader") {
                // Simulate a cache from before the fields were split, then read it with both schemas.
                JObject project = entry.Project!.ToJson();
                project.Remove("CurseForgeFileIdsV2");
                project["CurseForgeFileIds"] = new JArray(JToken.Parse(nextId), 10406712);
                JObject migrated = new ResourceProjectModel(project, projectServices).ToJson();
                List<int> oldReader = ((JArray)migrated["CurseForgeFileIds"]!).Select(id => id.ToObject<int>()).ToList();
                var roundTrip = new ResourceProjectModel(migrated, projectServices);
                List<int>? legacy = roundTrip.CurseForgeFileIds;
                Native.Check(oldReader.Single() == 10406712 && legacy?.Single() == 10406712 &&
                    roundTrip.AllCurseForgeFileIds!.Select(id => id.ToString()).SequenceEqual(new[] { nextId, "10406712" }),
                    "File ID cache round trip lost precision or legacy compatibility");
                JObject saved = JObject.Parse(MeloongCore.FileUtils.TryReadAsString(cachePath)!);
                Native.Check(saved["other-folder"]?["OnlineDataLoaded"]?.ToObject<bool>() == true &&
                    saved[cacheKey]?["Project"]?["CurseForgeFileIds"] is JArray { Count: 0 } &&
                    saved[cacheKey]?["Project"]?["CurseForgeFileIdsV2"]?[0]?.ToString() == nextId &&
                    (string?)saved[cacheKey]?["UpdateFile"]?["Id"] == nextId, "Concurrent cache entry or large file ID was lost");
                Native.Check(requests.Any(request => request.Url.EndsWith("/mods/files", StringComparison.Ordinal) &&
                    JObject.Parse(request.Body!)["fileIds"]![0]!.ToString() == nextId), "File ID changed in the batch request");

                // Start with the real update just found. A truncated stream reporting
                // 2 GiB and a missing SHA-1 must not invalidate the other rows.
                var oldUpdate = entry.UpdateFile;
                services.ReadHashCache = _ => "";
                services.OpenFingerprintStream = _ => new ShortReads(new byte[] { 1, 2 }, 1L << 31);
                services.Sha1 = _ => throw new IOException("Unreadable fixture");
                Native.Set(entry, "_CurseForgeHash", null);
                Local Peer(string name, uint? fingerprint) {
                    string path = Path.Combine(folder, name);
                    File.WriteAllText(path, name);
                    var peer = new Local(new FileInfo(path), services);
                    if (fingerprint.HasValue) {
                        Native.Set(peer, "_ModrinthHash", new string(fingerprint == 17 ? 'e' : 'f', 40));
                        Native.Set(peer, "_CurseForgeHash", fingerprint);
                    }
                    return peer;
                }
                var first = Peer("first.jar", 17);
                var last = Peer("last.jar", 17);
                var missing = Peer("missing.jar", null);
                var other = Peer("other.jar", 19);
                var mixed = new List<Local> { first, entry, missing, other, last };
                queued.Clear();
                requests.Clear();
                new LocalResourceLoaderEngine<Local,ResourceProjectModel,ResourceVersionModel>(host).LoadOnline(new LocalResourceOnlineTask<Local> {
                    Input = () => (mixed, new JObject(), target), IsCanceled = () => false, IsCanceledWithThread = _ => false });
                var fingerprints = JObject.Parse(requests.Single(r => r.Url.EndsWith("/fingerprints/432", StringComparison.Ordinal)).Body!)["fingerprints"]!;
                Native.Check(fingerprints.Values<uint>().Order().SequenceEqual(new uint[] { 17, 19 }) &&
                    first.OnlineDataLoaded && last.OnlineDataLoaded && first.HasUpdate && last.HasUpdate,
                    "A failed fingerprint dropped healthy or duplicate matches.");
                saved = JObject.Parse(MeloongCore.FileUtils.TryReadAsString(cachePath)!);
                Native.Check(warnings.Count == 2 && warnings.All(w => w is IOException) && !missing.OnlineDataLoaded &&
                    !entry.OnlineDataLoaded && ReferenceEquals(oldUpdate, entry.UpdateFile) &&
                    (bool?)saved[cacheKey]?["OnlineDataLoaded"] == false && (string?)saved[cacheKey]?["UpdateFile"]?["Id"] == nextId,
                    "A failed local read discarded or confirmed a cached update.");
                var failedCopy = Peer("failed-copy.jar", null);
                Native.Set(failedCopy, "_ModrinthHash", first.ModrinthHash);
                failedCopy.Project = first.Project;
                string sharedKey = first.ModrinthHash + target.VanillaName + (int)target.ModLoaders;
                foreach (var copies in new[] { new List<Local> { first, failedCopy }, new List<Local> { failedCopy, first } }) {
                    queued.Clear();
                    warnings.Clear();
                    new LocalResourceLoaderEngine<Local,ResourceProjectModel,ResourceVersionModel>(host).LoadOnline(new LocalResourceOnlineTask<Local> {
                        Input = () => (copies, new JObject(), target), OwnsSnapshot = true,
                        IsCanceled = () => false, IsCanceledWithThread = _ => false });
                    saved = JObject.Parse(MeloongCore.FileUtils.TryReadAsString(cachePath)!);
                    Native.Check(first.OnlineDataLoaded && !failedCopy.OnlineDataLoaded && warnings.Count == 1 &&
                        (bool?)saved[sharedKey]?["OnlineDataLoaded"] == true && (string?)saved[sharedKey]?["UpdateFile"]?["Id"] == nextId,
                        "A failed duplicate overwrote the successful lookup for the same content.");
                }
                int confirmations = 0;
                warnings.Clear();
                requests.Clear();
                JObject? exportVersions = null;
                var export = new ModpackExportPipeline<object, Local, ResourceProjectModel, ResourceVersionModel>(new() {
                    InfoLog = _ => { }, Warn = host.Warn,
                    StartThread = (run, _) => { run(); return Thread.CurrentThread; },
                    Confirm = (_, _, _, _) => { confirmations++; return 1; },
                    Request = (url, method, body, type) => exportVersions is not null && url == "https://api.modrinth.com/v2/version_files"
                        ? exportVersions : Request(url, method, body, type)
                });
                oldCf["hashes"]![0]!["value"] = first.ModrinthHash;
                Dictionary<Local, List<string>> matches = new();
                void Lookup(List<Local> inputs) => export.Online(new() { CheckHostedAssets = true }, new() {
                    Input = () => inputs, Output = () => matches, SetOutput = files => matches = files,
                    IsCanceled = () => false, Progress = () => 0, SetProgress = _ => { }
                });
                Lookup(mixed);
                Native.Check(confirmations == 1 && warnings.Count == 2 && requests.Count == 2 &&
                    matches.Count == 2 && matches.ContainsKey(first) && matches.ContainsKey(last),
                    "Partial export did not retain its confirmation or the healthy hosted copies.");
                oldCf.Remove("hashes");
                Lookup([first, last]);
                Native.Check(matches.Count == 2, "Identical copies lost their unambiguous CurseForge match.");
                var collision = Peer("collision.jar", 17);
                Native.Set(collision, "_ModrinthHash", installedHash);
                ((JArray)oldMr["files"]!).AddFirst(new JObject {
                    ["url"] = "https://example.invalid/unrelated.jar", ["hashes"] = new JObject { ["sha1"] = newHash }
                });
                exportVersions = new JObject { [installedHash] = oldMr };
                foreach (var copies in new[] { new List<Local> { first, collision }, new List<Local> { collision, first } }) {
                    Lookup(copies);
                    Native.Check(matches.Count == 1 && matches[collision].Single() == "https://example.invalid/old.jar",
                        "An ambiguous fingerprint overrode a secondary Modrinth file or guessed a download for another file.");
                }
            }
            if(expected)Native.Check(entry.UpdateFile?.Hash==newHash,"The update candidate is not the newer file for "+scenario);
            if(scenario=="mr-narrower")Native.Check(JObject.Parse(requests.Single(request=>request.Url.EndsWith("update_individual",StringComparison.Ordinal)).Body!)["hashes"]![0]!["loaders"]!.Values<string>().SequenceEqual(new[] {"fabric"}),"The update query uses the installed artifact's old loader set instead of the selected instance.");
        }
        Console.WriteLine("PASS native mod update discovery: selected loader/version, changed support sets, secondary hash files, cross-platform dates and incompatible candidate rejection.");
    }
    private static JObject Mr(string id,JArray loaders,string hash,string date,string game)=>new() {
        ["id"]=id,["project_id"]="fixture-project",["name"]=id,["version_number"]=id,["date_published"]=date,["downloads"]=1,["version_type"]="release",
        ["loaders"]=loaders,["game_versions"]=new JArray(game),["dependencies"]=new JArray(),["files"]=new JArray(new JObject {
            ["filename"]=id+".jar",["url"]="https://example.invalid/"+id+".jar",["size"]=3,["hashes"]=new JObject { ["sha1"]=hash } })
    };
    private static JObject Cf(string id,JArray games,string hash,string date)=>new() {
        ["id"]=id,["modId"]=123,["gameId"]=432,["displayName"]=id,["fileFingerprint"]=17,["fileName"]=id+".jar",["fileLength"]=3,["fileDate"]=date,
        ["releaseType"]=1,["downloadCount"]=1,["downloadUrl"]="https://example.invalid/"+id+".jar",["hashes"]=new JArray(new JObject { ["algo"]=1,["value"]=hash }),
        ["gameVersions"]=games,["dependencies"]=new JArray()
    };
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using PCLCS;
using Local = PCLCS.LocalResourceFileData<PCLCS.ResourceProjectModel, PCLCS.ResourceVersionModel>;

namespace PCLLF.Native.Facade.Tests;
// Uses production ToJson/FromJson/LoadOnline with
// synthetic in-memory project metadata and a fixture-owned file; no real network.
internal static class LocalResourceCacheCompatibilityChecks
{
    private const string FixtureHash = "0123456789abcdef0123456789abcdef01234567";

    internal static void Run(string fixtureRoot)
    {
        string folder = Path.Combine(fixtureRoot, "local-mod-cache-compat");
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, "fixture.jar");
        File.WriteAllText(file, "synthetic local mod hash fixture");
        var services = new LocalResourceFileServices<ResourceProjectModel, ResourceVersionModel>
        {
            ReadHashCache = _ => FixtureHash,
            ReadProject = data => new ResourceProjectModel(data, ProjectServices())
        };
        foreach (ModLoaders loaders in new[] { ModLoaders.None, ModLoaders.Forge, ModLoaders.Fabric, ModLoaders.Forge | ModLoaders.LiteLoader })
        {
            var version = new McVersion("1.20.1", true);
            foreach (ModLoaders flag in new[] { ModLoaders.Forge, ModLoaders.LiteLoader, ModLoaders.Fabric })
                if (loaders.HasFlag(flag)) version.ModLoaderVersions[flag] = "fixture";
            string numericKey = FixtureHash + "1.20.1" + ((int)loaders).ToString(System.Globalization.CultureInfo.InvariantCulture);
            string namedKey = FixtureHash + "1.20.1" + loaders.ToString();
            foreach (bool numeric in new[] { true, false })
            {
                var item = new Local(new FileInfo(file), services);
                JObject payload = Payload(file, services, "cached project");
                JObject cache = new() { ["version"] = Versions.LocalModCacheVersion, ["unrelated-extension"] = "keep", [numeric ? numericKey : namedKey] = payload };
                int networkStarts = 0;
                var host = new LocalResourceLoaderHost<Local, ResourceProjectModel, ResourceVersionModel>
                {
                    Info = _ => { },
                    StartThread = (_, _) => { networkStarts++; throw new InvalidOperationException("Fresh compatible cache unexpectedly reached network boundary."); }
                };
                var engine = new LocalResourceLoaderEngine<Local, ResourceProjectModel, ResourceVersionModel>(host);
                engine.LoadOnline(new LocalResourceOnlineTask<Local> { Input = () => (new List<Local> { item }, cache, version), IsCanceled = () => false });
                Require(item.Project?.RawName == "cached project" && item.Project.LogoUrl == "https://example.invalid/fixture.png", "Cached project/icon was not restored for " + loaders + "/" + numeric);
                Require(item.OnlineDataLoaded && networkStarts == 0, "Fresh cache caused online work.");
                Require((string?)cache["unrelated-extension"] == "keep", "Cache migration discarded an unrelated entry.");
                // Required when the agreed repair normalizes named-key cache in memory.
                Require(cache.ContainsKey(numericKey), "Compatible read did not retain/recover the old numeric key.");
            }
            var preferred = new Local(new FileInfo(file), services);
            JObject both = new() { [numericKey] = Payload(file, services, "numeric winner"), [namedKey] = Payload(file, services, "named fallback") };
            var selection = new LocalResourceLoaderEngine<Local, ResourceProjectModel, ResourceVersionModel>(new() { Info = _ => { }, StartThread = (_, _) => throw new InvalidOperationException("Cache unexpectedly requested network.") });
            selection.LoadOnline(new LocalResourceOnlineTask<Local> { Input = () => (new List<Local> { preferred }, both, version), IsCanceled = () => false });
            Require(preferred.Project?.RawName == "numeric winner", "Legacy numeric key did not win when both formats exist.");
        }
        CheckCachePublication(Directory.CreateDirectory(Path.Combine(folder, "publication")).FullName);
        CheckAfterUpdate(folder, file, services);
        CheckFileIdentity(Directory.CreateDirectory(Path.Combine(folder, "identity")).FullName);
        LocalResourceHashBatchChecks.Run(folder);
        CheckChangedDuringLookup(Directory.CreateDirectory(Path.Combine(folder, "online")).FullName);
    }

    private static void CheckFileIdentity(string folder)
    {
        var cache = new Dictionary<string, string>(StringComparer.Ordinal);
        int lookups = 0, shaReads = 0, fingerprintReads = 0;
        Action<string>? afterRead = null;
        byte[] Read(string path)
        {
            byte[] data = File.ReadAllBytes(path);
            afterRead?.Invoke(path);
            return data;
        }
        var services = new LocalResourceFileServices<ResourceProjectModel, ResourceVersionModel>
        {
            ReadHashCache = key =>
            {
                Require(key.StartsWith("v2-", StringComparison.Ordinal), "A legacy ModHash.ini key was consulted.");
                lookups++;
                return cache.GetValueOrDefault(key, "");
            },
            WriteHashCache = cache.Add,
            Sha1 = path => { shaReads++; return Convert.ToHexString(SHA1.HashData(Read(path))); },
            ReadBytes = path => { fingerprintReads++; return Read(path); }
        };
        Local Open(string name) => new(new FileInfo(Path.Combine(folder, name)), services);
        static void Write(Local item, string text, DateTime stamp)
        {
            File.WriteAllBytes(item.File.FullName, Encoding.ASCII.GetBytes(text));
            File.SetLastWriteTimeUtc(item.File.FullName, stamp);
        }
        static void Check(Local item, string text)
        {
            byte[] data = Encoding.ASCII.GetBytes(text);
            Require(item.ModrinthHash == Convert.ToHexString(SHA1.HashData(data)) &&
                item.CurseForgeHash == Local.Fingerprint(data), $"Wrong cached fingerprints for {item.File.Name}/{text}.");
        }

        var first = Open("fixture.jar");
        var stamp = new DateTime(2026, 11, 15, 19, 21, 6, 5, DateTimeKind.Utc);
        Write(first, "alpha", stamp);
        Check(first, "alpha");
        Check(first, "alpha");
        Require(lookups == 2 && cache.Count == 2, "A memory hit repeated persistent lookups.");
        Check(Open(first.File.Name), "alpha");
        Require(lookups == 4 && shaReads == 1 && fingerprintReads == 1, "A warm cache reopened the archive.");
        Check(new Local(new FileInfo(MeloongCore.PathUtils.ForApi(first.File.FullName)), services), "alpha");
        Require(shaReads == 1 && fingerprintReads == 1, "The extended Windows path bypassed the cache.");

        Write(first, "bravo", stamp.AddDays(44));
        Check(first, "bravo");
        Check(Open(first.File.Name), "bravo");
        stamp = stamp.AddDays(44).AddMilliseconds(960);
        Write(first, "delta", stamp);
        Check(Open(first.File.Name), "delta");
        Check(first, "delta");
        foreach (var (name, enabled) in new[] {
            ("fixture.jar.disabled", "fixture.jar"), ("fixture.jar.OLD", "fixture.jar"),
            ("fixture.old.jar", "fixture.old.jar"), ("fixture.disabled.jar", "fixture.disabled.jar"),
            ("fixture.old.jar.DisAblEd", "fixture.old.jar")
        })
        {
            var other = Open(name);
            Require(other.EnabledName == enabled && other.EnabledFullName == Path.Combine(folder, enabled),
                "Incorrect enabled name for " + name);
            Write(other, "omega", stamp);
            Check(other, "omega");
            Check(Open(name), "omega");
            Check(first, "delta");
        }
        Require(shaReads == 8 && fingerprintReads == 8, "Distinct files shared a fingerprint or a cache hit reread content.");

        if (Path.GetPathRoot(folder) is { Length: 3 } root && new DriveInfo(root).DriveFormat == "NTFS")
        {
            var created = File.GetCreationTimeUtc(first.File.FullName);
            Write(first, "hotel", stamp);
            Check(first, "hotel");
            Check(Open(first.File.Name), "hotel");
            var replacement = Open("replacement.tmp");
            Write(replacement, "india", stamp);
            File.SetCreationTimeUtc(replacement.File.FullName, created);
            File.Move(replacement.File.FullName, first.File.FullName, overwrite: true);
            Require(File.GetCreationTimeUtc(first.File.FullName) == created && File.GetLastWriteTimeUtc(first.File.FullName) == stamp,
                "The replacement fixture did not preserve creation and modification timestamps.");
            Check(first, "india");
            Check(Open(first.File.Name), "india");
        }

        foreach (bool modrinth in new[] { true, false })
        {
            var changing = Open(modrinth ? "during-sha.jar" : "during-fingerprint.jar");
            Write(changing, "alpha", stamp);
            int before = cache.Count;
            afterRead = _ => Write(changing, "bravo", stamp.AddDays(1));
            try
            {
                if (modrinth) _ = changing.ModrinthHash;
                else _ = changing.CurseForgeHash;
                throw new InvalidOperationException("A file changed during hashing without invalidating the result.");
            }
            catch (IOException) { }
            finally { afterRead = null; }
            Require(cache.Count == before, "An interrupted read published a hash.");
            Check(changing, "bravo");
        }

        var damaged = Open("damaged-cache.jar");
        Write(damaged, "delta", stamp);
        services.ReadHashCache = _ => new string('?', 40);
        var repaired = new Dictionary<string, string>();
        services.WriteHashCache = (key, value) => repaired[key] = value;
        Check(damaged, "delta");
        Require(repaired.Count == 2, "A malformed cache entry needs one repair for each affected platform.");
        int readCount = shaReads + fingerprintReads;
        services.ReadHashCache = key => repaired[key];
        Check(Open(damaged.File.Name), "delta");
        Require(shaReads + fingerprintReads == readCount, "A repaired entry did not become a cache hit.");
    }

    private static void CheckChangedDuringLookup(string folder)
    {
        int reads = 0, workers = 0, warnings = 0;
        var services = new LocalResourceFileServices<ResourceProjectModel, ResourceVersionModel>
        {
            ReadHashCache = _ => "", WriteHashCache = (_, _) => { }, ReadBytes = File.ReadAllBytes,
            Sha1 = path => { reads++; return Convert.ToHexString(SHA1.HashData(File.ReadAllBytes(path))); },
            ReadProject = data => new ResourceProjectModel(data, ProjectServices())
        };
        Local Create(string name)
        {
            string file = Path.Combine(folder, name);
            File.WriteAllText(file, name);
            var item = new Local(new FileInfo(file), services);
            item.FromJson(Payload(file, services, name));
            item.OnlineDataLoaded = false;
            return item;
        }
        var changed = Create("changed.jar");
        var stable = Create("stable.jar");
        var cache = new JObject();
        var target = new McVersion("1.20.1", true);
        Directory.CreateDirectory(Path.Combine(folder, "Cache"));
        var host = new LocalResourceLoaderHost<Local, ResourceProjectModel, ResourceVersionModel>
        {
            Request = (url, _, _, _) => url.EndsWith("/version_files", StringComparison.Ordinal)
                ? new JObject() : new JObject { ["data"] = new JObject { ["exactMatches"] = new JArray() } },
            StartThread = (work, _) =>
            {
                work();
                if (++workers == 2) File.WriteAllText(changed.File.FullName, "replacement");
                return Thread.CurrentThread;
            },
            TempPath = () => folder + Path.DirectorySeparatorChar, CacheVersion = () => Versions.LocalModCacheVersion,
            Info = _ => { }, Warn = (error, _) => { if (error is not IOException) throw error; warnings++; },
            IsUpdateFilter = () => false, RefreshBars = () => { }, DebugMode = () => false
        };
        var engine = new LocalResourceLoaderEngine<Local, ResourceProjectModel, ResourceVersionModel>(host);
        engine.LoadOnline(new()
        {
            Input = () => ([changed, stable], cache, target), IsCanceled = () => false, IsCanceledWithThread = _ => false
        });
        string key = stable.ModrinthHash + target.VanillaName + (int)target.ModLoaders;
        Require(workers == 2 && reads == 2 && warnings == 1 && changed.Project is null && !changed.OnlineDataLoaded &&
            stable.OnlineDataLoaded && cache.Count == 1 && cache.ContainsKey(key),
            "A stale response was re-keyed to replacement bytes or discarded the healthy row.");
        File.WriteAllText(stable.File.FullName, "another replacement");
        cache.RemoveAll();
        engine.LoadOnline(new()
        {
            Input = () => ([stable], cache, target), IsCanceled = () => false, IsCanceledWithThread = _ => false
        });
        Require(reads == 3 && !stable.OnlineDataLoaded && stable.Project is null && !cache.HasValues,
            "Reusing a row retained the previous archive's project under the new hash.");
        var missing = Create("gone.jar");
        missing.ProjectVersion = missing.UpdateFile = new ResourceVersionModel(new ResourceVersionServices());
        missing.ChangelogUrls.Add("https://example.invalid/stale");
        File.Delete(missing.File.FullName);
        engine.LoadOnline(new()
        {
            Input = () => ([missing], cache, target), IsCanceled = () => false, IsCanceledWithThread = _ => false
        });
        Require(warnings == 2 && missing.Project is null && missing.ProjectVersion is null && missing.UpdateFile is null &&
            !missing.HasUpdate && missing.ChangelogUrls.Count == 0 && !missing.OnlineDataLoaded,
            "A missing file retained its previous update when hashing failed.");
        changed = Create("partial.jar");
        changed.Project = null;
        changed.UpdateFile = new ResourceVersionModel(new ResourceVersionServices());
        workers = 0;
        engine.LoadOnline(new()
        {
            Input = () => ([changed], cache, target), IsCanceled = () => false, IsCanceledWithThread = _ => false
        });
        Require(warnings == 3 && changed.UpdateFile is null && !changed.HasUpdate,
            "A changed file retained an update from a partially restored row.");
    }

    private static void CheckAfterUpdate(string folder, string file, LocalResourceFileServices<ResourceProjectModel, ResourceVersionModel> services)
    {
        var version = new McVersion("1.20.1", true);
        string temp = Directory.CreateDirectory(Path.Combine(folder, "temp")).FullName + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(Path.Combine(temp, "Cache"));
        var cache = new JObject {
            ["version"] = Versions.LocalModCacheVersion,
            [FixtureHash + "1.20.10"] = Payload(file, services, "retained")
        };
        File.WriteAllText(Path.Combine(temp, "Cache", "LocalMod.json"), cache.ToString());
        bool updating = true, finished = false;
        ResourceProjectModel? published = null;
        var host = new LocalResourceLoaderHost<Local, ResourceProjectModel, ResourceVersionModel> {
            TempPath = () => temp, CacheVersion = () => Versions.LocalModCacheVersion, CurrentVersion = () => version,
            CreateLocal = path => new Local(new FileInfo(path), services), ReadCompatibility = () => null,
            IsUpdatingFolder = _ => updating, SetLoadText = _ => updating = false, SetShowProgress = _ => { },
            Info = _ => { }, ReloadFolder = () => { }, Warn = (error, _) => throw error,
            StartThread = (_, _) => throw new InvalidOperationException("Fresh post-update cache started network access.")
        };
        var engine = new LocalResourceLoaderEngine<Local, ResourceProjectModel, ResourceVersionModel>(host);
        host.StartOnline = (entries, data, target) => {
            engine.LoadOnline(new LocalResourceOnlineTask<Local> { Input = () => (entries, data, target), OwnsSnapshot = true, IsCanceled = () => false });
            Require(!data.HasValues && JToken.DeepEquals(cache, JObject.Parse(File.ReadAllText(Path.Combine(temp, "Cache", "LocalMod.json")))),
                "Completed loader retained a full document or changed a fresh local cache on disk.");
            Require(ReferenceEquals(published, entries.Single().Project), "The online worker reapplied cached data to a live row.");
            finished = true;
        };
        engine.LoadFiles(new LocalResourceFileTask<Local> {
            Input = () => folder + Path.DirectorySeparatorChar, IsCanceled = () => false,
            SetOutput = entries => {
                published = entries.Single().Project;
                Require(published?.RawName == "retained", "The post-update list was published before its cache was restored.");
            }
        });
        Require(finished, "Post-update cache handoff did not finish.");
    }
    private static void CheckCachePublication(string folder)
    {
        var target = new McVersion("1.20.1", true);
        var services = new LocalResourceFileServices<ResourceProjectModel, ResourceVersionModel>
        {
            ReadHashCache = _ => "", WriteHashCache = (_, _) => { }, Sha1 = path => Path.GetFileNameWithoutExtension(path),
            ReadBytes = File.ReadAllBytes, ReadProject = data => new ResourceProjectModel(data, ProjectServices())
        };
        string cachePath = Path.Combine(Directory.CreateDirectory(Path.Combine(folder, "Cache")).FullName, "LocalMod.json");
        string stable = Path.Combine(folder, "stable.jar"), broken = Path.Combine(folder, "broken.jar");
        File.WriteAllText(stable, "stable");
        File.WriteAllText(broken, "broken");
        string suffix = target.VanillaName + (int)target.ModLoaders;
        var pending = Payload(stable, services, "stable");
        pending["OnlineDataLoaded"] = false;
        int refreshes = 0, warnings = 0;
        Action? duringRequest = null;
        var engine = new LocalResourceLoaderEngine<Local, ResourceProjectModel, ResourceVersionModel>(new()
        {
            TempPath = () => folder + Path.DirectorySeparatorChar, CacheVersion = () => Versions.LocalModCacheVersion,
            Request = (url, _, _, _) => {
                if (url.EndsWith("/version_files", StringComparison.Ordinal)) { duringRequest?.Invoke(); return new JObject(); }
                return new JObject { ["data"] = new JObject { ["exactMatches"] = new JArray() } };
            },
            StartThread = (work, _) => { work(); return Thread.CurrentThread; },
            Info = _ => { }, Warn = (_, _) => warnings++, DebugMode = () => false,
            IsUpdateFilter = () => false, RefreshBars = () => refreshes++
        });
        void Lookup()
        {
            var good = new Local(new FileInfo(stable), services);
            var bad = new Local(new FileInfo(broken), services);
            var cache = new JObject { ["broken" + suffix] = "malformed", ["stable" + suffix] = pending.DeepClone() };
            engine.LoadOnline(new() {
                Input = () => ([bad, good], cache, target), IsCanceled = () => false, IsCanceledWithThread = _ => false
            });
            Require(good.OnlineDataLoaded && !bad.OnlineDataLoaded, "A damaged cache entry stopped a healthy resource lookup.");
        }

        var unrelated = new JObject { ["version"] = Versions.LocalModCacheVersion, ["other"] = "keep" };
        File.WriteAllText(cachePath, unrelated.ToString());
        using (File.Open(cachePath, FileMode.Open, FileAccess.Read, FileShare.Read)) Lookup();
        Require(warnings == 2 && refreshes == 1 && JToken.DeepEquals(unrelated, JObject.Parse(File.ReadAllText(cachePath))) &&
            !Directory.EnumerateFiles(Path.GetDirectoryName(cachePath)!, "*.tmp").Any(),
            "An unsuccessful atomic cache save lost the previous document, the UI refresh, or its temporary file cleanup.");
        Lookup();
        var saved = JObject.Parse(File.ReadAllText(cachePath));
        Require((string?)saved["other"] == "keep" && (bool?)saved["stable" + suffix]?["OnlineDataLoaded"] == true,
            "The cache writer failed to merge the latest disk document after contention.");

        var peer = new System.Runtime.Loader.AssemblyLoadContext("local-mod-cache-peer", isCollectible: true);
        try {
            var clear = peer.LoadFromAssemblyPath(typeof(LocalModCacheSync).Assembly.Location)
                .GetType(typeof(LocalModCacheSync).FullName!, true)!.GetMethod(nameof(LocalModCacheSync.Clear))!.CreateDelegate<Action<string>>();
            duringRequest = () => { clear(cachePath); File.WriteAllText(cachePath, unrelated.ToString()); };
            Lookup();
            Require(JToken.DeepEquals(unrelated, JObject.Parse(File.ReadAllText(cachePath))),
                "A pre-clear lookup repopulated the new cache after an independent launcher cleared it.");
            duringRequest = null;
            services.Sha1 = path => {
                if (path == stable) clear(cachePath);
                return Path.GetFileNameWithoutExtension(path);
            };
            Lookup();
            Require(!File.Exists(cachePath), "A lookup repopulated the cache after a clear during fingerprinting.");
        } finally { peer.Unload(); }
    }
    private static ResourceProjectServices ProjectServices() => new() { StoreCache = _ => { } };
    private static JObject Payload(string file, LocalResourceFileServices<ResourceProjectModel, ResourceVersionModel> services, string title)
    {
        // Build from the real Modrinth model path, then serialize through the
        // production local cache writer rather than hand-authoring its schema.
        JObject api = new() { ["id"] = "fixture", ["slug"] = "fixture", ["title"] = title, ["description"] = "synthetic", ["updated"] = DateTime.UtcNow, ["downloads"] = 0, ["icon_url"] = "https://example.invalid/fixture.png", ["project_type"] = "mod", ["categories"] = new JArray(), ["game_versions"] = new JArray("1.20.1") };
        var local = new Local(new FileInfo(file), services) { Project = new ResourceProjectModel(api, ProjectServices()), OnlineDataLoaded = true };
        return local.ToJson();
    }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}

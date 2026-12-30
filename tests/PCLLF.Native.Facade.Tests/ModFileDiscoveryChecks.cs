using System.Collections;
using System.IO.Compression;
using PCLCS;
using Local = PCLCS.LocalResourceFileData<PCLCS.ResourceProjectModel, PCLCS.ResourceVersionModel>;

namespace PCLLF.Native.Facade.Tests;

internal static class ModFileDiscoveryChecks {
    internal static void Run(string fixtureRoot) {
        string root = Directory.CreateDirectory(Path.Combine(fixtureRoot, "mod-discovery")).FullName;
        string mods = Directory.CreateDirectory(Path.Combine(root, "mods")).FullName;
        int sequence = 0;
        void Add(string relative) {
            string path = Path.Combine(mods, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
            using var writer = new StreamWriter(archive.CreateEntry("fabric.mod.json").Open());
            writer.Write($$"""{"schemaVersion":1,"id":"fixture_{{++sequence}}","version":"1.0"}""");
        }
        string[] common = ["a.old.JAR", "b.ZIP.OLD", "c.LITEMOD.Disabled"];
        string[] legacy = [..common, @"1.12.2\direct.jar", @"1.12.2\off.jar.disabled"];
        foreach (string name in legacy.Concat([@"backup\1.12.2\leak.jar", @"1.12.2\deep\leak.jar",
            @"1.12\short.jar", @"1.12.0\other.jar", @"1.13\modern.jar", "double.jar.old.disabled", "note.txt.old"])) Add(name);
        for (int i = 0; i < 40; i++) File.WriteAllText(Path.Combine(mods, $"ignore-{i}.txt"), "");

        var version = new McVersion("1.12.2");
        version.ModLoaderVersions[ModLoaders.Forge] = "14.23.5";
        var services = new LocalResourceFileServices<ResourceProjectModel, ResourceVersionModel>();
        int created = 0, cacheReads = 0, online = 0;
        List<Local>? onlineRows = null;
        var host = new LocalResourceLoaderHost<Local, ResourceProjectModel, ResourceVersionModel> {
            CurrentVersion = () => version, SetShowProgress = _ => { }, IsUpdatingFolder = _ => false,
            CreateLocal = path => { created++; return new Local(new FileInfo(path), services); },
            TempPath = () => { cacheReads++; return root + Path.DirectorySeparatorChar; },
            CacheVersion = () => Versions.LocalModCacheVersion, ReadCompatibility = () => null,
            StartOnline = (entries, _, _) => { online++; onlineRows = entries; },
            Info = _ => { }, Warn = (error, _) => throw error
        };
        var engine = new LocalResourceLoaderEngine<Local, ResourceProjectModel, ResourceVersionModel>(host);
        List<Local>? Load(string folder, Func<bool>? cancel = null) {
            created = cacheReads = online = 0;
            List<Local>? output = null;
            engine.LoadFiles(new LocalResourceFileTask<Local> {
                Input = () => folder + Path.DirectorySeparatorChar, IsCanceled = cancel ?? (() => false),
                SetOutput = rows => output = rows
            });
            Native.Check(online == (output is null ? 0 : 1), "Stale mod scan started online work or lost a current scan.");
            if (output is not null)
                Native.Check(!ReferenceEquals(output, onlineRows) && output.SequenceEqual(onlineRows!, ReferenceEqualityComparer.Instance),
                    "Online lookup must share row identities but keep its own stable list during UI edits.");
            return output;
        }
        void Expect(string folder, string[] expected) {
            var rows = Load(folder)!;
            Native.Check(rows.Count == expected.Length &&
                rows.Select(row => Path.GetRelativePath(folder, row.StorageKey)).ToHashSet().SetEquals(expected),
                "Mod list used the wrong folder or disabled suffix for " + version.VanillaName);
        }

        Expect(mods, legacy);
        var index = Native.Type("PCL.ModDependencyIndex");
        var cache = Native.Property(index, "CacheDirectory");
        object? previous = cache.GetValue(null);
        var context = Activator.CreateInstance(Native.Type("PCL.ModDependencyInspector+InspectionContext"))!;
        Native.Set(context, "LoaderKnown", true);
        Native.Set(context, "MinecraftVersion", "1.12.2");
        Native.Set(context, "LegacyForgeVersionFolder", "1.12.2");
        ((IDictionary)Native.Get(context, "LoaderVersions")!)["forge"] = "14.23.5";
        object Inspect(string folder) => Native.Call(index, "Inspect", null, folder, context, CancellationToken.None, false)!;
        void CheckIndex(string folder, string[] expected, bool hit = false) {
            var report = Inspect(folder);
            var files = ((IEnumerable)Native.Get(report, "Mods")!).Cast<object>().ToDictionary(
                item => Path.GetRelativePath(folder, (string)Native.Get(item, "RootPath")!),
                item => (bool)Native.Get(item, "Enabled")!);
            Native.Check(files.Keys.ToHashSet().SetEquals(expected) &&
                files.All(pair => pair.Value == (pair.Key == ModFileNames.EnabledPath(pair.Key))) &&
                (bool)Native.Get(report, "IndexHit")! == hit &&
                (int)Native.Get(report, "IndexArchivesRead")! == (hit ? 0 : expected.Length),
                "Mod dependency inventory diverged from the list or reopened a cached archive.");
        }
        try {
            cache.SetValue(null, Path.Combine(root, "index"));
            CheckIndex(mods, legacy);
            Add(@"more\1.12.2\ignored.jar");
            CheckIndex(mods, legacy, hit: true);
            Native.Set(context, "LegacyForgeVersionFolder", "..");
            File.WriteAllText(Path.Combine(root, "outside.jar"), "outside");
            CheckIndex(mods, common);
            Native.Set(context, "LegacyForgeVersionFolder", "1.12");
            CheckIndex(mods, common);
            Native.Set(context, "LegacyForgeVersionFolder", "1.12.2");
            string linked = Path.Combine(root, "linked-mods");
            EnvironmentHistoryChecks.WithJunction(linked, mods, () => {
                Expect(linked, []);
                CheckIndex(linked, []);
            });
            string other = Directory.CreateDirectory(Path.Combine(root, "other-mods")).FullName;
            EnvironmentHistoryChecks.WithJunction(Path.Combine(other, "1.12.2"), mods, () => {
                Expect(other, []);
                CheckIndex(other, []);
            });
        } finally { cache.SetValue(null, previous); }

        version.VanillaName = "1.12";
        Expect(mods, [..common, @"1.12\short.jar"]);
        version.VanillaName = "1.13";
        Expect(mods, common);
        version.VanillaName = "1.12.2";
        version.Reliable = false;
        Expect(mods, common);
        version = new McVersion("1.12.2");
        version.ModLoaderVersions[ModLoaders.Fabric] = "fixture";
        Expect(mods, common);
        int checks = 0;
        Native.Check(Load(mods, () => ++checks == 12) is null && checks == 12 && created == 0 && cacheReads == 0,
            "Cancellation was only checked after directory discovery.");
        host.ReadCompatibility = () => new LocalResourceCompatibilityContext { Folder = Path.Combine(root, "other-mods") };
        Native.Check(Load(mods) is null, "A scan for a different selected folder published its rows.");
        host.ReadCompatibility = () => { version = new McVersion("1.21.1"); return null; };
        Native.Check(Load(mods) is null, "A scan started for a previous instance published its rows.");
        Console.WriteLine("PASS mod discovery: direct Forge folders, disabled files, junctions, cache reuse, cancellation and instance changes.");
    }
}

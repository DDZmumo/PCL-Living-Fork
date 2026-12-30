// SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using PCLCS;
using Local = PCLCS.LocalResourceFileData<PCLCS.ResourceProjectModel, PCLCS.ResourceVersionModel>;
using Services = PCLCS.LocalResourceFileServices<PCLCS.ResourceProjectModel, PCLCS.ResourceVersionModel>;

namespace PCLLF.Native.Facade.Tests;

internal static class LocalResourceHashBatchChecks {
    internal static void Run(string root) {
        CheckIni(Directory.CreateDirectory(Path.Combine(root, "merge")).FullName);
        CheckScan(Directory.CreateDirectory(Path.Combine(root, "batch")).FullName);
        CheckCancellation(Directory.CreateDirectory(Path.Combine(root, "canceled")).FullName);
    }

    private static void CheckIni(string folder) {
        string batch = Path.Combine(folder, "ModHash.ini"), reference = Path.Combine(folder, "reference.ini");
        var cache = new ConcurrentDictionary<string, ConcurrentDictionary<string, string>>();
        const string seed = "[header]\r\n#注释\runtouched:v:a\nold:first\n\nold:second\r\nOLD:case\nA:尾部";
        foreach (var encoding in new Encoding[] { new UTF8Encoding(true), Encoding.Unicode, Encoding.BigEndianUnicode })
        foreach (var changes in new Dictionary<string, string>[] {
            new() { ["old"] = "single" },
            new() { ["miss"] = "key:value", ["old"] = "$1头\r\n尾", ["A"] = "", ["a.[]+"] = " x " },
            new() { ["o\nld"] = "normalized", ["old"] = "second", [""] = "empty" }
        }) {
            File.WriteAllText(batch, seed, encoding);
            File.WriteAllText(reference, seed, encoding);
            LegacyBaseOperations.UpdateIniValues(batch, changes, cache, default);
            LegacyBaseOperations.UpdateIniValues(reference, changes, cache, default);
            Native.Check(File.ReadAllBytes(batch).SequenceEqual(File.ReadAllBytes(reference)),
                "Batched writes changed duplicate keys, normalized keys, comments, encoding or line endings.");
        }
        byte[] before = File.ReadAllBytes(batch);
        try {
            LegacyBaseOperations.UpdateIniValues(batch, new Dictionary<string, string> { ["ok"] = "1", ["bad:key"] = "2" }, cache, default);
            throw new InvalidOperationException("An invalid INI key bypassed validation.");
        } catch (ArgumentException) { }
        Native.Check(before.SequenceEqual(File.ReadAllBytes(batch)), "An invalid group partially replaced the INI.");
    }

    private static void CheckScan(string folder) {
        const int count = 200;
        string ini = Path.Combine(folder, "ModHash.ini");
        File.WriteAllText(ini, "12345:legacy\r\n");
        var cache = new ConcurrentDictionary<string, ConcurrentDictionary<string, string>>();
        var writes = new ConcurrentQueue<int>();
        int reads = 0, singles = 0;
        var services = new Services {
            ReadHashCache = key => LegacyBaseOperations.ReadIni(ini, key, "", cache)!,
            WriteHashCache = (key, value) => { singles++; LegacyBaseOperations.WriteIni(ini, key, value, cache); },
            WriteHashCacheBatch = (values, token) => {
                LegacyBaseOperations.UpdateIniValues(ini, values, cache, token);
                writes.Enqueue(values.Count);
            },
            Sha1 = path => { Interlocked.Increment(ref reads); return Convert.ToHexString(SHA1.HashData(File.ReadAllBytes(path))); },
            ReadBytes = path => { Interlocked.Increment(ref reads); return File.ReadAllBytes(path); }
        };
        List<Local> Items(int start, int length, bool create) => Enumerable.Range(start, length).Select(i => {
            string name = Path.Combine(folder, i + ".jar");
            if (create) File.WriteAllText(name, "fixture-" + i);
            return new Local(new FileInfo(name), services);
        }).ToList();
        Load(folder, Items(0, count, true));
        Native.Check(reads == count * 2 && writes.SequenceEqual([count, count]) && singles == 0 &&
            File.ReadAllLines(ini).Length == count * 2 + 1, "A cold scan did not publish one batch per platform.");
        LegacyBaseOperations.IniClearCache(ini, cache);
        Load(folder, Items(0, count, false));
        Native.Check(reads == count * 2 && writes.Count == 2 && singles == 0, "A warm scan reopened or rewrote unchanged files.");
        Console.WriteLine($"PASS mod hash batches: {count} files, cold {reads} content reads / {writes.Count} INI writes, warm 0 / 0.");

        var standalone = Items(count, 1, true).Single();
        _ = standalone.ModrinthHash;
        _ = standalone.CurseForgeHash;
        Native.Check(singles == 2 && writes.Count == 2, "A standalone hash was deferred to an unrelated scan.");
        Parallel.Invoke(() => Load(folder, Items(count + 1, 4, true)), () => Load(folder, Items(count + 5, 5, true)));
        Native.Check(writes.Skip(2).Order().SequenceEqual([4, 4, 5, 5]) &&
            File.ReadAllLines(ini).Length == (count + 10) * 2 + 1, "Concurrent scans mixed batches or lost entries.");
    }

    private static void CheckCancellation(string folder) {
        int writes = 0, warnings = 0;
        bool canceled = false;
        var services = new Services {
            ReadHashCache = _ => "", WriteHashCache = (_, _) => throw new InvalidOperationException("Unexpected unbatched write."),
            WriteHashCacheBatch = (values, token) => writes++, ReadBytes = File.ReadAllBytes,
            Sha1 = path => { canceled = true; return "interrupted"; }
        };
        string file = Path.Combine(folder, "cancel.jar");
        File.WriteAllText(file, "before");
        Local Row() => new(new FileInfo(file), services);
        Load(folder, [Row()], () => canceled);
        Native.Check(writes == 0, "Cancellation published unfinished cache writes.");
        services.Sha1 = _ => "ok";
        services.WriteHashCacheBatch = (_, _) => { if (++writes == 1) throw new IOException("Injected save failure."); };
        Load(folder, [Row()], warn: (error, _) => { if (error is not IOException) throw error; warnings++; });
        Native.Check(writes == 2 && warnings == 1, "A failed INI publication prevented the other platform from running.");
        using var source = new CancellationTokenSource();
        string ini = Path.Combine(folder, "ModHash.ini");
        services.WriteHashCacheBatch = (values, token) => {
            source.Cancel();
            LegacyBaseOperations.UpdateIniValues(ini, values, new(), token);
        };
        try {
            Load(folder, [Row()], token: source.Token);
            throw new InvalidOperationException("The INI writer did not receive the loader cancellation token.");
        } catch (OperationCanceledException) { }
        Native.Check(!File.Exists(ini), "Canceled INI publication reached disk.");
        using var fingerprint = new CancellationTokenSource();
        int committed = 0;
        services.WriteHashCacheBatch = (_, _) => committed++;
        services.ReadBytes = path => { fingerprint.Cancel(); return File.ReadAllBytes(path); };
        Load(folder, [Row()], token: fingerprint.Token);
        Native.Check(committed == 1, "Cancellation during the second pass wrote its incomplete fingerprints.");
    }

    private static void Load(string folder, List<Local> rows, Func<bool>? canceled = null,
        Action<Exception, string>? warn = null, CancellationToken token = default) {
        var host = new LocalResourceLoaderHost<Local, ResourceProjectModel, ResourceVersionModel> {
            Info = _ => { }, Warn = warn ?? ((error, _) => throw error), TempPath = () => folder + Path.DirectorySeparatorChar,
            Request = (url, _, _, _) => url.EndsWith("/version_files", StringComparison.Ordinal)
                ? new JObject() : new JObject { ["data"] = new JObject { ["exactMatches"] = new JArray() } },
            StartThread = (work, _) => { work(); return Thread.CurrentThread; }
        };
        new LocalResourceLoaderEngine<Local, ResourceProjectModel, ResourceVersionModel>(host).LoadOnline(new() {
            Input = () => (rows, new JObject(), new McVersion("1.20.1", true)),
            IsCanceled = canceled ?? (() => false), IsCanceledWithThread = _ => canceled?.Invoke() ?? false, Cancellation = token
        });
    }
}

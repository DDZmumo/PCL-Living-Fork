// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using PCLLF.MMCC.Core;

namespace PCLLF.Mac;

internal static partial class Host {
    private static async Task InstallContents(string root, string folder, string id, JObject profile, CancellationToken token,
        bool hasInstaller = false) {
        var libraries = MacLibraries(profile).ToArray();
        if (!libraries.Any(lib => lib.Value<string>("name")!.EndsWith(":natives-macos-arm64", StringComparison.Ordinal)))
            throw new IOException("此版本未提供适用于 Apple 芯片的原生库。");

        List<InstallFile> files = [InstallFile.From($"{folder}/{id}.jar", profile["downloads"]?["client"])];
        foreach (var library in libraries) {
            var artifact = library["downloads"]!["artifact"]!;
            files.Add(InstallFile.From("libraries/" + artifact.Value<string>("path"), artifact));
        }
        if (profile["logging"]?["client"]?["file"] is JObject log)
            files.Add(InstallFile.From("assets/log_configs/" + Name(log.Value<string>("id") ?? ""), log));
        await MaterializeFiles(root, files, "校验并下载客户端和依赖库", 0.04, 0.32, token);
        foreach (var library in libraries) {
            var artifact = library["downloads"]!["artifact"]!;
            if (artifact.Value<long?>("size") == null)
                artifact["size"] = new FileInfo(Under(root, "libraries", artifact.Value<string>("path")!)).Length;
        }

        Report("校验资源索引", 0.33);
        string indexName = Name(profile["assetIndex"]?.Value<string>("id") ?? "");
        var index = InstallFile.From($"assets/indexes/{indexName}.json", profile["assetIndex"]);
        if (index.Size is null or <= 0 or > 16 * 1024 * 1024) throw new InvalidDataException("资源索引大小异常。");
        TransferMetrics.BeginBatch(1);
        await EnsureInstallFile(root, index, token);
        TransferMetrics.FileDone();

        // Mojang pins SHA-1. Bind MMCC's content key and structural checks to the
        // same verified snapshot, even if another instance just replaced this index.
        byte[] bytes = await File.ReadAllBytesAsync(Under(root, index.Relative), token);
        TransferMetrics.Read(bytes.Length);
        if (bytes.Length != index.Size || Convert.ToHexStringLower(SHA1.HashData(bytes)) != index.Sha1)
            throw new InvalidDataException("资源索引已变化，请重试。");
        string key = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var result = MmcAssetIndexReader.Read(new(key, bytes), key);
        if (result.HasErrors || result.Index is not { Virtual: false, MapToResources: false } document)
            throw new InvalidDataException("此资源索引损坏或需要旧版资源布局。");

        var assets = document.Objects.DistinctBy(item => item.Sha1).Select(item => {
            string suffix = item.Sha1[..2] + "/" + item.Sha1;
            return new InstallFile("assets/objects/" + suffix,
                "https://resources.download.minecraft.net/" + suffix, item.Sha1, item.SizeBytes);
        }).ToArray();
        await MaterializeFiles(root, assets, "校验并下载游戏资源", 0.34, hasInstaller ? 0.65 : 0.99, token);
    }

    private static async Task MaterializeFiles(string root, IReadOnlyList<InstallFile> files, string title,
        double start, double end, CancellationToken token) {
        int count = 0, step = Math.Max(1, files.Count / 150);
        object progressLock = new();
        int threads = TransferParallelism(8);
        TransferMetrics.BeginBatch(files.Count,threads);
        Report(title, start);
        await Parallel.ForEachAsync(files, new ParallelOptions { MaxDegreeOfParallelism = threads, CancellationToken = token },
            async (file, cancel) => {
                await EnsureInstallFile(root, file, cancel);
                TransferMetrics.FileDone();
                lock (progressLock) {
                    count++;
                    if (count % step == 0 || count == files.Count)
                        Report($"{title}（{count}/{files.Count}）", start + (end - start) * count / files.Count);
                }
            });
    }
}

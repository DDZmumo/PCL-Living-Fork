// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    // One child per operation. A single queue meters all of this operation's
    // concurrent readers, without allowing long idle periods to bank tokens.
    private enum TransferSource { Official, Adaptive, Mirror }
    private sealed class DownloadPolicy(int parallelism, int kibPerSecond,
        TransferSource files = TransferSource.Official, TransferSource catalog = TransferSource.Official) {
        internal TransferSource Files => files;
        internal TransferSource Catalog => catalog;
        internal bool RateLimited => kibPerSecond > 0;
        private readonly object gate = new();
        private long next;
        internal int Parallelism(int fallback) => parallelism == 0 ? fallback : parallelism;

        internal Task Reserve(int bytes, CancellationToken token) {
            token.ThrowIfCancellationRequested();
            if (bytes <= 0 || kibPerSecond == 0) return Task.CompletedTask;
            double seconds;
            lock (gate) {
                long now = Stopwatch.GetTimestamp();
                long cost = (long)Math.Ceiling(bytes * (double)Stopwatch.Frequency / (kibPerSecond*1024d));
                next = checked(Math.Max(next,now) + cost);
                seconds = (next-now)/(double)Stopwatch.Frequency;
            }
            return seconds < 0.001 ? Task.CompletedTask : Task.Delay(TimeSpan.FromSeconds(seconds),token);
        }
    }

    private static DownloadPolicy downloadPolicy = new(0,0);
    static void ConfigureTransfers(JObject input) {
        communityMode=input.Value<string>("communitySource") switch {
            null or "direct"=>CommunityMode.Direct,"preferred"=>CommunityMode.Preferred,
            "adaptive"=>CommunityMode.Adaptive,"mirror"=>CommunityMode.Mirror,
            _=>throw new IOException("未知的社区资源来源。")
        };
        var policy = input["transfers"] as JObject;
        int threads = policy?.Value<int?>("threads") ?? 0;
        int kib = policy?.Value<int?>("limitKiB") ?? 0;
        if (threads is < 0 or > 16 || kib is < 0 or > 1_048_576)
            throw new IOException("下载线程数或限速值无效。");
        static TransferSource Source(string? value) => value switch {
            null or "official" => TransferSource.Official,
            "adaptive" => TransferSource.Adaptive, "mirror" => TransferSource.Mirror,
            _ => throw new IOException("下载来源设置无效。")
        };
        downloadPolicy = new(threads,kib,Source(policy?.Value<string>("files")),Source(policy?.Value<string>("catalog")));
    }

    static int TransferParallelism(int fallback) => downloadPolicy.Parallelism(fallback);
    static Task LimitDownload(int bytes,CancellationToken token) => downloadPolicy.Reserve(bytes,token);

    private static async Task MeterFileDownload(int bytes, CancellationTokenSource idle, CancellationToken token) {
        // Deliberate throttling must not count as an idle socket. The caller
        // re-arms its deadline immediately before the next network read.
        idle.CancelAfter(Timeout.InfiniteTimeSpan);
        TransferMetrics.Download(bytes);
        await LimitDownload(bytes,token);
    }

    private const string MirrorHost = "bmclapi2.bangbang93.com";
    private const string MirrorCatalog = "https://" + MirrorHost + "/mc/game/version_manifest_v2.json";

    private static Uri[] InstallCandidates(Uri official, bool pinned, bool catalog) {
        TransferSource mode = catalog ? downloadPolicy.Catalog : downloadPolicy.Files;
        if (mode == TransferSource.Official || official.Query.Length > 0) return [official];
        // Use LF's public, pinned game-file transformations. Version browsing
        // can use the mirror list, but installers re-resolve pins at Mojang.
        var sources = new MinecraftDownloadSources(new() {SettingInteger = _ => mode == TransferSource.Mirror ? 0:2});
        string url = official.AbsoluteUri;
        IEnumerable<string> candidates = official.IdnHost switch {
            "piston-meta.mojang.com" when catalog && url == VersionManifest =>
                sources.DlVersionListOrder([url],[MirrorCatalog]),
            "resources.download.minecraft.net" when pinned => sources.DlSourceAssetsGet(url),
            "libraries.minecraft.net" when pinned => sources.DlSourceLibraryGet(url),
            "piston-meta.mojang.com" or "piston-data.mojang.com" when pinned => sources.DlSourceLauncherOrMetaGet(url),
            _ => [url]
        };
        return candidates.Select(value => new Uri(value)).Where(uri => uri == official ||
            uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.IdnHost == MirrorHost &&
            uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0).Distinct().ToArray();
    }

    private static bool TransferTooSlow(TimeSpan elapsed,long received,long? expected) =>
        !downloadPolicy.RateLimited && elapsed.TotalSeconds >= 8 &&
        received / elapsed.TotalSeconds < 64*1024 && (expected == null || expected-received > 256*1024);
}

// SPDX-License-Identifier: MPL-2.0
using System.Buffers;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private sealed record InstallFile(string Relative, string Url, string Sha1, long? Size) {
        public static InstallFile From(string relative, JToken? metadata) =>
            new(relative, metadata?.Value<string>("url") ?? "", InstallDigest(metadata?.Value<string>("sha1")),
                metadata?.Value<long?>("size"));
    }

    private static string InstallDigest(string? hash) =>
        hash is { Length: 40 } && hash.All(char.IsAsciiHexDigit)
            ? hash.ToLowerInvariant() : throw new InvalidDataException("下载清单缺少有效的 SHA-1 校验值。");

    private static Uri InstallAddress(string url) {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 ||
            uri.IdnHost is not ("piston-meta.mojang.com" or "piston-data.mojang.com" or
                "libraries.minecraft.net" or "resources.download.minecraft.net" or
                "meta.fabricmc.net" or "maven.fabricmc.net" or "files.minecraftforge.net" or
                "maven.minecraftforge.net" or "maven.neoforged.net" or "optifine.net"))
            throw new InvalidDataException("下载地址不是受支持的游戏或加载器官方地址。");
        return uri;
    }

    // Net does not follow redirects. The idle timeout also covers reads after HTTP headers.
    private static async Task FetchInstallFile(string url, Stream output, long limit, CancellationToken token,
        string? sha1 = null, long? size = null, bool catalog = false) {
        Uri origin = InstallAddress(url);
        var sources = InstallCandidates(origin, sha1 != null, catalog);
        int attempts = Math.Max(3, sources.Length);
        TransferSource mode = catalog ? downloadPolicy.Catalog : downloadPolicy.Files;
        if (size < 0 || size > limit) throw new InvalidDataException("文件大小超过下载限制。");
        limit = size ?? limit;
        for (int attempt = 0; ; attempt++) {
            token.ThrowIfCancellationRequested();
            output.SetLength(0);
            output.Position = 0;
            var uri = attempt < sources.Length ? sources[attempt] : origin;
            var next = attempt+1 < sources.Length ? sources[attempt+1] : origin;
            bool alternate = next != uri;
            try {
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
                var timeout = TimeSpan.FromSeconds(alternate && mode == TransferSource.Adaptive ? 8 : 45);
                idle.CancelAfter(timeout);
                var timer = Stopwatch.StartNew();
                using var slot = new TransferMetrics.DownloadSlot();
                var (message, expectedDigest) = await InstallResponse(uri,sha1,catalog,idle.Token);
                using var response = message;
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength is long length &&
                    (length > limit || (size.HasValue && size != length)))
                    throw new InvalidDataException("下载文件长度与清单不一致。");

                await using var source = await response.Content.ReadAsStreamAsync(idle.Token);
                using var hash = expectedDigest == null ? null : IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
                byte[] buffer = ArrayPool<byte>.Shared.Rent(65536);
                try {
                    while (true) {
                        idle.CancelAfter(timeout);
                        int count = await source.ReadAsync(buffer.AsMemory(), idle.Token);
                        if (count == 0) break;
                        if (output is FileStream) await MeterFileDownload(count,idle,token);
                        else TransferMetrics.Download(count);
                        if (output.Position + count > limit) throw new InvalidDataException("下载内容超过大小限制。");
                        hash?.AppendData(buffer, 0, count);
                        await output.WriteAsync(buffer.AsMemory(0, count), token);
                        if (output is FileStream) TransferMetrics.Write(count);
                        if (alternate && mode == TransferSource.Adaptive &&
                            TransferTooSlow(timer.Elapsed,output.Position,size ?? response.Content.Headers.ContentLength))
                            throw new HttpRequestException("下载源响应缓慢。");
                    }
                } finally {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
                if ((size.HasValue && size != output.Position) ||
                    (hash != null && Convert.ToHexStringLower(hash.GetHashAndReset()) != expectedDigest))
                    throw new InvalidDataException($"下载校验失败（{Path.GetFileName(uri.AbsolutePath)}）。");
                if (catalog && output is MemoryStream list &&
                    (InstallJson(new UTF8Encoding(false,true).GetString(list.GetBuffer(),0,(int)list.Length)) is not JObject data ||
                     data["versions"] is not JArray {Count:>0} versions ||
                     !versions.OfType<JObject>().Any(item => item.Value<string>("id") is {Length:>0} &&
                         DateTimeOffset.TryParse(item.Value<string>("releaseTime"),out _))))
                    throw new InvalidDataException("版本列表不完整。");
                return;
            } catch (Exception error) when (attempt + 1 < attempts && !token.IsCancellationRequested &&
                (alternate && error is HttpRequestException or JsonException or DecoderFallbackException ||
                 error is OperationCanceledException or HttpIOException or InvalidDataException ||
                 error is HttpRequestException { StatusCode: null or HttpStatusCode.RequestTimeout or
                     HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError })) {
                if (alternate) {
                    string reason = error switch {
                        HttpRequestException {StatusCode:{} status} => $"HTTP {(int)status}",
                        OperationCanceledException => "连接超时",
                        InvalidDataException => "文件未通过校验",
                        JsonException or DecoderFallbackException => "清单格式无效",
                        _ => "网络连接异常"
                    };
                    Report(reason + (next.IdnHost == MirrorHost ? "，正在切换到 BMCLAPI 镜像":"，正在切回官方源"),0);
                } else await Task.Delay(300 << attempt, token);
            }
        }
    }

    private static async Task<string> InstallText(string url, CancellationToken token, string? sha1 = null,
        int limit = MmcManagementReader.MaximumDocumentBytes, bool catalog = false) {
        using var buffer = new MemoryStream();
        await FetchInstallFile(url, buffer, limit, token, sha1, catalog:catalog);
        return new UTF8Encoding(false, true).GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    // Retain Mojang's timestamp strings unchanged when writing merged profiles.
    private static JToken InstallJson(string text) {
        using var reader = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None };
        var json = JToken.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
        if (reader.Read()) throw new InvalidDataException("版本清单尾部存在多余内容。");
        return json;
    }

    private static async Task EnsureInstallFile(string root, InstallFile file, CancellationToken token) {
        const long maxSize = 512L * 1024 * 1024;
        string target = Under(root, file.Relative);
        var legacy = LegacyPin(file.Url);
        if (legacy != null && (file.Relative != "libraries/"+legacy.Relative || file.Size != legacy.Bytes || file.Sha1 != legacy.Sha1))
            throw new InvalidDataException("旧版组件的文件路径或摘要无效。");
        if (new FileInfo(target) is { Exists: true } existing && existing.Length <= maxSize &&
            (file.Size == null || existing.Length == file.Size)) {
            await using var current = File.OpenRead(target);
            if (legacy != null) {
                if (Convert.ToHexStringLower(await SHA256.HashDataAsync(new TransferMetrics.Reader(current),token)) == legacy.Sha256) return;
            } else if (Convert.ToHexStringLower(await SHA1.HashDataAsync(new TransferMetrics.Reader(current), token)) == file.Sha1) return;
        }

        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("下载目录已移走，请重新连接磁盘。");
        Directory.CreateDirectory(Path.GetDirectoryName(Under(root, file.Relative))!);
        // Keep the temporary name independent of the final UTF-8 filename length.
        // Sharing its parent also avoids crossing volumes when the game is on another disk.
        string temp = Under(root, Path.Combine(Path.GetDirectoryName(file.Relative)!, $".pcl-{Guid.NewGuid():N}.part"));
        try {
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true)) {
                if (legacy != null) await FetchLegacyArtifact(legacy,output,token);
                else await FetchInstallFile(file.Url, output, maxSize, token, file.Sha1, file.Size);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, Under(root, file.Relative), true);
        } finally {
            boundDirectory?.Verify();
            File.Delete(temp);
        }
    }
}

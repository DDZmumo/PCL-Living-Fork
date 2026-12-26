// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MeloongCore;

namespace PCL;

internal enum SegmentedShardState { Pending, Connecting, Downloading, Retrying, Completed, Failed, Canceled }
internal enum SegmentedDownloadPhase { Idle, Discovering, Probing, Downloading, Verifying, Completed, Failed, Canceled }

internal sealed record SegmentedShardStatus(int Index, long Start, long End, long BytesReceived, int Attempts, string SourceAddress,
    SegmentedShardState State, string? LastError = null, bool SourceBound = false, double BytesPerSecond = 0)
{
    internal long Length => End - Start + 1;
    internal int RetryCount => Math.Max(0, Attempts - 1);
}

internal sealed record SegmentedDownloadStatus(SegmentedDownloadPhase Phase, string Message, Uri? Source = null, string? Destination = null,
    long TotalBytes = 0, long BytesDownloaded = 0, IReadOnlyList<SegmentedShardStatus>? Shards = null, bool DegradedSingleSource = false,
    bool UsesMultiplePublicSources = false, string? Integrity = null, double BytesPerSecond = 0, DateTime? UpdatedUtc = null)
{
    internal double Progress => TotalBytes > 0 ? Math.Clamp((double)BytesDownloaded / TotalBytes, 0, 1) : 0;
    internal int RetryCount => Shards?.Sum(shard => shard.RetryCount) ?? 0;
    internal IReadOnlyList<string> DistinctSources => Shards?.Where(shard => shard.SourceBound).Select(shard => shard.SourceAddress).Where(value => value.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() ?? Array.Empty<string>();
}

internal sealed record SegmentedDownloadResult(bool Succeeded, string Message, string? Destination, long BytesDownloaded, string? Integrity,
    IReadOnlyList<SegmentedShardStatus> Shards, bool UsedMultiplePublicSources, bool DegradedSingleSource);

/// <summary>
/// Range downloader whose each shard owns a socket bound to one explicit local source address. Distinct public source
/// addresses are counted only after bind succeeds and traffic starts; multiple threads on one address are reported as a
/// degraded single-source download. This transport has no UI dependency and has not been validated on a real public
/// multi-IPv6 provider network in the build environment.
/// </summary>
internal static class Ipv6SegmentedDownloadService
{
    private static SegmentedDownloadStatus _current = new(SegmentedDownloadPhase.Idle, "尚无可观测的多路径下载任务");
    internal static SegmentedDownloadStatus Current => Volatile.Read(ref _current);

    internal static Task<SegmentedDownloadResult> DownloadAsync(Uri source, string destination, Ipv6DownloadOptions options,
        string? expectedHash = null, CancellationToken cancellation = default) =>
        new Ipv6SegmentedDownloader(options).DownloadAsync(source, destination, expectedHash, cancellation);

    internal static void Publish(SegmentedDownloadStatus status) => Volatile.Write(ref _current, status with { UpdatedUtc = DateTime.UtcNow });

    private sealed class Ipv6SegmentedDownloader
    {
        private const int MaximumAttempts = 3;
        private readonly Ipv6DownloadOptions _options;
        private readonly object _gate = new();
        private Uri _source = null!, _finalSource = null!;
        private string _destination = null!;
        private long _total, _lastReport;
        private long _downloadStarted;
        private EntityTagHeaderValue? _etag;
        private IReadOnlyList<SegmentedShardStatus> _shards = Array.Empty<SegmentedShardStatus>();
        private SegmentedDownloadPhase _phase = SegmentedDownloadPhase.Idle;
        private string _message = "";
        private bool _degraded, _multi;
        private string? _integrity;

        internal Ipv6SegmentedDownloader(Ipv6DownloadOptions options) => _options = options;

        internal async Task<SegmentedDownloadResult> DownloadAsync(Uri source, string destination, string? expectedHash, CancellationToken cancellation)
        {
            if (!_options.Enabled) return Fail("多 IP 多路径下载未启用，请使用普通下载。", null);
            if (!source.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) && !source.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
                return Fail("多 IP 多路径下载只支持 HTTP 或 HTTPS 地址。", null);
            _source = source; _destination = destination;
            string temporary = destination + ".ipv6part-" + Guid.NewGuid().ToString("N")[..8];
            try
            {
                Update(SegmentedDownloadPhase.Discovering, "正在发现本机可绑定的公网源地址…");
                Ipv6SourceSnapshot discovered = Ipv6NetworkAddressResolver.Discover(_options);
                var sources = new List<IPAddress>(discovered.PublicIpv6);
                if (!_options.ForceIpv6 && _options.AllowIpv4Fallback) sources.AddRange(discovered.PublicIpv4);
                if (sources.Count == 0)
                {
                    string missing = _options.ForceIpv6 || !_options.AllowIpv4Fallback
                        ? "当前设备没有发现可用的公网 IPv6 源地址；已按配置禁止回退 IPv4。可关闭“强制使用 IPv6”并允许 IPv4，或在 More → IPv6 网络 Beta 中手动配置已绑定到本机的地址。"
                        : "当前设备没有发现可用的公网 IPv6 或公网 IPv4 源地址。NAT 后的内网地址不能被当作公网源；可手动填写已绑定到本机的地址。";
                    if (!string.IsNullOrEmpty(discovered.DiscoveryWarning)) missing += " " + discovered.DiscoveryWarning;
                    return Fail(missing, null);
                }
                int count = Math.Clamp(_options.Shards, 2, 32);
                Update(SegmentedDownloadPhase.Probing, $"发现 {sources.Count(IsV6)} 个公网 IPv6、{sources.Count(address => !IsV6(address))} 个公网 IPv4 候选，正在探测服务器分片能力…");

                using (HttpClient probe = CreateClient(null, cancellation, sources[0].AddressFamily))
                using (var probeRequest = new HttpRequestMessage(HttpMethod.Get, source)) {
                    probeRequest.Headers.Range = new RangeHeaderValue(0, 0);
                    using HttpResponseMessage response = await probe.SendAsync(probeRequest, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
                    if (response.StatusCode != HttpStatusCode.PartialContent || response.Content.Headers.ContentRange is not { HasRange: true, From: 0, To: 0, Length: > 0 } range)
                        return Fail("目标服务器不支持字节范围请求（HTTP 206 / Content-Range），不能安全拆分；未写入目标文件。", null);
                    _total = range.Length!.Value; _finalSource = response.RequestMessage?.RequestUri ?? source;
                    _etag = response.Headers.ETag is { IsWeak: false } strong ? strong : null;
                }
                if (_total <= 0) return Fail("服务器报告的文件长度无效。", null);
                Update(SegmentedDownloadPhase.Probing, "正在逐条绑定本地公网地址，探测真实下载目标的连通性、延迟与稳定性并排序…");
                MultiPathDiagnosticReport diagnostic = await MultiPathNetworkDiagnostics.RunAsync(_finalSource, _options, samples: 2, cancellation).ConfigureAwait(false);
                sources = diagnostic.Paths.Where(path => path.Reachable).Select(path => IPAddress.Parse(path.SourceAddress)).ToList();
                if (sources.Count == 0) return Fail("服务器支持分片，但所有候选公网源都无法通过绑定地址访问该目标：" + diagnostic.Summary, null);
                int distinct = sources.Select(address => address.ToString()).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                _degraded = distinct < 2; _multi = distinct >= 2;
                // Never create more than two concurrent range connections per verified reachable source. High shard
                // counts on a single-NIC/NAT path previously amplified retries and timeouts without adding capacity.
                count = Math.Min(count, Math.Max(2, distinct * 2));
                Logger.Info("多 IP 多路径下载：诊断排序=" + string.Join(" > ", diagnostic.Paths.Where(path => path.Reachable).Select(path => $"{path.SourceAddress}({path.AverageLatencyMs:0}ms/抖动{path.JitterMs:0}ms/评分{path.Score:0})")));
                if (_degraded) Logger.Warn("多 IP 多路径下载：诊断后只有 1 条可达路径，当前只能同源多线程降级，不能宣称多 IP 加速。");
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destination))!);
                await using (var init = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1, FileOptions.Asynchronous))
                    init.SetLength(_total);
                var statuses = new SegmentedShardStatus[count];
                var assignments = new IPAddress[count];
                for (int index = 0; index < count; index++)
                {
                    long start = (long)((decimal)_total * index / count);
                    long end = (long)((decimal)_total * (index + 1) / count) - 1;
                    assignments[index] = sources[index % sources.Count];
                    statuses[index] = new(index, start, end, 0, 0, assignments[index].ToString(), SegmentedShardState.Pending);
                }
                lock (_gate) _shards = statuses;
                for (int index = 0; index < assignments.Length; index++)
                    Logger.Info($"多 IP 多路径：分片 {index + 1}/{count} 计划路径 {assignments[index]} -> {_finalSource.Host}:{_finalSource.Port}；分片并非只是线程数，路径是否真正绑定成功以响应后的 SourceBound 与界面实时统计为准。");
                Update(SegmentedDownloadPhase.Downloading, _multi
                    ? $"正在通过 {distinct} 个不同公网源地址下载 {count} 个分片。"
                    : $"降级模式：{count} 个分片共用 1 个公网源地址，仅为多线程，不是多公网 IP。");
                _downloadStarted = Stopwatch.GetTimestamp();
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                Task[] workers = Enumerable.Range(0, count).Select(index => Task.Run(async () =>
                {
                    bool ok = await DownloadShardAsync(temporary, assignments[index], index, linked.Token).ConfigureAwait(false);
                    if (!ok) linked.Cancel();
                }, CancellationToken.None)).ToArray();
                try { await Task.WhenAll(workers).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!cancellation.IsCancellationRequested && workers.Any()) { }
                if (cancellation.IsCancellationRequested) { SetPhase(SegmentedDownloadPhase.Canceled, "分片下载已取消，目标文件未被替换。"); return Finish(false, "下载已取消。"); }
                if (statuses.Any(shard => shard.State != SegmentedShardState.Completed))
                {
                    int failed = statuses.Count(shard => shard.State == SegmentedShardState.Failed);
                    SetPhase(SegmentedDownloadPhase.Failed, $"有 {failed} 个分片在 {MaximumAttempts} 次尝试后仍失败；仅重试了各自区间，未从头重下整个文件。");
                    return Finish(false, $"{failed} 个分片失败。");
                }
                SetPhase(SegmentedDownloadPhase.Verifying, "全部分片完成，正在执行完整性校验…");
                string? mismatch = null;
                if (!string.IsNullOrWhiteSpace(expectedHash))
                    mismatch = new FileChecker { ActualSize = _total, Hash = expectedHash.Trim() }.Check(temporary);
                string digest;
                await using (FileStream input = new(temporary, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
                    digest = Convert.ToHexString(await SHA256.HashDataAsync(input, cancellation).ConfigureAwait(false)).ToLowerInvariant();
                if (mismatch is not null) { SetPhase(SegmentedDownloadPhase.Failed, "完整性校验失败：" + mismatch); return Finish(false, "完整性校验失败。"); }
                if (expectedHash is { Length: 64 } && !digest.Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
                { SetPhase(SegmentedDownloadPhase.Failed, "SHA-256 与提供方不一致。"); return Finish(false, "SHA-256 校验失败。"); }
                _integrity = "SHA-256 " + digest;
                File.Move(temporary, destination, overwrite: true);
                int actualDistinct = statuses.Where(shard => shard.SourceBound).Select(shard => shard.SourceAddress).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                bool actuallyMultiple = actualDistinct >= 2;
                foreach (SegmentedShardStatus shard in statuses)
                    Logger.Info($"多 IP 多路径实测路径：分片 {shard.Index + 1}，本地源 {shard.SourceAddress} -> {_finalSource.Host}:{_finalSource.Port}，{shard.Length} 字节，平均 {shard.BytesPerSecond / 1024d / 1024d:0.00} MiB/s，尝试 {shard.Attempts}");
                SetPhase(SegmentedDownloadPhase.Completed, actuallyMultiple ? $"完成：实际使用 {actualDistinct} 个不同公网源地址。" : "完成：实际只使用 1 个公网源地址（同 IP 多线程降级，不是多公网 IP）。");
                Logger.Info($"多 IP 多路径下载完成：{count} 分片，实际不同源地址 {actualDistinct} 个，多公网源={actuallyMultiple}，{"SHA-256 " + digest}");
                return Finish(true, actuallyMultiple ? "下载完成，并已使用多个不同公网源地址。" : "下载完成，但实际仅使用单一公网源，属于同 IP 多线程降级。");
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            { SetPhase(SegmentedDownloadPhase.Canceled, "分片下载已取消。"); return Finish(false, "下载已取消。"); }
            catch (Exception error)
            {
                Logger.Warn(error, "多 IP 多路径下载失败"); SetPhase(SegmentedDownloadPhase.Failed, "下载失败：" + error.Message); return Finish(false, error.Message);
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Logger.Warn(error, "清理未完成的分片临时文件失败"); }
            }
        }

        private async Task<bool> DownloadShardAsync(string file, IPAddress local, int index, CancellationToken cancellation)
        {
            SegmentedShardStatus current;
            lock (_gate) current = _shards[index];
            long offset = current.Start;
            for (int attempt = 1; attempt <= MaximumAttempts; attempt++)
            {
                cancellation.ThrowIfCancellationRequested();
                current = current with { Attempts = attempt, BytesReceived = offset - current.Start, State = attempt == 1 ? SegmentedShardState.Connecting : SegmentedShardState.Retrying };
                Replace(index, current);
                try
                {
                    using HttpClient client = CreateClient(local, cancellation);
                    var request = new HttpRequestMessage(HttpMethod.Get, _finalSource) { Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionOrLower };
                    request.Headers.Range = new RangeHeaderValue(offset, current.End);
                    if (_etag is not null) request.Headers.IfRange = new RangeConditionHeaderValue(_etag);
                    using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
                    if (response.StatusCode != HttpStatusCode.PartialContent || response.Content.Headers.ContentRange is not { HasRange: true } got || got.From != offset || got.To != current.End || got.Length != _total)
                        throw new InvalidDataException($"服务器返回了无效分片范围（期望 {offset}-{current.End}，状态 {(int)response.StatusCode}）。");
                    current = current with { State = SegmentedShardState.Downloading, SourceBound = true }; Replace(index, current);
                    await using FileStream output = new(file, FileMode.Open, FileAccess.Write, FileShare.ReadWrite, 128 * 1024, FileOptions.Asynchronous);
                    output.Seek(offset, SeekOrigin.Begin);
                    await using Stream payload = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
                    byte[] buffer = new byte[128 * 1024];
                    int read;
                    while ((read = await payload.ReadAsync(buffer.AsMemory(), cancellation).ConfigureAwait(false)) > 0)
                    {
                        if (offset + read > current.End + 1) throw new InvalidDataException("服务器发送了超过请求范围的字节。 ");
                        await output.WriteAsync(buffer.AsMemory(0, read), cancellation).ConfigureAwait(false);
                        offset += read; current = current with { BytesReceived = offset - current.Start }; Replace(index, current);
                    }
                    if (offset != current.End + 1) throw new EndOfStreamException($"分片提前结束：{offset - current.Start}/{current.Length} 字节。 ");
                    current = current with { State = SegmentedShardState.Completed, LastError = null }; Replace(index, current);
                    return true;
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { current = current with { State = SegmentedShardState.Canceled }; Replace(index, current); throw; }
                catch (Exception error) when (error is HttpRequestException or IOException or SocketException or TaskCanceledException or InvalidDataException or UnauthorizedAccessException)
                {
                    string reason = error is TaskCanceledException ? $"连接/读取超过 {_options.ConnectionTimeoutSeconds} 秒。" : error.Message;
                    current = current with { State = attempt == MaximumAttempts ? SegmentedShardState.Failed : SegmentedShardState.Retrying, LastError = reason }; Replace(index, current);
                    Logger.Warn(error, $"多 IP 多路径分片 #{index + 1} 第 {attempt} 次尝试失败，仅重试范围 {offset}-{current.End}：{reason}");
                    if (attempt == MaximumAttempts) return false;
                    await Task.Delay(TimeSpan.FromMilliseconds(250 * attempt), cancellation).ConfigureAwait(false);
                }
            }
            return false;
        }

        private HttpClient CreateClient(IPAddress? local, CancellationToken outer, AddressFamily? preferredFamily = null)
        {
            var handler = new SocketsHttpHandler
            {
                UseProxy = false, AllowAutoRedirect = true, AutomaticDecompression = DecompressionMethods.None,
                ConnectTimeout = TimeSpan.FromSeconds(_options.ConnectionTimeoutSeconds), PooledConnectionLifetime = TimeSpan.FromMinutes(1),
                ConnectCallback = async (context, token) =>
                {
                    using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token, outer); timeout.CancelAfter(TimeSpan.FromSeconds(_options.ConnectionTimeoutSeconds));
                    AddressFamily family = local?.AddressFamily ?? preferredFamily ?? AddressFamily.InterNetworkV6;
                    IPAddress[] resolved = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, timeout.Token).ConfigureAwait(false);
                    IPAddress? remote = resolved.FirstOrDefault(item => item.AddressFamily == family) ?? (local is null ? resolved.FirstOrDefault(item => item.AddressFamily == AddressFamily.InterNetworkV6) ?? resolved.FirstOrDefault() : null);
                    if (remote is null) throw new HttpRequestException(local is null ? "目标主机没有可解析的地址。" : $"目标主机没有与本地源 {local} 同地址族的记录。");
                    var socket = new Socket(remote.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                    try
                    {
                        if (local is not null) socket.Bind(new IPEndPoint(local, 0));
                        await socket.ConnectAsync(new IPEndPoint(remote, context.DnsEndPoint.Port), timeout.Token).ConfigureAwait(false);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch { socket.Dispose(); throw; }
                }
            };
            return new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
        }

        private static bool IsV6(IPAddress address) => address.AddressFamily == AddressFamily.InterNetworkV6;

        private void Replace(int index, SegmentedShardStatus status)
        {
            if (_downloadStarted != 0 && status.BytesReceived > 0)
            {
                double elapsed = Stopwatch.GetElapsedTime(_downloadStarted).TotalSeconds;
                if (elapsed > .05) status = status with { BytesPerSecond = status.BytesReceived / elapsed };
            }
            lock (_gate) { var copy = _shards.ToArray(); copy[index] = status; _shards = copy; }
            Report(force: status.State != SegmentedShardState.Downloading);
        }

        private void Update(SegmentedDownloadPhase phase, string message) { SetPhase(phase, message); Report(force: true); }
        private void SetPhase(SegmentedDownloadPhase phase, string message) { lock (_gate) { _phase = phase; _message = message; } }

        private void Report(bool force = false)
        {
            long now = Stopwatch.GetTimestamp(); if (!force && now - _lastReport < Stopwatch.Frequency / 10) return; _lastReport = now;
            IReadOnlyList<SegmentedShardStatus> shards; SegmentedDownloadPhase phase; string message;
            lock (_gate) { shards = _shards.ToArray(); phase = _phase; message = _message; }
            long bytes = shards.Sum(shard => shard.BytesReceived); IReadOnlyList<string> sources = shards.Where(shard => shard.SourceBound).Select(shard => shard.SourceAddress).Where(value => value.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            bool actualDegraded = _degraded || (sources.Count == 1 && shards.Any(shard => shard.SourceBound));
            Ipv6SegmentedDownloadService.Publish(new(phase, message, _source, _destination, _total, bytes, shards, actualDegraded, sources.Count >= 2, _integrity, shards.Sum(shard => shard.BytesPerSecond)));
        }

        private SegmentedDownloadResult Fail(string message, Exception? error)
        { if (error is not null) Logger.Warn(error, message); SetPhase(SegmentedDownloadPhase.Failed, message); Report(true); return Finish(false, message); }

        private SegmentedDownloadResult Finish(bool succeeded, string message)
        {
            Report(true); IReadOnlyList<SegmentedShardStatus> shards; lock (_gate) shards = _shards.ToArray();
            bool actualMulti = shards.Where(shard => shard.SourceBound).Select(shard => shard.SourceAddress).Distinct(StringComparer.OrdinalIgnoreCase).Count() >= 2;
            bool singleActual = shards.Any(shard => shard.SourceBound) && !shards.Where(shard => shard.SourceBound).Select(shard => shard.SourceAddress).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any();
            return new(succeeded, message, succeeded ? _destination : null, shards.Sum(shard => shard.BytesReceived), _integrity, shards, actualMulti && succeeded, _degraded || singleActual);
        }
    }
}

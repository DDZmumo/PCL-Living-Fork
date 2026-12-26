// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using MeloongCore;

namespace PCL;

internal sealed record MultiPathDiagnosticResult(string SourceAddress, string Family, bool Reachable, double AverageLatencyMs,
    double JitterMs, int Successes, int Samples, double Score, string? Error);

internal sealed record MultiPathDiagnosticReport(Uri Target, IReadOnlyList<MultiPathDiagnosticResult> Paths, string Summary, DateTime CompletedUtc);

/// <summary>Source-bound HTTP probes used by both the settings diagnostic and the downloader's path ordering.</summary>
internal static class MultiPathNetworkDiagnostics
{
    internal static async Task<MultiPathDiagnosticReport> RunAsync(Uri target, Ipv6DownloadOptions options, int samples = 3, CancellationToken cancellation = default)
    {
        samples = Math.Clamp(samples, 1, 5);
        Ipv6SourceSnapshot found = Ipv6NetworkAddressResolver.Discover(options);
        var sources = new List<IPAddress>(found.PublicIpv6);
        if (!options.ForceIpv6 && options.AllowIpv4Fallback) sources.AddRange(found.PublicIpv4);
        if (sources.Count == 0)
        {
            string summary = options.ForceIpv6 || !options.AllowIpv4Fallback
                ? "未发现可绑定的公网 IPv6；当前配置禁止回退 IPv4。" : "未发现可绑定的公网 IPv6 或 IPv4；NAT 内网地址不参与多路径。";
            Logger.Warn("多路径诊断：" + summary);
            return new(target, Array.Empty<MultiPathDiagnosticResult>(), summary, DateTime.UtcNow);
        }
        Task<MultiPathDiagnosticResult>[] work = sources.Select(source => ProbeAsync(target, source, options, samples, cancellation)).ToArray();
        MultiPathDiagnosticResult[] results = await Task.WhenAll(work).ConfigureAwait(false);
        foreach (MultiPathDiagnosticResult path in results)
            Logger.Info($"多路径诊断 {path.SourceAddress} ({path.Family})：可达={path.Reachable}，成功 {path.Successes}/{path.Samples}，平均 {path.AverageLatencyMs:0.0} ms，抖动 {path.JitterMs:0.0} ms，评分 {path.Score:0.0}" + (path.Error is null ? "" : "，错误：" + path.Error));
        MultiPathDiagnosticResult[] ordered = results.OrderByDescending(item => item.Score).ThenBy(item => item.AverageLatencyMs).ToArray();
        int reachable = ordered.Count(item => item.Reachable);
        string text = reachable == 0 ? "所有候选源均探测失败，不能建立多路径。" : reachable == 1 ? "只有 1 条可用路径；可继续单路径或同源多线程，但不能宣称多 IP 加速。" : $"发现 {reachable} 条可用路径，下载时会优先分配给评分最高、延迟和抖动更低的路径。";
        return new(target, ordered, text, DateTime.UtcNow);
    }

    private static async Task<MultiPathDiagnosticResult> ProbeAsync(Uri target, IPAddress local, Ipv6DownloadOptions options, int samples, CancellationToken outer)
    {
        var times = new List<double>(); string? lastError = null;
        for (int sample = 0; sample < samples; sample++)
        {
            outer.ThrowIfCancellationRequested();
            var handler = new SocketsHttpHandler
            {
                UseProxy = false, AllowAutoRedirect = true, AutomaticDecompression = DecompressionMethods.None,
                ConnectTimeout = TimeSpan.FromSeconds(Math.Clamp(options.ConnectionTimeoutSeconds, 3, 30)),
                ConnectCallback = async (context, token) =>
                {
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, outer); linked.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(options.ConnectionTimeoutSeconds, 3, 30)));
                    IPAddress[] resolved = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, linked.Token).ConfigureAwait(false);
                    IPAddress remote = resolved.FirstOrDefault(item => item.AddressFamily == local.AddressFamily) ?? throw new HttpRequestException($"目标没有与本地 {local} 同地址族的解析记录。");
                    var socket = new Socket(remote.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                    try { socket.Bind(new IPEndPoint(local, 0)); await socket.ConnectAsync(new IPEndPoint(remote, context.DnsEndPoint.Port), linked.Token).ConfigureAwait(false); return new NetworkStream(socket, ownsSocket: true); }
                    catch { socket.Dispose(); throw; }
                }
            };
            using var client = new HttpClient(handler, true) { Timeout = Timeout.InfiniteTimeSpan };
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(outer); timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(options.ConnectionTimeoutSeconds, 3, 30)));
            long started = Stopwatch.GetTimestamp();
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, target) { Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionOrLower };
                request.Headers.Range = new RangeHeaderValue(0, 0); request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
                using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                if ((int)response.StatusCode is < 200 or >= 400) throw new HttpRequestException($"HTTP {(int)response.StatusCode}");
                times.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
            catch (Exception error) when (error is HttpRequestException or IOException or SocketException or OperationCanceledException)
            { lastError = error is OperationCanceledException ? $"超时 {options.ConnectionTimeoutSeconds}s" : error.Message; }
            if (sample + 1 < samples) { try { await Task.Delay(120, outer).ConfigureAwait(false); } catch (OperationCanceledException) { break; } }
        }
        if (times.Count == 0) return new(local.ToString(), local.AddressFamily == AddressFamily.InterNetworkV6 ? "IPv6" : "IPv4", false, double.PositiveInfinity, 0, 0, samples, -1000, lastError ?? "不可达");
        double avg = times.Average(), jitter = times.Count > 1 ? Math.Sqrt(times.Sum(value => Math.Pow(value - avg, 2)) / times.Count) : 0;
        double ratio = (double)times.Count / samples, score = ratio * 100000 + 10000 / (avg + 50) - jitter * 5 - (samples - times.Count) * 500;
        return new(local.ToString(), local.AddressFamily == AddressFamily.InterNetworkV6 ? "IPv6" : "IPv4", true, avg, jitter, times.Count, samples, score, lastError);
    }
}

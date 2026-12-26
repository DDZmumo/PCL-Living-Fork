// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using MeloongCore;

namespace PCL;

internal enum Ipv6TcpState { Disabled, Unconnected, Connecting, Connected, ReconnectWaiting, Failed }

internal sealed record Ipv6TcpStatus(Ipv6TcpState State, string Message, string Endpoint = "", int Attempt = 0, DateTime? UpdatedUtc = null);

internal static class Ipv6EndpointParser
{
    /// <summary>
    /// Accepts a raw IPv6 literal (uses the separate port value) or bracketed [IPv6]:port. A bracketed port replaces
    /// the separate value, so callers never append a second port. Unbracketed text with a trailing hextet is always an
    /// address, because it is impossible to distinguish a port from part of an IPv6 literal.
    /// </summary>
    internal static bool TryParse(string? input, int fallbackPort, out IPAddress? address, out int port, out string error, bool allowLocalForTests = false)
    {
        address = null; port = fallbackPort; error = "";
        string text = (input ?? "").Trim();
        if (text.Length == 0) { error = "请输入目标 IPv6 地址。"; return false; }
        if (fallbackPort is < 1 or > 65535) { error = "端口必须在 1 到 65535 之间。"; return false; }
        if (text.StartsWith('['))
        {
            int close = text.IndexOf(']'); if (close < 2) { error = "方括号地址格式无效，应为 [IPv6地址]:端口。"; return false; }
            string suffix = text[(close + 1)..]; if (suffix.Length > 0)
            {
                if (!suffix.StartsWith(':') || !int.TryParse(suffix[1..], NumberStyles.None, CultureInfo.InvariantCulture, out port) || port is < 1 or > 65535)
                { error = "地址后的端口无效，端口必须在 1 到 65535 之间。"; return false; }
            }
            text = text[1..close];
        }
        else if (text.Contains('%') || text.Contains(':')) { /* raw IPv6 or scoped literal */ }
        else { error = "这里只接受 IPv6 地址；如需指定端口，请使用 [IPv6地址]:端口。"; return false; }
        if (!IPAddress.TryParse(text, out IPAddress? parsed) || parsed.AddressFamily != AddressFamily.InterNetworkV6)
        { error = "IPv6 地址格式无效。"; return false; }
        if (!allowLocalForTests && (parsed.Equals(IPAddress.IPv6Loopback) || parsed.Equals(IPAddress.IPv6Any) || parsed.IsIPv6Multicast || parsed.IsIPv6LinkLocal || parsed.IsIPv6SiteLocal || parsed.IsIPv6Teredo))
        { error = "目标必须是公网单播 IPv6 地址，不能是回环、未指定、组播、链路本地或 Teredo 地址。"; return false; }
        if (!allowLocalForTests && (parsed.GetAddressBytes()[0] & 0xE0) != 0x20)
        { error = "目标不是公网单播 IPv6 地址（需要 2000::/3）；本启动器不会把内网/ULA 地址当作公网 IPv6。"; return false; }
        address = parsed; return true;
    }

    internal static string Format(IPAddress address, int port) => $"[{address}]:{port}";
}

/// <summary>
/// Direct TCP transport over a native IPv6 socket. This type only opens and monitors the TCP connection; it does not
/// tunnel game traffic and does not promise to pass carrier NAT, firewall or ISP filtering. It has NOT been verified
/// against a real public IPv6 peer in the development environment; only parser, disabled-state and build checks ran.
/// </summary>
internal sealed class Ipv6TcpConnectionController
{
    private readonly object _gate = new();
    private CancellationTokenSource? _cancellation;
    private Task? _loop;
    private Socket? _socket;
    private int _generation;
    private Ipv6TcpStatus _status = new(Ipv6TcpState.Unconnected, "未连接");
    internal event Action<Ipv6TcpStatus>? StatusChanged;
    internal Ipv6TcpStatus Status { get { lock (_gate) return _status; } }
    internal Socket? Socket { get { lock (_gate) return _socket; } }

    internal Task<bool> ConnectAsync(Ipv6ConnectionOptions options)
    {
        if (!options.Enabled) { Publish(new(Ipv6TcpState.Disabled, "IPv6 联机未启用。请先打开启用开关。")); return Task.FromResult(false); }
        if (!Ipv6EndpointParser.TryParse(options.TargetAddress, options.Port, out IPAddress? target, out int port, out string error))
        { Publish(new(Ipv6TcpState.Failed, error)); return Task.FromResult(false); }
        var next = new CancellationTokenSource(); int generation;
        lock (_gate)
        {
            _cancellation?.Cancel(); _socket?.Dispose(); _socket = null;
            _cancellation = next; generation = ++_generation;
        }
        var normalized = new Ipv6ConnectionOptions { Enabled = options.Enabled, TargetAddress = target!.ToString(), Port = port,
            TimeoutSeconds = options.TimeoutSeconds, AutoReconnect = options.AutoReconnect };
        _loop = Task.Run(() => RunAsync(normalized, target, port, generation, next.Token));
        return Task.FromResult(true);
    }

    internal async Task DisconnectAsync()
    {
        Task? loop; lock (_gate) { _generation++; _cancellation?.Cancel(); _socket?.Dispose(); _socket = null; loop = _loop; _loop = null; }
        if (loop is not null) try { await loop.ConfigureAwait(false); } catch (OperationCanceledException) { }
        Publish(new(Ipv6TcpState.Unconnected, "未连接（已手动断开）"));
    }

    private async Task RunAsync(Ipv6ConnectionOptions options, IPAddress target, int port, int generation, CancellationToken token)
    {
        string endpoint = Ipv6EndpointParser.Format(target, port); int attempt = 0;
        while (!token.IsCancellationRequested && generation == CurrentGeneration())
        {
            attempt++; Publish(new(Ipv6TcpState.Connecting, $"正在直接连接 {endpoint}…", endpoint, attempt));
            Socket? connected = null;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(options.TimeoutSeconds, 1, 120)));
                connected = new Socket(AddressFamily.InterNetworkV6, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                connected.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                lock (_gate) { if (generation != _generation) { connected.Dispose(); return; } _socket = connected; }
                await connected.ConnectAsync(new IPEndPoint(target, port), timeout.Token).ConfigureAwait(false);
                Publish(new(Ipv6TcpState.Connected, $"已通过公网 IPv6 建立 TCP 连接：{endpoint}（尚未验证对端游戏协议或运营商可达性）", endpoint, attempt));
                Logger.Info("IPv6 联机 TCP 已连接 " + endpoint + "；底层连接只验证 TCP，不代表已完成真实联机测试。");
                while (!token.IsCancellationRequested && generation == CurrentGeneration() && connected.Connected)
                {
                    await Task.Delay(400, token).ConfigureAwait(false);
                    if (connected.Poll(0, SelectMode.SelectRead) && connected.Available == 0) throw new SocketException((int)SocketError.ConnectionReset);
                }
                if (token.IsCancellationRequested) break;
                throw new SocketException((int)SocketError.ConnectionReset);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception error) when (error is SocketException or OperationCanceledException or ObjectDisposedException)
            {
                connected?.Dispose(); lock (_gate) if (ReferenceEquals(_socket, connected)) _socket = null;
                string reason = error is OperationCanceledException ? $"连接超时（{options.TimeoutSeconds} 秒）" : error is SocketException socketError ? SocketReason(socketError, endpoint) : "套接字已关闭";
                if (!options.AutoReconnect || token.IsCancellationRequested)
                { Publish(new(Ipv6TcpState.Failed, "连接失败：" + reason + "。未验证运营商网络是否放行入站 TCP。", endpoint, attempt)); Logger.Warn(error, "IPv6 联机 TCP 连接失败"); return; }
                int delay = Math.Min(15, 1 << Math.Min(attempt - 1, 4)); Publish(new(Ipv6TcpState.ReconnectWaiting, $"连接失败：{reason}。{delay} 秒后自动重连。", endpoint, attempt));
                try { await Task.Delay(TimeSpan.FromSeconds(delay), token).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
            }
        }
        lock (_gate) { _socket?.Dispose(); _socket = null; if (generation == _generation) _cancellation = null; }
        if (!token.IsCancellationRequested && generation == CurrentGeneration()) Publish(new(Ipv6TcpState.Unconnected, "连接已结束。", endpoint, attempt));
    }

    private int CurrentGeneration() { lock (_gate) return _generation; }

    private static string SocketReason(SocketException error, string endpoint) => error.SocketErrorCode switch
    {
        SocketError.NetworkUnreachable or SocketError.HostUnreachable => $"本机当前没有到 {endpoint} 的可达 IPv6 路由，或公网 IPv6 未启用",
        SocketError.ConnectionRefused => "对端拒绝连接（端口未监听或被防火墙拒绝）",
        SocketError.TimedOut => "TCP 握手超时", SocketError.AddressNotAvailable => "目标地址不可用",
        _ => error.Message
    };

    private void Publish(Ipv6TcpStatus status)
    {
        status = status with { UpdatedUtc = DateTime.UtcNow }; lock (_gate) _status = status;
        try { StatusChanged?.Invoke(status); } catch (Exception error) { Logger.Warn(error, "IPv6 联机状态通知失败"); }
    }
}

internal static class Ipv6TcpConnectionService
{
    internal static Ipv6TcpConnectionController Shared { get; } = new();
}

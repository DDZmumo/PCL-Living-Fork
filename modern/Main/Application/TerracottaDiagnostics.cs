// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using STUN.Client;
using STUN.Enums;
using STUN.Messages;
using STUN.StunResult;
using System.Text.Json;
using PCLCS;

namespace PCL;

internal sealed record NetworkCheck(string Label, string Value, bool? Passed);
internal sealed record NetworkDiagnosis(string Title, string Advice, params NetworkCheck[] Checks);

/// <summary>Opt-in checks only. No room code, player information or observed addresses leave this service.</summary>
internal static class TerracottaDiagnostics
{
    // Terracotta v0.4.2 src/easytier/publics.rs. The two HTTPS paths share one transport endpoint.
    private static readonly (string Host, int Port)[] Nodes = [
        ("public.easytier.top", 11010), ("public2.easytier.cn", 54321), ("etnode.zkitefly.eu.org", 443)
    ];

    internal static async Task<NetworkDiagnosis> AssessAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var ip4 = ConnectAsync("www.cloudflare.com", 443, AddressFamily.InterNetwork, token);
        var ip6 = ConnectAsync("www.cloudflare.com", 443, AddressFamily.InterNetworkV6, token);
        var nodes = Nodes.Select(node => ConnectAsync(node.Host, node.Port, AddressFamily.Unspecified, token)).ToArray();
        var mapping = CheckMappingAsync(token);
        bool? global = GlobalIPv6();
        await Task.WhenAll(nodes.Append(ip4).Append(ip6)).ConfigureAwait(false);
        var nat = await mapping.ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return Evaluate(await ip4, await ip6, global, nat.Mapping, nodes.Select(t => t.Result).ToArray(), nat.Filter);
    }

    internal enum Mapping { Unknown, OneReply, Direct, Stable, Variable }
    internal enum Filtering { Unknown, Unsupported, Independent, Address, PortLikely }

    internal static NetworkDiagnosis Evaluate(bool v4, bool v6, bool? global, Mapping mapping, bool[] nodes,
        Filtering filter = Filtering.Unknown)
    {
        int count = nodes.Count(value => value);
        bool udp = mapping != Mapping.Unknown;
        var reasons = new List<string>();
        if (count == 0) reasons.Add("公共节点均未响应，检查 DNS、代理或换用其他网络。");
        if (!udp) reasons.Add("未收到 STUN 回包，可能是 UDP 受限或检测服务不可达，可用手机热点对比。");
        if (mapping == Mapping.Variable) reasons.Add("不同目标的公网映射不同，直连可能受限，可尝试交换房主。");
        if (mapping == Mapping.OneReply) reasons.Add("收到了 STUN 回包，但没有足够的映射信息。");
        if (filter == Filtering.PortLikely) reasons.Add("入站回包可能受地址和端口限制，可尝试交换房主。");
        if (!v4 && !v6) reasons.Add("双栈测试站点均未连通，建议检查网络后重试。");
        bool difficult = mapping == Mapping.Variable || filter == Filtering.PortLikely || count == 0 && (v4 || v6);
        string title = difficult ? "直连可能困难" : reasons.Count == 0 ? "直连条件良好" : "暂无法判断";
        if (reasons.Count == 0) reasons.Add("公共节点和 UDP 均有响应，未发现随目标变化的映射。");
        reasons.Add("仅评估本机网络，实际结果取决于双方网络和游戏端口。");
        string nat = mapping switch {
            Mapping.Variable => "NAT4 · 对称型（推测）",
            Mapping.Stable => filter switch {
                Filtering.Independent => "NAT1 · 全锥型（推测）",
                Filtering.Address => "NAT2 · 受限锥型（推测）",
                Filtering.PortLikely => "NAT3 · 端口受限锥型（推测）",
                _ => "映射稳定，类型待定"
            },
            Mapping.Direct when filter == Filtering.Independent => "开放网络",
            Mapping.Direct when filter == Filtering.PortLikely => "疑似对称 UDP 防火墙",
            Mapping.Direct => "未观察到地址转换", _ => "证据不足"
        };
        string incoming = filter switch {
            Filtering.Independent => "端点无关",
            Filtering.Address => "限制来源地址",
            Filtering.PortLikely => "可能限制地址与端口",
            Filtering.Unsupported => "服务未提供备用回包",
            _ => "证据不足"
        };
        string failed = string.Join("、", Nodes.Where((_, i) => !nodes[i]).Select(n => n.Host));
        return new NetworkDiagnosis(title, string.Join(LauncherText.Active == LauncherText.English ? " " : "", reasons.Select(LauncherText.Get)),
            new("IPv4 · TCP", v4 ? "已连通" : "未连通", v4),
            new("IPv6 · TCP", v6 ? "已连通" : "未连通", v6),
            new("全局 IPv6 地址", global switch { true => "已分配", false => "未发现", _ => "无法读取" }, global),
            new("UDP · IPv4", udp ? "收到 STUN 回包" : "无回包", udp),
            new("NAT 类型", nat, mapping is Mapping.Unknown or Mapping.OneReply ? null : mapping != Mapping.Variable),
            new("入站过滤", incoming, filter == Filtering.Independent ? true : null),
            new("公共节点 · TCP", LauncherText.Format("{0}/{1} 可达", count, nodes.Length) +
                (failed.Length > 0 ? LauncherText.Format("，未连通：{0}", failed) : ""), count > 0));
    }

    private static bool? GlobalIPv6()
    {
        try {
            return NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up &&
                n.NetworkInterfaceType != NetworkInterfaceType.Loopback).SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Any(a => a.Address.AddressFamily == AddressFamily.InterNetworkV6 &&
                    (a.Address.GetAddressBytes()[0] & 0xe0) == 0x20 && !a.Address.ToString().StartsWith("2001:db8:", StringComparison.OrdinalIgnoreCase));
        } catch (NetworkInformationException) { return null; }
    }

    private static async Task<bool> ConnectAsync(string host, int port, AddressFamily family, CancellationToken token)
    {
        if (family == AddressFamily.InterNetworkV6 && !Socket.OSSupportsIPv6 ||
            family == AddressFamily.InterNetwork && !Socket.OSSupportsIPv4) return false;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(4));
        try {
            using var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
            var addresses = await Dns.GetHostAddressesAsync(host, family, deadline.Token).ConfigureAwait(false);
            if (addresses.Length == 0) return false;
            await socket.ConnectAsync(addresses, port, deadline.Token).ConfigureAwait(false);
            return true;
        } catch (OperationCanceledException) when (!token.IsCancellationRequested) { return false; }
        catch (SocketException) { return false; }
    }

    // NatTypeTester 11.0.0 (Stun.Net.Protocol, MIT). Run discovery on dedicated
    // sockets so earlier destinations do not open the inbound filter under test.
    private static readonly string[] DiscoveryServers = [
        "stun.miwifi.com", "stun.m-online.net", "stun.fitauto.ru", "stun.voipgate.com"
    ];

    private static async Task<(Mapping Mapping, Filtering Filter)> CheckMappingAsync(CancellationToken token)
    {
        if (!Socket.OSSupportsIPv4) return default;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(10));
        var fallback = CompareBindingsAsync(budget.Token);
        var candidates = new List<Task<(Mapping, Filtering)>>();
        (Mapping Mapping, Filtering Filter) best = default;
        try {
            foreach (string host in DiscoveryServers) {
                if (budget.IsCancellationRequested) break;
                candidates.Add(DiscoverAsync(host, budget.Token));
                if (candidates.Count < 2) continue;
                if (await CollectAsync().ConfigureAwait(false)) return best;
            }
            while (candidates.Count > 0 && !budget.IsCancellationRequested)
                if (await CollectAsync().ConfigureAwait(false)) return best;
            var basic = await fallback.ConfigureAwait(false);
            return best.Mapping == Mapping.Unknown || basic.Item1 is Mapping.Variable or Mapping.Stable ? basic : best;
        } finally {
            budget.Cancel();
            await Task.WhenAll(candidates.Cast<Task>().Append(fallback)).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
        }

        async Task<bool> CollectAsync() {
            var task = await Task.WhenAny(candidates).ConfigureAwait(false);
            candidates.Remove(task);
            var result = await task.ConfigureAwait(false);
            if (result.Item1 == Mapping.Unknown) return false;
            best = result;
            if (result.Item1 == Mapping.OneReply) return false;
            return result.Item1 == Mapping.Variable || result.Item2 is Filtering.Independent or Filtering.Address or Filtering.PortLikely;
        }
    }

    private static async Task<(Mapping, Filtering)> DiscoverAsync(string host, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        (Mapping, Filtering) partialResult = default;
        try {
            var server = await ResolveAsync(host, 3478, deadline.Token).ConfigureAwait(false);
            if (server is null) return default;
            using var modern = BindLocal(server);
            var result = await RunDiscoveryAsync(modern, server, new Stun5389NatBehaviorDiscovery(server), deadline.Token).ConfigureAwait(false);
            var mapping = result.MappingBehavior switch {
                MappingBehavior.Direct => Mapping.Direct,
                MappingBehavior.EndpointIndependent => Mapping.Stable,
                MappingBehavior.AddressDependent or MappingBehavior.AddressAndPortDependent => Mapping.Variable,
                _ => Mapping.Unknown
            };
            var filtering = result.FilteringBehavior switch {
                FilteringBehavior.EndpointIndependent => Filtering.Independent,
                FilteringBehavior.AddressDependent => Filtering.Address,
                FilteringBehavior.AddressAndPortDependent => Filtering.PortLikely,
                _ => Filtering.Unknown
            };
            if (mapping != Mapping.Unknown) return (mapping, filtering);
            if (result.PublicEndPoint is not null) partialResult = (Mapping.OneReply, filtering);
            using var legacy = BindLocal(server);
            var classic = await RunDiscoveryAsync(legacy, server, new Stun3489NatTypeDiscovery(server), deadline.Token).ConfigureAwait(false);
            var classified = Classify(classic.NatType);
            if (classified.Item1 != Mapping.Unknown) return classified;
            return classic.PublicEndPoint is not null ? (Mapping.OneReply, filtering) : partialResult;
        } catch (Exception ex) when (ProbeFailed(ex)) { return partialResult; }
    }

    internal static (Mapping, Filtering) Classify(NatType type) => type switch {
        NatType.OpenInternet => (Mapping.Direct, Filtering.Independent),
        NatType.FullCone => (Mapping.Stable, Filtering.Independent),
        NatType.RestrictedCone => (Mapping.Stable, Filtering.Address),
        NatType.PortRestrictedCone => (Mapping.Stable, Filtering.PortLikely),
        NatType.Symmetric => (Mapping.Variable, Filtering.Unknown),
        NatType.SymmetricUdpFirewall => (Mapping.Direct, Filtering.PortLikely),
        _ => default
    };

    private static bool ProbeFailed(Exception ex) => ex is OperationCanceledException or SocketException or
        System.Security.Authentication.AuthenticationException or InvalidDataException or ArgumentException;

    private static UdpClient BindLocal(IPEndPoint server) {
        using var route = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        route.Connect(server);
        return new UdpClient(new IPEndPoint(((IPEndPoint)route.LocalEndPoint!).Address, 0));
    }

    private static async Task<IPEndPoint?> ResolveAsync(string host, int port, CancellationToken token) {
        var ips = await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, token).ConfigureAwait(false);
        return ips.FirstOrDefault() is { } ip ? new IPEndPoint(ip, port) : null;
    }

    // A remote STUN response must never redirect discovery to a private address
    // or to an unrelated port. Ordinary bindings only contact the configured server.
    internal static bool AllowDestination(IPEndPoint primary, IPEndPoint target) {
        if (target.Equals(primary)) return true;
        if (target.AddressFamily != AddressFamily.InterNetwork || target.Port is not (3478 or 3479)) return false;
        var ip = target.Address.GetAddressBytes();
        return ip[0] is not (0 or 10 or 127 or >= 224) &&
            !(ip[0] == 169 && ip[1] == 254 || ip[0] == 172 && ip[1] is >= 16 and <= 31 ||
              ip[0] == 192 && ip[1] is 0 or 168 || ip[0] == 100 && ip[1] is >= 64 and <= 127 ||
              ip[0] == 198 && ip[1] is 18 or 19);
    }

    internal static async Task<T> RunDiscoveryAsync<T>(UdpClient udp, IPEndPoint server, IStunDiscovery<T> discovery,
        CancellationToken token) where T : StunResult
    {
        var local = (IPEndPoint)udp.Client.LocalEndPoint!;
        for (int step = 0; discovery.Request is { } request; step++) {
            token.ThrowIfCancellationRequested();
            if (step >= 6 || !AllowDestination(server, request.SendTo)) throw new InvalidDataException("Invalid STUN destination.");
            bool accepted = false;
            for (int retry = 0; retry < 2 && !accepted; retry++) {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromMilliseconds(retry == 0 ? 450 : 850));
                try {
                    await udp.SendAsync(request.Message.Bytes, request.SendTo, timeout.Token).ConfigureAwait(false);
                    for (int i = 0; i < 8; i++) {
                        var packet = await udp.ReceiveAsync(timeout.Token).ConfigureAwait(false);
                        if (request.Message.ChangeRequest is null && !packet.RemoteEndPoint.Equals(request.SendTo)) continue;
                        if (StunMessage.TryParse(packet.Buffer, out var message) && discovery.Receive(message, packet.RemoteEndPoint, local)) {
                            accepted = true;
                            break;
                        }
                    }
                } catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
            }
            if (!accepted) discovery.HandleTimeout();
        }
        return discovery.Result;
    }

    // If no discovery-capable service answers, compare ordinary bindings on one socket.
    private static async Task<(Mapping, Filtering)> CompareBindingsAsync(CancellationToken token)
    {
        try {
            using var udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
            var a = await Binding("stun.cloudflare.com", 3478).ConfigureAwait(false);
            var b = await Binding("stun.l.google.com", 19302).ConfigureAwait(false);
            if (a is null && b is null) return default;
            if (a is null || b is null || a.Value.Server.Address.Equals(b.Value.Server.Address))
                return (Mapping.OneReply, Filtering.Unknown);
            return (a.Value.Public.Equals(b.Value.Public) ? Mapping.Stable : Mapping.Variable, Filtering.Unsupported);

            async Task<(IPEndPoint Server, IPEndPoint Public)?> Binding(string host, int port) {
                try {
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                    deadline.CancelAfter(TimeSpan.FromSeconds(3));
                    var endpoint = await ResolveAsync(host, port, deadline.Token).ConfigureAwait(false);
                    if (endpoint is null) return null;
                    var reply = await RunDiscoveryAsync(udp, endpoint,
                        new Stun5389NatBehaviorDiscovery(endpoint, StunTest.Binding), deadline.Token).ConfigureAwait(false);
                    return reply.PublicEndPoint is { } mapped ? (endpoint, mapped) : null;
                } catch (Exception ex) when (ProbeFailed(ex)) { return null; }
            }
        } catch (SocketException) { return default; }
    }

    // Terracotta guest-ok exposes only this IPv4 loopback endpoint. Do not follow arbitrary URLs.
    internal static int? GamePort(string? address)
    {
        if (address == "127.0.0.1") return 25565;
        const string prefix = "127.0.0.1:";
        return address?.StartsWith(prefix, StringComparison.Ordinal) == true &&
            int.TryParse(address.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int port) &&
            port is > 0 and <= 65535 ? port : null;
    }

    internal static async Task<NetworkDiagnosis> CheckGameAsync(string? address, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (GamePort(address) is not { } port)
            return new("无法检测游戏端口", "陶瓦没有返回可用的本机转发地址，请重新加入房间。");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        bool connected = false;
        try {
            using var client = new TcpClient(AddressFamily.InterNetwork);
            await client.ConnectAsync(IPAddress.Loopback, port, deadline.Token).ConfigureAwait(false);
            connected = true;
            using var stream = client.GetStream();
            // Java Edition server-list ping: handshake (protocol -1, next state status) then status request. Never login.
            byte[] query = [19, 0, 255, 255, 255, 255, 15, 9, .. "127.0.0.1"u8, 0, 0, 1, 1, 0];
            BinaryPrimitives.WriteUInt16BigEndian(query.AsSpan(17, 2), (ushort)port);
            await stream.WriteAsync(query, deadline.Token).ConfigureAwait(false);
            int length = await ReadLength(stream, deadline.Token).ConfigureAwait(false);
            if (length is < 3 or > 131072) throw new InvalidDataException();
            byte[] frame = new byte[length];
            await stream.ReadExactlyAsync(frame, deadline.Token).ConfigureAwait(false);
            using var packet = new MemoryStream(frame);
            if (packet.ReadByte() != 0 || await ReadLength(packet, deadline.Token) != packet.Length - packet.Position)
                throw new InvalidDataException();
            using var status = JsonDocument.Parse(frame.AsMemory((int)packet.Position));
            if (status.RootElement.ValueKind != JsonValueKind.Object ||
                !status.RootElement.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Object ||
                !version.TryGetProperty("protocol", out var protocol) || protocol.ValueKind != JsonValueKind.Number)
                throw new InvalidDataException();
            return new("游戏端口可达", "已通过陶瓦收到 Minecraft 状态响应。登录仍需版本、模组与账号匹配。");
        } catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or SocketException or OperationCanceledException) {
            token.ThrowIfCancellationRequested();
            return connected
                ? new("本机转发已连接，游戏响应未确认", "请房主确认存档仍对局域网开放，并检查游戏端口。关闭服务器状态查询也可能导致检测超时。")
                : new("本机转发端口不可达", "请检查陶瓦是否仍在运行，确认房间状态后重新加入。");
        }
    }

    private static async Task<int> ReadLength(Stream stream, CancellationToken token)
    {
        byte[] b = new byte[1];
        int value = 0;
        for (int shift = 0; shift <= 14; shift += 7) {
            await stream.ReadExactlyAsync(b, token).ConfigureAwait(false);
            value |= (b[0] & 127) << shift;
            if (b[0] < 128) return value;
        }
        throw new InvalidDataException();
    }
}

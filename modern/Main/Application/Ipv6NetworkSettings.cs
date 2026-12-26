// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using MeloongCore;

namespace PCL;

internal static class Ipv6SettingKeys
{
    internal const string DownloadEnabled = "UiIpv6DownloadEnabled";
    internal const string DownloadShards = "UiIpv6DownloadShards";
    internal const string DownloadTimeout = "UiIpv6DownloadTimeoutSeconds";
    internal const string DownloadForceIpv6 = "UiIpv6DownloadForceIpv6";
    internal const string DownloadAllowIpv4Fallback = "UiIpv6DownloadAllowIpv4Fallback";
    internal const string ConnectionEnabled = "UiIpv6ConnectionEnabled";
    internal const string ConnectionTarget = "UiIpv6ConnectionTarget";
    internal const string ConnectionPort = "UiIpv6ConnectionPort";
    internal const string ConnectionTimeout = "UiIpv6ConnectionTimeoutSeconds";
    internal const string ConnectionAutoReconnect = "UiIpv6ConnectionAutoReconnect";

    internal static Ipv6DownloadOptions ReadDownloadOptions()
    {
        Ipv6DownloadOptions result = Ipv6NetworkOptionsStore.Read();
        result.Enabled = Settings.Get<bool>(DownloadEnabled);
        result.Shards = Math.Clamp(Settings.Get<int>(DownloadShards), 2, 32);
        result.ConnectionTimeoutSeconds = Math.Clamp(Settings.Get<int>(DownloadTimeout), 5, 120);
        result.ForceIpv6 = Settings.Get<bool>(DownloadForceIpv6);
        result.AllowIpv4Fallback = Settings.Get<bool>(DownloadAllowIpv4Fallback);
        return result;
    }

    internal static Ipv6ConnectionOptions ReadConnectionOptions() => new()
    {
        Enabled = Settings.Get<bool>(ConnectionEnabled), TargetAddress = Settings.Get<string>(ConnectionTarget) ?? "",
        Port = Math.Clamp(Settings.Get<int>(ConnectionPort), 1, 65535), TimeoutSeconds = Math.Clamp(Settings.Get<int>(ConnectionTimeout), 1, 120),
        AutoReconnect = Settings.Get<bool>(ConnectionAutoReconnect)
    };
}

internal static class Ipv6NetworkOptionsStore
{
    private const string StoreName = "ipv6-network-options";
    internal const string RiskNotice = "手动填写的源地址必须已经分配给本机网卡，并允许该程序绑定。地址错误、运营商禁止源地址选择或使用代理/VPN 时，绑定可能失败；请只填写你确认归属本机的公网地址。";

    internal static Ipv6DownloadOptions Read() => LauncherFeatureStorage.Read(StoreName, () => new Ipv6DownloadOptions());

    internal static void SaveManualAddresses(IEnumerable<string> ipv6, IEnumerable<string> ipv4)
    {
        Ipv6DownloadOptions options = Read(); options.ManualIpv6Addresses = Clean(ipv6, AddressFamily.InterNetworkV6); options.ManualIpv4Addresses = Clean(ipv4, AddressFamily.InterNetwork);
        LauncherFeatureStorage.Write(StoreName, options);
    }

    private static List<string> Clean(IEnumerable<string> values, AddressFamily family)
    {
        var result = new List<string>();
        foreach (string raw in values) {
            if (!IPAddress.TryParse(raw.Trim().Trim('[', ']'), out IPAddress? address) || address.AddressFamily != family) throw new FormatException(family == AddressFamily.InterNetworkV6 ? "手动源地址中存在无效的 IPv6 地址。" : "手动源地址中存在无效的 IPv4 地址。");
            string canonical = address.ToString(); if (!result.Contains(canonical, StringComparer.OrdinalIgnoreCase)) result.Add(canonical);
        }
        return result;
    }
}

internal sealed record Ipv6SourceSnapshot(IReadOnlyList<IPAddress> PublicIpv6, IReadOnlyList<IPAddress> PublicIpv4, string? DiscoveryWarning)
{
    internal bool HasPublicIpv6 => PublicIpv6.Count > 0;
    internal bool CanUseMultipleSources => PublicIpv6.Count + PublicIpv4.Count >= 2;
}

/// <summary>Discovers globally routable local source addresses. Link-local, loopback, multicast and private ranges are excluded.</summary>
internal static class Ipv6NetworkAddressResolver
{
    internal static Ipv6SourceSnapshot Discover(Ipv6DownloadOptions? configured = null)
    {
        configured ??= Ipv6NetworkOptionsStore.Read();
        var v6 = new List<IPAddress>(); var v4 = new List<IPAddress>(); string? warning = null;
        try
        {
            foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up || adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback || adapter.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                foreach (UnicastIPAddressInformation unicast in adapter.GetIPProperties().UnicastAddresses)
                {
                    IPAddress address = Normalize(unicast.Address);
                    if (IsPublicIpv6(address)) Add(v6, address); else if (IsPublicIpv4(address)) Add(v4, address);
                }
            }
        }
        catch (Exception error) when (error is NetworkInformationException or PlatformNotSupportedException or InvalidOperationException)
        { warning = "读取本机网卡地址失败：" + error.Message; Logger.Warn(error, "读取 IPv6 源地址失败"); }
        foreach (string raw in configured.ManualIpv6Addresses ?? new()) if (IPAddress.TryParse(raw, out IPAddress? address) && address.AddressFamily == AddressFamily.InterNetworkV6) Add(v6, address);
        foreach (string raw in configured.ManualIpv4Addresses ?? new()) if (IPAddress.TryParse(raw, out IPAddress? address) && address.AddressFamily == AddressFamily.InterNetwork) Add(v4, address);
        return new(v6, v4, warning);
    }

    internal static IPAddress Normalize(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    internal static bool IsPublicIpv6(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetworkV6) return false;
        if (address.IsIPv4MappedToIPv6 || address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.IPv6Loopback) || address.Equals(IPAddress.IPv6None) ||
            address.IsIPv6Multicast || address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Teredo) return false;
        byte first = address.GetAddressBytes()[0];
        // Only 2000::/3 global unicast. ULA (fc00::/7), deprecated site-local and link-local are not public sources.
        return (first & 0xE0) == 0x20;
    }

    internal static bool IsPublicIpv4(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        byte[] b = address.GetAddressBytes();
        if (b[0] == 0 || b[0] == 10 || b[0] == 127 || b[0] >= 224) return false;
        if (b[0] == 100 && b[1] is >= 64 and <= 127) return false; // carrier-grade NAT
        if (b[0] == 169 && b[1] == 254) return false;
        if (b[0] == 172 && b[1] is >= 16 and <= 31) return false;
        if (b[0] == 192 && b[1] == 168) return false;
        if (b[0] == 192 && b[1] == 0 && b[2] == 2) return false;
        if (b[0] == 198 && (b[1] == 18 || b[1] == 19)) return false;
        return true;
    }

    private static void Add(List<IPAddress> target, IPAddress address)
    {
        if (!target.Any(existing => existing.Equals(address))) target.Add(address);
    }
}

// SPDX-License-Identifier: MPL-2.0
using System.Net;

namespace PCLLF.Native.Facade.Tests;

internal static class Ipv6NetworkChecks
{
    internal static void DownloadFoundation(FixtureEnvironment environment)
    {
        Native.Check(PCL.Ipv6NetworkAddressResolver.IsPublicIpv6(IPAddress.Parse("2606:4700:4700::1111")) &&
            !PCL.Ipv6NetworkAddressResolver.IsPublicIpv6(IPAddress.Parse("fd00::1")) &&
            !PCL.Ipv6NetworkAddressResolver.IsPublicIpv6(IPAddress.Parse("fe80::1")) &&
            !PCL.Ipv6NetworkAddressResolver.IsPublicIpv6(IPAddress.IPv6Loopback),
            "Public IPv6 classification accepted private, link-local or loopback sources.");
        Native.Check(PCL.Ipv6NetworkAddressResolver.IsPublicIpv4(IPAddress.Parse("8.8.8.8")) &&
            !PCL.Ipv6NetworkAddressResolver.IsPublicIpv4(IPAddress.Parse("192.168.1.2")) &&
            !PCL.Ipv6NetworkAddressResolver.IsPublicIpv4(IPAddress.Parse("100.64.0.1")),
            "Public IPv4 classification accepted NAT/private sources as bindable public addresses.");

        string destination = Path.Combine(environment.Root, "must-not-exist.bin");
        PCL.SegmentedDownloadResult result = PCL.Ipv6SegmentedDownloadService.DownloadAsync(
            new Uri("https://example.invalid/not-downloaded"), destination, new PCL.Ipv6DownloadOptions { Enabled = false }, cancellation: default).GetAwaiter().GetResult();
        Native.Check(!result.Succeeded && result.BytesDownloaded == 0 && !File.Exists(destination) &&
            PCL.Ipv6SegmentedDownloadService.Current.Message.Contains("未启用", StringComparison.Ordinal),
            "Disabled segmented transport did not fail safely without writing a file.");
        environment.AssertNoForbiddenIo();
    }
}

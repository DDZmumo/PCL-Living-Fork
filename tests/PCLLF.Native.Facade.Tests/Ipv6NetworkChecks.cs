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

        Native.Check(PCL.Ipv6EndpointParser.TryParse("2408:8207::1234", 25565, out IPAddress? bare, out int barePort, out _) &&
            barePort == 25565 && bare!.Equals(IPAddress.Parse("2408:8207::1234")),
            "A raw public IPv6 target did not retain the separate port.");
        Native.Check(PCL.Ipv6EndpointParser.TryParse("[2408:8207::1234]:30000", 25565, out IPAddress? bracketed, out int explicitPort, out _) &&
            explicitPort == 30000 && PCL.Ipv6EndpointParser.Format(bracketed!, explicitPort) == "[2408:8207::1234]:30000",
            "[IPv6]:port was not parsed without duplicating the port.");
        Native.Check(PCL.Ipv6EndpointParser.TryParse("[::1]:12345", 25565, out _, out int localPort, out _, allowLocalForTests: true) && localPort == 12345,
            "The loopback parser fixture failed.");
        Native.Check(!PCL.Ipv6EndpointParser.TryParse("192.168.1.2", 25565, out _, out _, out _) &&
            !PCL.Ipv6EndpointParser.TryParse("[2408:8207::1]:99999", 25565, out _, out _, out _) &&
            !PCL.Ipv6EndpointParser.TryParse("::1", 25565, out _, out _, out _) &&
            !PCL.Ipv6EndpointParser.TryParse("2408::not-hex", 25565, out _, out _, out _),
            "IPv4, invalid ports, loopback targets or malformed IPv6 were accepted as public IPv6 targets.");

        var controller = new PCL.Ipv6TcpConnectionController();
        Native.Check(!controller.ConnectAsync(new PCL.Ipv6ConnectionOptions { Enabled = false }).GetAwaiter().GetResult() &&
            controller.Status.State == PCL.Ipv6TcpState.Disabled,
            "Disabled IPv6 connection did not remain idle with a clear disabled status.");
        Native.Check(!controller.ConnectAsync(new PCL.Ipv6ConnectionOptions { Enabled = true, TargetAddress = "not-an-address", Port = 25565 }).GetAwaiter().GetResult() &&
            controller.Status.State == PCL.Ipv6TcpState.Failed && controller.Status.Message.Length > 0,
            "Invalid IPv6 connection input did not return a handled failure status.");
        environment.AssertNoForbiddenIo();
    }
}

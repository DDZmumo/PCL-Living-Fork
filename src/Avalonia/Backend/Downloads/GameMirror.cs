// SPDX-License-Identifier: MPL-2.0
// Adapted from macos-swiftui-exp 58ee3737, macOS/Core/InstallMirrors.cs.
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace PCLLF.Desktop.Backend;

internal static class GameMirror
{
    internal const string Host = "bmclapi2.bangbang93.com";
    private static readonly HttpClient Nodes = new(new SocketsHttpHandler
    {
        UseCookies = false, AllowAutoRedirect = false, MaxConnectionsPerServer = 16,
        ConnectTimeout = TimeSpan.FromSeconds(8), ConnectCallback = ConnectNode
    });

    internal static bool PublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return false;
        byte[] ip = address.GetAddressBytes();
        if (ip.Length == 16) return (ip[0] & 0xe0) == 0x20 &&
            !(ip[0] == 0x20 && ip[1] == 0x01 && (ip[2] == 0 || ip[2] == 0x0d && ip[3] == 0xb8)) &&
            !(ip[0] == 0x20 && ip[1] == 0x02);
        return ip.Length == 4 && ip[0] is not (0 or 10 or 127 or >= 224) &&
            !(ip[0] == 169 && ip[1] == 254) && !(ip[0] == 172 && ip[1] is >= 16 and <= 31) &&
            !(ip[0] == 192 && ip[1] is 0 or 168) && !(ip[0] == 100 && ip[1] is >= 64 and <= 127) &&
            !(ip[0] == 198 && ip[1] is 18 or 19 or 51) && !(ip[0] == 203 && ip[1] == 0 && ip[2] == 113);
    }

    // Direct connections use exactly the address checked here. Never change the
    // system proxy or apply this transport to a normal HTTP request.
    private static async ValueTask<Stream> ConnectNode(SocketsHttpConnectionContext context, CancellationToken token)
    {
        var endpoint = context.DnsEndPoint;
        if (endpoint.Port != 443 || context.InitialRequestMessage.RequestUri?.IdnHost != endpoint.Host)
            throw new IOException("镜像下载节点无效。");
        foreach (var address in await Dns.GetHostAddressesAsync(endpoint.Host, token).ConfigureAwait(false))
        {
            if (!PublicAddress(address)) continue;
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(address, endpoint.Port, token).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException) { socket.Dispose(); }
            catch { socket.Dispose(); throw; }
        }
        throw new IOException("无法连接镜像下载节点。");
    }

    internal static string ValidateRedirect(Uri? next, string? pin, bool catalog)
    {
        if (next is not { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0, Fragment.Length: 0,
                HostNameType: UriHostNameType.Dns, Query.Length: <= 2048 } || !next.IdnHost.Contains('.') ||
            next.AbsolutePath.Split('/') is not ["", "download", var digest] ||
            digest.Length != 40 || !digest.All(char.IsAsciiHexDigit) ||
            !catalog && !digest.Equals(pin, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("镜像下载地址与校验值不符。");
        var fields = next.Query.TrimStart('?').Split('&');
        if (fields.Length is not (2 or 3) ||
            !fields.All(v => v.Length > 2 && (v.StartsWith("e=") || v.StartsWith("s=") || v.StartsWith("name="))) ||
            fields.Count(v => v.StartsWith("s=")) != 1 || fields.Count(v => v.StartsWith("e=")) != 1)
            throw new InvalidDataException("镜像下载参数无效。");
        return digest;
    }

    // A system proxy resolves destinations itself. Restrict that case to named
    // BMCLAPI nodes. Unknown destinations fall back to the original official URL.
    internal static bool KnownNode(string host) =>
        System.Text.RegularExpressions.Regex.IsMatch(host, @"\Abmclapi[0-9]{1,3}\.(?:sakura\.sld\.tw|mcsw\.io)\z");

    private static async Task<(HttpResponseMessage Response, string? Digest)> Request(HttpClient client, Uri origin,
        string? digest, bool catalog, CancellationToken token)
    {
        var response = await client.GetAsync(origin, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (origin.IdnHost != Host || response.StatusCode is not (HttpStatusCode.MovedPermanently or HttpStatusCode.Redirect
            or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect))
            return (response, digest);
        using (response)
        {
            Uri? next = response.Headers.Location;
            digest = ValidateRedirect(next, digest, catalog);
            bool proxy = !HttpClient.DefaultProxy.IsBypassed(next!);
            if (proxy && !KnownNode(next!.IdnHost)) throw new InvalidDataException("代理无法核实下载节点。");
            var node = await (proxy ? client : Nodes).GetAsync(next, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            return (node, digest);
        }
    }

    internal static async Task<HttpResponseMessage> GetFile(HttpClient client, Uri url, string digest, CancellationToken token) =>
        (await Request(client, url, digest, false, token).ConfigureAwait(false)).Response;

    internal static async Task<byte[]> ReadMetadata(HttpClient client, Uri url, string? hash, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(45));
        token = limit.Token;
        var (response, digest) = await Request(client, url, hash, hash == null, token).ConfigureAwait(false);
        using (response)
        {
            response.EnsureSuccessStatusCode();
            await response.Content.LoadIntoBufferAsync(32 << 20, token).ConfigureAwait(false);
            byte[] bytes = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
            if (digest != null && !Convert.ToHexString(SHA1.HashData(bytes)).Equals(digest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("版本清单校验失败。");
            return bytes;
        }
    }
}

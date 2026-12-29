// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Sockets;

namespace PCLLF.Mac;

internal static partial class Host {
    // BMCLAPI delegates to a rotating set of download nodes. Use a separate
    // no-cookie client with no account headers and connect to the exact public
    // address just checked, leaving TLS hostname verification to .NET.
    private static readonly HttpClient MirrorNodes = new(new SocketsHttpHandler {
        UseCookies = false, AllowAutoRedirect = false, UseProxy = false,
        MaxConnectionsPerServer = 16, ConnectTimeout = TimeSpan.FromSeconds(8),
        ConnectCallback = ConnectMirror
    });

    private static bool PublicMirrorAddress(IPAddress address) {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return false;
        byte[] ip = address.GetAddressBytes();
        if (ip.Length == 16) return (ip[0] & 0xe0) == 0x20 &&
            !(ip[0] == 0x20 && ip[1] == 0x01 && ip[2] == 0x0d && ip[3] == 0xb8) &&
            !(ip[0] == 0x20 && ip[1] == 0x02);
        return ip.Length == 4 && ip[0] is not (0 or 10 or 127 or >=224) &&
            !(ip[0] == 169 && ip[1] == 254) && !(ip[0] == 172 && ip[1] >= 16 && ip[1] <= 31) &&
            !(ip[0] == 192 && ip[1] is 0 or 168) && !(ip[0] == 100 && ip[1] >= 64 && ip[1] <= 127) &&
            !(ip[0] == 198 && ip[1] is 18 or 19 or 51) && !(ip[0] == 203 && ip[1] == 0 && ip[2] == 113);
    }

    private static bool SyntheticAddress(IPAddress address) {
        byte[] bytes = address.GetAddressBytes();
        return bytes.Length == 4 && bytes[0] == 198 && bytes[1] is 18 or 19;
    }

    // Some system DNS proxies assign a different synthetic address to every
    // public name. A node alone must never opt us into that mode. Require the
    // same proxy assignment for both fixed authorities and keep TLS, path,
    // status, size and content checks unchanged.
    private static async Task<bool> SyntheticMirror(IPAddress address,CancellationToken token) {
        if (!SyntheticAddress(address)) return false;
        foreach (string host in new[] {MirrorHost,"piston-meta.mojang.com"}) {
            var resolved = await Dns.GetHostAddressesAsync(host,AddressFamily.InterNetwork,token);
            if (resolved.Length == 0 || resolved.Contains(address) || !resolved.All(SyntheticAddress)) return false;
        }
        return true;
    }

    private static bool IsHomeGallery(string host,int port) =>
        port==26994 && host.Equals("pclhomeplazaoss.lingyunawa.top",StringComparison.OrdinalIgnoreCase);

    private static async ValueTask<Stream> ConnectMirror(SocketsHttpConnectionContext context,CancellationToken token) {
        var endpoint=context.DnsEndPoint;
        if (endpoint.Port != 443 && !IsHomeGallery(endpoint.Host,endpoint.Port)) throw new IOException("镜像端口无效。");
        foreach (var address in await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host,token)) {
            if (!PublicMirrorAddress(address) && !await SyntheticMirror(address,token)) continue;
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) {NoDelay=true};
            try {
                await socket.ConnectAsync(address,endpoint.Port,token);
                return new NetworkStream(socket,ownsSocket:true);
            } catch (SocketException) {socket.Dispose();}
            catch {socket.Dispose();throw;}
        }
        throw new IOException("无法连接到有效的镜像下载节点。");
    }

    private static bool IsRedirect(HttpStatusCode code) => code is HttpStatusCode.MovedPermanently or HttpStatusCode.Redirect or
        HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    private static string? MirrorRedirect(Uri origin,Uri current,Uri next,string? pin,bool catalog) {
        if (origin.IdnHost != MirrorHost || !next.IsAbsoluteUri || next.Scheme != Uri.UriSchemeHttps ||
            !next.IsDefaultPort || next.UserInfo.Length != 0 || next.Fragment.Length != 0 ||
            next.HostNameType != UriHostNameType.Dns || !next.IdnHost.Contains('.') || next.Query.Length > 2048)
            throw new InvalidDataException("镜像重定向地址无效。");
        if (current == origin && next.AbsolutePath.Split('/') is ["","download",var digest] &&
            digest.Length == 40 && digest.All(char.IsAsciiHexDigit) && (catalog || digest == pin)) {
            var parts = next.Query.TrimStart('?').Split('&');
            if (parts.Length is >= 2 and <= 3 &&
                parts.All(value=>value.Length>2 && (value.StartsWith("s=") || value.StartsWith("e=") || value.StartsWith("name="))) &&
                parts.Count(value=>value.StartsWith("s=")) == 1 && parts.Count(value=>value.StartsWith("e=")) == 1)
                return digest;
        }
        if (!catalog && pin != null && next.Query.Length == 0 &&
            (origin.AbsolutePath.StartsWith("/maven/",StringComparison.Ordinal) || origin.AbsolutePath.StartsWith("/libraries/",StringComparison.Ordinal)) &&
            next.AbsolutePath == "/bmclapi/" + origin.AbsolutePath.Split('/',3)[2] &&
            (current == origin && next.IdnHost == "mirrors.cernet.edu.cn" ||
             current.IdnHost == "mirrors.cernet.edu.cn" && next.IdnHost.EndsWith(".edu.cn",StringComparison.Ordinal)))
            return pin;
        throw new InvalidDataException("镜像下载目标与文件校验值不符。");
    }

    private static async Task<(HttpResponseMessage Response,string? Digest)> InstallResponse(Uri origin,string? pin,
        bool catalog,CancellationToken token) {
        var uri = origin;
        for (int i=0;i<3;i++) {
            var response = await (i == 0 ? Net : MirrorNodes).GetAsync(uri,HttpCompletionOption.ResponseHeadersRead,token);
            if (origin.IdnHost != MirrorHost || !IsRedirect(response.StatusCode)) return (response,pin);
            using (response) {
                var next = response.Headers.Location ?? throw new InvalidDataException("镜像没有返回下载位置。");
                pin = MirrorRedirect(origin,uri,next,pin,catalog);
                uri = next;
            }
        }
        throw new InvalidDataException("镜像下载重定向次数过多。");
    }
}

// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Http;
using System.Text;
using PCLLF.MMCC.Core;

namespace PCLCS;

public sealed partial class MmcPlatformOriginCatalog {
    // Keep production transport inside the same trust boundary as the legacy
    // network adapter. A caller-provided delegate is only valid for loopback.
    public static MmcPlatformOriginCatalog Modrinth { get; } = new(ReadModrinthAsync, MmcPlatformApiPolicy.Production);
    private static readonly HttpClient MetadataClient = new(new SocketsHttpHandler {
        AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(12), PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }) { MaxResponseContentBufferSize = MmcPlatformOriginCodec.MaximumMetadataBytes };

    private static async Task<string> ReadModrinthAsync(Uri address, CancellationToken token) {
        if (address.Scheme != "https" || !address.IsDefaultPort || address.Host != "api.modrinth.com" ||
            address.UserInfo.Length != 0 || address.Fragment.Length != 0 || !address.AbsolutePath.StartsWith("/v2/", StringComparison.Ordinal))
            throw new IOException("当前仅支持通过 Modrinth 官方接口核实 MMC 来源。");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.UserAgent.ParseAdd("PCL-Living-Fork/ModernPreview (github.com/DDZmumo/PCL-Living-Fork)");
        request.Headers.CacheControl = new() { NoCache = true, NoStore = true };
        try {
            using var response = await MetadataClient.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            return new UTF8Encoding(false, true).GetString(await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false));
        } catch (OperationCanceledException) when (!token.IsCancellationRequested) {
            throw new IOException("核实 Modrinth 版本信息超时。");
        }
    }
}

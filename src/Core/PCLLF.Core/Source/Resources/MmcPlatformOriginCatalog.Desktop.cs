// SPDX-License-Identifier: MPL-2.0
using System.Collections.Immutable;
using System.Net;
using System.Net.Http;
using System.Text;
using PCLLF.MMCC.Core;

namespace PCLCS;

public sealed partial class MmcPlatformOriginCatalog {
    // Only the fixed official transport can produce production origin evidence.
    // The host supplies a key, never a replacement endpoint or response delegate.
    public static MmcPlatformOriginCatalog Modrinth { get; } = CreateDesktop(null);
    public static MmcPlatformOriginCatalog CreateDesktop(string? curseForgeKey) {
        if (curseForgeKey != null && (curseForgeKey.Length is 0 or > 1024 || curseForgeKey.Any(c => c is < '!' or > '~')))
            throw new ArgumentException("CurseForge API Key 格式无效。");
        return new((address, token) => ReadDesktopAsync(address, curseForgeKey, token), MmcPlatformApiPolicy.Production);
    }

    // Manual IDs send no local hash. Only release files whose complete set of
    // advertised digests and sizes match the original ZIP can enter the picker.
    public async Task<ImmutableArray<MmcPlatformReleaseDescriptor>> FindExactCandidatesAsync(string originalZip,
        ResourcePlatforms platform, string projectId, string versionId, CancellationToken token = default) {
        token.ThrowIfCancellationRequested();
        var measured = await MmcPlatformOriginFiles.MeasureAsync(originalZip, token).ConfigureAwait(false);
        var releases = await GetReleaseAsync(platform, projectId, versionId, token).ConfigureAwait(false);
        return releases.Where(item => item.File.SizeBytes == measured.SizeBytes &&
            (item.File.Sha1 == null || item.File.Sha1 == measured.Sha1) &&
            (item.File.Sha512 == null || item.File.Sha512 == measured.Sha512)).ToImmutableArray();
    }

    private static readonly HttpClient MetadataClient = new(new SocketsHttpHandler {
        AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(12), PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }) { MaxResponseContentBufferSize = MmcPlatformOriginCodec.MaximumMetadataBytes };

    internal static HttpRequestMessage DesktopRequest(Uri address, string? curseForgeKey) {
        bool curse = address.Host == "api.curseforge.com" && address.AbsolutePath.StartsWith("/v1/mods/", StringComparison.Ordinal);
        bool modrinth = address.Host == "api.modrinth.com" && address.AbsolutePath.StartsWith("/v2/", StringComparison.Ordinal);
        if (address.Scheme != "https" || !address.IsDefaultPort || address.UserInfo.Length != 0 ||
            address.Fragment.Length != 0 || !(curse || modrinth))
            throw new IOException("MMC 平台来源核实仅支持官方元数据接口。");
        if (curse && string.IsNullOrEmpty(curseForgeKey))
            throw new IOException("请设置 PCL_CURSEFORGE_API_KEY 后重启预览版，再核实 CurseForge 来源。");
        var request = new HttpRequestMessage(HttpMethod.Get, address);
        if (curse) request.Headers.Add("x-api-key", curseForgeKey);
        request.Headers.UserAgent.ParseAdd("PCL-Living-Fork/ModernPreview (github.com/DDZmumo/PCL-Living-Fork)");
        request.Headers.CacheControl = new() { NoCache = true, NoStore = true };
        return request;
    }

    private static async Task<string> ReadDesktopAsync(Uri address, string? curseForgeKey, CancellationToken token) {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var request = DesktopRequest(address, curseForgeKey);
        try {
            using var response = await MetadataClient.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new IOException("平台拒绝访问，请核实项目下载权限或 API Key。");
            if (response.StatusCode == HttpStatusCode.NotFound) throw new IOException("平台未找到指定项目或版本。");
            response.EnsureSuccessStatusCode();
            return new UTF8Encoding(false, true).GetString(await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false));
        } catch (OperationCanceledException) when (!token.IsCancellationRequested) {
            throw new IOException("核实整合包平台信息超时。");
        }
    }
}

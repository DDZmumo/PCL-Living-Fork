// SPDX-License-Identifier: MPL-2.0
using System.Buffers;
using System.Net;
using System.Text;
using MeloongCore.Extensions;
using PCLCS.Network;

namespace PCLCS.Applications;

public sealed partial class LauncherSession
{
    public LauncherContentDownload Content { get; } = new();
}

/// <summary>Untrusted text. The desktop must still validate and instantiate it before publishing the cache.</summary>
public sealed record HomepageContent(string Version, string Markup);

/// <summary>Bounded homepage, help and image reads. This service has no UI, decoder, settings or cache-write dependency.</summary>
public sealed class LauncherContentDownload
{
    public const int MarkupBytes = 2 * 1024 * 1024;
    public const int HelpMetadataBytes = 64 * 1024;
    public const int VersionBytes = 4096;
    public const int ImageBytes = 8 * 1024 * 1024;

    private static class Production
    {
        internal static readonly HttpClient Client = new(new SafeRedirectHandler(new HttpClientHandler {
            AllowAutoRedirect = false, UseCookies = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli
        }));
    }

    private readonly HttpClient? transport;

    /// <summary>Use the production policy by default. An injected client remains owned by its caller.</summary>
    public LauncherContentDownload(HttpClient? transport = null) => this.transport = transport;

    public static bool IsHttps([NotNullWhen(true)] Uri? uri) =>
        uri is { IsAbsoluteUri: true, Scheme: "https", Host.Length: > 0, UserInfo.Length: 0 };

    public static Uri? RemoteHelpAddress(string argument) =>
        Uri.TryCreate(argument, UriKind.Absolute, out var uri) && IsHttps(uri) &&
        uri.AbsolutePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? uri : null;

    public static string? LocalHelpName(string argument)
    {
        if (Path.IsPathRooted(argument) || !argument.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return null;
        string[] parts = argument.Split(['/', '\\']);
        return parts.All(IsFileName) ? string.Join(Path.DirectorySeparatorChar, parts) : null;
    }

    // Content may be shared between platforms. Enforce the Windows filename restrictions on every host.
    public static bool IsFileName(string name) => name.Length is > 0 and <= 255 && name is not ("." or "..") &&
        !name.EndsWith('.') && !name.EndsWith(' ') && name.IndexOfAny(['<', '>', ':', '"', '/', '\\', '|', '?', '*']) < 0 &&
        !name.Any(ch => ch < 32);

    public static void ValidateMarkupSize(string content)
    {
        if (Encoding.UTF8.GetByteCount(content) > MarkupBytes)
            throw new InvalidDataException("自定义页面超过允许的大小。");
    }

    // The legacy cache key and .png suffix also identify WebP files. A stale item remains usable
    // while the presentation refreshes it. Only the presentation decides if the bytes decode.
    public static string ImageCachePath(string tempRoot, string address) =>
        Path.Combine(tempRoot, "MyImage", address.GetStableHashCode() + ".png");

    public static (byte[] Bytes, bool Fresh)? ReadCachedImage(string path, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        try {
            DateTime written = File.GetLastWriteTimeUtc(path);
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var bytes = ReadImage(file, cancellation);
            return bytes == null ? null : (bytes, DateTime.UtcNow - written < TimeSpan.FromDays(7));
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
            return null;
        }
    }

    internal static byte[]? ReadImage(FileStream file, CancellationToken cancellation)
    {
        long length = file.Length;
        if (length is <= 0 or > ImageBytes) return null;
        var bytes = new byte[(int)length];
        file.ReadExactly(bytes);
        cancellation.ThrowIfCancellationRequested();
        return bytes;
    }

    public static void ValidateImageSize(int width, int height)
    {
        if (width is <= 0 or > 8192 || height is <= 0 or > 8192 || (long)width * height > 16_000_000)
            throw new InvalidDataException("图片尺寸超出上限。");
    }

    /// <summary>
    /// Pass a cached version only for a usable page at this exact URL. A null result means it is current.
    /// A missing or rejected version is never a cache hit. The actual page must pass all bounds independently.
    /// </summary>
    public async Task<HomepageContent?> FetchHomepageAsync(string address, string? cachedVersion,
        CancellationToken cancellation = default, Action<Exception>? versionFailure = null)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!Uri.TryCreate(address, UriKind.Absolute, out var page) || !IsHttps(page))
            throw new InvalidDataException("联网主页需要使用 HTTPS 地址。");
        var versionAddress = new UriBuilder(page) { Path = page.AbsolutePath.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase)
            ? page.AbsolutePath + ".ini" : page.AbsolutePath.TrimEnd('/') + "/version" };
        string version;
        try {
            version = await FetchTextAsync(versionAddress.Uri.AbsoluteUri, VersionBytes, cancellation).ConfigureAwait(false);
            if (version.Length > 1000) throw new InvalidDataException($"获取的主页版本过长（{version.Length} 字符）");
            if (version.Length != 0 && version == cachedVersion) return null;
        } catch (Exception error) when (!error.IsCanceled() && !cancellation.IsCancellationRequested) {
            version = "";
            versionFailure?.Invoke(error);
        }
        cancellation.ThrowIfCancellationRequested();
        string markup = await FetchTextAsync(address, MarkupBytes, cancellation).ConfigureAwait(false);
        ValidateMarkupSize(markup);
        return new HomepageContent(version, markup);
    }

    public async Task<byte[]> FetchAsync(string address, int maximum, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegative(maximum);
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || !IsHttps(uri))
            throw new InvalidDataException("联网内容需要使用 HTTPS 地址。");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        try {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("PCL-Living-Fork");
            using var response = await (transport ?? Production.Client).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > maximum) throw TooLarge(maximum);
            using var input = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            return await ReadAsync(input, maximum, deadline.Token).ConfigureAwait(false);
        } catch (OperationCanceledException) when (!cancellation.IsCancellationRequested) {
            throw new TimeoutException("读取联网内容超时。");
        }
    }

    public async Task<string> FetchTextAsync(string address, int maximum, CancellationToken cancellation = default) =>
        DecodeText(await FetchAsync(address, maximum, cancellation).ConfigureAwait(false));

    public static string ReadFile(string path, int maximum)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maximum);
        using var input = File.OpenRead(path);
        if (input.Length > maximum) throw TooLarge(maximum);
        return DecodeText(ReadAsync(input, maximum, CancellationToken.None).GetAwaiter().GetResult());
    }

    private static async Task<byte[]> ReadAsync(Stream input, int maximum, CancellationToken cancellation)
    {
        using var output = new MemoryStream();
        byte[] buffer = ArrayPool<byte>.Shared.Rent(8192);
        try {
            while (true) {
                int count = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, maximum - output.Length + 1)), cancellation).ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
                if (count == 0) return output.ToArray();
                if (count > maximum - output.Length) throw TooLarge(maximum);
                output.Write(buffer, 0, count);
            }
        } finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private static InvalidDataException TooLarge(int maximum) => new($"内容大小超过 {maximum / 1024} KiB。");

    private static string DecodeText(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }
}

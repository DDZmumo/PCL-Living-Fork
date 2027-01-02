// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Security.Cryptography;
using System.Text;
using PCLCS.Applications;
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Backend;

// A fetch is only triggered by the explicit settings button. Neither startup,
// a markup refresh action nor changing the text of the URL makes a request.
public sealed class OnlineHome
{
    private static readonly LauncherContentDownload Download = new(new HttpClient(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All
    }));
    private readonly string markup;
    public CustomHomeDocument Document { get; }
    public HomeSettings Settings { get; }

    private OnlineHome(string address, string text, CancellationToken token)
    {
        markup = text;
        Document = CustomHomeDocument.Parse(text, token);
        Settings = new(HomeSource.Online) { Address = address, ContentHash = Hash(address, text) };
    }

    private static string Address(string? value)
    {
        if (value is not { Length: > 0 and <= 1024 } || value.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) ||
            value.IndexOfAny(['\\', '@', '?', '#']) >= 0 || !Uri.TryCreate(value, UriKind.Absolute, out var url) ||
            !LauncherContentDownload.IsHttps(url) || !url.IsDefaultPort || url.IsLoopback ||
            url.HostNameType != UriHostNameType.Dns || !url.IdnHost.Contains('.') || url.AbsoluteUri.Length > 1024)
            throw new InvalidDataException("请输入不含凭据、查询参数和片段的完整 HTTPS 主页地址。");
        return url.AbsoluteUri;
    }

    private static string Hash(string address, string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(address + "\0" + text)));

    public static Task<OnlineHome> PreviewAsync(string address, CancellationToken token) =>
        PreviewAsync(address, Download, token);

    internal static async Task<OnlineHome> PreviewAsync(string address, LauncherContentDownload download, CancellationToken token)
    {
        string url = Address(address);
        string text = await download.FetchTextAsync(url, LauncherContentDownload.MarkupBytes, token).ConfigureAwait(false);
        return new(url, text, token);
    }

    private static string Location(string root, string? hash)
    {
        if (hash is not { Length: 64 } || !hash.All(char.IsAsciiHexDigit))
            throw new InvalidDataException("缺少已确认的联网主页，请重新预览。");
        string path = Path.Combine(root, "homepages", hash + ".xaml");
        var file = new FileInfo(path);
        for (FileSystemInfo? item = file; item != null; item = item is FileInfo f ? f.Directory : ((DirectoryInfo)item).Parent)
            if (item.LinkTarget != null || item.Exists && (item.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("主页快照不能位于链接目录。");
        return path;
    }

    // Content-addressed files let the previous workspace keep using its
    // original page if the subsequent workspace.json commit fails.
    public void Publish() => Publish(DesktopPaths.Data);

    internal void Publish(string root)
    {
        string path = Location(root, Settings.ContentHash);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string staging = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            using (var file = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var text = new StreamWriter(file, new UTF8Encoding(false, true))) text.Write(markup);
            Location(root, Settings.ContentHash);
            File.Move(staging, path, overwrite: true);
        }
        finally { File.Delete(staging); }
    }

    internal static CustomHomeDocument Read(HomeSettings selection, string root, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string url = Address(selection.Address);
        string path = Location(root, selection.ContentHash);
        if (!File.Exists(path)) throw new InvalidDataException("联网主页快照缺失，请在个性化设置中重新预览。");
        string text = LauncherContentDownload.ReadFile(path, LauncherContentDownload.MarkupBytes);
        if (Hash(url, text) != selection.ContentHash)
            throw new InvalidDataException("联网主页快照已变化，请重新预览。");
        return CustomHomeDocument.Parse(text, token);
    }
}

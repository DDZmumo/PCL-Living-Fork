// SPDX-License-Identifier: MPL-2.0
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;

namespace PCLLF.Host.Linux;

internal sealed class LinuxRoomPlatform : IRoomPlatform
{
    private const string LinuxVersion = "0.4.2";
    public string Version => LinuxVersion;
    private const string Name = "terracotta-" + LinuxVersion + "-linux-x86_64";
    private const long Length = 11861032;
    private const string ArchiveSha = "675C4FD6C74D49ED8165151BA2BE5B6582E0AF20FB6D912074543C2484B1E10A";
    private const string FileSha = "DC8EED0338A1888743AB38468D88B9DD8A60D60C29DF072ADBA7C8D2EDAF7937";
    private static string DirectoryPath => Path.Combine(DesktopPaths.Data, "Terracotta");
    private static string Binary => Path.Combine(DirectoryPath, Name);
    public bool Cached => File.Exists(Binary);

    public async Task<ComponentHealth> VerifyAsync(CancellationToken token)
    {
        var status = await RoomArchive.VerifyAsync(Binary, Length, FileSha, token).ConfigureAwait(false);
        if (status != ComponentHealth.Verified) return status;
        return OperatingSystem.IsLinux() && (File.GetUnixFileMode(Binary) & UnixFileMode.UserExecute) != 0
            ? ComponentHealth.Verified : ComponentHealth.Invalid;
    }

    public async Task InstallAsync(CancellationToken token, IProgress<Transfer>? progress)
    {
        token.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("此平台暂未提供对应架构的联机组件。");
        if (Directory.CreateDirectory(DirectoryPath).LinkTarget != null || new FileInfo(Binary).LinkTarget != null)
            throw new IOException("陶瓦组件路径包含链接，请检查组件目录。");
        using var http = new HttpClient { MaxResponseContentBufferSize = 10165199, Timeout = TimeSpan.FromMinutes(4) };
        byte[] bytes;
        using (DesktopTransfer.BeginDownload())
            bytes = await http.GetByteArrayAsync($"{DesktopTerracotta.ProjectUrl}/releases/download/v{Version}/{Name}-pkg.tar.gz", token);
        DesktopTransfer.Downloaded(bytes.Length);
        if (Convert.ToHexString(SHA256.HashData(bytes)) != ArchiveSha) throw new IOException("陶瓦安装包校验失败。");
        using var archive = new TarReader(new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress));
        var entry = archive.GetNextEntry();
        if (entry?.Name != Name || entry.Length != Length || entry.DataStream == null)
            throw new IOException("陶瓦安装包不完整。");
        using var content = new MemoryStream();
        await entry.DataStream.CopyToAsync(content, token);
        var data = content.ToArray();
        if (Convert.ToHexString(SHA256.HashData(data)) != FileSha) throw new IOException("陶瓦程序校验失败。");
        string temp = Binary + "." + Guid.NewGuid().ToString("N");
        bool created = false;
        try
        {
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                await file.WriteAsync(data, token);
                DesktopTransfer.Written(data.Length);
            }
            File.SetUnixFileMode(temp, UnixFileMode.UserExecute | UnixFileMode.UserRead | UnixFileMode.UserWrite);
            token.ThrowIfCancellationRequested();
            File.Move(temp, Binary, true);
            created = false;
        }
        finally { if (created) File.Delete(temp); }
    }

    public async Task<TerracottaConnection> StartAsync(CancellationToken token, IProgress<Transfer>? progress)
    {
        var runtime = Path.Combine(DesktopPaths.Runtime, "Terracotta");
        if (await VerifyAsync(token).ConfigureAwait(false) != ComponentHealth.Verified)
            throw new IOException("请先在组件更新页安装或修复陶瓦联机组件。");
        return await TerracottaConnection.StartAsync(runtime, Binary, Version, token).ConfigureAwait(false);
    }
}

// SPDX-License-Identifier: MPL-2.0
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using PCLCS.Applications;
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Backend;

public enum ComponentHealth { Unsupported, Missing, Invalid, Verified }

/// <summary>The desktop adapter owns only the pinned package. Core owns IPC, the helper and room state.</summary>
public static class DesktopTerracotta
{
    public const string Version = "0.4.2";
    public const string ProjectUrl = "https://github.com/burningtnt/Terracotta";
    private const string Name = "terracotta-" + Version + "-linux-x86_64";
    private const long Length = 11861032;
    private const string ArchiveSha = "675C4FD6C74D49ED8165151BA2BE5B6582E0AF20FB6D912074543C2484B1E10A";
    private const string FileSha = "DC8EED0338A1888743AB38468D88B9DD8A60D60C29DF072ADBA7C8D2EDAF7937";
    private static string DirectoryPath => Path.Combine(DesktopPaths.Data, "Terracotta");
    private static string Binary => Path.Combine(DirectoryPath, Name);
    public static bool Supported => DesktopTarget.Current.SupportsTerracotta;
    public static bool Cached => Supported && File.Exists(Binary);

    public static Task<ComponentHealth> VerifyAsync(CancellationToken token) =>
        Supported ? VerifyAsync(Binary, token) : Task.FromResult(ComponentHealth.Unsupported);

    internal static async Task<ComponentHealth> VerifyAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var file = new FileInfo(path);
        if (file.Directory?.LinkTarget != null || file.LinkTarget != null) return ComponentHealth.Invalid;
        if (!file.Exists) return ComponentHealth.Missing;
        if (file.Length != Length || OperatingSystem.IsLinux() &&
            (file.UnixFileMode & UnixFileMode.UserExecute) == 0) return ComponentHealth.Invalid;
        using var stream = File.OpenRead(path);
        var bytes = await SHA256.HashDataAsync(stream, token).ConfigureAwait(false);
        DesktopTransfer.Read(stream.Position);
        return Convert.ToHexString(bytes) == FileSha ? ComponentHealth.Verified : ComponentHealth.Invalid;
    }

    public static async Task InstallAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Supported || !OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("此平台暂未提供对应架构的联机组件。");
        if (Directory.CreateDirectory(DirectoryPath).LinkTarget != null || new FileInfo(Binary).LinkTarget != null)
            throw new IOException("陶瓦组件路径包含链接，请检查组件目录。");
        using var http = new HttpClient { MaxResponseContentBufferSize = 10165199, Timeout = TimeSpan.FromMinutes(4) };
        byte[] bytes;
        using (DesktopTransfer.BeginDownload())
            bytes = await http.GetByteArrayAsync($"{ProjectUrl}/releases/download/v{Version}/{Name}-pkg.tar.gz", token);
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

    public static async Task<TerracottaConnection> StartAsync(CancellationToken token)
    {
        if (await VerifyAsync(token).ConfigureAwait(false) != ComponentHealth.Verified)
            throw new IOException("请先在组件更新页安装或修复陶瓦联机组件。");
        return await TerracottaConnection.StartAsync(Path.Combine(DesktopPaths.Runtime, "Terracotta"),
            Binary, Version, token).ConfigureAwait(false);
    }

    public static bool ValidCode(string? code) => code?.Trim() is { Length: > 0 and <= 512 } value && !value.Any(char.IsControl);

    public static string Difficulty(string? value) => value switch
    {
        "EASIEST" => "很容易", "SIMPLE" => "较容易", "MEDIUM" => "中等", "TOUGH" => "较困难", _ => "暂无法判断"
    };

    public static string Failure(int? error) => error switch
    {
        0 => "无法联系房主。请确认房间码和房间状态，再检测公共节点是否可达。",
        1 => "与房主的连接已中断。请双方检查网络，必要时交换房主重试。",
        2 or 3 => "联机组网进程已退出。请在组件页校验本机组件并重试。",
        4 => "房主的游戏端口已断开。请重新对局域网开放存档。",
        5 => "房间未能完成协议协商。请双方核对陶瓦版本后重试。",
        _ => "陶瓦联机会话遇到异常。"
    };
}

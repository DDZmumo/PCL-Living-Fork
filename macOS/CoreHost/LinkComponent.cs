// SPDX-License-Identifier: MPL-2.0
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using PCL;

namespace PCLLF.Mac;

// The C# lobby is upstream TerracottaConnection.cs. Substitute the macOS archive and POSIX permissions.
internal static class LinkComponent {
    internal const string Version = "0.4.2";
    internal const string FileName = "terracotta-"+Version+"-macos-arm64";
    internal const string Url = "https://github.com/burningtnt/Terracotta/releases/download/v"+Version+"/"+FileName+"-pkg.tar.gz";
    const string ArchiveHash = "13DE7F9CE8733971B23493FABBE7E16D480F1E0D16A6265B4861F5A01BBECB60";
    const string BinaryHash = "14A6CFA98E841C33B552F2291B0637461F37813C0BB3D29C6B56A59CB5E6714A";
    const int ArchiveSize = 12320189, BinarySize = 6527184;
    internal static void CheckFolder(string directory) {
        if (!OperatingSystem.IsMacOS() || System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture != System.Runtime.InteropServices.Architecture.Arm64)
            throw new PlatformNotSupportedException("当前组件需要 Apple 芯片。");
        if (new DirectoryInfo(directory).Name != "Terracotta") throw new IOException("无效的陶瓦联机路径。");
        foreach (string name in new[]{"data",FileName,FileName+".pkg"}) {
            if (new FileInfo(Path.Combine(directory,name)).LinkTarget != null) throw new IOException("联机组件不支持符号链接。");
        }
    }
    internal static string Verify(string directory) {
        CheckFolder(directory);
        var path = Path.Combine(directory,FileName);
        var file = new FileInfo(path);
        if (!file.Exists || file.Length != BinarySize || file.LinkTarget != null || Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) != BinaryHash)
            throw new IOException("未安装陶瓦组件或组件校验失败。");
        return path;
    }
    static async Task<byte[]> Download(CancellationToken ct) {
        using var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) {
            Timeout = TimeSpan.FromSeconds(480), MaxResponseContentBufferSize = ArchiveSize
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PCLLF/1.8.3");
        Uri address = new(Url);
        for (int n=0;n<5;n++) {
            using var response = await client.GetAsync(address,HttpCompletionOption.ResponseHeadersRead,ct);
            if ((int)response.StatusCode is >= 300 and <= 399 && response.Headers.Location is Uri location) {
                address = new Uri(address,location);
                if (address.Scheme!="https" || address.UserInfo!="" || address.Port!=443 ||
                    address.Host is not ("github.com" or "objects.githubusercontent.com" or "release-assets.githubusercontent.com"))
                    throw new IOException("联机组件下载来源无效。");
                continue;
            }
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is long size && size != ArchiveSize) throw new IOException("陶瓦组件包大小不符。");
            using var source = await response.Content.ReadAsStreamAsync(ct);
            var data = new byte[ArchiveSize];
            await source.ReadExactlyAsync(data,ct);
            if (await source.ReadAsync(new byte[1],ct) != 0) throw new IOException("联机组件包异常。");
            return data;
        }
        throw new IOException("联机组件下载跳转过多。");
    }
    internal static async Task Install(string directory,string? offline,CancellationToken ct) {
        CheckFolder(directory);
        byte[] compressed;
        if (offline != null) {
            if (new FileInfo(offline).Length != ArchiveSize) throw new IOException("不是正确的陶瓦组件包。");
            compressed = await File.ReadAllBytesAsync(offline,ct);
        } else compressed = await Download(ct);
        if (Convert.ToHexString(SHA256.HashData(compressed)) != ArchiveHash)
            throw new InvalidDataException("陶瓦组件包校验失败。");
        using var gzip = new GZipStream(new MemoryStream(compressed),CompressionMode.Decompress);
        using var tar = new TarReader(gzip);
        while (tar.GetNextEntry() is TarEntry entry) {
            if (entry.Name != FileName) continue;
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)
                || entry.DataStream == null || entry.Length != BinarySize) throw new IOException("陶瓦组件文件无效。");
            var body = new byte[BinarySize];
            await entry.DataStream.ReadExactlyAsync(body,ct);
            if (Convert.ToHexString(SHA256.HashData(body)) != BinaryHash)
                throw new InvalidDataException("陶瓦组件程序校验失败。");
            Directory.CreateDirectory(directory);
            string temp = Path.Combine(directory,".setup-"+Guid.NewGuid().ToString("N"));
            try {
                await using (var stream = new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    await stream.WriteAsync(body,ct);
                if (OperatingSystem.IsMacOS()) File.SetUnixFileMode(temp,UnixFileMode.UserRead|UnixFileMode.UserExecute);
                File.Move(temp,Path.Combine(directory,FileName),true);
            } finally {if(File.Exists(temp)) File.Delete(temp);}
            Verify(directory);
            return;
        }
        throw new IOException("联机组件包缺少程序。");
    }
}

internal static partial class Program {
    static async Task<object> Component(JObject request) {
        var directory = Absolute(request,"folder");
        if (request.Value<bool>("install")) {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(510));
            var local = request.ContainsKey("archive") ? Absolute(request,"archive"):null;
            await LinkComponent.Install(directory,local,limit.Token);
        }
        return new { version = LinkComponent.Version, path = LinkComponent.Verify(directory) };
    }
    // A single launcher-owned pipe keeps the official helper alive across page changes.
    static async Task<int> Lobby() {
        TerracottaConnection? connection = null;
        try {
            while (Console.ReadLine() is string line) {
                if (line.Length > 16384) return 1;
                try {
                    var action = JObject.Parse(line);
                    string command = action.Value<string>("action") ?? "";
                    string player = action.Value<string>("player") ?? "";
                    using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(21));
                    if (command == "stop") break;
                    if (connection == null) {
                        if (command != "enable") throw new InvalidOperationException("请先启用陶瓦联机。");
                        connection = await TerracottaConnection.StartAsync(Absolute(action,"folder"),limit.Token);
                    }
                    switch (command) {
                        case "enable":case "state":break;
                        case "create":await connection.CreateAsync(player,limit.Token);break;
                        case "join":await connection.JoinAsync(action.Value<string>("code") ?? "",player,limit.Token);break;
                        case "leave":await connection.LeaveAsync(limit.Token);break;
                        default:throw new ArgumentException("无法识别的联机操作。");
                    }
                    var room = await connection.ReadAsync(limit.Token);
                    Print(new {ok = true,value = room});
                } catch (Exception e) {
                    Print(new { ok = false, error = e.Message.Length < 500 ? e.Message:"联机组件没有返回有效状态。" });
                }
                Console.Out.Flush();
            }
        } finally {
            if(connection != null) await connection.StopAsync();
        }
        return 0;
    }
}

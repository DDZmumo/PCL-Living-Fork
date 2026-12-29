// SPDX-License-Identifier: MPL-2.0
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

// The two Mach-O/macOS installer entries come from the official upstream
// release. Use the unmodified executable only, never install a LaunchAgent.
internal static partial class Host {
    private const string TerracottaProject="burningtnt/Terracotta";
    private const string BundledTC="0.4.2";
    private const string BundledExecutableDigest="14a6cfa98e841c33b552f2291b0637461f37813c0bb3d29c6b56a59cb5e6714a";
    private static readonly ReleaseAsset PinnedTC = new(TerracottaProject,"v"+BundledTC,
        "terracotta-"+BundledTC+"-macos-arm64-pkg.tar.gz",12320189,"13de7f9ce8733971b23493fabbe7e16d480f1e0d16a6265b4861f5a01bbecb60");
    private const long TCSizeLimit=64L*1024*1024;
    private static string TCVersion(string text) {
        if (!Regex.IsMatch(text,@"\A[0-9]{1,4}\.[0-9]{1,4}\.[0-9]{1,6}\z"))
            throw new IOException("陶瓦版本号无效。");
        return text;
    }
    private static string TCExecutable(string version) => "terracotta-"+TCVersion(version)+"-macos-arm64";
    private sealed record TCRelease(ReleaseAsset asset,string notes,string date);
    private sealed record TCReceipt(string version,string hash);
    private static string TCRoot(JObject input) => Under(Root(input),"Terracotta");
    private static string TCPath(string folder,string version) => Under(folder,TCExecutable(version));

    private static async Task<TCRelease> TCUpstream(CancellationToken token) {
        var release = await ReleaseMetadata(TerracottaProject,"/latest",token) as JObject ??
            throw new IOException("陶瓦发布信息无效。");
        var tag=release.Value<string>("tag_name") ?? "";
        if (!tag.StartsWith('v') || release.Value<bool>("draft") || release.Value<bool>("prerelease"))
            throw new IOException("仅支持正式发行版陶瓦组件。");
        var version=TCVersion(tag[1..]);
        var name=TCExecutable(version)+"-pkg.tar.gz";
        var file=(release["assets"] as JArray)?.OfType<JObject>().SingleOrDefault(a=>a.Value<string>("name")==name)
            ?? throw new IOException("此版本未提供 Apple Silicon 发行包。");
        var asset=ReleaseAsset.Parse(file,TerracottaProject,tag,name,TCSizeLimit);
        if (version==BundledTC && asset!=PinnedTC)
            throw new IOException("上游发行内容与内置校验信息不符，请勿安装。");
        return new(asset,string.Concat((release.Value<string>("body") ?? "").Take(8192)),release.Value<string>("published_at")??"");
    }
    private static TCReceipt TCSelected(string folder) {
        string receipt=Under(folder,"selected.json");
        if (File.Exists(receipt) && new FileInfo(receipt).Length<=4096) {
            try {
                PackageBoundary(folder,receipt);
                var saved=JObject.Parse(File.ReadAllText(receipt));
                string version=TCVersion(saved.Value<string>("version") ?? "");
                if (Version.Parse(version)>Version.Parse(BundledTC) && saved.Value<string>("hash") is string hash &&
                    hash.Length==64 && hash.All(char.IsAsciiHexDigit))
                    return new(version,hash);
            } catch (Exception error) when (error is Newtonsoft.Json.JsonException or IOException or FormatException) {
                // A damaged selection cannot change the built-in executable or its digest.
            }
        }
        return new(BundledTC,BundledExecutableDigest);
    }
    private static async Task<string> TCHealth(string folder,TCReceipt selected,CancellationToken token) {
        string exe=TCPath(folder,selected.version);
        if (!File.Exists(exe)) return "missing";
        if (new FileInfo(exe).Length is <=0 or > TCSizeLimit ||
            OperatingSystem.IsMacOS() && !File.GetUnixFileMode(exe).HasFlag(UnixFileMode.UserExecute)) return "damaged";
        await using var stream = ReportSource.Read(folder,Path.GetFileName(exe),long.MinValue,long.MaxValue,out _)
            ?? throw new IOException("陶瓦程序不能是链接或特殊文件。");
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream,token))==selected.hash ? "intact":"damaged";
    }
    private static async Task<TCReceipt> TCExtract(Stream archive,string output,string version,CancellationToken token) {
        archive.Position=0;
        await using var gzip=new GZipStream(archive,CompressionMode.Decompress,true);
        await using var reader=new TarReader(gzip,true);
        string name=TCExecutable(version);
        long total=0;
        var seen=new HashSet<string>(StringComparer.Ordinal);
        string? digest=null;
        while (await reader.GetNextEntryAsync(copyData:false,cancellationToken:token) is { } entry) {
            token.ThrowIfCancellationRequested();
            total=checked(total+entry.Length);
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) ||
                entry.Length<=0 || total>TCSizeLimit*2 || (entry.Name!=name && entry.Name!=name+".pkg") ||
                !seen.Add(entry.Name) || entry.DataStream is null) throw new IOException("陶瓦发行包的内容不符合预期。");
            if (entry.Name!=name) continue;
            await using var file=new FileStream(output,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
            await entry.DataStream.CopyToAsync(file,token);
            if (file.Length!=entry.Length || file.Length<32) throw new IOException("陶瓦文件长度不符。");
            file.Position=0;
            byte[] header=new byte[16];
            await file.ReadExactlyAsync(header,token);
            if (BitConverter.ToUInt32(header,0)!=0xfeedfacf || BitConverter.ToUInt32(header,4)!=0x0100000c ||
                BitConverter.ToUInt32(header,12)!=2) throw new IOException("此组件不是 Apple Silicon 原生程序。");
            file.Position=0;
            digest=Convert.ToHexStringLower(await SHA256.HashDataAsync(file,token));
            if (version==BundledTC && digest!=BundledExecutableDigest) throw new IOException("陶瓦程序校验不符。");
            file.Flush(true);
        }
        if (digest==null) throw new IOException("发行包缺少陶瓦程序。");
        if (OperatingSystem.IsMacOS())
            File.SetUnixFileMode(output,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
        return new(version,digest);
    }

    private static FileStream TCExclusive(string folder) {
        Directory.CreateDirectory(folder);
        try {return new FileStream(Under(folder,"component.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
        catch(IOException e) {throw new IOException("请先关闭使用此组件的陶瓦会话。",e);}
    }

    static async Task<object> Terracotta(JObject input,CancellationToken token) {
        string folder=TCRoot(input);
        var action=input.Value<string>("action") ?? "status";
        using var lease=action is "install" or "rollback" or "remove" ? TCExclusive(folder):null;
        var selected=TCSelected(folder);
        TCRelease? latest=null;
        switch (action) {
            case "status":break;
            case "check":latest=await TCUpstream(token);break;
            case "rollback":
            case "install":{
                if (input.Value<bool?>("approved")!=true) throw new IOException("请确认安装陶瓦联机组件。");
                var asset=PinnedTC;
                if (action=="install" && input.Value<string>("version") is string wanted && wanted!=BundledTC) {
                    latest=await TCUpstream(token);
                    if (latest.asset.Tag!="v"+wanted || latest.asset.Digest!=input.Value<string>("digest") ||
                        Version.Parse(wanted)<=Version.Parse(BundledTC))
                        throw new IOException("陶瓦发行信息已变化，请重新检查。");
                    asset=latest.asset;
                }
                string version=asset.Tag[1..];
                string temporary=Under(folder,".install-"+Guid.NewGuid().ToString("N"));
                var identity=DirectoryBinding.Capture(folder);
                try {
                    var next=new TCReceipt(BundledTC,BundledExecutableDigest);
                    if (version!=BundledTC || await TCHealth(folder,next,token)!="intact") {
                        using var archive=new MemoryStream();
                        await DownloadRelease(asset,archive,"下载陶瓦联机组件",token);
                        Report("校验 Apple Silicon 组件",0.90);
                        next=await TCExtract(archive,temporary,version,token);
                        identity.Verify();
                        token.ThrowIfCancellationRequested();
                        File.Move(temporary,TCPath(folder,version),true);
                    }
                    identity.Verify();
                    LocalGameDataStore.AtomicWrite(Under(folder,"selected.json"),
                        Encoding.UTF8.GetBytes(JObject.FromObject(next).ToString()),null,false);
                    selected=next;
                    Report("陶瓦联机组件已安装",1);
                } finally {identity.Verify();File.Delete(temporary);}
                break;
            }
            case "remove":
                if (input.Value<bool?>("approved")!=true) throw new IOException("请确认卸载。");
                foreach (var file in Directory.EnumerateFiles(folder)) {
                    string leaf=Path.GetFileName(file);
                    if (leaf!="selected.json" && !Regex.IsMatch(leaf,@"^terracotta-\d+\.\d+\.\d+-macos-arm64$")) continue;
                    PackageBoundary(folder,file);
                    File.Delete(file);
                }
                selected=TCSelected(folder);
                break;
            default:throw new IOException("不支持的陶瓦操作。");
        }
        return new {version=selected.version,bundled=BundledTC,health=await TCHealth(folder,selected,token),
            available=latest?.asset.Tag[1..],digest=latest?.asset.Digest,notes=latest?.notes,date=latest?.date,
            size=latest?.asset.Size ?? PinnedTC.Size};
    }
}

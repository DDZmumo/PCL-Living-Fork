// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private const string LauncherGit="DDZmumo/PCL-Living-Fork";
    private const string LauncherCnb="ddzmumo/PCL-Living-Fork";
    private sealed record LauncherOffer(string tag,string version,string title,string date,string notes,bool preview,
        bool newer,bool allowed,ReleaseAsset? payload) {
        public object Summary => new {tag,version,title,date,notes,preview,newer,allowed,
            file=payload?.FileName,digest=payload?.Digest,size=payload?.Size};
    }

    private static LauncherOffer[] ParseLauncherReleases(JArray source,string current,bool preview,bool cnb) {
        string project=cnb ? LauncherCnb:LauncherGit;
        var offers=new List<LauncherOffer>();
        var tags=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var release in source.OfType<JObject>()) {
            string? tag=release.Value<string>("tag_name");
            if (tag==null || !LauncherReleaseVersion.TryParse(tag,out _,out var pre) || !tags.Add(tag) ||
                release.Value<bool>("draft")) continue;
            string version=tag.TrimStart('v','V');
            bool test=pre!="" || release.Value<bool>("prerelease");
            ReleaseAsset? package=null;
            if (release["assets"] is JArray assets) {
                // Exact platform and architecture, not "the first .zip". The default
                // PC release includes another asset bearing the same version number.
                string name=$"PCL-Living-Fork-{version}-macos-arm64.zip";
                var matches=assets.OfType<JObject>().Where(a=>a.Value<string>("name")==name).ToArray();
                if (matches.Length==1) {
                    try {package=ReleaseAsset.Parse(matches[0],project,tag,name,512L*1024*1024,cnb);}
                    catch (IOException) { /* notes remain available if a digest is missing */ }
                }
            }
            string title=release.Value<string>("name")??version;
            string date=release.Value<string>("published_at")??"";
            if (release["published_at"]?.Type==JTokenType.Date)
                date=release.Value<DateTime>("published_at").ToLocalTime().ToString("yyyy-MM-dd");
            string notes=release.Value<string>("body")??"";
            offers.Add(new(tag,version,title[..Math.Min(180,title.Length)],date,notes[..Math.Min(8192,notes.Length)],
                test,LauncherReleaseVersion.Compare(tag,current)>0,!test || preview,package));
        }
        return offers.OrderByDescending(v=>v.tag,Comparer<string>.Create(LauncherReleaseVersion.Compare)).ToArray();
    }

    private static async Task<LauncherOffer[]> ReadLauncherCatalog(bool cnb,string current,bool preview,CancellationToken token) {
        var project=cnb ? LauncherCnb:LauncherGit;
        var entries=new JArray();
        var fingerprints=new HashSet<string>();
        for (int page=1;page<=10;page++) {
            token.ThrowIfCancellationRequested();
            string endpoint=(cnb ? "?page_size=100&page=":"?per_page=100&page=")+page;
            var response=await ReleaseMetadata(project,endpoint,token,cnb) as JArray ??
                throw new InvalidDataException("版本列表格式不正确。");
            if (!fingerprints.Add(PackageSignature(response))) throw new IOException("更新源重复返回同一页。");
            entries.Merge(response);
            if (response.Count<100) break;
        }
        var result=ParseLauncherReleases(entries,current,preview,cnb);
        if (result.Length==0) throw new IOException("未找到可核实的版本记录。");
        return result;
    }

    static async Task<object> LauncherUpdate(JObject input,CancellationToken token) {
        string current=input.Value<string>("version")??"";
        if (!LauncherReleaseVersion.TryParse(current,out _,out _)) throw new IOException("无法确定当前版本。");
        bool cnb=input.Value<string>("source") switch {
            null or "github"=>false, "cnb"=>true, _=>throw new IOException("未知更新来源。")
        };
        bool preview=input.Value<bool>("preview");
        bool install=input.Value<string>("action")=="download";
        LauncherOffer[] offers;
        try {offers=await ReadLauncherCatalog(cnb,current,preview,token);}
        catch (Exception error) when (!install && (error is IOException or HttpRequestException or Newtonsoft.Json.JsonException ||
            error is TaskCanceledException && !token.IsCancellationRequested)) {
            cnb=!cnb;
            offers=await ReadLauncherCatalog(cnb,current,preview,token);
        }
        if (!install) return new {source=cnb ? "cnb":"github",items=offers.Select(offer=>offer.Summary)};
        var item=offers.SingleOrDefault(o=>o.tag==input.Value<string>("tag"));
        if (input.Value<bool?>("approved")!=true || item is not {newer:true,allowed:true,payload:not null} ||
            item.payload.Digest!=input.Value<string>("digest"))
            throw new IOException("所选更新不适用于此 Mac，或版本、通道和校验信息已变化。请重新检查。");
        string root=Root(input);
        var owner=DirectoryBinding.Capture(root);
        string stage=Under(root,".update-"+Guid.NewGuid().ToString("N"));
        string archive=Under(root,".download-"+Guid.NewGuid().ToString("N"));
        string destination=Under(root,"PCLLF.app");
        if (Path.Exists(destination)) throw new IOException("更新缓存已被占用。");
        var staging=DirectoryBinding.Capture(Directory.CreateDirectory(stage).FullName);
        try {
            await using (var file=new FileStream(archive,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,131072,true)) {
                await DownloadRelease(item.payload,file,"下载 Mac 更新",token);
                await ExtractLauncher(file,stage,token);
            }
            owner.Verify();staging.Verify();token.ThrowIfCancellationRequested();
            PublishDirectory(stage,destination);
            Report("已解包，准备检查应用签名",1);
            return new {path=destination};
        } finally {
            owner.Verify();
            File.Delete(archive);
            if (Directory.Exists(stage)) {staging.Verify();Directory.Delete(stage,true);}
        }
    }

    private static async Task ExtractLauncher(FileStream file,string stage,CancellationToken token) {
        file.Position=0;
        _=MmcBoundedArchiveClassifier.IsMmcCandidate(file,20000,8*1024*1024,token);
        file.Position=0;
        using var zip=new ZipArchive(file,ZipArchiveMode.Read,true);
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long bytes=0;
        int completed=0;
        foreach (var entry in zip.Entries) {
            token.ThrowIfCancellationRequested();
            bool dir=entry.FullName.EndsWith('/');
            string name=dir ? entry.FullName[..^1]:entry.FullName;
            if (dir && name=="PCLLF.app") continue;
            int mode=(entry.ExternalAttributes>>16)&0xffff;
            if (!name.StartsWith("PCLLF.app/Contents/",StringComparison.Ordinal) && !(dir && name=="PCLLF.app/Contents") ||
                name.Length>1024 || name.Contains('\\') || !seen.Add(name.Normalize()) ||
                (mode&0xf000)!=0 && (mode&0xf000)!=(dir ? 0x4000:0x8000) ||
                entry.Length<0 || entry.Length>512L*1024*1024 || (bytes+=entry.Length)>1024L*1024*1024)
                throw new IOException("更新包包含不受支持的路径、文件类型或内容大小。");
            var destination=Under(stage,name["PCLLF.app/".Length..]);
            if (dir) {Directory.CreateDirectory(destination);continue;}
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            await using var source=entry.Open();
            await using var output=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true);
            await source.CopyToAsync(output,token);
            if (output.Length!=entry.Length) throw new IOException("更新文件不完整。");
            if (OperatingSystem.IsMacOS() && (mode&0x49)!=0)
                File.SetUnixFileMode(destination,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead|UnixFileMode.GroupExecute|UnixFileMode.OtherRead|UnixFileMode.OtherExecute);
            Report("展开更新包",0.85+0.14*++completed/zip.Entries.Count);
        }
        foreach (var relative in new[]{"Contents/MacOS/Workbench","Contents/Resources/Core/WorkbenchCore"}) {
            var path=Under(stage,relative);
            if (!File.Exists(path) || ExecutableArchitecture(new FileInfo(path))!="arm64" ||
                OperatingSystem.IsMacOS() && (File.GetUnixFileMode(path)&UnixFileMode.UserExecute)==0)
                throw new IOException("更新包缺少 Apple Silicon 工作台程序或业务核心。");
        }
    }
}

// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    // MinecraftDownloadCatalog.DlOptiFabricList uses the same CurseForge project.
    private const string OptiFabricProject = "322385";
    private sealed record BridgeMetadata(string Version,string Sha1,string Sha256);

    private static async Task<BridgeMetadata> InspectBridge(string path,string game,string loader,CancellationToken token) {
        if (!Path.IsPathFullyQualified(path) || !path.EndsWith(".jar",StringComparison.OrdinalIgnoreCase) || !VersionTag(loader))
            throw new IOException("请选择与当前 Fabric Loader 匹配的 OptiFabric JAR。");
        string root = Root(new JObject {["root"]=Path.GetDirectoryName(path)});
        using var source = ReportSource.Read(root,Path.GetFileName(path),long.MinValue,long.MaxValue,out _)
            ?? throw new IOException("无法打开 OptiFabric 模组文件。");
        if (source.Length is <=0 or > 32L<<20) throw new IOException("OptiFabric 文件大小无效。");
        MmcBoundedArchiveClassifier.IsMmcCandidate(source,12_000,8UL<<20,token);
        source.Position = 0;
        string sha256 = Convert.ToHexStringLower(await SHA256.HashDataAsync(new TransferMetrics.Reader(source),token));
        source.Position = 0;
        string sha1 = Convert.ToHexStringLower(await SHA1.HashDataAsync(new TransferMetrics.Reader(source),token));
        source.Position = 0;
        using var zip = new ZipArchive(source,ZipArchiveMode.Read,true);
        var manifests = zip.Entries.Where(e=>e.FullName.Equals("fabric.mod.json",StringComparison.OrdinalIgnoreCase)).ToArray();
        if (manifests.Length != 1 || manifests[0].FullName != "fabric.mod.json" || manifests[0].Length > 1_048_576)
            throw new InvalidDataException("模组缺少唯一的 fabric.mod.json。");
        var data = await PackageMetadata(manifests[0],token);
        if (data.Value<string>("id") != "optifabric" || data.Value<string>("environment") == "server" ||
            data.Value<string>("version") is not {Length:>0 and <=96} version || version.Any(char.IsControl))
            throw new InvalidDataException("这不是有效的 OptiFabric 客户端模组。");
        foreach (var (key,actual) in new[] {("minecraft",game),("fabricloader",loader)}) {
            if (data["depends"]?[key] is JToken requires &&
                ModDependencyVersions.MatchVersions(actual,requires,"fabric") != ModDependencyMatchState.Satisfied)
                throw new IOException($"此 OptiFabric 需要 {key} {requires}，请重新选择。");
            if (data["breaks"]?[key] is JToken breaks &&
                ModDependencyVersions.MatchVersions(actual,breaks,"fabric") != ModDependencyMatchState.Unsatisfied)
                throw new IOException("此 OptiFabric 与当前游戏或加载器版本冲突。");
        }
        return new(version,sha1,sha256);
    }

    private static async Task<object> OptiFabricVersions(JObject input,string game,CancellationToken token) {
        if (input.Value<string>("file") is {Length:>0} local) {
            var metadata = await InspectBridge(local,game,input.Value<string>("loaderVersion") ?? "",token);
            return new {versions=new[] {new {id="local",version=metadata.Version,file=Path.GetFileName(local),digest=metadata.Sha256}}};
        }
        var releases = await CurseCompatible(input,OptiFabricProject,game,"fabric",token);
        return new {versions=releases.Where(v=>v.Size <= 32L<<20).Select(v=>new {
            id=v.Id,version=v.Display ?? v.FileName,file=v.FileName,digest=v.Hash
        })};
    }

    private static async Task<(McComponents,McInstallManifest.ManagedFile)> InstallOptiFabric(JObject input,
        JObject selected,string folder,McComponents components,CancellationToken token) {
        string game = components.MinecraftVersion, loader = components.ModLoaderVersions[ModLoaders.Fabric];
        string? digest = selected.Value<string>("digest");
        string temp = Under(folder,".pcl-optifabric-"+Guid.NewGuid().ToString("N")+".jar");
        var owner = DirectoryBinding.Capture(folder);
        Report("校验 OptiFabric 与游戏版本",0.69);
        try {
            string? local = selected.Value<string>("file");
            if (local != null) {
                var origin = await InspectBridge(local,game,loader,token);
                if (origin.Sha256 != digest) throw new IOException("本地 OptiFabric 已变化，请重新选择。");
                string parent = Root(new JObject {["root"]=Path.GetDirectoryName(local)});
                using var source = ReportSource.Read(parent,Path.GetFileName(local),long.MinValue,long.MaxValue,out _)
                    ?? throw new IOException("本地 OptiFabric 已移动。");
                if (source.Length > 32L<<20) throw new IOException("OptiFabric 文件过大。");
                await using var output = new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true);
                FileTaskProgress.CopyStream(source,output,token);
            } else {
                string revision = CurseID(selected.Value<string>("id") ?? "");
                var release = await CurseExact(input,OptiFabricProject,revision,token);
                if (release.Size > 32L<<20 || release.Hash != digest || !CurseMatches(release,game,"fabric"))
                    throw new IOException("OptiFabric 版本不匹配或已变化，请刷新列表。");
                TransferMetrics.BeginBatch(1);
                await using var output = new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true);
                await CurseDownload(release,output,token);
                TransferMetrics.FileDone();
            }
            owner.Verify();
            var metadata = await InspectBridge(temp,game,loader,token);
            if ((local == null ? metadata.Sha1 : metadata.Sha256) != digest)
                throw new IOException("OptiFabric 校验失败。");
            string relative = "mods/optifabric-"+metadata.Sha256[..16]+".jar";
            string destination = Under(folder,relative);
            token.ThrowIfCancellationRequested();
            File.Move(temp,destination,overwrite:false);
            return (components with {OptiFabricVersion=metadata.Version},
                new(relative,metadata.Sha1,File.GetLastWriteTimeUtc(destination),"OptiFabric"));
        } finally {
            owner.Verify();
            File.Delete(temp);
        }
    }

    private static async Task<string?> BundledBridge(PackDocument pack, CancellationToken token) {
        if (pack.Loader != ModLoaders.Fabric || pack.OptiFine == null) return null;
        string[] paths = pack.Files.Values.Where(file => file.Relative!.StartsWith("mods/optifabric-",StringComparison.OrdinalIgnoreCase)
                && file.Relative.EndsWith(".jar",StringComparison.OrdinalIgnoreCase) && file.Payload!=null)
            .Select(file=>file.Payload!).ToArray();
        if (paths.Length != 1) throw new IOException("整合包需要唯一、已启用的 OptiFabric 模组文件。");
        return (await InspectBridge(paths[0],pack.Minecraft!,pack.Pin!,token)).Version;
    }
}

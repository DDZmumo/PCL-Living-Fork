// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private static async Task FetchForgeArtifact(string url,string destination,CancellationToken token) {
        var digest = (await InstallText(url+".sha256",token,limit:512)).Trim();
        if (digest.Length != 64 || !digest.All(char.IsAsciiHexDigit))
            throw new InvalidDataException("官方安装器缺少有效的 SHA-256 校验值。");
        TransferMetrics.BeginBatch(1);
        await using var stream = new FileStream(destination,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,true);
        await FetchInstallFile(url,stream,64L<<20,token);
        stream.Position = 0;
        byte[] bytes = await SHA256.HashDataAsync(new TransferMetrics.Reader(stream),token);
        if (!Convert.ToHexString(bytes).Equals(digest,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("安装器 SHA-256 校验失败。");
        TransferMetrics.FileDone();
    }

    // The Save As command never selects Java or runs a processor. Resolve the
    // exact release again; neither a URL nor a digest comes from the menu.
    static async Task<object> SaveComponentFile(JObject input,CancellationToken token) {
        string root = Root(input), game = Name(input.Value<string>("id") ?? "");
        string name = Name(input.Value<string>("name") ?? "");
        if (!name.EndsWith(".jar",StringComparison.OrdinalIgnoreCase)) throw new IOException("请使用 .jar 文件名。");
        if (Path.Exists(Under(root,name))) throw new IOException("文件已存在，请选择其他名称。");
        string kind = input.Value<string>("component") ?? "", version = input.Value<string>("version") ?? "";
        var directory = DirectoryBinding.Capture(root);
        string tempFolder = Under(root,".pcl-component-"+Guid.NewGuid().ToString("N"));
        var stage = DirectoryBinding.Capture(Directory.CreateDirectory(tempFolder).FullName);
        string temporary = Under(tempFolder,"installer.jar");
        try {
            Report("核对组件官方版本",0.02);
            if (kind == "optifine") {
                if (!OptiFinePins.Value.TryGetValue(version,out string? digest))
                    throw new IOException("请从具有可信校验值的 OptiFine 版本中选择。");
                var entry = (await OptiFineEntries(game,token)).SingleOrDefault(entry=>entry.FileName==version)
                    ?? throw new IOException("OptiFine 与所选游戏版本不匹配。");
                directory.Verify();
                Report("下载并校验 OptiFine",0.18);
                await FetchOptiFine(new(entry,null,digest),temporary,token);
            } else if (kind is "forge" or "neoforge") {
                var loader = kind=="forge" ? ModLoaders.Forge:ModLoaders.NeoForge;
                if (!VersionTag(version) || !(await LoaderEntries(game,kind,token)).Any(entry=>entry.version==version))
                    throw new IOException("官方目录中没有与所选游戏版本匹配的加载器。");
                directory.Verify();
                Report("下载并校验 "+loader+" 安装器",0.18);
                await FetchForgeArtifact(InstallerUrl(game,loader,version),temporary,token);
                using var zip = ZipFile.OpenRead(temporary);
                if (InstallerDocument(zip,"install_profile.json").Value<string>("minecraft") != game ||
                    InstallerDocument(zip,"version.json").Value<string>("inheritsFrom") != game)
                    throw new InvalidDataException("安装器适用的游戏版本与所选版本不符。");
            } else throw new IOException("不支持该组件的单独下载。");
            token.ThrowIfCancellationRequested();
            directory.Verify();
            stage.Verify();
            File.Move(Under(stage.Path,"installer.jar"),Under(root,name),overwrite:false);
            Report("已保存 "+name,1);
            return new {id=name};
        } finally {
            directory.Verify();
            stage.Verify();
            Directory.Delete(stage.Path,true);
        }
    }
}

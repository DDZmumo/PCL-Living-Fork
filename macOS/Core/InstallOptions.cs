// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    // Keep the same vanilla categories, icons and special lore as the WPF catalog.
    // Unsupported Apple Silicon versions remain available for separate JAR downloads.
    private sealed record CatalogVersion(string id, string type, string date, string published, string lore,
        bool forgeAvailable, bool canInstall, string? wikiSlug);
    private static CatalogVersion CatalogEntry(JObject entry) {
        string id = entry.Value<string>("id")!, type = entry.Value<string>("type") ?? "";
        var release = DateTimeOffset.Parse(entry.Value<string>("releaseTime")!, CultureInfo.InvariantCulture);
        string lore = type == "snapshot" ? LegacyMinecraftText.GetMcFoolName(id) : "";
        if (type == "snapshot") {
            string lower = id.ToLowerInvariant();
            if (lore != "" || release.UtcDateTime.AddHours(2) is {Month:4, Day:1}) type = "special";
            else if (lower.StartsWith("1.",StringComparison.Ordinal) &&
                !new[] {"combat","rc","experimental","pre"}.Any(lower.Contains)) type = "release";
        }
        return new(id,type,release.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),
            release.UtcDateTime.ToString("O",CultureInfo.InvariantCulture),lore,McVersion.IsStandardFormat(id),CanInstall(entry,release),
            MinecraftVersionWiki.Page(id,type));
    }

    static async Task<object> SaveVersion(JObject input, CancellationToken token) {
        string root = Root(input), game = Name(input.Value<string>("id") ?? "");
        string name = Name(input.Value<string>("name") ?? "");
        if (!name.EndsWith(".jar",StringComparison.OrdinalIgnoreCase)) throw new IOException("请使用 .jar 文件名。");
        string destination = Under(root,name);
        if (Path.Exists(destination)) throw new IOException("文件已存在，请选择其他名称。");
        if (input["component"] != null) throw new IOException("请使用组件下载命令。");
        string side = input.Value<bool>("server") ? "server":"client";
        TransferMetrics.BeginBatch(1);
        Report("读取 Minecraft 版本清单",0.01);
        var entry = (await InstallCatalog(token,browse:true)).SingleOrDefault(item => item.Value<string>("id") == game)
            ?? throw new IOException("未找到所选版本。");
        string json = await InstallText(entry.Value<string>("url")!,token,InstallDigest(entry.Value<string>("sha1")));
        if (InstallJson(json) is not JObject profile || profile.Value<string>("id") != game ||
            profile["downloads"]?[side] is not JObject download) throw new IOException("此版本未提供所选文件。");
        string temp = Under(root,".pcl-save-" + Guid.NewGuid().ToString("N") + ".part");
        try {
            Report(side == "client" ? "下载客户端":"下载服务端",0.1);
            await using (var file = new FileStream(temp, FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true))
                await FetchInstallFile(download.Value<string>("url")!,file,512L<<20,token,
                    InstallDigest(download.Value<string>("sha1")),download.Value<long?>("size"));
            token.ThrowIfCancellationRequested();
            File.Move(temp,Under(root,name),false);
            TransferMetrics.FileDone();
        } finally {
            boundDirectory?.Verify();
            File.Delete(temp);
        }
        Report("已保存 "+name,1);
        return new { id=name };
    }

    private const string FabricApiProject = "P7dR8mSH";
    private static async Task<object> FabricApiList(string game,CancellationToken token) {
        var entries = await CompatibleVersions(FabricApiProject,ProjectType("mod"),game,token);
        return new { versions = entries.OrderByDescending(v => v["date_published"]!.ToObject<DateTimeOffset>()).Select(item => new {
            id = item.Value<string>("id"), version = item.Value<string>("version_number") ?? item.Value<string>("name"),
            channel = item.Value<string>("version_type"),
            published = item["date_published"]!.ToObject<DateTimeOffset>().UtcDateTime.ToString("O",CultureInfo.InvariantCulture)
        }) };
    }

    private static async Task<(McComponents,McInstallManifest.ManagedFile)> InstallFabricApi(
        string stage,McComponents components,string revision,CancellationToken token) {
        Report("校验 Fabric API 版本",0.66);
        var (release,digest) = await ProjectRelease(FabricApiProject,ProjectType("mod"),components.MinecraftVersion,revision,token);
        var uri = ProjectAddress(release.DownloadUrls![0],"cdn.modrinth.com");
        string name = Name(release.FileName!);
        if (Uri.UnescapeDataString(uri.AbsolutePath).Split('/') is not ["","data",FabricApiProject,"versions",var version,var filename]
            || version != revision || filename != name || release.Size > 64L<<20)
            throw new IOException("Fabric API 文件与所选版本不一致。");
        string path = Under(stage,"mods",name);
        TransferMetrics.BeginBatch(1);
        progressOffset = 0.66;
        try {
            await using var output = new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,true);
            await ReadProjectData(uri,output,release.Size,token,digest);
            output.Position = 0;
            if (Convert.ToHexStringLower(await SHA1.HashDataAsync(new TransferMetrics.Reader(output),token)) != InstallDigest(release.Hash))
                throw new InvalidDataException("Fabric API 文件校验失败。");
            output.Position = 0;
            using var archive = new ZipArchive(output,ZipArchiveMode.Read,true);
            if (archive.GetEntry("fabric.mod.json") is not { Length: > 0 and <= 1048576 } metadata)
                throw new InvalidDataException("缺少 Fabric API 模组元数据。");
            using var reader = new StreamReader(metadata.Open());
            var mod = InstallJson(await reader.ReadToEndAsync(token));
            if (mod.Value<string>("id") is not ("fabric-api" or "fabric"))
                throw new InvalidDataException("模组不是 Fabric API。");
            string loader = components.ModLoaderVersions[ModLoaders.Fabric];
            if (mod["depends"]?["fabricloader"] is JToken requirement &&
                ModDependencyVersions.MatchVersions(loader,requirement,"fabric") == ModDependencyMatchState.Unsatisfied)
                throw new IOException($"该 Fabric API 需要 Fabric Loader {requirement}，请更换所选版本。");
        } finally { progressOffset = 0; }
        TransferMetrics.FileDone();
        return (components with { FabricApiVersion = release.Version ?? revision },
            new("mods/"+name,InstallDigest(release.Hash),File.GetLastWriteTimeUtc(path),"FabricApi"));
    }
}

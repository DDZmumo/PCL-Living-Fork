// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private static void CheckWorldEntry(ZipArchiveEntry file) {
        string path = file.FullName.TrimEnd('/');
        if (path.Length is 0 or > 1024 || path.Any(char.IsControl) || path.Contains('\\') ||
            path.Contains(':') || path.Split('/').Any(part => part is "" or "." or "..") ||
            ((file.ExternalAttributes >> 16) & 0xf000) == 0xa000 ||
            (file.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("压缩包包含无效路径或链接。");
    }

    // Import a single Java world, either directly in the ZIP or in a named
    // folder. Keep the source read-only and publish a verified new directory.
    private static Task<object> WorldResource(JObject input, CancellationToken token) =>
        ImportWorldFile(InstanceDirectory(input),input.Value<string>("archive") ?? "",input.Value<string>("name") ?? "",token);

    private static async Task<object> ImportWorldFile(string instance,string source,string name,CancellationToken token) {
        var identity = DirectoryBinding.Capture(instance);
        if (!Path.IsPathFullyQualified(source) || Path.GetExtension(source).ToLowerInvariant() != ".zip" ||
            new FileInfo(source) is not { Exists:true, LinkTarget:null, Length:>0 and <= 4_294_967_296L })
            throw new IOException("请选择不超过 4 GiB 的地图 ZIP 文件。");
        string id = Name(name);
        string saves = Under(instance,"saves");
        string destination = Under(saves,id);
        if (Path.Exists(destination)) throw new IOException("同名存档已存在，请更改地图名称。");
        using var archive = File.OpenRead(source);
        using var zip = new ZipArchive(new TransferMetrics.Reader(archive), ZipArchiveMode.Read);
        if (zip.Entries.Count is 0 or > 100_000) throw new IOException("地图文件数量异常。");
        long size = 0;
        var levels = new List<string>();
        foreach (var item in zip.Entries) {
            token.ThrowIfCancellationRequested();
            CheckWorldEntry(item);
            if (item.Length > 1_073_741_824 || (size += item.Length) > 8_589_934_592L)
                throw new IOException("解压后的地图超过安全大小限制。");
            if (item.Name == "level.dat") levels.Add(item.FullName);
        }
        if (levels.Count != 1) throw new IOException("请选择包含一个 level.dat 文件的 Java 版地图。");
        string prefix = levels[0][..^"level.dat".Length];
        string stage = Under(saves,".pcl-map-"+Guid.NewGuid().ToString("N"));
        identity.Verify();
        Directory.CreateDirectory(stage);
        var pending = DirectoryBinding.Capture(stage);
        try {
            long processed = 0;
            int files = 0;
            byte[] buffer = new byte[65536];
            var selected = zip.Entries.Where(item => {
                if (!item.FullName.StartsWith(prefix,StringComparison.Ordinal) || item.Name.Length == 0) return false;
                string path = item.FullName[prefix.Length..];
                return path is not ("session.lock" or ".DS_Store") && !path.StartsWith("__MACOSX/",StringComparison.Ordinal);
            }).ToList();
            TransferMetrics.BeginBatch(selected.Count);
            foreach (var item in selected) {
                token.ThrowIfCancellationRequested();
                string relative = item.FullName[prefix.Length..];
                identity.Verify();
                pending.Verify();
                string target = Under(stage,relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                await using var output = new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true);
                await using var data = item.Open();
                long written = 0;
                nuint crc = 0;
                int n;
                while ((n = await data.ReadAsync(buffer,token)) > 0) {
                    if ((written += n) > item.Length) throw new InvalidDataException("地图文件长度不符。");
                    crc = PackCrc(crc,buffer,(uint)n);
                    await output.WriteAsync(buffer.AsMemory(0,n),token);
                    TransferMetrics.Write(n);
                }
                if (written != item.Length || (uint)crc != item.Crc32) throw new InvalidDataException("地图文件校验失败。");
                TransferMetrics.FileDone();
                processed += written;
                if (files++ % 40 == 0) Report("导入地图",0.95*processed/Math.Max(1,size));
            }
            if (WorldMetadataFiles.Read(stage,false,Boundary) == null) throw new IOException("无法读取这个地图的存档信息。");
            token.ThrowIfCancellationRequested();
            identity.Verify();
            pending.Verify();
            PublishDirectory(stage,destination);
            Report("导入完成",1);
            return new { id };
        } finally {
            if (Directory.Exists(stage)) {
                identity.Verify();
                pending.Verify();
                Directory.Delete(stage,true);
            }
        }
    }
}

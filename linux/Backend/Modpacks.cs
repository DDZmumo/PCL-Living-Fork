// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;
using static PCLLF.Desktop.Backend.LibraryFiles;

namespace PCLLF.Desktop.Backend;

public static class Modpacks
{
    public static async Task Install(string archive, string root, string name, int workers,
        IProgress<Transfer> progress, CancellationToken token)
    {
        var temp = Child(root, ".pack-" + Guid.NewGuid().ToString("N"));
        progress.Report(Transfer.Phase("读取整合包…"));
        await ExtractNew(archive, temp, token);
        try
        {
            var manifest = await Read(temp, token);
            var dependencies = (JObject)manifest["dependencies"]!;
            var version = (string)dependencies["minecraft"]!;
            var loader = (string?)dependencies["fabric-loader"];
            progress.Report(new(0, 0, "准备 Minecraft " + version) { Stage = "准备 Minecraft" });
            await Downloads.Install(root, Leaf(name), version, loader, workers, progress, token, pack: temp);
        }
        finally { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
    }

    private static async Task<JObject> Read(string temp, CancellationToken ct)
    {
        var file = new FileInfo(Child(temp, "modrinth.index.json"));
        if (!file.Exists || file.Length > 16 << 20) throw new IOException("无效的 Modrinth 整合包。");
        var manifest = JObject.Parse(await File.ReadAllTextAsync(file.FullName, ct));
        if ((int?)manifest["formatVersion"] != 1 || (string?)manifest["game"] != "minecraft" ||
            manifest["dependencies"] is not JObject deps || !InstanceService.IsModern((string?)deps["minecraft"] ?? "") ||
            deps.Properties().Any(p => p.Name is not ("minecraft" or "fabric-loader")) ||
            manifest["files"] is not JArray { Count: <= 5000 })
            throw new InvalidDataException("仅支持 1.19 至 1.21.x 的原版与 Fabric 整合包。");
        return manifest;
    }

    internal static async Task Populate(string temp, string stage, string name, int workers,
        IProgress<Transfer> progress, CancellationToken ct)
    {
        var manifest = await Read(temp, ct);
        var downloads = new List<Fetch>();
        string Target(string path)
        {
            if (path.Equals(name + ".jar", StringComparison.OrdinalIgnoreCase) ||
                path.Equals(name + ".json", StringComparison.OrdinalIgnoreCase) || path.StartsWith('.'))
                throw new IOException("整合包试图替换实例配置。");
            if (path.Equals("PCL/Setup.ini", StringComparison.OrdinalIgnoreCase)) path = "PCL/Setup.ini";
            return Child(stage, path);
        }
        long remaining = 8L << 30;
        foreach (var row in manifest["files"]!)
        {
            ct.ThrowIfCancellationRequested();
            if ((string?)row["env"]?["client"] is "unsupported" or "optional") continue;
            var path = Target((string?)row["path"] ?? "");
            var hash = (string?)row["hashes"]?["sha512"] ?? "";
            var size = (long?)row["fileSize"] ?? -1;
            if (size <= 0 || (remaining -= size) < 0 || hash.Length != 128 || row["downloads"] is not JArray urls)
                throw new IOException("整合包缺少校验信息或尺寸异常。");
            var url = urls.Values<string>().FirstOrDefault(u => u != null && u.StartsWith("https://cdn.modrinth.com/", StringComparison.Ordinal));
            if (url == null) throw new IOException("整合包包含 Modrinth 以外的下载来源。");
            downloads.Add(new(url, path, hash, size));
        }
        await Downloads.Batch(downloads, workers, progress, ct, "校验和下载整合包文件");
        progress.Report(Transfer.Phase("正在应用整合包配置"));
        foreach (var prefix in new[] { "overrides", "client-overrides" })
        {
            var folder = Child(temp, prefix);
            if (!Directory.Exists(folder)) continue;
            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            {
                ct.ThrowIfCancellationRequested();
                var target = Target(Path.GetRelativePath(folder, file).Replace(Path.DirectorySeparatorChar, '/'));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(file, target, true);
            }
        }

        // Only the new install stage belongs to this pack. Apply policy after all
        // three sources and read it back with the same resolver used by Scan.
        ct.ThrowIfCancellationRequested();
        var setup = Child(stage, "PCL/Setup.ini");
        if (File.Exists(setup) && new FileInfo(setup).Length > MmcManagementReader.MaximumDocumentBytes)
            throw new InvalidDataException("整合包的实例设置文件过大。");
        Directory.CreateDirectory(Path.GetDirectoryName(setup)!);
        LegacyBaseOperations.UpdateIniValues(setup, new Dictionary<string, string>
        {
            ["VersionArgumentIndie"] = "1",
            ["VersionArgumentIndieV2"] = "True"
        }, new(), ct);
        ct.ThrowIfCancellationRequested();
        if (new FileInfo(setup).Length > MmcManagementReader.MaximumDocumentBytes ||
            !InstanceCatalogService.ResolveInstanceIsolation(stage, desktopSetting: false))
            throw new InvalidDataException("整合包的实例隔离设置校验失败，已停止安装。");
    }
}

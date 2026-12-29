// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private sealed record PackExportFile(string Path, string Group, long Bytes, string Stamp) {
        internal string? Sha1, Sha512;
        internal JObject? Hosted;
        internal bool IsResource => Group is "mods" or "resourcepacks" or "shaders" &&
            Path.Count(c=>c=='/') == 1 && (Path.EndsWith(".jar",StringComparison.OrdinalIgnoreCase) ||
                                           Path.EndsWith(".zip",StringComparison.OrdinalIgnoreCase));
    }
    private sealed record PackInventory(ComponentState State, PackExportFile[] Files, string Signature, int Omitted);

    private static string? PackageCategory(string relative) {
        string lower = relative.ToLowerInvariant(), name = Path.GetFileName(lower);
        string[] parts = lower.Split('/');
        if (parts.Any(piece => piece.StartsWith('.')) || PrivatePackFile(lower)) return null;
        if (parts.Length == 1) {
            if (name.StartsWith("licen",StringComparison.Ordinal)) return "licenses";
            if (name is "options.txt" or "optionsof.txt" or "optionsshaders.txt") return "options";
            if (name is "servers.dat") return "servers";
            if (name is "hotbar.nbt" or "command_history.txt" or "emi.json" or "patchouli_data.json") return "personal";
            if (name is "icon.png" or "resource_assorts.json") return "content";
            if (name is "trashslotsavestate.json" or "customfov.txt" or "paraglidersettings.nbt" or "liteloader.properties" or "default_reference.xml") return "config";
            return null;
        }
        return parts[0] switch {
            "mods" when name.EndsWith(".disabled") || name.EndsWith(".old") => "disabled",
            "mods" or "coremods" or "lib" => "mods",
            "config" when lower.StartsWith("config/jei/world/") || lower.StartsWith("config/litematica/litematica_") => "personal",
            "config" when lower.StartsWith("config/xaero") || lower.StartsWith("config/journeymap") ||
                lower.StartsWith("config/voxelmap") || lower.Contains("waypoint") => "maps",
            "config" when lower.StartsWith("config/worldedit/") && name != "worldedit.properties" ||
                lower.StartsWith("config/spark/") && name != "config.json" => null,
            "config" or "defaultconfigs" or "configureddefaults" or "serverconfig" => "config",
            "resourcepacks" or "texturepacks" => "resourcepacks",
            "shaderpacks" when name.EndsWith(".txt") => "shaderOptions",
            "shaderpacks" => "shaders",
            "saves" => "saves",
            "screenshots" => "screenshots",
            "schematics" => "schematics",
            "replay_recordings" or "replay_videos" => "replays",
            "xaero" or "xaerowaypoints" or "xaeroworldmap" or "voxelmap" => "maps",
            "journeymap" => parts[1] is "config" or "server" ? "config":"maps",
            "local" when name is "client_config.json" or "ftbl.json" or "sidebar_buttons.json" or
                "ftbutilities.cfg" or "ftblib.cfg" or "xencraft.cfg" => "config",
            "kubejs" when parts[1] is "probe" or "exported" or "jsconfig.json" or "readme.txt" => null,
            "resources" or "scripts" or "kubejs" or "datapacks" or "global_packs" or "openloader" or
            "global_resource_packs" or "global_data_packs" or "optional_data_packs" or "moonlight-global-datapacks" or
            "patchouli_books" or "structures" or "modpack-update-checker" or "mods-resourcepacks" or "maps" or
            "hotai" or "bansoukou" or "addons" or "multiblocked" or "matmos" or "resource_assorts" or "worldshape" or
            "fontfiles" or "oresources" or "packmenu" or "craftpresence" or "pointblanks" or "fancymenu" or
            "crafttweaker" or "contenttweaker" or "tacz" or "immersive_paintings" => "content",
            _ when parts[0].StartsWith("template") && parts[1] is not ("playerdata" or "stats") => "content",
            _ => null
        };
    }

    private static PackInventory ScanPackExport(JObject input, CancellationToken token) {
        var state = ReadComponents(input,token);
        var files = new Dictionary<string,PackExportFile>(StringComparer.OrdinalIgnoreCase);
        var game = DirectoryBinding.Capture(state.Game);
        int omitted = 0, inspected = 0;
        void Scan(string folder,string prefix,int depth) {
            if (depth > 96) throw new IOException("整合包目录过深，请先清理嵌套目录。");
            token.ThrowIfCancellationRequested();
            foreach (var item in new DirectoryInfo(folder).EnumerateFileSystemInfos()) {
                token.ThrowIfCancellationRequested();
                if (++inspected > 150_000) throw new IOException("目录包含过多文件，请缩小导出范围。");
                string relative = prefix + item.Name;
                if (item.LinkTarget != null || item.Name.StartsWith('.')) {omitted++;continue;}
                if (item is DirectoryInfo) {
                    if (depth == 0 && PackageCategory(relative+"/example") == null && item.Name != "local") continue;
                    if (PrivatePackFile(relative)) {omitted++;continue;}
                    Scan(Under(state.Game,relative),relative+"/",depth+1);
                    continue;
                }
                string? group = PackageCategory(relative);
                if (group == null || state.Managed.Any(entry => entry.Component == "OptiFine" && entry.RelativePath == relative)) {
                    if (depth > 0) omitted++;
                    continue;
                }
                if (item is not FileInfo info) continue;
                using var source = ReportSource.Read(state.Game,relative,long.MinValue,long.MaxValue,out _);
                if (source == null) {omitted++;continue;}
                if (source.Length > MaxPackFile) {omitted++;continue;}
                string name = PackPath(relative);
                if (!files.TryAdd(name,new(relative,group,source.Length,ResourceStamp(info))))
                    throw new IOException("文件名仅大小写或组合字符不同，无法安全导出：" + relative);
                if (files.Count > 49_990) throw new IOException("可导出的文件数量超过上限。");
            }
        }
        Scan(state.Game,"",0);
        game.Verify();
        state.Instance.Verify();
        var list = files.Values.OrderBy(file=>file.Path,StringComparer.Ordinal).ToArray();
        string signature = PackageSignature(new {state.Signature,game,list});
        return new(state,list,signature,omitted);
    }

    private static async Task HashExportFile(string root, PackExportFile file, Stream? output, CancellationToken token) {
        using var source = ReportSource.Read(root,file.Path,long.MinValue,long.MaxValue,out _)
            ?? throw new IOException("不能导出链接或特殊文件。");
        var current = new FileInfo(Under(root,file.Path));
        if (source.Length != file.Bytes || ResourceStamp(current) != file.Stamp)
            throw new IOException("文件已变化，请刷新导出清单：" + file.Path);
        using var fast = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        using var strong = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(65536);
        try {
            long total = 0;
            while (true) {
                int count = await source.ReadAsync(buffer.AsMemory(),token);
                if (count == 0) break;
                total += count;
                if (total > file.Bytes) throw new IOException("导出期间文件变大：" + file.Path);
                TransferMetrics.Read(count);
                fast.AppendData(buffer,0,count);
                strong.AppendData(buffer,0,count);
                if (output != null) {
                    await output.WriteAsync(buffer.AsMemory(0,count),token);
                    TransferMetrics.Write(count);
                }
            }
            string sha1 = Convert.ToHexStringLower(fast.GetHashAndReset()), sha512 = Convert.ToHexStringLower(strong.GetHashAndReset());
            current.Refresh();
            if (total != file.Bytes || ResourceStamp(current) != file.Stamp ||
                file.Sha1 != null && file.Sha1 != sha1 || file.Sha512 != null && file.Sha512 != sha512)
                throw new IOException("文件在导出期间发生了变化：" + file.Path);
            file.Sha1 = sha1;
            file.Sha512 = sha512;
        } finally {System.Buffers.ArrayPool<byte>.Shared.Return(buffer);}
    }
}

// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private static (int Kind, string Directory) ResourceFolder(JObject input) {
        int kind = input.Value<string>("kind") switch {
            "worlds" => 0, "mods" => 5, "screenshots" => 1, "packs" => 2, "shaders" => 3, "schematics" => 4,
            _ => throw new IOException("未知的本地资源类型。")
        };
        string folder = Under(InstanceDirectory(input),kind == 5 ? "mods":InstanceResourceKindRules.FolderName(kind));
        if (input["folders"] != null) {
            if (kind != 4 || input["folders"] is not JArray {Count:>0 and <=64} components)
                throw new IOException("只有投影管理支持进入资源子目录。");
            foreach (var component in components) {
                if (component is not JObject node || node.Value<string>("file") is not string name ||
                    node.Value<uint?>("device") is not uint device || node.Value<ulong?>("inode") is not ulong inode)
                    throw new IOException("投影子目录信息不完整。");
                folder = Under(folder,Name(name));
                if (!Directory.Exists(folder) || DirectoryBinding.Capture(folder) != new DirectoryBinding(folder,device,inode))
                    throw new IOException("投影子目录已移动或被替换，请返回上一级重新打开。");
            }
        }
        return (kind,folder);
    }

    private static bool ManagedAccept(int kind, string name, bool directory) {
        if (directory) return kind is 0 or 2 or 3 or 4;
        if (kind == 5) return ModFileInstall.IsModFile(name) && (name.EndsWith(".jar",StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".jar.disabled",StringComparison.OrdinalIgnoreCase));
        if (kind is 2 or 3 && name.EndsWith(".disabled",StringComparison.OrdinalIgnoreCase)) name = name[..^9];
        return InstanceResourceFileRules.AcceptFile(kind, name);
    }

    private static string ResourceStamp(FileSystemInfo item) {
        var identity = DirectoryBinding.Capture(item.FullName);
        return $"{identity.Device}/{identity.Inode}/{item.LastWriteTimeUtc.Ticks}/{(item as FileInfo)?.Length}";
    }

    // The Windows catalog's path containment check expects backslashes.
    // Keep LF's type, extension and metadata rules while enumerating real Mac paths.
    static object LocalResources(JObject input, CancellationToken token) {
        var (kind, folder) = ResourceFolder(input);
        if (kind is 2 or 3 or 5) Under(InstanceDirectory(input),"PCL/ResourceUpdateLocks.json");
        var items = new List<object>();
        int iconBudget = 2 * 1024 * 1024;
        if (Directory.Exists(folder)) {
            foreach (var child in new DirectoryInfo(folder).EnumerateFileSystemInfos().OrderByDescending(x => x.LastWriteTimeUtc)) {
                token.ThrowIfCancellationRequested();
                try {
                    if (child.Name.StartsWith('.') || child.LinkTarget != null) continue;
                    string path = Under(folder, child.Name);
                    bool directory = child is DirectoryInfo;
                    if (!ManagedAccept(kind,child.Name,directory)) continue;
                    if (kind == 0 && !File.Exists(Under(path,"level.dat"))) continue;
                    string stamp = ResourceStamp(child);
                    long size = (child as FileInfo)?.Length ?? 0;
                    string detail = directory ? "文件夹" : InstanceResourceDetailsRules.FormatSize(size);
                    string? icon = null;
                    if (kind == 2) {
                        if (directory) Under(path, "pack.mcmeta");
                        var entry = new InstanceResourceEntryData { FullPath = path, IsDirectory = directory };
                        try {
                            InstanceResourceCatalog.ReadPackInfo(entry, ref detail, (_, _, _) => {}, (_, stream, _) => {
                                if (stream is MemoryStream bytes && bytes.Length is > 0 and <= 131072 && bytes.Length <= iconBudget) {
                                    iconBudget -= (int)bytes.Length;
                                    icon = Convert.ToBase64String(bytes.ToArray());
                                }
                            }, text => text.ReplaceLineEndings(" "));
                        } catch (Exception e) when (e is InvalidDataException or InvalidOperationException or FormatException) {
                            detail = "无法读取资源包信息";
                        }
                    }
                    bool locked = kind is 2 or 3 or 5 && ResourceUpdateLocks.IsLocked(LockPath(path));
                    items.Add(new { id = child.Name, directory, detail, stamp, icon, size, locked,
                        added = child.CreationTimeUtc.Ticks, modified = child.LastWriteTimeUtc.Ticks,
                        date = child.LastWriteTime.ToString("yyyy-MM-dd HH:mm") });
                } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                    // A file moved during enumeration must not obscure the remaining entries.
                    boundDirectory?.Verify();
                }
            }
        }
        return new { folder, items };
    }

    // Revalidate the selected item immediately before revealing it or opening Quick Look.
    static object LocalFolder(JObject input) {
        var (kind, folder) = ResourceFolder(input);
        if (input["files"] != null) {
            if (input["files"] is not JArray { Count: > 0 } selected || selected.Any(item => item is not JObject))
                throw new IOException("请先选择资源。");
            string[] paths = selected.Cast<JObject>().Select(item => ValidateLocalSelection(item, folder, kind)).ToArray();
            if (input.Value<bool>("openImage")) {
                if (kind != 1 || paths.Length != 1) throw new IOException("请选择一张截图。");
                ValidateLocalFile(paths[0],kind,Path.GetFileName(paths[0]),default);
            }
            return new { paths };
        }
        if (input["file"] == null) {
            Directory.CreateDirectory(folder);
            return new { path = ResourceFolder(input).Directory };
        }
        return new { path = ValidateLocalSelection(input, folder, kind) };
    }

    private static string ValidateLocalSelection(JObject input, string folder, int kind) {
        string name = input.Value<string>("file") ?? "";
        string path = Under(folder, name);
        if (name != Path.GetFileName(path) || name.StartsWith('.')) throw new IOException("无效的资源名称。");
        FileSystemInfo item = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
        if (!item.Exists || !ManagedAccept(kind,name,item is DirectoryInfo) ||
            ResourceStamp(item) != input.Value<string>("stamp"))
            throw new IOException("资源已移动或发生变化，请刷新后再试。");
        PackageBoundary(folder,path);
        return path;
    }

    private static void ValidateLocalFile(string path, int kind, string name, CancellationToken token) {
        if (kind is 2 or 3 or 5) {
            if (kind != 5) InstanceResourcePackageRules.ValidatePackage(path, kind);
            using var archive = ZipFile.OpenRead(path);
            if (kind == 5 && !new[] {"fabric.mod.json","META-INF/mods.toml","META-INF/neoforge.mods.toml","quilt.mod.json"}
                .Any(key => archive.GetEntry(key) is {Length: >0 and <=1048576}))
                throw new IOException("未检测到可识别的模组元数据，请选择有效的 Mod JAR。");
            foreach (var entry in archive.Entries) {
                token.ThrowIfCancellationRequested();
                string value = entry.FullName.TrimEnd('/');
                if (value.Contains('\\') || value.Contains(':') || value.Split('/').Any(p => p is "" or "." or "..") ||
                    ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000)
                    throw new IOException("压缩包中含有链接或无效的条目路径。");
            }
        } else if (kind == 4) {
            // Match SchematicKit's supported NBT encodings without decoding a full scene on import.
            using var file = File.OpenRead(path);
            int marker = file.ReadByte();
            file.Position = 0;
            using Stream decoded = marker switch {
                10 => file,
                0x1f => new GZipStream(file, CompressionMode.Decompress),
                _ when (marker & 15) == 8 => new ZLibStream(file, CompressionMode.Decompress),
                _ => throw new IOException("无法识别投影文件的 NBT 格式。")
            };
            if (decoded.ReadByte() != 10 || decoded.ReadByte() < 0 || decoded.ReadByte() < 0)
                throw new IOException("投影文件缺少有效的 NBT 根标签。");
        } else if (kind == 1) {
            using var image = File.OpenRead(path);
            Span<byte> head = stackalloc byte[8];
            if (image.Read(head) != head.Length || !(Path.GetExtension(name).ToLowerInvariant() switch {
                ".png" => head.SequenceEqual(new byte[] { 137,80,78,71,13,10,26,10 }),
                ".jpg" or ".jpeg" => head[0] == 255 && head[1] == 216 && head[2] == 255,
                ".bmp" => head.StartsWith("BM"u8),
                _ => false
            })) throw new IOException("请选择有效的截图文件。");
        }
    }

    static async Task<object> LocalImport(JObject input, CancellationToken token) {
        var (kind, folder) = ResourceFolder(input);
        string source = input.Value<string>("source") ?? "";
        string name = Name(Path.GetFileName(source));
        if (!Path.IsPathFullyQualified(source) || !ManagedAccept(kind,name,false))
            throw new IOException("文件类型与当前页面不匹配。");
        string parent = Root(new JObject { ["root"] = Path.GetDirectoryName(source) });
        var origin = new FileInfo(Under(parent, name));
        long limit = kind == 1 ? 64L << 20 : 1024L << 20;
        if (!origin.Exists || origin.Length <= 0 || origin.Length > limit)
            throw new IOException($"文件不存在、为空或超过 {InstanceResourceDetailsRules.FormatSize(limit)}。");
        string original = ResourceStamp(origin);
        var instance = DirectoryBinding.Capture(InstanceDirectory(input));
        Directory.CreateDirectory(folder);
        var destination = DirectoryBinding.Capture(ResourceFolder(input).Directory);
        void CheckDestination() {
            if (Path.Exists(Under(folder,name)) || (kind is 2 or 3 or 5 &&
                Path.Exists(Under(folder,name.EndsWith(".disabled",StringComparison.OrdinalIgnoreCase) ? name[..^9]:name+".disabled"))))
                throw new IOException("已有同名资源，未覆盖现有文件。");
        }
        CheckDestination();

        string temporary = Under(folder, ".pcl-import-" + Guid.NewGuid().ToString("N"));
        DirectoryBinding? pending = null;
        try {
            TransferMetrics.BeginBatch(1);
            Report("正在导入 " + name, 0.05);
            await using (var src = ReportSource.Read(parent,name,long.MinValue,long.MaxValue,out _) ??
                throw new IOException("不能从链接或特殊文件导入资源。"))
            await using (var dst = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true)) {
                pending = DirectoryBinding.Capture(temporary);
                byte[] bytes = new byte[131072];
                while (dst.Position < origin.Length) {
                    int n = await src.ReadAsync(bytes, token);
                    if (n == 0 || dst.Position + n > origin.Length) throw new IOException("导入期间文件已变化。");
                    TransferMetrics.Read(n);
                    await dst.WriteAsync(bytes.AsMemory(0, n), token);
                    TransferMetrics.Write(n);
                }
            }
            if (ResourceStamp(new FileInfo(Under(parent, name))) != original) throw new IOException("导入期间文件已变化。");
            Report("校验" + (kind == 5 ? "模组":InstanceResourceKindRules.Title(kind)), 0.9);
            ValidateLocalFile(temporary, kind, name, token);
            token.ThrowIfCancellationRequested();
            instance.Verify();
            destination.Verify();
            pending.Verify();
            CheckDestination();
            File.Move(temporary, Under(ResourceFolder(input).Directory, name), overwrite: false);
            pending = null;
            TransferMetrics.FileDone();
            return new { id = name };
        } finally {
            if (pending != null) {
                boundDirectory?.Verify();
                destination.Verify();
                pending.Verify();
                File.Delete(temporary);
            }
        }
    }
}

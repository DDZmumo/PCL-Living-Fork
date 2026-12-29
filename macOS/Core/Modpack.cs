// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using PCLCS;
using PackRules = PCLCS.PackUpdateEngine<PCLLF.Mac.PackMember, PCLLF.Mac.PackDocument,
    PCLCS.PackUpdateChangeData<PCLLF.Mac.PackMember>,
    PCLCS.PackUpdatePlanData<PCLLF.Mac.PackDocument, PCLCS.PackUpdateChangeData<PCLLF.Mac.PackMember>>, object>;

namespace PCLLF.Mac;

internal sealed class PackMember : PackUpdateFileData {
    internal ZipArchiveEntry? Entry;
    internal long Bytes;
    internal string? SecondHash;
    internal ResourceVersionModel? CurseFile;
}

internal sealed class PackDocument : PackUpdatePackageData<PackMember> {
    internal ModLoaders Loader => Loaders.Keys.SingleOrDefault();
    internal string? Pin => Loaders.Values.SingleOrDefault();
    internal bool NeedsInstaller => Loader is ModLoaders.Forge or ModLoaders.NeoForge;
}

internal static partial class Host {
    private const long MaxPackFile = 1L << 30, MaxPackBytes = 12L << 30;
    // The production host owns one command per process. Reserve the remaining
    // fraction for the standard game installer only after pack files are ready.
    private static double progressOffset;

    // ZipArchive exposes the declared CRC but its entry stream does not
    // verify it. Darwin ships zlib, which also supports incremental CRCs.
    [DllImport("/usr/lib/libz.1.dylib", EntryPoint = "crc32")]
    private static extern nuint PackCrc(nuint previous, byte[] bytes, uint count);

    private static string PackPath(string raw) {
        if (raw.Length > 1024 || raw.Any(char.IsControl) || raw.Contains('\\') || raw.Contains(':'))
            throw new InvalidDataException("整合包中有无效的文件路径。");
        string path = PackRules.RelativePath(raw.Normalize(NormalizationForm.FormC));
        if (PackRules.IsPrivate(path) || path.Equals("PCL", StringComparison.OrdinalIgnoreCase) ||
            path.Split('/')[0].ToLowerInvariant() is "mmc-pack.json" or "instance.cfg" or ".workbench")
            throw new InvalidDataException("整合包不能修改启动器管理文件。");
        return path;
    }

    private static Uri PackSource(string url) {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.IdnHost != "cdn.modrinth.com" || !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
            uri.Fragment.Length != 0 || uri.AbsolutePath.Split('/') is not ["", "data", {Length: > 0}, "versions", {Length: > 0}, {Length: > 0}])
            throw new InvalidDataException("整合包引用了不支持的下载来源，目前只支持 Modrinth 官方 CDN。");
        return uri;
    }

    private static async Task<PackDocument> ReadModpack(ZipArchive zip, CancellationToken token) {
        if (zip.Entries.Count > 50000) throw new InvalidDataException("整合包文件数量超出限制。");
        var index = zip.GetEntry("modrinth.index.json");
        if (index == null || index.Length is <= 0 or > 16 * 1024 * 1024)
            throw new InvalidDataException("未找到有效的 modrinth.index.json。");
        byte[] bytes = new byte[(int)index.Length];
        await using (var stream = index.Open()) {
            await stream.ReadExactlyAsync(bytes, token);
            if (stream.ReadByte() != -1 || PackCrc(0, bytes, (uint)bytes.Length) != index.Crc32)
                throw new InvalidDataException("整合包索引校验失败，请重新下载。");
        }
        if (InstallJson(new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF')) is not JObject data ||
            data.Value<int>("formatVersion") != 1 || data.Value<string>("game") != "minecraft" ||
            data["dependencies"] is not JObject components || data["files"] is not JArray files || files.Count > 10000)
            throw new InvalidDataException("请选择 Modrinth 格式的 Minecraft 客户端整合包。");

        var pack = new PackDocument {
            Name = data.Value<string>("name")?.Trim(), Version = data.Value<string>("versionId")?.Trim(),
            Minecraft = Name(components.Value<string>("minecraft") ?? "")
        };
        if (pack.Name is not { Length: > 0 and <= 200 } || pack.Name.Any(char.IsControl) ||
            pack.Version is not { Length: > 0 and <= 200 } || pack.Version.Any(char.IsControl))
            throw new InvalidDataException("整合包名称或版本无效。");
        foreach (var dependency in components.Properties()) {
            if (dependency.Name == "minecraft") continue;
            var loader = dependency.Name switch {
                "fabric-loader" => ModLoaders.Fabric,
                "forge" => ModLoaders.Forge,
                "neoforge" or "neo-forge" => ModLoaders.NeoForge,
                _ => throw new InvalidDataException("暂不支持此整合包加载器：" + dependency.Name)
            };
            if (pack.Loaders.Count != 0) throw new InvalidDataException("整合包声明了多个加载器。");
            if (dependency.Value.Type != JTokenType.String || !VersionTag(dependency.Value.ToString()))
                throw new InvalidDataException("整合包的加载器版本无效。");
            pack.Loaders.Add(loader, dependency.Value.ToString());
        }

        // Keep LF's portable path, hash and duplicate checks, plus the original
        // author manifest for future updates. Apply client overrides last.
        var engine = new PackRules(new());
        long total = 0;
        foreach (var value in files) {
            token.ThrowIfCancellationRequested();
            if (value is not JObject file) throw new InvalidDataException("整合包文件信息无效。");
            string? client = file["env"]?.Value<string>("client");
            if (client == "unsupported") continue;
            if (client is not (null or "required" or "optional") || file["hashes"] is not JObject hashes ||
                file["downloads"] is not JArray {Count: > 0 and <= 32} urls || file["fileSize"]?.Type != JTokenType.Integer)
                throw new InvalidDataException("整合包缺少文件的校验信息或下载地址。");
            var member = new PackMember {
                Relative = PackPath(file.Value<string>("path") ?? ""),
                Bytes = file.Value<long>("fileSize"), OptionalFile = client == "optional",
                Hash = PackRules.ValidHash("sha512", hashes.Value<string>("sha512")),
                SecondHash = PackRules.ValidHash("sha1", hashes.Value<string>("sha1"))
            };
            if (member.Bytes is < 0 or > MaxPackFile || (total += member.Bytes) > MaxPackBytes)
                throw new InvalidDataException("整合包下载大小超出限制。");
            foreach (var url in urls.Values<string>()) {
                if (Uri.TryCreate(url, UriKind.Absolute, out var source) && source.IdnHost == "cdn.modrinth.com")
                    member.Urls.Add(PackSource(url!).AbsoluteUri);
            }
            if (member.Urls.Count == 0)
                throw new InvalidDataException($"文件缺少 Modrinth 官方下载地址：{member.Relative}");
            string[] path = new Uri(member.Urls[0]).AbsolutePath.Split('/');
            member.Identity = "modrinth:" + path[2];
            if (path[4].All(char.IsAsciiLetterOrDigit)) member.FileIdentity = "modrinth:" + path[4];
            engine.AddFile(pack, member);
        }

        ReadOverrides(zip,pack,ref total,["overrides/", "client-overrides/"],token);
        return pack;
    }

    private static void ReadOverrides(ZipArchive zip,PackDocument pack,ref long total,string[] layers,CancellationToken token) {
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries) {
            token.ThrowIfCancellationRequested();
            int kind = (entry.ExternalAttributes >> 16) & 0xf000;
            if (kind is not (0 or 0x4000 or 0x8000) || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("整合包中不能含有符号链接或特殊文件。");
            string name = PackRules.RelativePath(entry.FullName.TrimEnd('/').Normalize(NormalizationForm.FormC));
            if (!seen.Add(name) || entry.FullName.Contains('\\') || name.Contains(':') || name.Any(char.IsControl))
                throw new InvalidDataException("整合包中有重复路径或无效文件名。");
        }
        foreach (string layer in layers) {
            foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith(layer, StringComparison.Ordinal) && !e.FullName.EndsWith('/'))) {
                token.ThrowIfCancellationRequested();
                if (entry.Length is < 0 or > MaxPackFile || (total += entry.Length) > MaxPackBytes)
                    throw new InvalidDataException("整合包覆写文件大小超出限制。");
                string raw = entry.FullName[layer.Length..];
                if (raw.Equals("PCL/Setup.ini", StringComparison.OrdinalIgnoreCase)) continue; // Windows-only LF export settings
                string path = PackPath(raw);
                if (pack.Files.TryGetValue(path, out var lower) && lower.Relative != path)
                    throw new InvalidDataException("整合包内文件名大小写冲突：" + path);
                pack.Files[path] = new PackMember { Relative = path, Entry = entry, Bytes = entry.Length };
            }
        }
    }

    private static async Task SavePackFile(string directory, PackMember member, CancellationToken token) {
        string path = Under(directory, member.Relative!);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (member.CurseFile is {} curse) {
            await using var destination = new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true);
            await CurseDownload(curse,destination,token);
            member.Payload = path;
            TransferMetrics.FileDone();
            return;
        }
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
        var timeout = TimeSpan.FromSeconds(45);
        idle.CancelAfter(timeout);
        using var slot = member.Entry == null ? new TransferMetrics.DownloadSlot():null;
        using var response = member.Entry == null
            ? await Net.GetAsync(PackSource(member.Urls[0]), HttpCompletionOption.ResponseHeadersRead, idle.Token)
            : null;
        response?.EnsureSuccessStatusCode();
        if (response?.Content.Headers.ContentLength is long length && length != member.Bytes)
            throw new InvalidDataException("整合包文件大小不符：" + member.Relative);
        await using var source = member.Entry?.Open() ?? await response!.Content.ReadAsStreamAsync(idle.Token);
        await using var output = new FileStream(Under(directory, member.Relative!), FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
        using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        using var sha512 = member.Entry == null ? IncrementalHash.CreateHash(HashAlgorithmName.SHA512) : null;
        byte[] buffer = new byte[65536];
        nuint crc = 0;
        while (true) {
            idle.CancelAfter(timeout);
            int count = await source.ReadAsync(buffer, idle.Token);
            if (count == 0) break;
            if (member.Entry == null) TransferMetrics.Download(count);
            if (output.Position + count > member.Bytes) throw new InvalidDataException("文件内容超过声明的大小：" + member.Relative);
            sha1.AppendData(buffer, 0, count);
            sha512?.AppendData(buffer, 0, count);
            if (member.Entry != null) crc = PackCrc(crc, buffer, (uint)count);
            await output.WriteAsync(buffer.AsMemory(0, count), token);
            TransferMetrics.Write(count);
        }
        string digest = "sha1:" + Convert.ToHexStringLower(sha1.GetHashAndReset());
        if (output.Position != member.Bytes || member.Entry != null && member.Entry.Crc32 != crc || sha512 != null &&
            (member.Hash != "sha512:" + Convert.ToHexStringLower(sha512.GetHashAndReset()) || member.SecondHash != digest))
            throw new InvalidDataException("整合包文件校验失败：" + member.Relative);
        member.Hash = digest;
        member.Payload = path;
        TransferMetrics.FileDone();
    }

    private static Task<object> Modpack(JObject input, CancellationToken token) => Modpack(input, token, RunInstaller);
    private static async Task<object> Modpack(JObject input, CancellationToken token, ForgeProcessor process) {
        token.ThrowIfCancellationRequested();
        string path = input.Value<string>("archive") ?? "";
        bool curse = input.Value<bool>("cursePack");
        if (!Path.IsPathFullyQualified(path) || !path.EndsWith(curse ? ".zip":".mrpack",StringComparison.OrdinalIgnoreCase))
            throw new IOException("请选择本地 .mrpack 或 CurseForge .zip 整合包。");
        string parent = Root(new JObject { ["root"] = Path.GetDirectoryName(path) });
        path = Under(parent, Path.GetFileName(path));
        if (new FileInfo(path) is not { Exists: true, Length: > 0 and <= 2_147_483_648L })
            throw new IOException("找不到整合包或文件过大。");
        if (MmcBoundedArchiveClassifier.IsMmcCandidate(path))
            throw new InvalidDataException("此文件为 MultiMC 实例，无法按此整合包格式导入。");
        await using var original = File.OpenRead(path);
        async Task<string> Fingerprint() {
            original.Position = 0;
            return Convert.ToHexStringLower(await SHA256.HashDataAsync(new TransferMetrics.Reader(original), token));
        }
        string digest = await Fingerprint();
        original.Position = 0;
        using var zip = InstanceResourcePackageRules.OpenRead(new TransferMetrics.Reader(original), leaveOpen: true);
        var pack = curse ? await ReadCursePack(input,zip,token) : await ReadModpack(zip, token);
        var entries = pack.Files.Values;
        if (input.Value<string>("action") == "preview") {
            return new {
                digest, title = pack.Name, version = pack.Version, minecraft = pack.Minecraft,
                loader = pack.Pin == null ? "原版" : $"{pack.Loader} {pack.Pin}", requiresInstaller = pack.NeedsInstaller,
                required = entries.Count(item => item.Entry == null && !item.OptionalFile),
                optional = entries.Where(item => item.OptionalFile).Select(item => item.Relative),
                overrides = entries.Count(item => item.Entry != null)
            };
        }
        if (input.Value<string>("action") != "install" || input.Value<string>("digest") != digest)
            throw new IOException("整合包已变化，请重新选择并确认。");
        if (pack.NeedsInstaller) ConfirmInstaller(input);
        string id = Name(input.Value<string>("name") ?? "");
        string root = Root(input), target = Under(root, "versions", id);
        if (Path.Exists(target)) throw new IOException("已有同名实例，请更换名称。");
        if (pack.Files.Keys.Any(file => file.Split('/')[0].Equals(id + ".jar", StringComparison.OrdinalIgnoreCase) ||
                                        file.Split('/')[0].Equals(id + ".json", StringComparison.OrdinalIgnoreCase)))
            throw new IOException("实例名称与整合包内的文件冲突，请更换名称。");
        var optional = input["optional"]?.ToObject<HashSet<string>>() ?? [];
        if (optional.Any(name => !pack.Files.TryGetValue(name, out var item) || !item.OptionalFile || item.Relative != name))
            throw new IOException("可选文件已变化，请重新确认。");

        string stage = "versions/.pcl-modpack-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(Under(root, stage));
        try {
            var profile = await InstallProfile(pack.Minecraft!, id, pack.Loader == ModLoaders.Fabric, pack.Pin, token);
            // Only a version pin comes from the archive. The official index,
            // Java choice and consent are resolved by the normal game installer.
            var options = new JObject { ["id"] = id, ["java"] = input["java"], ["acceptInstaller"] = input["acceptInstaller"] };
            var forge = await PrepareInstaller(options, profile, pack.Loader, pack.Pin, token);
            string folder = Under(root, stage);
            var chosen = entries.Where(item => !item.OptionalFile || optional.Contains(item.Relative!)).ToList();
            // A ZipArchive has one seek cursor. Extract local members serially.
            TransferMetrics.BeginBatch(chosen.Count);
            Report("解压整合包配置", 0.04);
            foreach (var item in chosen.Where(item => item.Entry != null)) await SavePackFile(folder, item, token);
            if (digest != await Fingerprint()) throw new IOException("整合包在解压时发生了变化，请重试。");
            var downloads = chosen.Where(item => item.Entry == null).ToArray();
            int count = 0;
            object gate = new();
            const int threads = 6;
            TransferMetrics.BeginBatch(downloads.Length,threads);
            await Parallel.ForEachAsync(downloads, new ParallelOptions { MaxDegreeOfParallelism = threads, CancellationToken = token },
                async (item, cancel) => {
                    await SavePackFile(folder, item, cancel);
                    lock (gate) {
                        count++;
                        Report($"下载整合包文件（{count}/{downloads.Length}）", 0.05 + 0.30 * count / downloads.Length);
                    }
                });
            progressOffset = 0.35;
            await InstallContents(root, stage, id, profile, token, forge != null);
            if (forge != null) await InstallForge(root, stage, id, profile, forge, process, token);
            if (pack.Loader != ModLoaders.None) Directory.CreateDirectory(Under(folder, "mods"));
            await WriteInstallMetadata(root, stage, id, profile, new McComponents(pack.Minecraft!, pack.Loaders), token);
            var manifest = PackRules.Manifest(pack).ToString(Newtonsoft.Json.Formatting.None);
            if (Encoding.UTF8.GetByteCount(manifest) > 16 * 1024 * 1024) throw new IOException("整合包清单过大。");
            await File.WriteAllTextAsync(Under(folder, PackRules.ManifestName), manifest, token);
            token.ThrowIfCancellationRequested();
            PublishDirectory(Under(root, stage), Under(root, "versions", id));
        } finally {
            progressOffset = 0;
            string pending = Under(root, stage);
            if (Directory.Exists(pending)) Directory.Delete(pending, true);
        }
        Report("整合包安装完成", 1);
        return new { id };
    }
}

// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private const string SkippedPrivateFiles = "已跳过账号、登录凭据、启动器设置、日志和缓存文件。";
    private static bool PrivatePackFile(string relative) {
        string lower = relative.ToLowerInvariant();
        string name = Path.GetFileName(lower);
        return lower.Split('/')[0] is "logs" or "crash-reports" or "natives" or "server-resource-packs" or
            "libraries" or "assets" or "versions" or "runtime" or "__macosx" or ".ssh" or ".gnupg" or ".aws" or ".git" ||
            name is "accounts.json" or "accounts.cfg" or "microsoft_accounts.json" or "launcher_accounts.json" or
                "launcher_profiles.json" or "launcher_profiles_microsoft_store.json" or "multimc.cfg" or "prismlauncher.cfg" or
                "usercache.json" or "usernamecache.json" or "session.lock" or ".ds_store" or ".env" or
                "accounts.dat" or "auth.json" or "secrets.json" or "tokens.json" or "token.json" or "authlib-injector.jar" ||
            name.Contains("credential") || name.Contains("password") || name.Contains("access_token") ||
            Path.GetExtension(name) is ".key" or ".pem" or ".p12" or ".keystore" or ".jks" or ".log" or ".dmp" ||
            name.StartsWith("._", StringComparison.Ordinal) || name.StartsWith("hs_err_pid", StringComparison.Ordinal) ||
            lower.StartsWith("essential/account",StringComparison.Ordinal) || lower.Contains("/.ssh/",StringComparison.Ordinal);
    }

    private sealed class OpenedPackage(FileStream source, ZipArchive zip, string digest, PackDocument pack) : IDisposable {
        internal string Digest => digest;
        internal PackDocument Pack => pack;
        internal long Size => source.Length;

        // ZipArchive and all hash reads share a single seek cursor. Never run
        // these methods concurrently with local member extraction.
        internal async Task<string> Hash(string algorithm, CancellationToken token) {
            source.Position = 0;
            var input = new TransferMetrics.Reader(source);
            byte[] bytes = algorithm switch {
                "sha512" => await SHA512.HashDataAsync(input, token),
                "sha256" => await SHA256.HashDataAsync(input, token),
                "sha1" => await SHA1.HashDataAsync(input, token),
                _ => throw new InvalidOperationException()
            };
            return Convert.ToHexStringLower(bytes);
        }
        internal async Task Verify(CancellationToken token) {
            if (await Hash("sha256", token) != digest)
                throw new IOException("整合包在读取期间发生了变化，请重新选择。");
        }
        public void Dispose() {
            try {zip.Dispose();}
            finally {source.Dispose();}
        }
    }

    private static async Task<OpenedPackage> OpenPackage(JObject input, string path, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(path) || Path.GetExtension(path).ToLowerInvariant() is not (".zip" or ".mrpack"))
            throw new IOException("请选择 .mrpack 或 .zip 整合包。");
        string parent = Root(new JObject {["root"] = Path.GetDirectoryName(path)});
        string name = Path.GetFileName(path);
        path = Under(parent, name);
        var file = ReportSource.Read(parent, name, long.MinValue, long.MaxValue, out _)
            ?? throw new IOException("不能从链接或特殊文件读取整合包。");
        ZipArchive? zip = null;
        try {
            if (file.Length is <= 0 or > MaxPackBytes) throw new IOException("整合包为空或超过 12 GiB。");
            bool mmc = MmcBoundedArchiveClassifier.IsMmcCandidate(file, 50_000, 64UL << 20, token);
            file.Position = 0;
            var reader = new TransferMetrics.Reader(file);
            string hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(reader, token));
            file.Position = 0;
            zip = InstanceResourcePackageRules.OpenRead(reader, leaveOpen:true);
            var pack = await IdentifyPackage(input, zip, path, hash, mmc, token);
            if (input.Value<bool>("cursePack") && pack.Format != "CurseForge")
                throw new InvalidDataException("下载的文件与 CurseForge 整合包格式不符。");
            if (pack.Name is not {Length:>0 and <=200} || pack.Name.Any(char.IsControl) ||
                pack.Version is not {Length:>0 and <=200} || pack.Version.Any(char.IsControl))
                throw new InvalidDataException("整合包名称或版本无效。");
            if (pack.Files.Count > 50_000) throw new InvalidDataException("整合包文件数量超过限制。");
            var directories = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            long pathBudget = 32L << 20;
            foreach (string relative in pack.Files.Keys) {
                token.ThrowIfCancellationRequested();
                if (PrivatePackFile(relative)) throw new InvalidDataException("整合包包含受保护的文件。");
                int index = relative.LastIndexOf('/');
                while (index > 0) {
                    if ((pathBudget -= index) < 0) throw new InvalidDataException("目录路径过长或嵌套过深。");
                    string directory = relative[..index];
                    if (pack.Files.ContainsKey(directory))
                        throw new InvalidDataException("文件和目录使用了相同的路径：" + relative);
                    if (!directories.TryAdd(directory,directory) && directories[directory] != directory)
                        throw new InvalidDataException("整合包目录大小写不一致：" + directory);
                    index = relative.LastIndexOf('/', index - 1);
                }
            }
            pack.Source ??= new();
            pack.Source["format"] = pack.Format;
            pack.Source["archiveSha256"] = hash;
            if (pack.OptiFine != null) pack.Source["optiFine"] = pack.OptiFine;
            return new(file, zip, hash, pack);
        } catch {
            zip?.Dispose();
            file.Dispose();
            throw;
        }
    }

    private static async Task<JObject> PackageMetadata(ZipArchiveEntry entry, CancellationToken token) {
        if (entry.Length is <= 0 or > 8 * 1024 * 1024) throw new InvalidDataException("整合包清单大小异常。");
        byte[] bytes = new byte[checked((int)entry.Length)];
        await using var source = entry.Open();
        await source.ReadExactlyAsync(bytes,token);
        if (source.ReadByte() != -1 || PackCrc(0, bytes, (uint)bytes.Length) != entry.Crc32)
            throw new InvalidDataException("整合包清单校验失败。");
        return InstallJson(new UTF8Encoding(false,true).GetString(bytes).TrimStart('\uFEFF')) as JObject
            ?? throw new InvalidDataException("整合包清单格式错误。");
    }

    // Online provenance is re-bound to the selected API revision and to the
    // actual archive bytes. Embedded claims and user-supplied URLs never count.
    private static async Task SetPackOrigin(OpenedPackage archive, JObject input, CancellationToken token) {
        if (input["project"] == null && input["revision"] == null) return;
        string project = input.Value<string>("project") ?? "", revision = input.Value<string>("revision") ?? "";
        var pack = archive.Pack;
        bool curse = IsCurse(project);
        if (curse && pack.Format == "CurseForge") {
            var selected = await CurseExact(input,project,revision,token,ResourceTypes.ModPack);
            if (selected.Size != archive.Size || await archive.Hash("sha1",token) != selected.Hash)
                throw new IOException("整合包校验失败，与 CurseForge 记录不符。");
        } else if (!curse && pack.Format == "Modrinth" && ProjectID(project) && ProjectID(revision)) {
            if (await ProjectJson($"https://api.modrinth.com/v2/version/{revision}",token) is not JObject data ||
                ParsePackRelease(project,data) is not { } selected || selected.Id != revision ||
                selected.Size != archive.Size || await archive.Hash("sha512",token) != selected.Sha512)
                throw new IOException("整合包校验失败，与 Modrinth 记录不符。");
        } else throw new IOException("整合包项目与文件格式不符。");
        pack.Source!["platform"] = curse ? "CurseForge" : "Modrinth";
        pack.Source["project"] = curse ? CurseID(project) : project;
        pack.Source["version"] = revision;
    }

    private static async Task ExtractPackFiles(OpenedPackage archive, string folder, IReadOnlyList<PackMember> chosen,
        CancellationToken token) {
        var directory = DirectoryBinding.Capture(folder);
        // A ZipArchive has one seek cursor. Extract local members serially.
        TransferMetrics.BeginBatch(chosen.Count);
        var local = chosen.Where(member => member.Entry != null).ToList();
        int done = 0;
        Report("解压整合包配置",0.01);
        foreach (var member in local) {
            directory.Verify();
            await SavePackFile(folder, member, token);
            if (++done % Math.Max(1, local.Count/100) == 0) Report("校验整合包内容", 0.01 + 0.04*done/local.Count);
        }
        await archive.Verify(token);
        var downloads = chosen.Where(item => item.Entry == null).ToArray();
        int count = 0;
        object gate = new();
        int threads = TransferParallelism(6);
        TransferMetrics.BeginBatch(downloads.Length, threads);
        await Parallel.ForEachAsync(downloads, new ParallelOptions {MaxDegreeOfParallelism = threads, CancellationToken = token},
            async (item, cancel) => {
                directory.Verify();
                await SavePackFile(folder, item, cancel);
                lock (gate) {
                    count++;
                    Report($"下载整合包文件（{count}/{downloads.Length}）", 0.05 + 0.30*count/downloads.Length);
                }
            });
        directory.Verify();
    }
}

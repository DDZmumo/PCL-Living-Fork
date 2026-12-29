// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS;
using PackRules = PCLCS.PackUpdateEngine<PCLLF.Mac.PackMember, PCLLF.Mac.PackDocument,
    PCLCS.PackUpdateChangeData<PCLLF.Mac.PackMember>,
    PCLCS.PackUpdatePlanData<PCLLF.Mac.PackDocument, PCLCS.PackUpdateChangeData<PCLLF.Mac.PackMember>>, object>;

namespace PCLLF.Mac;

internal static partial class Host {
    // All package formats enter the same LF planner and durable file transaction.
    // Download and archive handling stay with the bounded, allowlisted Mac readers.
    private static PackRules PackEngine() => new(new() {
        CreateFile = () => new(), CreatePackage = () => new(), CreatePlan = () => new(), CreateChange = () => new(),
        EnsureWithin = PackageBoundary, AtomicWrite = WritePackageLog,
        Request = (_,_,_) => throw new IOException("请在模组页核实并补全个人模组的前置。"),
        ParseVersion = (_,_) => throw new IOException("未核实的依赖不能写入实例。"),
        CreateDownload = (_,_,_) => throw new IOException("整合包文件尚未经过平台校验。"),
        Download = (_,_) => throw new IOException("整合包下载没有经过校验。")
    });

    private static void PackageBoundary(string root, string path) {
        Boundary(root, path);
        if (!File.Exists(path)) return;
        using var stream = ReportSource.Read(root, Path.GetRelativePath(root, path), long.MinValue, long.MaxValue, out _)
            ?? throw new IOException("不能处理链接或特殊文件：" + Path.GetFileName(path));
    }

    private static void WritePackageLog(string path, byte[] bytes) {
        string parent = Root(new JObject { ["root"] = Path.GetDirectoryName(path) });
        // LF's interruption scanner reads at most 16 MiB per journal. Leave
        // room for a rollback record before allowing the first mutation.
        if (bytes.Length > ((File.Exists(path) ? 16L : 14L) << 20))
            throw new IOException("本次修改的恢复记录过大，请先减少文件数量。");
        var directory = DirectoryBinding.Capture(parent);
        string temporary = Under(parent, ".pcl-transaction-" + Guid.NewGuid().ToString("N"));
        try {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                file.Write(bytes);
                file.Flush(flushToDisk:true);
            }
            directory.Verify();
            File.Move(temporary, Under(parent, Path.GetFileName(path)), overwrite:true);
        } finally {
            directory.Verify();
            File.Delete(temporary);
        }
    }

    // Recovery is deliberately narrower than a general file transaction. Its
    // on-disk journal is local, untrusted input. Refuse another instance, an
    // exchanged volume, foreign backups and forged paths to swap artifacts.
    private static void RecoverInstanceUpdates(JObject input, CancellationToken token) {
        string root = Root(input), id = Name(input.Value<string>("id") ?? "");
        string folder = Under(root, "versions", id);
        if (!Directory.Exists(folder) || !Directory.Exists(Under(folder, "PCL/PackUpdateBackups"))) return;
        var instance = DirectoryBinding.Capture(folder);
        var engine = PackEngine();
        var pending = engine.Pending(folder);
        if (pending.Count == 0) return;
        if (pending.Count != 1) throw new IOException("实例存在多份中断记录，请检查 PCL/PackUpdateBackups。");
        string file = pending.Single(), transaction = Path.GetDirectoryName(file)!;
        if (!Guid.TryParseExact(Path.GetFileName(transaction), "N", out _) ||
            InstallJson(File.ReadAllText(file)) is not JObject log ||
            log.Value<string>("gameRoot") is not string game ||
            game != folder && (!input.Value<bool>("shared") || game != root) ||
            log["files"] is not JArray entries)
            throw new IOException("中断操作的游戏目录或实例已经变化，请检查原目录。");
        HashSet<string> paths = new(StringComparer.OrdinalIgnoreCase);
        var identity = DirectoryBinding.Capture(file);
        for (int i = 0; i < entries.Count; i++) {
            token.ThrowIfCancellationRequested();
            if (entries[i] is not JObject entry || entry.Value<string>("target") is not string target ||
                !paths.Add(target.Normalize()) || !Path.IsPathFullyQualified(target) || Path.GetFullPath(target) != target)
                throw new IOException("实例恢复记录包含无效或重复路径。");
            bool inVersion = target.StartsWith(folder + "/", StringComparison.Ordinal);
            string parent = inVersion ? folder : game;
            PackageBoundary(parent, target);
            string relative = Path.GetRelativePath(parent, target);
            if (!(inVersion && IsHistoryPayload(relative,true)) && !((!inVersion || game == folder) && IsHistoryPayload(relative,false)))
                throw new IOException("恢复操作超出了实例备份范围：" + relative);
            foreach (string key in new[] {"before", "after"})
                if (entry.Value<string>(key) is string hash) PackRules.NormalizeHash(hash);
            if (entry.Value<string>("backup") is string backup) {
                if (backup != Under(transaction, i + ".bak") && backup != Under(transaction, i + ".recovered.bak"))
                    throw new IOException("实例恢复记录中的备份路径无效。");
                PackageBoundary(transaction, backup);
            }
            if (entry.Value<string>("conflictBackup") is string conflict) PackageBoundary(transaction, conflict);
            foreach (var (field, suffix) in new[] {
                ("swapped", ".pcl-swap-"), ("restoreDisplaced", ".pcl-restore-"),
                ("rollbackSwapped", ".pcl-rb-swap-"), ("rollbackRestoreDisplaced", ".pcl-rb-restore-")
            }) {
                if (entry.Value<string>(field) is not string artifact) continue;
                if (!artifact.StartsWith(target + suffix, StringComparison.Ordinal) ||
                    !Guid.TryParseExact(artifact[(target.Length + suffix.Length)..], "N", out _))
                    throw new IOException("实例恢复记录中的临时文件路径无效。");
                PackageBoundary(parent, artifact);
            }
        }
        token.ThrowIfCancellationRequested();
        instance.Verify();
        identity.Verify();
        Report("正在回退上次中断的修改", 0);
        engine.Recover(folder, game);
    }

    private static string PackageSignature(object value) => Convert.ToHexStringLower(
        SHA256.HashData(Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(value, Formatting.None))));

    // Build beside the instance, outside both the game payload and the restore
    // point. A directory exchanged during a long download must never be deleted.
    private sealed class PackageStage : IDisposable {
        private readonly DirectoryBinding identity;
        internal readonly string Relative;
        internal string Folder => identity.Path;
        internal void Verify() { boundDirectory?.Verify(); identity.Verify(); }

        internal PackageStage(string root) {
            Relative = "versions/.pcl-package-" + Guid.NewGuid().ToString("N");
            identity = DirectoryBinding.Capture(Directory.CreateDirectory(Under(root, Relative)).FullName);
        }

        public void Dispose() {
            progressOffset = 0;
            Verify();
            Directory.Delete(Folder, true);
        }
    }
}

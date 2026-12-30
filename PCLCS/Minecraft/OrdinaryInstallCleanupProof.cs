using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text;
using MeloongCore;
using PCLCS.Applications;

namespace PCLCS;

// Original LF host implementation; repository LICENCE applies.
// A live installer task can prove only its own initially absent target. Historical
// folders and other incomplete observations never acquire this narrow permission.
internal static class OrdinaryInstallCleanupProof {
    private sealed class Proof(string root, string? jsonName, bool exclusive = false) {
        internal readonly string Root = root;
        internal readonly string? JsonName = jsonName;
        internal readonly bool Exclusive = exclusive;
        internal readonly byte[] Marker = Encoding.UTF8.GetBytes("PCLLF.OrdinaryInstall/v1\n" + Guid.NewGuid().ToString("N") + "\n" + root);
        internal DirectoryBinding? Directory;
        internal DirectoryBinding? Parent;
    }
    private static readonly ConditionalWeakTable<object, Proof> proofs = new();
    internal static void Register(object task, string folder, string instanceName) {
        string root = MmcCanonicalPaths.ForTrustedRoot(folder);
        string leaf = Path.GetFileName(root);
        bool sameName = string.Equals(instanceName, leaf, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        if (MmcInstancePaths.Attributes(root) is null) proofs.Add(task, new(root, sameName ? leaf + ".json" : null));
    }
    internal static void RegisterExclusive(object task, string folder, string instanceName) {
        string root = MmcCanonicalPaths.ForTrustedRoot(folder);
        string leaf = Path.GetFileName(root);
        MmcInstancePaths.ValidateSegments(instanceName);
        if (!string.Equals(instanceName, leaf, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new IOException("实例名称与安装目标目录不一致。");
        // Record the claim even before it succeeds so a losing task cannot use legacy cleanup.
        string parent = Path.GetDirectoryName(root) ?? throw new IOException("缺少安装父目录。");
        while (!Directory.Exists(parent))
            parent = Path.GetDirectoryName(parent) ?? throw new IOException("缺少安装父目录。");
        proofs.Add(task, new(root, leaf + ".json", exclusive: true) { Parent = DirectoryBinding.Capture(parent) });
    }
    internal static bool HasExclusiveClaim(IEnumerable<object> tasks) =>
        tasks.Any(task => proofs.TryGetValue(task, out var proof) && proof.Exclusive);

    internal static void AssertOwned(object task) {
        if (!proofs.TryGetValue(task, out var proof) || !proof.Exclusive || proof.Directory is null || !Matches(proof))
            throw new IOException("本次安装已失去目标目录的所有权。");
    }

    internal static void WriteMarker(object task, string folder) {
        const string original = "用于临时地在 PCL 的版本列表中屏蔽此版本。";
        if (!proofs.TryGetValue(task, out var proof) || proof.JsonName is null) { FileUtils.Write(Path.Combine(folder, ".pclignore"), original); return; }
        lock (proof) {
            if (proof.Exclusive) {
                if (proof.Directory is not null) { AssertOwned(task); return; }
                proof.Parent!.Validate();
                if (!string.Equals(MmcCanonicalPaths.ForTrustedRoot(folder), proof.Root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
                    || MmcInstancePaths.Attributes(proof.Root) is not null)
                    throw new IOException("安装目标目录已被占用。");
                string parent = Path.GetDirectoryName(proof.Root)!;
                Directory.CreateDirectory(parent);
                MmcInstancePaths.EnsureNoLinks(parent);
                MmcOwnedImportReservation.CreateExclusiveDirectory(OperatingSystem.IsWindows() ? PathUtils.ForApi(proof.Root) : proof.Root);
                var directoryIdentity = DirectoryBinding.Capture(proof.Root);
                MmcDurableFiles.WriteNew(Path.Combine(proof.Root, ".pclignore"), proof.Marker);
                proof.Directory = directoryIdentity;
                return;
            }
            Directory.CreateDirectory(folder);
            string marker = Path.Combine(folder, ".pclignore");
            if (proof.Directory is not null) {
                if (!Matches(proof)) throw new IOException("本次普通安装的目录或标识已变化，已保留现场。");
                return;
            }
            if (File.Exists(marker)) return; // An existing marker never becomes this task's nonce.
            var identity = DirectoryBinding.Capture(proof.Root);
            MmcDurableFiles.WriteNew(marker, proof.Marker);
            proof.Directory = identity;
        }
    }
    internal static bool TryAuthorize(IEnumerable<object> tasks, string folder, out bool hasProof, out string? refusal) {
        hasProof = false; refusal = null;
        try {
            string? root = null;
            foreach (object task in tasks) {
                if (!proofs.TryGetValue(task, out var proof)) continue;
                hasProof = true;
                root ??= MmcCanonicalPaths.ForTrustedRoot(folder);
                if (!string.Equals(root, proof.Root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) continue;
                if (proof.Directory is null || proof.JsonName is null) throw new IOException("本次普通安装尚未取得同名 JSON、目录身份和 nonce 证明，已保留现场。");
                if (!Matches(proof))
                    throw new IOException("普通安装的目标目录身份或 nonce 标识已变化。");
                if (Directory.Exists(Path.Combine(proof.Root, "saves")) || Directory.Exists(Path.Combine(proof.Root, "versions")))
                    throw new IOException("安装目录含有玩家存档或版本目录，已保留。");
                var snapshot = MmcManagementProbe.Capture(proof.Root);
                if (!snapshot.ObservationComplete || snapshot.HasSourceRecords || snapshot.HasPendingTransaction || snapshot.Definition.Exists || snapshot.Definition.Error is not null ||
                    snapshot.ConfigHint.Exists || snapshot.ConfigHint.Error is not null || snapshot.VersionHint.Exists)
                    throw new IOException("安装目录存在 MMC 证据或其它未确认的观察，不能按普通安装清理。");
                if (snapshot.VersionHint.Error is not null) {
                    string json = Path.Combine(proof.Root, proof.JsonName); MmcInstancePaths.EnsureNoLinks(json);
                    using var input = new FileStream(json, FileMode.Open, FileAccess.Read, FileShare.Read);
                    if (input.Length != 0) throw new IOException("未完成的版本 JSON 不是本次安装的空下载目标。");
                    // Only this live task's known empty JSON is treated as absent here.
                    // The global probe and every other management capability remain strict.
                    snapshot = snapshot with { VersionHint = MmcManagementDocument.Missing };
                }
                if (!MmcManagementReader.Evaluate(snapshot).CanUseLegacyBackend) throw new IOException("普通安装清理仍有未确认的管理状态。");
                return true;
            }
            if (hasProof) refusal = "当前安装任务没有绑定此清理目标，已保留现场。";
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or Win32Exception or PlatformNotSupportedException) { refusal = error.Message; }
        return false;
    }
    private static bool Matches(Proof proof) {
        string marker = Path.Combine(proof.Root, ".pclignore"); MmcInstancePaths.EnsureNoLinks(marker);
        proof.Parent?.Validate();
        proof.Directory!.Validate(proof.Root);
        using var input = new FileStream(marker, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length != proof.Marker.Length) return false;
        byte[] bytes = new byte[proof.Marker.Length]; int offset = 0;
        while (offset < bytes.Length) { int count = input.Read(bytes, offset, bytes.Length - offset); if (count == 0) return false; offset += count; }
        return input.ReadByte() == -1 && bytes.AsSpan().SequenceEqual(proof.Marker);
    }
}

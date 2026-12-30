// Extracted from LF ModpackInstallEngine.cs and 58ee3737. Repository LICENCE applies.
using System.IO.Compression;
using System.Security.Cryptography;
using PCLCS.Applications;

namespace PCLCS;

internal static class PackArchiveExtraction {
    // The receipt is built from the bytes read out of the archive. A directory
    // swap, a new file or a changed payload after review must invalidate it.
    internal sealed class Receipt(string root) {
        private readonly DirectoryBinding owner = DirectoryBinding.Capture(root);
        private readonly Dictionary<string, string?> expected = new(StringComparer.OrdinalIgnoreCase);
        internal void Add(string name, string? digest) {
            name = name.Normalize();
            expected[name] = digest;
            for (int slash = name.LastIndexOf('/'); slash > 0; slash = name.LastIndexOf('/', slash - 1))
                if (!expected.TryAdd(name[..slash], null)) break;
        }
        internal void Validate(CancellationToken token) {
            owner.Validate();
            var remaining = new Dictionary<string, string?>(expected, expected.Comparer);
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.TryPop(out var folder)) {
                MmcInstancePaths.EnsureNoLinks(folder);
                foreach (var path in Directory.EnumerateFileSystemEntries(folder)) {
                    token.ThrowIfCancellationRequested();
                    MmcInstancePaths.EnsureNoLinks(path);
                    string relative = Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/').Normalize();
                    if (!remaining.Remove(relative, out string? expectedHash) || Directory.Exists(path) != (expectedHash is null))
                        throw new IOException("安装包的暂存内容已变化。");
                    if (expectedHash is null) pending.Push(path);
                    else {
                        using var input = File.OpenRead(path);
                        if (Convert.ToHexString(SHA256.HashDataAsync(input, token).AsTask().GetAwaiter().GetResult()) != expectedHash)
                            throw new IOException("安装包的暂存文件未通过复核。");
                    }
                }
            }
            owner.Validate();
            if (remaining.Count != 0) throw new IOException("安装包的暂存文件不完整。");
        }
    }

    // Never delete a caller's chosen destination. Both shells and the portable
    // installer unpack into a new or still-empty directory.
    internal static Receipt? Unpack(ZipArchive archive, string folder, CancellationToken token, ProgressProvider? progress = null,
        bool instance = false) {
        token.ThrowIfCancellationRequested();
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        MmcInstancePaths.EnsureNoLinks(root);
        Directory.CreateDirectory(root);
        MmcInstancePaths.EnsureNoLinks(root);
        if (Directory.EnumerateFileSystemEntries(root).Any()) throw new IOException("请使用空目录解压整合包。");
        var owner = DirectoryBinding.Capture(root);
        var receipt = instance ? new Receipt(root) : null;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (archive.Entries.Count > 500_000) throw new InvalidDataException("整合包文件条目过多。");
        long remaining = 32L * 1024 * 1024 * 1024;
        var buffer = new byte[81920];
        int count = 0;
        foreach (ZipArchiveEntry entry in archive.Entries) {
            token.ThrowIfCancellationRequested();
            string name = InstanceCloneExportIsolationRules.NormalizeRelative(entry.FullName).Replace('\\', '/');
            int kind = (entry.ExternalAttributes >> 16) & 0xF000;
            if (kind is not (0 or 0x4000 or 0x8000) || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("整合包包含无效路径或链接。");
            if (entry.Length < 0 || entry.Length > remaining) throw new InvalidDataException("整合包展开后超出限制。");
            remaining -= entry.Length;
            bool directory = entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\');
            if (!seen.Add(name.Normalize()) || instance && name.Split('/')[0].Equals(".pclignore", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("整合包包含重复文件或未完成标记。");
            if (directory && entry.Length != 0 || name.Count(c => c == '/') >= 128)
                throw new InvalidDataException("整合包包含无效的目录条目。");
            try { MmcInstancePaths.ValidateSegments(name); }
            catch (IOException error) { throw new InvalidDataException("整合包包含无效的文件名。", error); }
            string path = Path.Combine(root, name);
            owner.Validate();
            MmcInstancePaths.EnsureNoLinks(path);
            if (directory) {
                Directory.CreateDirectory(path);
                receipt?.Add(name, null);
            } else {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                MmcInstancePaths.EnsureNoLinks(path);
                using var source = entry.Open();
                using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                using var digest = instance ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
                uint crc = uint.MaxValue;
                int read;
                while ((read = source.Read(buffer)) != 0) {
                    token.ThrowIfCancellationRequested();
                    if (output.Position > entry.Length - read) throw new InvalidDataException("解压文件超过声明长度。");
                    crc = MmcArtifactIo.AppendCrc32(crc, buffer.AsSpan(0, read));
                    digest?.AppendData(buffer, 0, read);
                    output.Write(buffer, 0, read);
                }
                if (output.Length != entry.Length || ~crc != entry.Crc32) throw new InvalidDataException("解压后的文件与整合包记录不一致。");
                receipt?.Add(name, Convert.ToHexString(digest!.GetHashAndReset()));
            }
            progress?.Set((double)++count / archive.Entries.Count);
        }
        token.ThrowIfCancellationRequested();
        owner.Validate();
        progress?.Finish();
        return receipt;
    }
}

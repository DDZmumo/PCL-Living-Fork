// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using MeloongCore;

namespace PCL;

/// <summary>Reuses a local artifact only when its content digest and length match the provider's expected values.</summary>
internal static class LocalResourceReuseService
{
    internal sealed record ReuseRecord(DateTime TimeUtc, string Operation, string Source, string Destination, string Hash, long Bytes);
    private static readonly object RecordsGate = new();
    private static readonly List<ReuseRecord> Records = new();
    internal static event Action? Changed;
    internal static IReadOnlyList<ReuseRecord> CurrentReuseList { get { lock (RecordsGate) return Records.ToArray(); } }
    internal static void ClearReuseList() { lock (RecordsGate) Records.Clear(); Changed?.Invoke(); }
    internal static bool Enabled => Settings.Get<bool>("ToolLocalResourceReuse");

    internal static bool TryReuse(string destination, string? expectedHash, long expectedSize, out string sourcePath, out string reason, string operation = "资源下载")
    {
        sourcePath = ""; reason = "";
        if (!Enabled) { reason = "本地资源复用已关闭"; return false; }
        string expected = (expectedHash ?? "").Trim();
        HashAlgorithmName? algorithm = expected.Length switch { 32 => HashAlgorithmName.MD5, 40 => HashAlgorithmName.SHA1, 64 => HashAlgorithmName.SHA256, 128 => HashAlgorithmName.SHA512, _ => null };
        if (algorithm is null || expected.Any(character => !Uri.IsHexDigit(character))) { reason = "提供方没有可用的加密哈希，拒绝仅按文件名或大小复用"; return false; }
        string target = Path.GetFullPath(destination);
        try
        {
            if (File.Exists(target) && Verified(target, expected, expectedSize, algorithm.Value)) { sourcePath = target; reason = "目标位置已有校验一致的文件"; Record(operation, target, target, expected, expectedSize); return true; }
            foreach (string candidate in Candidates(target, expectedSize).OrderByDescending(path => CommonRootScore(path, target)))
            {
                if (PathUtils.IsSame(candidate, target) || !Verified(candidate, expected, expectedSize, algorithm.Value)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                string staged = target + ".reuse-" + Guid.NewGuid().ToString("N")[..8];
                try
                {
                    File.Copy(candidate, staged, overwrite: false);
                    if (!Verified(staged, expected, expectedSize, algorithm.Value)) throw new IOException("本地复用副本二次校验失败。");
                    File.Move(staged, target, overwrite: true);
                }
                finally { try { if (File.Exists(staged)) File.Delete(staged); } catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { } }
                sourcePath = candidate;
                Record(operation, candidate, target, expected, expectedSize);
                Logger.Info($"本地资源复用：{candidate} → {target}，内容哈希 {algorithm.Value.Name}:{expected.ToLowerInvariant()} 校验一致，已跳过网络下载。");
                return true;
            }
            reason = "本地没有内容和哈希都一致的副本"; return false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
        { Logger.Warn(error, "本地资源复用失败，将回退网络下载"); reason = error.Message; return false; }
    }

    private static void Record(string operation, string source, string destination, string hash, long expectedSize)
    {
        var record = new ReuseRecord(DateTime.UtcNow, string.IsNullOrWhiteSpace(operation) ? "资源操作" : operation, source, destination, hash.ToLowerInvariant(), expectedSize);
        lock (RecordsGate) Records.Add(record);
        Logger.Info($"本地复用清单：[{record.Operation}] {record.Source} → {record.Destination}，{record.Hash}，{record.Bytes} 字节");
        try { Changed?.Invoke(); } catch (Exception error) { Logger.Warn(error, "通知本地复用清单变化失败"); }
    }

    internal static bool Matches(string path, string expectedHash, long expectedSize = -1)
    {
        HashAlgorithmName? algorithm = expectedHash.Length switch { 32 => HashAlgorithmName.MD5, 40 => HashAlgorithmName.SHA1, 64 => HashAlgorithmName.SHA256, 128 => HashAlgorithmName.SHA512, _ => null };
        return algorithm.HasValue && Verified(path, expectedHash, expectedSize, algorithm.Value);
    }

    private static bool Verified(string path, string expected, long expectedSize, HashAlgorithmName algorithm)
    {
        FileInfo info = new(path); if (!info.Exists || expectedSize >= 0 && info.Length != expectedSize) return false;
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan);
        byte[] actual = HashData(algorithm, stream); return Convert.ToHexString(actual).Equals(expected, StringComparison.OrdinalIgnoreCase);
    }

    private static byte[] HashData(HashAlgorithmName name, Stream stream)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(name);
        byte[] buffer = new byte[1024 * 1024]; int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0) hash.AppendData(buffer, 0, read);
        return hash.GetHashAndReset();
    }

    private static IEnumerable<string> Candidates(string destination, long expectedSize)
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (ModMinecraft.McInstance instance in ModMinecraft.McInstanceList.Values.SelectMany(list => list ?? new List<ModMinecraft.McInstance>()))
            {
                if (instance is null) continue;
                foreach (string relative in new[] { "mods", "resourcepacks", "shaderpacks", "datapacks" }) roots.Add(Path.Combine(instance.PathIndie, relative));
            }
            foreach (ModMinecraft.McFolder folder in ModMinecraft.McFolderList ?? new List<ModMinecraft.McFolder>())
            {
                if (string.IsNullOrWhiteSpace(folder.Location)) continue;
                foreach (string relative in new[] { "mods", "resourcepacks", "shaderpacks" }) roots.Add(Path.Combine(folder.Location, relative));
            }
            roots.Add(ModDownloadInstaller.DownloadCache());
            roots.Add(Path.Combine(Paths.Base, "PCL", "Advanced", "ReuseCache"));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException) { Logger.Warn(error, "枚举本地资源复用目录失败"); }
        foreach (string root in roots.Where(Directory.Exists))
        {
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories); } catch { continue; }
            foreach (string file in files)
            {
                FileInfo info; try { info = new FileInfo(file); } catch { continue; }
                if (info.Exists && (expectedSize < 0 || info.Length == expectedSize) && info.Length > 0 &&
                    Path.GetExtension(file).Equals(Path.GetExtension(destination), StringComparison.OrdinalIgnoreCase)) yield return file;
            }
        }
    }

    private static int CommonRootScore(string candidate, string target)
    {
        string a = Path.GetDirectoryName(candidate) ?? "", b = Path.GetDirectoryName(target) ?? ""; int score = 0;
        while (a.Length > 0 && b.Length > 0 && string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) { score++; a = Path.GetDirectoryName(a) ?? ""; b = Path.GetDirectoryName(b) ?? ""; }
        return score;
    }
}

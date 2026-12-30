// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using System.Security.Cryptography;

namespace PCLCS;

/// <summary>One read-only inspection of enabled JARs. Start a fresh inspection when committing the chosen dependencies.</summary>
public sealed class InstalledModHashes(string folder) {
    private readonly Dictionary<int, HashSet<string>> hashes = new();

    public static (string Minecraft, ModLoaders Loader) Environment(ResourceVersionModelData version,
        string? minecraft = null, IEnumerable<string>? available = null) {
        if (available == null) {
            var versions = (version.ExactGameVersions ?? version.GameVersions).Distinct().ToArray();
            return (versions.Length == 1 ? versions[0] : "", version.ModLoaders);
        }
        ModLoaders loaders = ModLoaders.None;
        foreach (string name in available) loaders |= name switch {
            "fabricloader" => ModLoaders.Fabric, "forge" => ModLoaders.Forge, "neoforge" => ModLoaders.NeoForge, _ => ModLoaders.None
        };
        return (minecraft ?? "", version.ModLoaders & loaders);
    }

    public bool Contains(ResourceVersionModelData version, CancellationToken token) => Contains(version.Hash, token);
    public bool Contains(string? expected, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(expected) || expected.Length is not (32 or 40 or 64 or 128) || !Directory.Exists(folder)) return false;
        if (!hashes.TryGetValue(expected.Length, out var values)) {
            values = new(StringComparer.OrdinalIgnoreCase);
            MmcInstancePaths.EnsureNoLinks(folder);
            int count = 0;
            foreach (string path in Directory.EnumerateFiles(folder)) {
                token.ThrowIfCancellationRequested();
                if (!path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) continue;
                if (++count > 8192) throw new IOException("模组数量超过自动前置检查上限。");
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) continue;
                using var stream = File.OpenRead(path);
                values.Add(Hash(stream, expected.Length, token));
            }
            hashes.Add(expected.Length, values);
        }
        return values.Contains(expected);
    }

    public static bool Matches(string path, string? expected, CancellationToken token) {
        if (string.IsNullOrWhiteSpace(expected)) return false;
        using var input = File.OpenRead(path);
        return Matches(input, expected, token);
    }

    internal static bool Matches(Stream source, string expected, CancellationToken token) =>
        expected.Length is 32 or 40 or 64 or 128 && Hash(source, expected.Length, token).Equals(expected, StringComparison.OrdinalIgnoreCase);

    private static string Hash(Stream source, int length, CancellationToken token) {
        using var digest = IncrementalHash.CreateHash(length switch { 32 => HashAlgorithmName.MD5, 40 => HashAlgorithmName.SHA1,
            64 => HashAlgorithmName.SHA256, 128 => HashAlgorithmName.SHA512, _ => throw new IOException("未识别的模组校验值。") });
        byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(65536);
        try {
            while (true) {
                token.ThrowIfCancellationRequested();
                int count = source.Read(buffer);
                if (count == 0) break;
                digest.AppendData(buffer, 0, count);
            }
            return Convert.ToHexString(digest.GetHashAndReset());
        } finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }
}

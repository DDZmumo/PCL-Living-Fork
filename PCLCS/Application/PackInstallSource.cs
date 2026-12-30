// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using System.Security.Cryptography;

namespace PCLCS.Applications;

/// <summary>Bind the ordinary pack selected during classification to every later extraction and origin record.</summary>
internal sealed class PackInstallSource {
    private readonly DirectoryBinding directory;
    private readonly LocalResourceFileIdentity initial;
    private readonly string? digest;
    internal string Path { get; }

    internal PackInstallSource(string file) {
        Path = System.IO.Path.GetFullPath(file);
        directory = DirectoryBinding.Capture(System.IO.Path.GetDirectoryName(Path)!);
        initial = Read();
        if (!initial.CanCache) digest = Hash();
    }

    private LocalResourceFileIdentity Read() {
        string file = System.IO.Path.Combine(directory.PhysicalPath, System.IO.Path.GetFileName(Path));
        MmcInstancePaths.EnsureNoLinks(file);
        return LocalResourceFileIdentity.Read(new FileInfo(file));
    }
    private string Hash() {
        using var input = File.OpenRead(Path);
        return Convert.ToHexString(SHA256.HashData(input));
    }

    internal void Validate() {
        directory.Validate();
        var current = Read();
        if (initial.Length != current.Length || initial.WrittenUtc != current.WrittenUtc || initial.CreatedUtc != current.CreatedUtc ||
            (initial.CanCache ? current != initial : digest != Hash()))
            throw new IOException("整合包文件在确认后发生变化，请重新选择。");
    }
}

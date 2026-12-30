// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using PCLCS.Platform;

namespace PCLCS.Applications;

/// <summary>A binding belongs to one request. A new path with the old spelling is not the old directory.</summary>
public sealed class DirectoryBinding {
    private readonly DirectoryIdentity identity;
    internal DirectoryIdentity Identity => identity;
    public string LogicalPath { get; }
    public string PhysicalPath { get; }
    private DirectoryBinding(string path) {
        LogicalPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        PhysicalPath = Resolve(LogicalPath);
        identity = DirectoryIdentity.Read(PhysicalPath);
    }

    public static DirectoryBinding Capture(string path) {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return new(path);
    }

    public void Validate() => Validate(LogicalPath);
    public void Validate(string path) {
        var current = Resolve(path);
        if (!string.Equals(current, PhysicalPath, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) ||
            identity != DirectoryIdentity.Read(current))
            throw new IOException("工作目录的身份已变化，操作已停止。请重新选择目录。");
    }

    // Existing root aliases are supported. An operation must still validate its
    // descendants independently (e.g. MmcInstancePaths.EnsureNoLinks).
    internal static string Resolve(string path) {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (OperatingSystem.IsWindows()) return MmcCanonicalPaths.ForTrustedRoot(path);
        string result = Path.GetPathRoot(path)!;
        foreach (string part in path[result.Length..].Split('/', StringSplitOptions.RemoveEmptyEntries)) {
            result = Path.Combine(result, part);
            var info = new DirectoryInfo(result);
            if (info.LinkTarget is not null)
                result = info.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? throw new IOException("无法解析目录链接。");
        }
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(result));
    }
}

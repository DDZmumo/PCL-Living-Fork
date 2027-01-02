// SPDX-License-Identifier: MPL-2.0
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace PCLCS;

// Both the management list and dependency inspection need disabled archives.
// Whether a declaration can actually run remains a loader-specific decision.
internal static class ModFileDiscovery {
    internal static string? LegacyForgeVersion(McVersion? version) =>
        version is { Reliable: true } && (version.ModLoaders & ModLoaders.Forge) != 0 ? version.VanillaName : null;

    internal static bool IsModFile(string name) {
        var extension = Path.GetExtension(ModFileNames.EnabledPath(name).AsSpan());
        return extension.Equals(".jar", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".zip", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".litemod", StringComparison.OrdinalIgnoreCase);
    }

    // Match a single literal child, including two-part names such as 1.12.
    internal static bool IsLegacyVersion(string? name) =>
        name is not null && Regex.IsMatch(name, @"\A1\.(?:[0-9]|1[0-2])(?:\.[0-9]+)?\z");

    internal sealed record Folder(string Path, bool Exists, bool IsLink) {
        internal List<FileInfo> Files { get; } = [];
        internal List<string> LinkedFiles { get; } = [];
    }

    internal static IEnumerable<Folder> Enumerate(string root, string? legacyForgeVersion, Action checkCanceled,
        Action<Exception>? onError = null) {
        var folder = ReadFolder(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), checkCanceled, onError);
        if (folder is null) yield break;
        yield return folder;
        // Never probe the version directory through a linked root.
        if (!folder.Exists || folder.IsLink || !IsLegacyVersion(legacyForgeVersion)) yield break;
        var version = ReadFolder(Path.Combine(folder.Path, legacyForgeVersion!), checkCanceled, onError);
        if (version is not null) yield return version;
    }

    private static Folder? ReadFolder(string path, Action checkCanceled, Action<Exception>? onError) {
        checkCanceled();
        try {
            var directory = new DirectoryInfo(path);
            var folder = new Folder(path, directory.Exists,
                directory.Exists && (directory.Attributes & FileAttributes.ReparsePoint) != 0);
            if (!folder.Exists || folder.IsLink) return folder;
            // Check every entry, even a non-mod or a subdirectory. FileInfo
            // carries the Windows directory record used by the index.
            foreach (var item in directory.EnumerateFileSystemInfos()) {
                checkCanceled();
                if (item is not FileInfo file || !IsModFile(file.Name)) continue;
                if ((file.Attributes & FileAttributes.ReparsePoint) != 0) folder.LinkedFiles.Add(file.Name);
                else folder.Files.Add(file);
            }
            checkCanceled();
            folder.Files.Sort(static (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
            folder.LinkedFiles.Sort(StringComparer.OrdinalIgnoreCase);
            return folder;
        } catch (Exception error) when (onError is not null && error is IOException or UnauthorizedAccessException) {
            onError(error);
            return null;
        }
    }
}

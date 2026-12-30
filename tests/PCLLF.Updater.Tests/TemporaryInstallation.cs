// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using PCLCS;
using PCLCS.Applications;

namespace PCLLF.Updater.Tests;

/// <summary>Only named fixture files in the newly created temp directory may be changed or removed.</summary>
internal sealed class TemporaryInstallation : IDisposable {
    private readonly DirectoryBinding root;
    internal string Root => root.PhysicalPath;
    private string Data => LauncherRuntimePaths.DataFolder(Root);
    private string Updates => LauncherRuntimePaths.UpdateFolder(Root);
    internal string Staged => Path.Combine(Updates, "PCL-Living-Fork-dev_edition.exe");
    internal string Target => Path.Combine(Root, "Renamed LF target.exe");
    internal string Foreign => Path.Combine(Root, "foreign.exe");
    internal string Config => Target + ".config";

    internal TemporaryInstallation() {
        string prefix = "pcllf-updater-" + Guid.NewGuid().ToString("N") + "-";
        var parent = DirectoryBinding.Capture(Path.GetTempPath());
        var directory = Directory.CreateTempSubdirectory(prefix);
        root = DirectoryBinding.Capture(directory.FullName);
        parent.Validate(Path.GetDirectoryName(Root)!);
        if (!Path.GetFileName(Root).StartsWith(prefix, StringComparison.Ordinal) || Directory.EnumerateFileSystemEntries(Root).Any())
            throw new IOException("Refusing an unknown temporary directory.");
    }

    internal void CheckStage(string path) {
        root.Validate();
        if (!Path.IsPathFullyQualified(path) || Path.GetDirectoryName(Path.GetFullPath(path)) != Updates)
            throw new IOException("Update transfer escaped its fixture.");
        CheckDirectory(Data);
        CheckDirectory(Updates);
        if (new FileInfo(path).LinkTarget is not null) throw new IOException("Unexpected staged file link.");
    }

    public void Dispose() {
        root.Validate();
        CheckDirectory(Data);
        CheckDirectory(Updates);
        // Fail on extra files, including stale partial downloads or replacement backups.
        if (Directory.Exists(Updates)) {
            File.Delete(Staged);
            Directory.Delete(Updates, recursive: false);
        }
        if (Directory.Exists(Data)) Directory.Delete(Data, recursive: false);
        foreach (var path in new[] { Target, Foreign, Config }) File.Delete(path);
        Directory.Delete(Root, recursive: false);
    }

    private static void CheckDirectory(string path) {
        var directory = new DirectoryInfo(path);
        if (directory.LinkTarget is not null || directory.Exists && directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Unexpected update directory link.");
    }
}

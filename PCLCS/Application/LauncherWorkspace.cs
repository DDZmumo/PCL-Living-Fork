// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using Microsoft.Win32.SafeHandles;

namespace PCLCS.Applications;

/// <summary>Explicit, isolated developer workspace. The scan command never adopts an existing game root for writing.</summary>
public sealed class LauncherWorkspace {
    private const string Marker = ".pcllf-headless";
    private readonly DirectoryBinding root;
    private readonly string marker;
    internal string MarkerId => marker;
    public string Root => root.PhysicalPath;
    private LauncherWorkspace(string path, string marker) {
        root = DirectoryBinding.Capture(path);
        this.marker = marker;
    }

    public static LauncherWorkspace Create(string path) {
        string full = Path.GetFullPath(path);
        MmcInstancePaths.EnsureNoLinks(full);
        Directory.CreateDirectory(full);
        MmcInstancePaths.EnsureNoLinks(full);
        if (Directory.EnumerateFileSystemEntries(full).Any()) throw new IOException("验证工作区必须为空。");
        string marker = Guid.NewGuid().ToString("N");
        using (var writer = new StreamWriter(new FileStream(Path.Combine(full, Marker), FileMode.CreateNew,
            FileAccess.Write, FileShare.None))) writer.Write(marker);
        return Open(full);
    }

    public static LauncherWorkspace Open(string path) {
        var full = Path.GetFullPath(path);
        return new(full, ReadMarker(full));
    }

    private static string ReadMarker(string path) {
        var file = Path.Combine(path, Marker);
        MmcInstancePaths.EnsureNoLinks(file);
        if (new FileInfo(file).Length != 32) throw new InvalidDataException("无效的工作区。");
        string value = File.ReadAllText(file);
        if (!Guid.TryParseExact(value, "N", out _)) throw new InvalidDataException("无效的工作区标记。");
        return value;
    }

    public void Validate() {
        root.Validate();
        if (ReadMarker(Root) != marker) throw new IOException("工作区已变化。");
    }

    public string Resolve(params string[] components) {
        Validate();
        string path = Root;
        foreach (string value in components) {
            if (string.IsNullOrWhiteSpace(value) || value is "." or ".." || value.IndexOfAny(['/', '\\', ':', '\0']) >= 0 ||
                value.EndsWith('.') || value.EndsWith(' ') || value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new InvalidDataException("工作区路径无效。");
            path = Path.Combine(path, value);
        }
        Check(path);
        return path;
    }

    internal void Check(string fullPath) {
        string relative = Path.GetRelativePath(Root, Path.GetFullPath(fullPath));
        if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new IOException("文件超出了工作区。");
        MmcInstancePaths.EnsureNoLinks(fullPath);
    }

    // Callers retain their own path/ownership checks. Opening a FIFO by name on
    // Unix can block forever, before a cancellation token can even be observed.
    internal static FileStream OpenRegularFile(string path) => OpenRegularFile(path, lockArchive: false);

    internal static FileStream OpenRegularFile(string path, bool lockArchive) {
        bool linux = OperatingSystem.IsLinux();
        if (!linux && !OperatingSystem.IsMacOS()) return File.OpenRead(path);
        SafeFileHandle handle;
        if (lockArchive) {
            // An externally selected archive can live under a system alias such as
            // /tmp on macOS. Resolve its parent, then open the leaf without following
            // links and with a nonblocking lock so an occupied archive still fails.
            string folder = DirectoryBinding.Resolve(Path.GetDirectoryName(path) ?? throw new IOException("安装包路径无效。"));
            using var parent = linux ? LinuxHandleDeletion.Open(folder) : MacHandleDeletion.DirectoryHandle(folder);
            if (parent.IsInvalid) throw new IOException("无法打开安装包所在目录。");
            string leaf = Path.GetFileName(path);
            handle = linux ? LinuxHandleDeletion.Child(parent, leaf, false) : MacHandleDeletion.ChildHandle(parent, leaf, false);
        } else {
            handle = linux ? LinuxHandleDeletion.Open(path) : MacHandleDeletion.ReadHandle(path);
        }
        try {
            if (handle.IsInvalid) throw new IOException("无法安全打开文件。");
            ushort mode = linux ? LinuxHandleDeletion.Inspect(handle).Mode : MacHandleDeletion.Inspect(handle).Mode;
            if ((mode & 0xf000) != 0x8000) throw new IOException("不能读取非常规文件。");
            return new FileStream(handle, FileAccess.Read);
        } catch {
            handle.Dispose();
            throw;
        }
    }
}

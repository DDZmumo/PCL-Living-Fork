// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using PCLCS.Applications;

namespace PCLCS.Network;

/// <summary>One download destination. Retries write new private siblings; only verified bytes reach the requested path.</summary>
internal sealed class DownloadPublication {
    private readonly record struct Stamp(long Size, DateTime Written, DateTime Created, long? Changed);
    private readonly DirectoryBinding parent;
    private readonly Stamp? before;
    internal string Target { get; }

    internal DownloadPublication(string path, DirectoryBinding? directory = null) {
        string full = Path.GetFullPath(path);
        string folder = Path.GetDirectoryName(full) ?? throw new IOException("下载目标缺少父目录。");
        parent = directory ?? DirectoryBinding.Capture(Directory.CreateDirectory(folder).FullName);
        string name = Path.GetFileName(full);
        MmcInstancePaths.ValidateSegments(name);
        Target = Path.Combine(parent.PhysicalPath, name);
        before = Observe();
    }

    private Stamp? Observe() {
        if (MmcInstancePaths.Attributes(Target) is not { } attributes) return null;
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException("下载目标被文件夹或链接占用。");
        var info = new FileInfo(Target);
        return new(info.Length, info.LastWriteTimeUtc, info.CreationTimeUtc, ModArchiveChangeStamp.Read(Target));
    }

    internal void Validate() {
        parent.Validate();
        if (Observe() != before) throw new IOException("下载期间目标文件已变化，已保留原文件。");
    }

    internal Pending Stage(Action<FileStream> write) {
        Validate();
        var pending = new Pending(this);
        try {
            using (var stream = new FileStream(pending.Path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                pending.Owned = true;
                write(stream);
                stream.Flush();
            }
            return pending;
        } catch {
            pending.Dispose();
            throw;
        }
    }

    internal sealed class Pending(DownloadPublication destination) : IDisposable {
        internal string Path { get; } = System.IO.Path.Combine(destination.parent.PhysicalPath,
            ".pcl-download-" + Guid.NewGuid().ToString("N") + ".tmp");
        internal bool Owned;

        internal void Publish() {
            if (!Owned) throw new InvalidOperationException("下载暂存文件已经发布或释放。");
            destination.Validate();
            MmcInstancePaths.EnsureNoLinks(Path);
            if (destination.before is null) File.Move(Path, destination.Target);
            else File.Replace(Path, destination.Target, null, true);
            Owned = false;
        }

        public void Dispose() {
            if (!Owned) return;
            Owned = false;
            try {
                destination.parent.Validate();
                MmcInstancePaths.EnsureNoLinks(Path);
                File.Delete(Path);
            } catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
                Logger.Warn(error, "清理未发布的下载暂存文件失败");
            }
        }
    }
}

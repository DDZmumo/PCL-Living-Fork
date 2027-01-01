// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using PCLCS.Applications;
using static PCLLF.Desktop.Backend.LibraryFiles;

namespace PCLLF.Desktop.Backend;

internal static class ResourceTrash
{
    // Existing preview data belongs to the user. Do not enumerate or migrate its contents.
    internal const string LegacyFolder = ".pcllf-trash";

    internal static void CheckFolder(string folder, CancellationToken token)
    {
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(folder));
        while (pending.TryPop(out var current))
        {
            token.ThrowIfCancellationRequested();
            current.Refresh();
            if (current.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("资源目录已变为链接。");
            foreach (var entry in current.EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                if (entry.Name.Equals(LegacyFolder, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("此文件夹包含旧版保留的资源，请先在文件管理器中处理：" + entry.FullName);
                if (entry is DirectoryInfo child && !entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    pending.Push(child);
            }
        }
    }

    // Direct removal keeps each item's real path in the system's restore metadata.
    // Check the complete selection before moving anything, then check each item again
    // because a native confirmation can leave the job suspended for a long time.
    internal static async Task Delete(string[] paths, Action<int> validate, CancellationToken token,
        Func<string, CancellationToken, Task> move)
    {
        if (paths.Distinct(StringComparer.OrdinalIgnoreCase).Count() != paths.Length)
            throw new IOException("重复或仅大小写不同的文件请分别处理。");
        var files = new (long Length, DateTime Modified, DateTime Created)[paths.Length];
        var folders = new DirectoryBinding?[paths.Length];
        for (int i = 0; i < paths.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            validate(i);
            if (Directory.Exists(paths[i]))
            {
                folders[i] = DirectoryBinding.Capture(paths[i]);
                CheckFolder(paths[i], token);
            }
            else
            {
                var info = new FileInfo(paths[i]);
                if (!info.Exists || info.LinkTarget != null) throw new IOException("资源已改变，请刷新后重试。");
                files[i] = (info.Length, info.LastWriteTimeUtc, info.CreationTimeUtc);
            }
        }
        for (int i = 0; i < paths.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            validate(i);
            if (folders[i] is { } folder)
            {
                folder.Validate();
                CheckFolder(paths[i], token);
                folder.Validate();
            }
            else
            {
                var current = new FileInfo(paths[i]);
                if (!current.Exists || current.LinkTarget != null ||
                    (current.Length, current.LastWriteTimeUtc, current.CreationTimeUtc) != files[i])
                    throw new IOException("资源已改变，请刷新后重试：" + current.Name);
            }
            try { await Send(paths[i], token, move).ConfigureAwait(false); }
            catch (IOException error) when (i > 0)
            {
                throw new IOException($"前 {i} 项已移入系统回收站。{error.Message}");
            }
        }
    }

    internal static async Task Send(string path, CancellationToken token, Func<string, CancellationToken, Task> move)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            await move(path, token).ConfigureAwait(false);
            if (File.Exists(path) || Directory.Exists(path)) throw new IOException("系统没有移走所选项目。");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            throw new IOException($"无法将「{Path.GetFileName(path)}」移入系统回收站，已停止操作。{error.Message}");
        }
    }
}

// Keep all original names in one private folder. The system receives it only after
// every replacement has succeeded, so a declined or unavailable trash operation
// can still roll back the entire update. Never delete an unrestored original.
internal sealed class UpdateOriginals : IDisposable
{
    private readonly DirectoryBinding stage, folder;
    private readonly Dictionary<string, string> saved = new(StringComparer.Ordinal);
    private bool sent;

    internal UpdateOriginals(DirectoryBinding stage)
    {
        stage.Validate();
        this.stage = stage;
        string path = Child(stage.LogicalPath, $"PCLLF-更新前-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        folder = DirectoryBinding.Capture(path);
    }

    internal void Validate()
    {
        stage.Validate();
        folder.Validate();
    }

    internal string Save(string path, string hash)
    {
        Validate();
        string target = Child(folder.LogicalPath, Path.GetFileName(path));
        File.Move(path, target);
        saved.Add(target, hash);
        return target;
    }

    internal async Task Send(CancellationToken token, Func<string, CancellationToken, Task> move, Action validate)
    {
        Validate();
        foreach (var (path, hash) in saved)
        {
            token.ThrowIfCancellationRequested();
            if (new FileInfo(path).LinkTarget != null) throw new IOException("原件已变为链接。");
            using var stream = LauncherWorkspace.OpenRegularFile(path);
            var bytes = await SHA512.HashDataAsync(stream, token).ConfigureAwait(false);
            if (!Convert.ToHexString(bytes).Equals(hash, StringComparison.OrdinalIgnoreCase))
                throw new IOException("原件内容已变化，已停止更新。");
        }
        validate();
        Validate();
        if (saved.Count == 0 || !saved.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(Directory.EnumerateFileSystemEntries(folder.LogicalPath)))
            throw new IOException("更新暂存目录已变化，未送入系统回收站。");
        await ResourceTrash.Send(folder.LogicalPath, token, move).ConfigureAwait(false);
        sent = true;
    }

    public void Dispose()
    {
        if (sent) return;
        try
        {
            Validate();
            if (!Directory.EnumerateFileSystemEntries(folder.LogicalPath).Any()) Directory.Delete(folder.LogicalPath);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}

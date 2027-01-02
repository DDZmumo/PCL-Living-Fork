// SPDX-License-Identifier: MPL-2.0
using PCLCS;
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Backend;

// Snapshot the exact files shown in the confirmation. A game may write a new
// log or replace a directory between the scan and the job acquiring its lease.
public sealed class ToolboxCleanup
{
    private sealed record Candidate(string Path, long Size, DateTime Modified);
    private static readonly StringComparer Paths = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private readonly Dictionary<string, Candidate> files = new(Paths);
    private ToolboxCleanup() { }
    public int Count => files.Count;
    public long Bytes { get; private set; }
    public int Skipped { get; private set; }

    public static ToolboxCleanup Scan(IEnumerable<string> gameFolders, string cache, CancellationToken token)
    {
        var result = new ToolboxCleanup();
        var roots = new HashSet<string>(Paths);
        foreach (var folder in gameFolders)
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(folder)) continue;
            try
            {
                if (!Path.IsPathFullyQualified(folder)) { result.Skipped++; continue; }
                var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
                if (Path.GetDirectoryName(root) == null) { result.Skipped++; continue; }
                roots.Add(root);
            }
            catch (Exception error) when (PathFailure(error)) { result.Skipped++; }
        }
        string? cachePath = Path.IsPathFullyQualified(cache)
            ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(cache)) : null;
        bool InCache(string path) => cachePath != null && (Paths.Equals(path, cachePath) ||
            path.StartsWith(Path.EndsInDirectorySeparator(cachePath) ? cachePath : cachePath + Path.DirectorySeparatorChar,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));

        FileSystemInfo[] Entries(DirectoryInfo folder)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                CloneService.NoLinks(folder.FullName);
                return folder.GetFileSystemInfos();
            }
            catch (Exception error) when (PathFailure(error)) { result.Skipped++; return []; }
        }

        void Visit(DirectoryInfo game)
        {
            var pending = new Stack<DirectoryInfo>();
            pending.Push(game);
            while (pending.TryPop(out var current))
            {
                foreach (var item in Entries(current))
                {
                    token.ThrowIfCancellationRequested();
                    if (current == game && !(item is DirectoryInfo
                        ? LegacyGameGarbageCleaner.IsGarbageDirectoryName(game.FullName, item.Name)
                        : LegacyGameGarbageCleaner.IsGarbageFileName(item.Name))) continue;
                    try
                    {
                        if ((item.Attributes & FileAttributes.ReparsePoint) != 0 ||
                            roots.Contains(item.FullName) || InCache(item.FullName))
                        {
                            result.Skipped++;
                            continue;
                        }
                        if (item is DirectoryInfo dir) pending.Push(dir);
                        else if (item is FileInfo file &&
                            result.files.TryAdd(file.FullName, new(file.FullName, file.Length, file.LastWriteTimeUtc)))
                            result.Bytes += file.Length;
                    }
                    catch (Exception error) when (PathFailure(error)) { result.Skipped++; }
                }
            }
        }

        foreach (var root in roots)
        {
            token.ThrowIfCancellationRequested();
            var versions = new DirectoryInfo(Path.Combine(root, "versions"));
            if (InCache(root) || !versions.Exists || (versions.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                result.Skipped++;
                continue;
            }
            Visit(new DirectoryInfo(root));
            if (InCache(versions.FullName)) continue;
            foreach (var dir in Entries(versions).OfType<DirectoryInfo>())
                if (!roots.Contains(dir.FullName) && !InCache(dir.FullName)) Visit(dir);
        }
        return result;
    }

    private static bool PathFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    private static bool Unchanged(Candidate candidate)
    {
        try
        {
            CloneService.NoLinks(candidate.Path);
            var file = new FileInfo(candidate.Path);
            return file.Exists && file.Length == candidate.Size && file.LastWriteTimeUtc == candidate.Modified;
        }
        catch (Exception error) when (PathFailure(error)) { return false; }
    }

    public async Task<(int Moved, long Bytes, int Skipped)> MoveToTrashAsync(DesktopFiles shell,
        IProgress<Transfer> progress, CancellationToken token)
    {
        int done = 0, moved = 0;
        long bytes = 0;
        foreach (var file in files.Values)
        {
            token.ThrowIfCancellationRequested();
            bool move = Unchanged(file);
            if (move)
            {
                // A cancelled or failed system trash operation must stop here.
                await shell.MoveToTrash(file.Path, token).ConfigureAwait(false);
                moved++;
                bytes += file.Size;
            }
            progress.Report(new(++done, Count, (move ? "" : "已跳过 ") + Path.GetFileName(file.Path))
                { RemainingFiles = Count - done, CountsFiles = true });
        }
        return (moved, bytes, Skipped + Count - moved);
    }
}

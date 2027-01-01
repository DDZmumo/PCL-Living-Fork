// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PCLCS;
using PCLCS.Applications;

namespace PCLLF.Desktop.Backend;

// An explicit "close on ready" outlives the desktop process. Keep the native
// directory available to the client, and retire only our unchanged files on a
// later start. A journal contains no account data, paths or deletion commands.
internal sealed class DeferredNatives
{
    private sealed record Entry(string Name, long Created, long Size, string Hash);
    private sealed record Record(string Game, bool Local, int Pid, long Started, long Created, Entry[] Files);
    private readonly string path;
    private readonly string game;
    private readonly bool local;
    private readonly long created;
    private readonly Entry[] files;
    private bool saved;

    private static string Key(string game) => Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(Path.GetFullPath(game)).ToUpperInvariant())));
    private static string Store(string cache) => LibraryFiles.Child(cache, "natives/pending");
    private static string Resolve(string cache, string game, string id, bool local) =>
        local ? LibraryFiles.Child(game, ".pcl-natives-" + id) : LibraryFiles.Child(cache, "natives/" + id);

    internal DeferredNatives(string cache, string data, string directory, CancellationToken token)
    {
        var name = Path.GetFileName(directory);
        local = LaunchNativeDirectory.IsLocalName(name);
        string id = local ? name[".pcl-natives-".Length..] : name;
        if (!Guid.TryParseExact(id, "N", out _) || !Path.GetFullPath(directory).Equals(
            Resolve(cache, data, id, local), StringComparison.OrdinalIgnoreCase)) throw new IOException("原生库目录不属于本次启动。");
        path = LibraryFiles.Child(Store(cache), id + ".json");
        game = Key(data);
        created = Directory.GetCreationTimeUtc(directory).Ticks;
        files = Inventory(directory, token);
    }

    private static Entry[] Inventory(string directory, CancellationToken token)
    {
        MmcInstancePaths.EnsureNoLinks(directory);
        var list = new List<Entry>();
        long remaining = 512L << 20;
        void Visit(string current, int depth)
        {
            if (depth > 8) throw new IOException("原生库目录层级过深。");
            foreach (var path in Directory.EnumerateFileSystemEntries(current))
            {
                token.ThrowIfCancellationRequested();
                MmcInstancePaths.EnsureNoLinks(path);
                var flags = File.GetAttributes(path);
                var relative = Path.GetRelativePath(directory, path).Replace(Path.DirectorySeparatorChar, '/');
                if (relative.Length > 512 || list.Count >= 2048) throw new IOException("原生库目录过大。");
                if (flags.HasFlag(FileAttributes.Directory))
                {
                    list.Add(new(relative, Directory.GetCreationTimeUtc(path).Ticks, -1, ""));
                    Visit(path, depth + 1);
                }
                else
                {
                    using var stream = LauncherWorkspace.OpenRegularFile(path);
                    if ((remaining -= stream.Length) < 0) throw new IOException("原生库文件过大。");
                    list.Add(new(relative, File.GetCreationTimeUtc(path).Ticks, stream.Length,
                        Convert.ToHexString(SHA256.HashData(stream))));
                }
            }
        }
        Visit(directory, 0);
        return list.OrderBy(item => item.Name, StringComparer.Ordinal).ToArray();
    }

    internal void RecordReady(int pid)
    {
        if (saved) return;
        using var process = Process.GetProcessById(pid);
        var value = new Record(game, local, pid, process.StartTime.ToUniversalTime().Ticks, created, files);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        MmcInstancePaths.EnsureNoLinks(path);
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(output, value);
        saved = true;
    }

    internal void Forget()
    {
        if (!saved) return;
        MmcInstancePaths.EnsureNoLinks(path);
        File.Delete(path);
    }

    internal static void Recover(string cache, string data, CancellationToken token)
    {
        string root = Store(cache);
        if (!Directory.Exists(root)) return;
        MmcInstancePaths.EnsureNoLinks(root);
        string key = Key(data);
        foreach (var name in Directory.EnumerateFiles(root, "*.json").Take(2048))
        {
            token.ThrowIfCancellationRequested();
            string id = Path.GetFileNameWithoutExtension(name);
            if (!Guid.TryParseExact(id, "N", out _)) continue;
            try
            {
                MmcInstancePaths.EnsureNoLinks(name);
                Record? record;
                using (var input = LauncherWorkspace.OpenRegularFile(name))
                {
                    if (input.Length > 4 << 20) continue;
                    record = JsonSerializer.Deserialize<Record>(input);
                }
                if (record is not { Pid: > 0, Started: > 0, Created: > 0, Files.Length: <= 2048 } ||
                    record.Game != key || LocalGameDataStore.ProcessMatches(record.Pid, record.Started)) continue;
                string directory = Resolve(cache, data, id, record.Local);
                if (!Directory.Exists(directory)) { File.Delete(name); continue; }
                var binding = DirectoryBinding.Capture(directory);
                if (Directory.GetCreationTimeUtc(directory).Ticks != record.Created) continue;
                var current = Inventory(directory, token);
                if (!current.SequenceEqual(record.Files)) continue;
                binding.Validate();
                // Enumerate only the measured names. Never recursively delete an
                // old session or follow any path taken from a journal.
                foreach (var item in current.Reverse())
                {
                    string path = LibraryFiles.Child(directory, item.Name);
                    if (item.Size == -1) Directory.Delete(path, false);
                    else File.Delete(path);
                }
                binding.Validate();
                Directory.Delete(directory, false);
                File.Delete(name);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
            { Trace.TraceWarning("Kept stale native directory: {0}", error.GetType().Name); }
        }
    }
}

// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Platform;
using static PCLLF.Desktop.Backend.LibraryFiles;

namespace PCLLF.Desktop.Backend;

public sealed record LocalModInfo(string Path, string Title, string[] Ids, string? Version,
    string? Loader, string? Icon, bool Locked, bool Incompatible)
{
    public string? Problem { get; init; }
    public string? Description { get; init; }
    public OptiFabricRole OptiFabric { get; init; }
    public bool Matches(string query) => Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        Description?.Contains(query, StringComparison.OrdinalIgnoreCase) == true ||
        Ids.Any(id => id.Contains(query, StringComparison.OrdinalIgnoreCase)) ||
        Version?.Contains(query, StringComparison.OrdinalIgnoreCase) == true ||
        Loader?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
}

/// <summary>Writes run inside the instance reservation held by DesktopJob.</summary>
public static class LocalMods
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    public static bool Enabled(string path) => ModFileNames.EnabledPath(path) == path;

    private static bool Supported(string name) => !name.StartsWith('.') &&
        Path.GetExtension(ModFileNames.EnabledPath(name)).Equals(".jar", StringComparison.OrdinalIgnoreCase);

    public static string Folder(Instance game)
    {
        if (game.Isolated) _ = Child(game.Root, "versions/" + Leaf(game.Id));
        return DataFolder(game, "mods");
    }

    // Only enumerate directory records here. The shared archive reader runs on background workers.
    public static string[] List(Instance game) => List(game, out _);

    // Keep the same directory snapshot for either time direction. Reversing the
    // path array reverses equal-time names and puts unavailable timestamps first.
    public static string[] List(Instance game, out IReadOnlyDictionary<string, DateTime?> times)
    {
        var folder = new DirectoryInfo(Folder(game));
        var snapshot = new Dictionary<string, DateTime?>(StringComparer.Ordinal);
        times = snapshot;
        if (!folder.Exists) return [];
        foreach (var file in folder.EnumerateFiles())
        {
            if (!Supported(file.Name) || (file.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            var time = file.CreationTimeUtc;
            snapshot[file.FullName] = time > DateTime.FromFileTimeUtc(0) ? time : null;
        }
        return LocalResourceSort.ByTime(snapshot.Keys, true, path => snapshot[path],
            path => Path.GetFileName(path), path => path).ToArray();
    }

    public static void Validate(Instance game, string path)
    {
        string name = Path.GetFileName(path);
        if (!Supported(name) || path != Child(Folder(game), name) || !File.Exists(path) ||
            (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Mod 路径或状态已变化，请刷新列表。");
    }

    private static void CheckPreferences(Instance game)
    {
        _ = Child(game.Data, "PCL/ResourceUpdateLocks.json");
        _ = Child(game.Data, "PCL/ResourceUpdateLocks.json.lock");
    }

    public static bool IsLocked(Instance game, string path)
    {
        Validate(game, path);
        CheckPreferences(game);
        return ResourceUpdateLocks.IsLocked(path);
    }

    public static LocalModInfo ReadInfo(Instance game, string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string fallback = Path.GetFileNameWithoutExtension(ModFileNames.EnabledPath(path));
        bool locked = IsLocked(game, path);
        if (new FileInfo(path).Length >= 22)
        {
            var report = ModRelationInspector.ReadSingleArchive(path, ModRelations.ContextFor(game), token);
            var declarations = report.Mods.Where(m => !m.IsBuiltin && !m.IsNested && !m.IsGeneratedLibrary && !m.IsMetadataOnly).ToArray();
            if (declarations.FirstOrDefault() is { } first)
            {
                var ids = declarations.Select(m => m.Id).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().ToArray();
                return new(path, string.IsNullOrWhiteSpace(first.Name) ? ids.FirstOrDefault() ?? fallback : first.Name,
                    ids, first.Version, first.Format, first.IconPath, locked, declarations.Any(m => m.IncompatibleLoader))
                {
                    OptiFabric = first.OptiFabric,
                    Description = first.Format == "Fabric" ? FabricDescription(game, path, first.Id, token) : null
                };
            }
        }
        return new(path, fallback, [], null, null, null, locked, false);
    }

    // Dependency inspection omits descriptive text. Only inspect the outer Fabric manifest,
    // on the metadata worker. Missing or unreadable prose must not hide valid dependency data.
    private static string? FabricDescription(Instance game, string path, string id, CancellationToken token)
    {
        try
        {
            if (ReadEntry(game, path, "fabric.mod.json", 64 << 10, token) is not { } data) return null;
            token.ThrowIfCancellationRequested();
            var bom = Encoding.UTF8.Preamble;
            using var json = JsonDocument.Parse(data.AsMemory(data.AsSpan().StartsWith(bom) ? bom.Length : 0));
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("id", out var identity) ||
                identity.ValueKind != JsonValueKind.String || !identity.ValueEquals(id) ||
                !root.TryGetProperty("description", out var description) || description.ValueKind != JsonValueKind.String ||
                description.GetString() is not { } text || string.IsNullOrWhiteSpace(text)) return null;
            return string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    public static byte[]? ReadIcon(Instance game, LocalModInfo info, CancellationToken token) =>
        ReadIcon(game, info.Path, info.Icon, token);

    public static byte[]? ReadIcon(Instance game, string path, string? icon, CancellationToken token) =>
        ReadEntry(game, path, icon, 2 << 20, token);

    // Read a single declared entry without extracting anything or retaining a ZipArchive per row.
    private static byte[]? ReadEntry(Instance game, string path, string? name, int limit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(name)) return null;
        Validate(game, path);
        using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var zip = new ZipArchive(file, ZipArchiveMode.Read);
        if (zip.GetEntry(name) is not { Length: > 0 } entry || entry.Length > limit) return null;
        using var input = entry.Open();
        var bytes = new byte[(int)entry.Length];
        for (int offset = 0; offset < bytes.Length;)
        {
            token.ThrowIfCancellationRequested();
            int read = input.Read(bytes, offset, Math.Min(65536, bytes.Length - offset));
            if (read == 0) throw new EndOfStreamException();
            offset += read;
        }
        return input.ReadByte() == -1 ? bytes : null;
    }

    private static void CheckBatch(Instance game, IReadOnlyList<string> paths, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        JobAccess.CheckMods(game);
        CheckPreferences(game);
        if (paths.Distinct(Names).Count() != paths.Count) throw new IOException("选择中有重名的 Mod，请分别操作。");
        foreach (var path in paths)
        {
            token.ThrowIfCancellationRequested();
            Validate(game, path);
        }
    }

    public static void Lock(Instance game, string[] files, bool value, CancellationToken token)
    {
        CheckBatch(game, files, token);
        token.ThrowIfCancellationRequested();
        ResourceUpdateLocks.SetLocked(files, value);
    }

    public static void SetEnabled(Instance game, string[] files, bool enabled, CancellationToken token)
    {
        var sources = files.Where(path => Enabled(path) != enabled).ToArray();
        CheckBatch(game, sources, token);
        // Never silently merge an existing .old/.disabled variant with another file.
        var targets = new HashSet<string>(Names);
        foreach (string path in sources)
        {
            var target = enabled ? ModFileNames.EnabledPath(path) : path + ".disabled";
            if (!targets.Add(target))
                throw new IOException($"已有同名 Mod，请先处理冲突：{Path.GetFileName(path)}");
            if (!enabled) targets.Add(path + ".old");
        }
        var folder = DirectoryBinding.Capture(Folder(game));
        void CheckTargets()
        {
            JobAccess.CheckMods(game);
            folder.Validate();
            foreach (string target in targets)
            {
                token.ThrowIfCancellationRequested();
                if (File.Exists(target) || Directory.Exists(target) || new FileInfo(target).LinkTarget != null)
                    throw new IOException($"已有同名 Mod，请先处理冲突：{Path.GetFileName(target)}");
            }
        }
        CheckTargets();
        var batch = new LocalModFileBatch(game.Data, sources, enabled ? LocalModAction.Enable : LocalModAction.Disable, token);
        if (batch.Failure != null) throw new IOException(batch.Failure);
        batch.Commit(CheckTargets, token);
        if (batch.Failure != null) throw new IOException(batch.Failure);
        if (batch.Conflicts.Count != 0) throw new IOException("已有同名 Mod，已保留冲突文件。");
    }

    public static void Install(Instance game, string[] sources, CancellationToken token)
    {
        JobAccess.CheckMods(game);
        token.ThrowIfCancellationRequested();
        CheckPreferences(game);
        var folder = Folder(game);
        foreach (var path in sources)
        {
            token.ThrowIfCancellationRequested();
            string name = Leaf(Path.GetFileName(path));
            if (!Supported(name) || !Enabled(name) || !Path.IsPathFullyQualified(path) ||
                !File.Exists(path) || new FileInfo(path).LinkTarget != null) throw new IOException("请选择本地的 .jar 文件。");
            if (new[] { name, name + ".old", name + ".disabled" }.Any(n => File.Exists(Child(folder, n))))
                throw new IOException("已有同名 Mod，已保留原文件：" + name);
            using var zip = ZipFile.OpenRead(path);
            if (zip.Entries.Count == 0) throw new InvalidDataException("Mod 压缩包为空：" + name);
        }
        if (LocalModInstall.Install(game.Data, sources, _ => false, commit => { JobAccess.CheckMods(game); commit(); }, _ => { }, token) == null)
            throw new IOException("已有同名 Mod，已保留原文件。");
    }

    public static Task DeleteAsync(Instance game, string[] paths, CancellationToken token, DesktopFiles files) =>
        DeleteAsync(game, paths, token, files.MoveToTrash);

    internal static async Task DeleteAsync(Instance game, string[] paths, CancellationToken token,
        Func<string, CancellationToken, Task> move)
    {
        paths = paths.ToArray();
        CheckBatch(game, paths, token);
        if (paths.Length == 0) return;
        var live = DirectoryBinding.Capture(Folder(game));
        using var lease = ResourceUpdateLocks.BeginReplace(paths);
        await ResourceTrash.Delete(paths, i =>
        {
            JobAccess.CheckMods(game);
            live.Validate(Folder(game));
            Validate(game, paths[i]);
        }, token, move).ConfigureAwait(false);
    }
}

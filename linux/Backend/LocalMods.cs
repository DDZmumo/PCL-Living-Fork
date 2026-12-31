// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using PCLCS;
using PCLCS.Applications;
using static PCLLF.Desktop.Backend.LibraryFiles;

namespace PCLLF.Desktop.Backend;

public sealed record LocalModInfo(string Path, string Title, string[] Ids, string? Version,
    string? Loader, string? Icon, bool Locked, bool Incompatible)
{
    public string? Problem { get; init; }
    public string? Description { get; init; }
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
    public static string[] List(Instance game)
    {
        var folder = new DirectoryInfo(Folder(game));
        if (!folder.Exists) return [];
        return folder.EnumerateFiles().Where(f => Supported(f.Name) && (f.Attributes & FileAttributes.ReparsePoint) == 0)
            .OrderByDescending(f => f.CreationTimeUtc).ThenBy(f => f.Name, Names).Select(f => f.FullName).ToArray();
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
        PackGuard.ThrowIfLocked(PackFeature.Mods);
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
        if (LocalModInstall.Install(game.Data, sources, _ => false, commit => commit(), _ => { }, token) == null)
            throw new IOException("已有同名 Mod，已保留原文件。");
    }

    // Keep the desktop's reversible removal semantics on every platform. There is no permanent delete.
    public static void MoveToTrash(Instance game, string[] originals, bool restore, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        PackGuard.ThrowIfLocked(PackFeature.Mods);
        CheckPreferences(game);
        var folder = Folder(game);
        var trash = Child(folder, ".pcllf-trash");
        var live = DirectoryBinding.Capture(folder);
        var moves = new List<(string From, string To)>();
        foreach (var path in originals)
        {
            token.ThrowIfCancellationRequested();
            var name = Path.GetFileName(path);
            if (!Supported(name) || path != Child(folder, name)) throw new IOException("无效的 Mod 路径。");
            var saved = Child(trash, name);
            var (from, to) = restore ? (saved, path) : (path, saved);
            if (!File.Exists(from) || File.Exists(to)) throw new IOException("文件已移动或目标有同名文件：" + name);
            moves.Add((from, to));
        }
        using var lease = ResourceUpdateLocks.BeginReplace(originals);
        token.ThrowIfCancellationRequested();
        live.Validate();
        if (!restore) Directory.CreateDirectory(Child(folder, ".pcllf-trash"));
        var bin = DirectoryBinding.Capture(Child(folder, ".pcllf-trash"));
        int completed = 0;
        try
        {
            foreach (var move in moves)
            {
                token.ThrowIfCancellationRequested();
                live.Validate();
                bin.Validate();
                if (new FileInfo(move.From).LinkTarget != null)
                    throw new IOException("文件已被替换为链接，请刷新 Mod 列表。");
                File.Move(move.From, move.To);
                completed++;
            }
        }
        catch (Exception failure)
        {
            List<Exception> errors = [failure];
            while (completed > 0)
            {
                var move = moves[--completed];
                try { live.Validate(); bin.Validate(); File.Move(move.To, move.From); }
                catch (Exception error) { errors.Add(error); }
            }
            if (errors.Count > 1) throw new AggregateException("部分文件未能还原，请检查 " + trash, errors);
            throw;
        }
    }
}

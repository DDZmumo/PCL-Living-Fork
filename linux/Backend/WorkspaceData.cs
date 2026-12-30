// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Backend;

public sealed record Favorite(string Id, string Type, string Title, string Description, string Note = "", string Folder = "默认收藏夹")
{
    // Older exports only contain the six positional fields.
    public string? IconUrl { get; init; }
    public string[]? Tags { get; init; }
    public string? Loaders { get; init; }
    public string? GameVersions { get; init; }
    public long Downloads { get; init; }
    public DateTimeOffset? Updated { get; init; }
}
public sealed record Profile(string Name, string? Skin = null)
{
    public string? Uuid { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string PlayerId => PCLCS.OfflinePlayerUuid.TryNormalize(Uuid, out var id)
        ? id : PCLCS.OfflinePlayerUuid.GetDefault(Name);
}
public sealed class GameSettings
{
    public int Memory { get; set; }
    public string Java { get; set; } = "";
    public string Notes { get; set; } = "";
    public bool? Fullscreen { get; set; }
    public string? Wallpaper { get; set; }
    public string? Profile { get; set; }
    public bool Hidden { get; set; }
    public bool Pinned { get; set; }
}
public sealed class WorkspaceData
{
    public List<Favorite> Favorites { get; set; } = [];
    // A project can have a note without being in a collection. Keep the original
    // Favorite.Note field as the portable representation for imports and exports.
    public Dictionary<string, string> ProjectNotes { get; set; } = [];
    public string NoteFor(string id) => Favorites.Find(item => item.Id == id)?.Note
        ?? ProjectNotes.GetValueOrDefault(id, "");

    public void SetProjectNote(string id, string? value)
    {
        var text = (value ?? "").Replace("\r\n", "\n").Trim();
        if (text.Length > PCLCS.ResourceNoteStore.MaxLength) throw new IOException("备注过长。");
        int index = Favorites.FindIndex(item => item.Id == id);
        if (index >= 0) Favorites[index] = Favorites[index] with { Note = text };
        if (text.Length == 0 || index >= 0) ProjectNotes.Remove(id);
        else ProjectNotes[id] = text;
    }
    public List<string> Collections { get; set; } = ["默认收藏夹"];
    public List<Profile> Profiles { get; set; } = [];
    public Dictionary<string, string> AccountPictures { get; set; } = [];
    public List<string> LoginSites { get; set; } = [];
    public List<string> JavaPriority { get; set; } = [];
    public string DownloadFolder { get; set; } = "";
    public string WindowTitle { get; set; } = "";
    public string Information { get; set; } = "PCL";
    public int Isolation { get; set; } = 4;
    public bool IsolateNewGame(bool modded) => Isolation == 4 || modded && Isolation is 1 or 3;
    public int Priority { get; set; } = 1;
    public int? Visibility { get; set; }
    public int WindowMode { get; set; } = 1;
    public int WindowWidth { get; set; } = 854;
    public int WindowHeight { get; set; } = 480;
    public bool AutomaticMemory { get; set; }
    public bool ShowHidden { get; set; }
    public bool InstanceGrid { get; set; }
    public Dictionary<string, string> FolderNames { get; set; } = [];
    public string Model { get; set; } = "";
    public string Endpoint { get; set; } = "";
    public bool Anthropic { get; set; }
    public bool AgentEnabled { get; set; } = true;
    public bool AgentPersona { get; set; } = true;
    public int AgentEffort { get; set; }
    public int AgentApproval { get; set; }
    public int AgentContext { get; set; } = 856_000;
    public string AgentInstructions { get; set; } = "";
    public bool AgentFiles { get; set; } = true;
    public bool AgentSkills { get; set; } = true;
    public bool AgentInspectionEnabled { get; set; } = true;
    public bool AgentImages { get; set; } = true;
    public List<string> Folders { get; set; } = [];
    public Dictionary<string, GameSettings> Games { get; set; } = [];
    public Dictionary<string, string> Selections { get; set; } = [];
    public bool CheckMods { get; set; } = true;
    public bool AutoFill { get; set; }
    public bool ShowLog { get; set; }
    public bool Expanded { get; set; }
    public bool Fullscreen { get; set; }
    public bool ConfirmStop { get; set; } = true;
    public bool Minimize { get; set; }
    public string Language { get; set; } = "zh-CN";
    public bool Timing { get; set; }
    public int VisualMode { get; set; } = 1;
    public bool Motion { get; set; } = true;
    public int Memory { get; set; } = 2048;
    public int Parallelism { get; set; } = 6;
    public string Wallpaper { get; set; } = "";
    public double Opacity { get; set; } = 0.68;
    public string? ProfileName { get; set; }

    public GameSettings For(Instance game)
    {
        if (!Games.TryGetValue(game.Folder, out var result))
            Games[game.Folder] = result = new() { Pinned = game.StarredByCore, Hidden = game.HiddenByCore };
        return result;
    }
    static string Location => Path.Combine(DesktopPaths.Config, "workspace.json");
    public static WorkspaceData Load()
    {
        try
        {
            if (File.Exists(Location) && JsonSerializer.Deserialize<WorkspaceData>(File.ReadAllText(Location))
                is { Collections: { Count: > 0 }, Favorites: not null, Profiles: not null, Folders: not null, Games: not null, Selections: not null } data)
            {
                data.ProjectNotes ??= [];
                data.JavaPriority ??= [];
                data.AccountPictures ??= [];
                data.LoginSites ??= [];
                return data;
            }
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { Console.Error.WriteLine(e.Message); }
        return new();
    }

    public void Save()
    {
        Directory.CreateDirectory(DesktopPaths.Config);
        var temp = Location + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(this));
            File.Move(temp, Location, true);
        }
        finally { File.Delete(temp); }
    }
}

public static class LibraryFiles
{
    public static string Child(string parent, string relative)
    {
        if (!Path.IsPathFullyQualified(parent) || string.IsNullOrWhiteSpace(relative) ||
            relative.IndexOfAny(['\\', ':', '\0']) >= 0 || relative.Split('/').Any(p => p is "" or "." or ".."))
            throw new IOException("无效的相对路径。");
        var full = Path.GetFullPath(parent);
        foreach (var part in relative.Split('/'))
        {
            full = Path.Combine(full, part);
            if (new FileInfo(full).LinkTarget != null) throw new IOException("不允许通过符号链接写入：" + full);
        }
        return full;
    }

    public static string Leaf(string name)
    {
        if (name.Length > 128 || name.StartsWith('.') || name.Contains('/') || name.Contains('\\') ||
            string.IsNullOrWhiteSpace(name) || name.Contains(':') || name.Any(char.IsControl))
            throw new IOException("名称不能为空，且不能包含路径或控制字符。");
        return name;
    }

    public static string DataFolder(Instance game, string kind) => Child(game.Data, kind);

    public static string BackupFolder(Instance game)
    {
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(game.Folder)))[..24];
        return Path.Combine(DesktopPaths.Data, "backups", hash);
    }

    public static string[] Items(string directory) => Directory.Exists(directory)
        ? Directory.EnumerateFileSystemEntries(directory).Where(p => !Path.GetFileName(p).StartsWith('.') &&
            new FileInfo(p).LinkTarget == null).OrderByDescending(File.GetLastWriteTimeUtc).ToArray() : [];

    public static void CopyNew(string source, string directory)
    {
        if (!File.Exists(source) || new FileInfo(source).LinkTarget != null) throw new IOException("请选择普通文件。");
        Directory.CreateDirectory(directory);
        File.Copy(source, Child(directory, Leaf(Path.GetFileName(source))));
    }

    static IEnumerable<string> Walk(string root)
    {
        foreach (var path in Directory.EnumerateFileSystemEntries(root))
        {
            if (new FileInfo(path).LinkTarget != null) throw new IOException($"请移除链接后重试：{path}");
            if (Directory.Exists(path))
            {
                foreach (var file in Walk(path)) yield return file;
            }
            else yield return path;
        }
    }

    public static async Task<string> Backup(string source, string destination, CancellationToken token)
    {
        Directory.CreateDirectory(destination);
        var zip = Child(destination, $"{Leaf(Path.GetFileName(source))}-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..5]}.zip");
        try
        {
            using (var archive = ZipFile.Open(zip + ".partial", ZipArchiveMode.Create))
            {
                foreach (var file in Walk(source))
                {
                    token.ThrowIfCancellationRequested();
                    var relative = Path.GetRelativePath(source, file).Replace(Path.DirectorySeparatorChar, '/');
                    using var input = File.OpenRead(file);
                    using var output = archive.CreateEntry(relative, CompressionLevel.Fastest).Open();
                    await input.CopyToAsync(output, token);
                }
            }
            File.Move(zip + ".partial", zip);
            return zip;
        }
        finally { File.Delete(zip + ".partial"); }
    }

    // Restore to a new directory. A failed or cancelled import cannot overwrite an existing save.
    public static async Task ExtractNew(string archive, string target, CancellationToken token)
    {
        if (Directory.Exists(target)) throw new IOException("目标已存在，请使用其他名称。");
        var temp = target + "." + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(temp);
        try
        {
            using var zip = ZipFile.OpenRead(archive);
            if (zip.Entries.Count > 50000) throw new IOException("压缩包内文件过多。");
            long left = 4L << 30;
            foreach (var entry in zip.Entries)
            {
                token.ThrowIfCancellationRequested();
                if (entry.Length > left) throw new IOException("解压后大小超过 4 GiB。");
                left -= entry.Length;
                var path = Child(temp, entry.FullName.TrimEnd('/'));
                if (entry.Name == "") { Directory.CreateDirectory(path); continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var read = entry.Open();
                using var write = new FileStream(path, FileMode.CreateNew);
                await read.CopyToAsync(write, token);
            }
            Directory.Move(temp, target);
        }
        finally { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
    }

    public static async Task Clone(Instance source, string name, CancellationToken token)
    {
        string destination = Child(source.Root, "versions/" + Leaf(name));
        if (Directory.Exists(destination)) throw new IOException("该实例已存在。");
        var temp = Child(source.Root, ".clone-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            foreach (var file in Walk(source.Folder))
            {
                var relative = Path.GetRelativePath(source.Folder, file).Replace(Path.DirectorySeparatorChar, '/');
                if (relative == source.Id + ".json" || relative == source.Id + ".jar") relative = name + Path.GetExtension(relative);
                var path = Child(temp, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var input = File.OpenRead(file);
                using var output = new FileStream(path, FileMode.CreateNew);
                await input.CopyToAsync(output, token);
            }
            Directory.Move(temp, destination);
        }
        finally { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
    }
}

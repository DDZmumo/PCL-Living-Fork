// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Text;
using PCLCS.Applications;
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Backend;

public sealed record Favorite(string Id, string Type, string Title, string Description, string Note = "", string Folder = "默认收藏夹")
{
    // Older exports only contain the six positional fields.
    public string? IconUrl { get; init; }
    public string[]? Tags { get; init; }
    public string? Loaders { get; init; }
    public string? GameVersions { get; init; }
    public string[]? AdditionalFolders { get; init; }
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
public sealed partial class GameSettings
{
    public string? DisplayIcon { get; set; }
    public bool? CompactBeforeLaunch { get; set; }
    public int DisplayGroup { get; set; }
    public int Memory { get; set; }
    public string Java { get; set; } = "";
    public string Notes { get; set; } = "";
    public bool? Fullscreen { get; set; }
    public string? Wallpaper { get; set; }
    public string? Profile { get; set; }
    public bool Hidden { get; set; }
    public bool Pinned { get; set; }
}
public sealed partial class WorkspaceData
{
    public int LocalResourcePageSize { get; set; } = 30;
    public bool CompactBeforeLaunch { get; set; }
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
    public List<SavedMicrosoftAccount> SavedMicrosoft { get; set; } = [];
    public List<string> LoginSites { get; set; } = [];
    // Same scope as the preview profile. Never persist the Microsoft access token.
    public bool HintBuy { get; set; }
    public List<string> JavaPriority { get; set; } = [];
    // Imported records are hints, never permission to run a program.
    public List<string> JavaSuggestions { get; set; } = [];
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
    public bool LaunchLogWrap { get; set; }
    public bool LaunchLogAutoScroll { get; set; } = true;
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
    // Same defaults as LegacySettingsDefinitions. Stored user choices keep precedence.
    public double Opacity { get; set; } = 0.85;
    public bool DefaultChinese { get; set; } = true;
    public bool ShowModUpdateBanner { get; set; } = true;
    public bool BackgroundNotifications { get; set; }
    public int AnnouncementPreference { get; set; }
    public string CacheFolder { get; set; } = "";
    public string? ProfileName { get; set; }

    public GameSettings For(Instance game)
    {
        if (!Games.TryGetValue(game.Folder, out var result))
            Games[game.Folder] = result = new() { Pinned = game.StarredByCore, Hidden = game.HiddenByCore };
        if (game.HasDataDirectory)
        {
            // Seed pre-existing WPF settings once. The desktop keeps subsequent
            // edits in its own profile, never rewriting the source Setup.ini.
            // A previously bound null is an inherited preference, not an edit.
            bool bound = protectedGames.ContainsKey(result);
            if (!bound || !PCLCS.PackGuard.Locked(PCLCS.PackFeature.Java))
                result.DisableJavaWrapper ??= game.DisableJavaWrapper;
            if (!bound || !PCLCS.PackGuard.Locked(PCLCS.PackFeature.Arguments))
            {
                result.DisableKeybindPatch ??= game.DisableKeybindPatch;
                result.DisableLwjglAgent ??= game.DisableLwjglAgent;
            }
        }
        BindGame(result);
        return result;
    }
    private ProfileFile? storage;
    private static string Location => Path.Combine(DesktopPaths.Config, "workspace.json");
    public static WorkspaceData Load() => Load(Location);
    internal static WorkspaceData Load(string path)
    {
        var file = new ProfileFile(path);
        var data = file.Load(() => new WorkspaceData(), item =>
            item is { Collections: { Count: > 0 }, Favorites: not null, Profiles: not null, Folders: not null,
                Games: not null, Selections: not null, FolderNames: not null } &&
            item.Collections.All(name => !string.IsNullOrWhiteSpace(name)) &&
            item.Profiles.All(p => p != null) && item.Games.Values.All(g => g != null));
        data.storage = file;
        data.ProjectNotes ??= [];
        data.JavaPriority ??= [];
        data.JavaSuggestions ??= [];
        data.AccountPictures ??= [];
        data.LoginSites ??= [];
        data.RememberedSites = (data.RememberedSites ?? []).Where(server => server != null &&
            data.LoginSites.Contains(server, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal).ToList();
        data.SavedMicrosoft = (data.SavedMicrosoft ?? []).Where(a => a?.Valid() == true)
            .DistinctBy(a => a.Key()).ToList();
        data.BindPackSettings();
        return data;
    }

    public void Save()
    {
        CheckPackSettings();
        (storage ??= new ProfileFile(Location)).Save(this);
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

    // Reserve the suffix before truncation. A legal UTF-16 name can still exceed
    // the component length on a UTF-8 filesystem, especially with a temp extension.
    internal static string FitLeaf(string stem, string suffix, string extension = "")
    {
        int maxChars = 128 - suffix.Length;
        int maxBytes = 255 - Encoding.UTF8.GetByteCount(suffix + extension);
        int chars = 0;
        foreach (var rune in stem.EnumerateRunes())
        {
            if (chars + rune.Utf16SequenceLength > maxChars || rune.Utf8SequenceLength > maxBytes) break;
            chars += rune.Utf16SequenceLength;
            maxBytes -= rune.Utf8SequenceLength;
        }
        return Leaf(stem[..chars].TrimEnd(' ', '.') + suffix);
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

    static IEnumerable<string> Walk(string root, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (new DirectoryInfo(root).LinkTarget != null) throw new IOException($"请移除链接后重试：{root}");
        foreach (var path in Directory.EnumerateFileSystemEntries(root))
        {
            token.ThrowIfCancellationRequested();
            if (new FileInfo(path).LinkTarget != null) throw new IOException($"请移除链接后重试：{path}");
            if (Directory.Exists(path))
            {
                foreach (var file in Walk(path, token)) yield return file;
            }
            else yield return path;
        }
    }

    private const int ArchiveFiles = 50_000;
    private const long ArchiveBytes = 4L << 30;
    public const string BackupLimits = "备份及还原上限为 50,000 项，解压后共 4 GiB。";

    internal static long ReserveEntry(int count, long remaining, long bytes)
    {
        if (count > ArchiveFiles || bytes < 0 || bytes > remaining) throw new IOException(BackupLimits);
        return remaining - bytes;
    }

    private static List<(string Relative, long Length)> PlanBackup(string source, CancellationToken token)
    {
        var files = new List<(string, long)>();
        long left = ArchiveBytes;
        foreach (var path in Walk(source, token))
        {
            token.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(source, path).Replace(Path.DirectorySeparatorChar, '/');
            var file = new FileInfo(Child(source, relative));
            left = ReserveEntry(files.Count + 1, left, file.Length);
            files.Add((relative, file.Length));
        }
        return files;
    }

    public static Task<string> Backup(string source, string destination, CancellationToken token) =>
        Backup(source, destination, token, null);

    internal static async Task<string> Backup(string source, string destination, CancellationToken token, string? comment)
    {
        var entries = await Task.Run(() => PlanBackup(source, token), token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(destination);
        var suffix = $"-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..5]}";
        var zip = Child(destination, FitLeaf(Path.GetFileName(Path.TrimEndingDirectorySeparator(source)), suffix, ".zip.partial") + ".zip");
        bool ownsPartial = false;
        try
        {
            using (var outputFile = new FileStream(zip + ".partial", FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsPartial = true;
                using var archive = new ZipArchive(outputFile, ZipArchiveMode.Create);
                if (comment != null) archive.Comment = comment;
                foreach (var (relative, length) in entries)
                {
                    token.ThrowIfCancellationRequested();
                    using var input = LauncherWorkspace.OpenRegularFile(Child(source, relative));
                    if (input.Length != length) throw new IOException("文件大小已改变，请重新备份。");
                    using var output = archive.CreateEntry(relative, CompressionLevel.Fastest).Open();
                    await input.CopyToAsync(output, token);
                    if (input.Position != length || input.Length != length)
                        throw new IOException("备份期间文件大小已改变，请重试。");
                }
            }
            token.ThrowIfCancellationRequested();
            File.Move(zip + ".partial", zip);
            ownsPartial = false;
            return zip;
        }
        finally { if (ownsPartial) File.Delete(zip + ".partial"); }
    }

    // Restore to a new directory. A failed or cancelled import cannot overwrite an existing save.
    public static async Task ExtractNew(string archive, string target, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Directory.Exists(target) || File.Exists(target) || new FileInfo(target).LinkTarget != null)
            throw new IOException("目标已存在，请使用其他名称。");
        var temp = Child(Path.GetDirectoryName(Path.GetFullPath(target))!, ".extract-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            using var zip = ZipFile.OpenRead(archive);
            if (zip.Entries.Count > ArchiveFiles) throw new IOException(BackupLimits);
            long left = ArchiveBytes;
            var buffer = new byte[65536];
            foreach (var entry in zip.Entries)
            {
                token.ThrowIfCancellationRequested();
                left = ReserveEntry(zip.Entries.Count, left, entry.Length);
                if (((entry.ExternalAttributes >> 16) & 0xf000) == 0xa000 ||
                    (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                    throw new IOException("压缩包中不能包含链接。");
                var relative = entry.FullName.TrimEnd('/');
                if (OperatingSystem.IsWindows())
                    foreach (var part in relative.Split('/')) InstanceInstaller.ValidateName(part);
                var path = Child(temp, relative);
                if (entry.Name == "") { Directory.CreateDirectory(path); continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var read = entry.Open();
                using var write = new FileStream(path, FileMode.CreateNew);
                long remaining = entry.Length;
                int count;
                while ((count = await read.ReadAsync(buffer, token)) != 0)
                {
                    if ((remaining -= count) < 0) throw new InvalidDataException("压缩包条目超出声明大小。");
                    await write.WriteAsync(buffer.AsMemory(0, count), token);
                }
                if (remaining != 0) throw new InvalidDataException("压缩包条目不完整。");
            }
            token.ThrowIfCancellationRequested();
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
            foreach (var file in Walk(source.Folder, token))
            {
                var relative = Path.GetRelativePath(source.Folder, file).Replace(Path.DirectorySeparatorChar, '/');
                if (relative == source.Id + ".json" || relative == source.Id + ".jar") relative = name + Path.GetExtension(relative);
                var path = Child(temp, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var input = File.OpenRead(file);
                using var output = new FileStream(path, FileMode.CreateNew);
                await input.CopyToAsync(output, token);
            }
            token.ThrowIfCancellationRequested();
            Directory.Move(temp, destination);
        }
        finally { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
    }
}

// SPDX-License-Identifier: MPL-2.0
using System.Text.RegularExpressions;
using PCLCS;
using PCLCS.Applications;
using static PCLLF.Desktop.Backend.LibraryFiles;

namespace PCLLF.Desktop.Backend;

public sealed record SavedWorld(string Folder, string Name, DateTime PlayedUtc, string? Version, string[] Archives);
public sealed record WorldLibrary(SavedWorld[] Worlds, string[] Archives)
{
    private static readonly Regex Suffix = new(@"-\d{8}-\d{6}-[a-f0-9]{5}\.zip\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    public static WorldLibrary Scan(string saves, string backups, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var archives = ArchivesIn(backups, token);
        var byWorld = archives.ToLookup(path => Suffix.Replace(Path.GetFileName(path), ""), StringComparer.Ordinal);
        var worlds = new List<SavedWorld>();
        if (Directory.Exists(saves))
        {
            foreach (var folder in Directory.EnumerateDirectories(saves))
            {
                token.ThrowIfCancellationRequested();
                string name = Path.GetFileName(folder);
                if (name.StartsWith('.') || new DirectoryInfo(folder).LinkTarget != null) continue;
                var file = new FileInfo(Path.Combine(folder, "level.dat"));
                if (!file.Exists || file.LinkTarget != null) continue;
                WorldMetadataInfo? info = null;
                try
                {
                    info = WorldMetadataFiles.Read(folder, false, CheckMetadata);
                }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or OverflowException)
                { /* Damaged worlds must remain accessible for backup and recovery. */ }
                var label = info?.Name?.ReplaceLineEndings(" ").Trim();
                worlds.Add(new(folder, string.IsNullOrWhiteSpace(label) ? name : label,
                    info != null && info.LastPlayedUtc != default ? info.LastPlayedUtc : file.LastWriteTimeUtc,
                    info?.VersionName, byWorld[name].ToArray()));
            }
        }
        return new(worlds.OrderByDescending(w => w.PlayedUtc).ThenBy(w => w.Name, StringComparer.CurrentCultureIgnoreCase).ToArray(), archives);
    }

    public static void CheckMetadata(string root, string path)
    {
        string file = Child(root, Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/'));
        if (!OperatingSystem.IsWindows() && File.Exists(file)) using (LauncherWorkspace.OpenRegularFile(file)) { }
    }

    public static string[] ArchivesIn(string directory, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Directory.Exists(directory)) return [];
        var files = new List<FileInfo>();
        foreach (var file in new DirectoryInfo(directory).EnumerateFiles("*.zip"))
        {
            token.ThrowIfCancellationRequested();
            if (file.LinkTarget == null && !file.Name.StartsWith('.')) files.Add(file);
        }
        return files.OrderByDescending(f => f.LastWriteTimeUtc).Select(f => f.FullName).ToArray();
    }
}

// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Threading;
using MeloongCore;
using Newtonsoft.Json;
using PCLLF.Presentation.Shell;

namespace PCL;

internal enum NeuroSinger { Local, Neuro, Evil, Duet }
internal enum NeuroMusicSection { Discover, Neuro, Evil, Duet, Originals, Local, Favorites, Playlists, Recent, Settings }
internal enum NeuroMusicSort { Default, Title, Reverse, Artist }

// Small per-installation index. Files remain where the user chose them; a
// playlist edit never writes to, moves, or deletes an audio file.
internal sealed class NeuroMusicLibrary
{
    internal const string Karaoke = "https://neurokaraoke.com/";
    internal static readonly StringComparer PathsEqual = StringComparer.OrdinalIgnoreCase;
    private static readonly Lazy<NeuroMusicLibrary> Instance = new(() =>
        new NeuroMusicLibrary(Path.Combine(Paths.Base, "PCL", "NeuroMusic.json")));
    internal static NeuroMusicLibrary Current => Instance.Value;
    private const int RecentLimit = 50;
    private const int FileLimit = 8 * 1024 * 1024;
    private const int DefaultCacheMiB = 8;
    internal static ReadOnlySpan<int> CacheLimitsMiB => [0, 4, 8, 16, 32];
    internal static string DefaultDownloadFolder => Path.Combine(Paths.Base, "PCL", "MusicDownloads");

    private sealed class Catalog
    {
        public List<string> Imports = new();
        public HashSet<string> Favorites = new(PathsEqual);
        public List<string> Recent = new();
        public Dictionary<string, List<string>> Lists = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, NeuroSinger> Artists = new(PathsEqual);
        public HashSet<string> Originals = new(PathsEqual);
        public HashSet<string> Covers = new(PathsEqual);
        public NeuroMusicSort Sort;
        public HashSet<Guid> CatalogFavorites = new();
        public List<Guid> CatalogRecent = new();
        public bool Online;
        public bool RememberHistory = true;
        public int CacheLimitMiB = DefaultCacheMiB;
        public string? DownloadFolder;
    }

    private readonly string file;
    private Catalog data = new();
    private bool invalid;
    private bool errorReported;
    internal bool Online => data.Online;
    internal int CacheLimitMiB => data.CacheLimitMiB;
    internal bool RememberHistory => data.RememberHistory;
    internal bool HasHistory => data.Recent.Count > 0 || data.CatalogRecent.Count > 0;
    internal string DownloadFolder => data.DownloadFolder ?? DefaultDownloadFolder;
    internal bool UsesDefaultDownloadFolder => data.DownloadFolder is null;
    internal NeuroMusicSort Sort => data.Sort;
    internal IEnumerable<string> Playlists => data.Lists.Keys;
    internal event Action? Changed;

    internal NeuroMusicLibrary(string path)
    {
        file = path;
        try {
            if (!File.Exists(file)) return;
            if (new FileInfo(file).Length > FileLimit) throw new InvalidDataException("音乐库索引过大。");
            var saved = JsonConvert.DeserializeObject<Catalog>(File.ReadAllText(file),
                new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore, MaxDepth = 8 })
                ?? throw new InvalidDataException("音乐库内容无效。");
            saved.Lists = new(saved.Lists.Where(entry => entry.Value != null), StringComparer.OrdinalIgnoreCase);
            saved.Favorites = new(saved.Favorites, PathsEqual);
            saved.Artists = new(saved.Artists, PathsEqual);
            saved.Originals = new(saved.Originals, PathsEqual);
            saved.Covers = new(saved.Covers, PathsEqual);
            if (!Enum.IsDefined(saved.Sort)) saved.Sort = NeuroMusicSort.Default;
            saved.Recent = saved.Recent.Take(RecentLimit).ToList();
            saved.CatalogRecent = (saved.CatalogRecent ?? new List<Guid>())
                .Where(id => id != Guid.Empty).Distinct().Take(RecentLimit).ToList();
            if (!CacheLimitsMiB.Contains(saved.CacheLimitMiB)) saved.CacheLimitMiB = DefaultCacheMiB;
            if (string.IsNullOrWhiteSpace(saved.DownloadFolder)) saved.DownloadFolder = null;
            data = saved;
        } catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException) {
            invalid = true;
            Logger.Warn(ex, "无法读取 Neuro Music 索引，保留原文件", LogBehavior.None);
        }
    }

    internal event Action? HistoryUpdated;
    internal static void RecordStart(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || ModMain.FrmMain is not { } window || window.GlassPreviewState != null) return;
        if (MusicTrack.TryOnlineKey(path, out var songId)) {
            window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => Current.RecordCatalog(songId)));
            return;
        }
        window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => Current.Record(path)));
    }

    internal static NeuroSinger Classify(string path) => Current.Singer(path);
    internal NeuroSinger Singer(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return NeuroSinger.Local;
        if (data.Artists.TryGetValue(path, out var who) && Enum.IsDefined(who)) return who;
        var name = Path.GetFileNameWithoutExtension(path);
        // Only immediate category folders and the song name count. The launcher
        // itself commonly lives under a folder called NeurosamaTheme.
        string? folder = Path.GetFileName(Path.GetDirectoryName(path));
        if (Has(name, "合唱") || Has(name, "duet") || Has(name, "twins") ||
            (Has(name, "evil") && Has(name, "neuro") &&
                (name.IndexOf("neuro", StringComparison.OrdinalIgnoreCase) < name.IndexOf("evil", StringComparison.OrdinalIgnoreCase)
                 || name.IndexOfAny(['&', '+', '×']) >= 0))) return NeuroSinger.Duet;
        if (Has(name, "evil") || Has(name, "小邪")) return NeuroSinger.Evil;
        if (Has(name, "neuro") || Has(name, "小牛")) return NeuroSinger.Neuro;
        return folder?.ToLowerInvariant() switch {
            "neuro" or "neuro-sama" or "neurosama" => NeuroSinger.Neuro,
            "evil" or "evil neuro" or "evil-neuro" => NeuroSinger.Evil,
            "duet" or "twins" or "合唱" => NeuroSinger.Duet,
            _ => NeuroSinger.Local
        };
        static bool Has(string text, string part) => text.Contains(part, StringComparison.OrdinalIgnoreCase);
    }

    internal static string Name(NeuroSinger singer) => singer switch {
        NeuroSinger.Neuro => "Neuro", NeuroSinger.Evil => "Evil", NeuroSinger.Duet => "双子合唱", _ => "本地音乐"
    };

    internal bool Favorite(string path) => data.Favorites.Contains(path);
    internal bool Original(string path)
    {
        if (data.Covers.Contains(path)) return false;
        if (data.Originals.Contains(path)) return true;
        string? folder = Path.GetFileName(Path.GetDirectoryName(path));
        return folder is "原创" or "原创曲" || PathsEqual.Equals(folder, "Originals") ||
            Path.GetFileNameWithoutExtension(path).Contains("[原创]", StringComparison.Ordinal);
    }
    internal bool InPlaylist(string list, string path) => data.Lists.TryGetValue(list, out var songs) && songs.Contains(path, PathsEqual);

    internal string[] ImportedPaths() => data.Imports.ToArray();

    internal string[] Tracks(IReadOnlyList<string> local, NeuroMusicSection section, string? playlist)
    {
        // Untrusted paths from the index are never opened as network resources.
        var all = local.Distinct(PathsEqual).ToArray();
        IEnumerable<string> result = all;
        switch (section) {
            case NeuroMusicSection.Neuro: result = all.Where(s => Singer(s) == NeuroSinger.Neuro); break;
            case NeuroMusicSection.Evil: result = all.Where(s => Singer(s) == NeuroSinger.Evil); break;
            case NeuroMusicSection.Duet: result = all.Where(s => Singer(s) == NeuroSinger.Duet); break;
            case NeuroMusicSection.Originals: result = all.Where(Original); break;
            case NeuroMusicSection.Favorites: result = all.Where(Favorite); break;
            case NeuroMusicSection.Playlists:
            case NeuroMusicSection.Recent:
                var available = all.ToHashSet(PathsEqual);
                var saved = section == NeuroMusicSection.Recent ? data.Recent :
                    playlist != null && data.Lists.TryGetValue(playlist, out var tracks) ? tracks : new List<string>();
                result = saved.Where(available.Contains);
                break;
            case NeuroMusicSection.Discover:
                // Personal selections precede the rest of the local collection.
                result = all.OrderByDescending(Favorite).ThenByDescending(Original)
                    .ThenBy(s => Singer(s) == NeuroSinger.Local);
                break;
        }
        return result.ToArray();
    }

    internal void Record(string path)
    {
        if (!RememberHistory) return;
        if (data.Recent.Count > 0 && PathsEqual.Equals(data.Recent[0], path)) return;
        data.Recent.RemoveAll(p => PathsEqual.Equals(p, path));
        data.Recent.Insert(0, path);
        if (data.Recent.Count > RecentLimit) data.Recent.RemoveRange(RecentLimit, data.Recent.Count - RecentLimit);
        Save(notify: false);
        HistoryUpdated?.Invoke();
    }

    internal void RecordCatalog(Guid id)
    {
        if (!RememberHistory || id == Guid.Empty) return;
        if (data.CatalogRecent.Count > 0 && data.CatalogRecent[0] == id) return;
        data.CatalogRecent.Remove(id);
        data.CatalogRecent.Insert(0, id);
        if (data.CatalogRecent.Count > RecentLimit) data.CatalogRecent.RemoveRange(RecentLimit, data.CatalogRecent.Count - RecentLimit);
        Save(notify: false);
        HistoryUpdated?.Invoke();
    }

    internal int Import(IEnumerable<string> paths, NeuroSinger? singer, bool original, string? playlist)
    {
        int added = 0;
        foreach (string path in paths.Distinct(PathsEqual)) {
            if (!ModMusic.MusicIsLocalTrack(path)) continue;
            if (!data.Imports.Contains(path, PathsEqual)) data.Imports.Add(path);
            if (singer.HasValue) data.Artists[path] = singer.Value;
            if (original) { data.Covers.Remove(path); data.Originals.Add(path); }
            if (playlist != null && data.Lists.TryGetValue(playlist, out var songs) && !songs.Contains(path, PathsEqual)) songs.Add(path);
            added++;
        }
        if (added > 0) Save();
        return added;
    }

    internal void ToggleFavorite(string path) { if (!data.Favorites.Remove(path)) data.Favorites.Add(path); Save(); }
    internal void ToggleOriginal(string path)
    {
        if (Original(path)) { data.Originals.Remove(path); data.Covers.Add(path); }
        else { data.Covers.Remove(path); data.Originals.Add(path); }
        Save();
    }
    internal void Tag(string path, NeuroSinger singer) { data.Artists[path] = singer; Save(); }
    internal bool Rename(string? oldName, string? proposed)
    {
        string name = proposed?.Trim() ?? "";
        if (name.Length is 0 or > 60 || name.Any(char.IsControl) || data.Lists.ContainsKey(name)) return false;
        List<string> songs = new();
        if (oldName != null && !data.Lists.Remove(oldName, out songs!)) return false;
        data.Lists.Add(name, songs);
        Save();
        return true;
    }
    internal void Delete(string name) { if (data.Lists.Remove(name)) Save(); }
    internal void ToggleInPlaylist(string name, string path)
    {
        if (!data.Lists.TryGetValue(name, out var songs)) return;
        if (songs.RemoveAll(p => PathsEqual.Equals(p, path)) == 0) songs.Add(path);
        Save();
    }
    internal void Move(string name, string path, int step)
    {
        if (!data.Lists.TryGetValue(name, out var songs)) return;
        int i = songs.FindIndex(p => PathsEqual.Equals(p, path)), j = i + step;
        if (i < 0 || j < 0 || j >= songs.Count) return;
        (songs[i], songs[j]) = (songs[j], songs[i]);
        data.Sort = NeuroMusicSort.Default;
        Save();
    }
    internal void RemoveImport(string path) { data.Imports.RemoveAll(p => PathsEqual.Equals(p, path)); Save(); }
    internal bool Imported(string path) => data.Imports.Contains(path, PathsEqual);
    internal void SetSort(NeuroMusicSort sort) { data.Sort = sort; Save(); }
    internal bool IsCatalogFavorite(Guid id) => data.CatalogFavorites.Contains(id);
    internal IReadOnlyList<Guid> CatalogRecentIds => data.CatalogRecent.ToArray();
    internal void ToggleCatalogFavorite(Guid id)
    {
        if (!data.CatalogFavorites.Remove(id)) data.CatalogFavorites.Add(id);
        Save(notify: false);
    }

    internal void SetOnline(bool enabled) { data.Online = enabled; Save(); }
    internal void SetRememberHistory(bool enabled)
    {
        if (data.RememberHistory == enabled) return;
        data.RememberHistory = enabled;
        Save(notify: false);
        HistoryUpdated?.Invoke();
    }

    internal void ClearHistory()
    {
        data.Recent.Clear();
        data.CatalogRecent.Clear();
        Save(notify: false);
        HistoryUpdated?.Invoke();
    }
    internal void SetCacheLimit(int mebibytes)
    {
        if (!CacheLimitsMiB.Contains(mebibytes)) throw new ArgumentOutOfRangeException(nameof(mebibytes));
        if (data.CacheLimitMiB == mebibytes) return;
        data.CacheLimitMiB = mebibytes;
        Save(notify: false);
    }

    internal bool SetDownloadFolder(string? path, out string error)
    {
        error = "";
        if (path != null) {
            if (!TryDownloadFolder(path, false, out var full, out error)) return false;
            path = PathsEqual.Equals(full, DefaultDownloadFolder) ? null : full;
        }
        // A null override keeps the default relative to the portable launcher.
        if (PathsEqual.Equals(data.DownloadFolder, path)) return true;
        data.DownloadFolder = path;
        Save();
        return true;
    }

    // Revalidate the saved path at the point of use. A drive may be replaced or
    // a directory turned into a junction after the user picked it.
    internal static bool TryDownloadFolder(string? path, bool create, out string fullPath, out string error)
    {
        fullPath = "";
        error = "请选择本地磁盘上的文件夹。";
        path ??= DefaultDownloadFolder;
        if (path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1] != ':' ||
            path[2] is not ('\\' or '/') || path.IndexOf(':', 2) >= 0) return false;
        try {
            string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (folder.Length <= 3 || new DriveInfo(folder[..3]).DriveType is not
                (DriveType.Fixed or DriveType.Removable or DriveType.Ram)) return false;

            // "Clear background music" owns PCL\Musics recursively.
            string local = Path.GetFullPath(Path.Combine(Paths.Base, "PCL", "Musics")) + "\\";
            if ((folder + "\\").StartsWith(local, StringComparison.OrdinalIgnoreCase) ||
                local.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase)) {
                error = @"请选择与 PCL\Musics 互不包含的独立文件夹。";
                return false;
            }

            string current = folder[..3];
            foreach (var part in folder[3..].Split('\\')) {
                if (part.EndsWith('.') || part.EndsWith(' ')) return false;
                current = Path.Combine(current, part);
                FileAttributes attributes;
                try { attributes = File.GetAttributes(current); }
                catch (Exception ex) when (create && ex is FileNotFoundException or DirectoryNotFoundException) {
                    Directory.CreateDirectory(current);
                    attributes = File.GetAttributes(current);
                }
                if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Offline)) != FileAttributes.Directory) {
                    error = "路径中包含同名文件、链接或脱机目录，请选择其他本地文件夹。";
                    return false;
                }
            }
            fullPath = folder;
            error = "";
            return true;
        } catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException or UnauthorizedAccessException or System.Security.SecurityException) {
            error = "下载目录不可用，请检查磁盘、文件夹和访问权限。";
            return false;
        }
    }

    internal bool OpenKaraoke(Action<string> open)
    {
        if (!Online) return false;
        open(Karaoke);
        return true;
    }

    private void Save(bool notify = true)
    {
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            if (invalid) throw new InvalidDataException("无法保存音乐库，请检查原索引文件。");
            var text = JsonConvert.SerializeObject(data);
            if (Encoding.UTF8.GetByteCount(text) > FileLimit) throw new IOException("音乐库索引过大。");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(temp, text, new UTF8Encoding(false));
            File.Move(temp, file, true);
        } catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException) {
            Logger.Warn(ex, "保存 Neuro Music 失败", LogBehavior.None);
            if (!errorReported) ModMain.Hint("音乐库暂时无法保存，本次更改仅在当前会话有效。", ModMain.HintType.Red);
            errorReported = true;
        } finally {
            try { File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        if (notify) Changed?.Invoke();
    }
}

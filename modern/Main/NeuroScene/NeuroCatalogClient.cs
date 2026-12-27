// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PCLLF.Presentation.Shell;

namespace PCL;

// Keep searchable metadata plus a validated storage-relative audio path. Full
// media URLs, arbitrary origins and authentication are not part of the model.
internal sealed record NeuroCatalogSong(Guid Id, string Title, NeuroSinger Singer, string Artist,
    string Performer, int Duration, int Plays, DateTime? Date, bool Original, string? AudioPath = null);
// Keep the row identity stable across searches. Only the dispatcher changes
// the display number; queue preparation uses the immutable fields below.
internal sealed class NeuroCatalogItem(NeuroMusicPage page, NeuroCatalogSong song, string? localFile)
{
    internal NeuroMusicPage Page { get; } = page;
    internal NeuroCatalogSong Song { get; } = song;
    internal string? LocalFile { get; } = localFile;
    internal int Index { get; set; }
    internal bool IsLocal => !string.IsNullOrWhiteSpace(LocalFile);
}

internal sealed class NeuroCatalogClient : IDisposable
{
    private const string Endpoint = "https://api.neurokaraoke.com/api/songs";
    private const int MaxBytes = 12 * 1024 * 1024, MaxRecords = 10000;
    private const int MaxText = 300, MaxNames = 10, MaxCredits = MaxText * MaxNames + MaxNames - 1;
    private readonly HttpClient client;

    internal NeuroCatalogClient() : this(new HttpClientHandler {
        AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All
    }) { }

    internal NeuroCatalogClient(HttpMessageHandler transport)
    {
        client = new HttpClient(transport) { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = MaxBytes };
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PCL-Living-Fork/" + ModBase.ReleaseBaselineVersion);
    }

    internal async Task<NeuroCatalogSong[]> ReadAsync(CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var cancel = timeout.Token;
        var seen = new HashSet<Guid>();
        var result = new List<NeuroCatalogSong>();
        int consumed = 0, bytes = 0;
        // GET currently returns just 100 entries. POST returns a paged envelope.
        // One public catalog request normally covers the whole library. If the
        // server caps the size, follow its pages, never a server-provided URL.
        for (int page = 0; page < 32; page++) {
            cancel.ThrowIfCancellationRequested();
            using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint) {
                Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { page, pageSize = 5000,
                    sortBy = "KaraokeDate", sortDesc = true }), Encoding.UTF8, "application/json")
            };
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (!string.Equals(response.Content.Headers.ContentType?.MediaType, "application/json", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("在线曲库未返回 JSON。");
            if (response.Content.Headers.ContentLength > MaxBytes - bytes) throw new InvalidDataException("在线曲库响应过大。");
            await response.Content.LoadIntoBufferAsync(MaxBytes - bytes, cancel).ConfigureAwait(false);
            var data = await response.Content.ReadAsByteArrayAsync(cancel).ConfigureAwait(false);
            bytes += data.Length;
            using var document = JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = 32 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("items", out var items) ||
                items.ValueKind != JsonValueKind.Array || !root.TryGetProperty("totalCount", out var count) ||
                count.ValueKind != JsonValueKind.Number || !count.TryGetInt32(out int total) ||
                total is < 0 or > MaxRecords || consumed + items.GetArrayLength() > MaxRecords ||
                (root.TryGetProperty("page", out var number) && (number.ValueKind != JsonValueKind.Number ||
                    !number.TryGetInt32(out int actual) || actual != page)))
                throw new InvalidDataException("在线曲库的分页格式已变更。");

            int previous = result.Count;
            foreach (var row in items.EnumerateArray()) {
                cancel.ThrowIfCancellationRequested();
                if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty("id", out var key) ||
                    key.ValueKind != JsonValueKind.String || !key.TryGetGuid(out var id) || id == Guid.Empty ||
                    seen.Contains(id) || !row.TryGetProperty("title", out var label)) continue;
                string title = Text(label);
                if (title.Length == 0) continue;
                var performers = Names(row, "coverArtists");
                var original = Names(row, "originalArtists");
                bool neuro = performers.Any(n => HasArtist(n, true));
                bool evil = performers.Any(n => HasArtist(n, false));
                bool ownSong = original.Any(n => neuro && HasArtist(n, true) || evil && HasArtist(n, false));
                var singer = neuro && evil ? NeuroSinger.Duet : neuro ? NeuroSinger.Neuro : evil ? NeuroSinger.Evil : NeuroSinger.Local;
                var date = row.TryGetProperty("streamDate", out var stamp) && stamp.ValueKind == JsonValueKind.String &&
                    stamp.TryGetDateTime(out var dt) ? dt : (DateTime?)null;
                seen.Add(id);
                result.Add(new NeuroCatalogSong(id, title, singer, string.Join("、", original), string.Join("、", performers),
                    Number(row, "duration"), Number(row, "playCount"), date, ownSong, AudioPath(row)));
            }
            consumed += items.GetArrayLength();
            if (page > 0 && result.Count == previous && items.GetArrayLength() > 0 ||
                consumed < total && items.GetArrayLength() == 0 || total > 0 && result.Count == 0)
                throw new InvalidDataException("在线曲库没有返回新的有效记录。");
            if (consumed >= total) return result.ToArray();
        }
        throw new InvalidDataException("曲库分页数量超出限制。");
    }

    private static bool HasArtist(string value, bool neuro)
    {
        foreach (var name in value.Split(['&', '×', '+', '/', '、'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)) {
            string key = name.ToLowerInvariant();
            if (neuro ? key is "neuro" or "neuro-sama" or "neurosama" or "neuro v1" or "neuro v2" or "neuro v3"
                : key is "evil" or "evil neuro" or "evil-neuro" or "evil neuro-sama") return true;
        }
        return false;
    }
    private static string Text(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String) return "";
        string s = value.GetString()?.Trim() ?? "";
        return s.Length > MaxText || s.Any(char.IsControl) ? "" : s;
    }
    private static string[] Names(JsonElement row, string field)
    {
        if (!row.TryGetProperty(field, out var values)) return [];
        if (values.ValueKind == JsonValueKind.String) return [Text(values)];
        return values.ValueKind == JsonValueKind.Array ?
            values.EnumerateArray().Take(MaxNames).Select(Text).Where(s => s.Length > 0).ToArray() : [];
    }
    private static int Number(JsonElement row, string field) =>
        row.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.Number &&
            value.TryGetInt32(out int n) && n >= 0 ? n : 0;
    private static string? AudioPath(JsonElement row) {
        if (!row.TryGetProperty("absolutePath", out var value) || value.ValueKind != JsonValueKind.String) return null;
        return MusicRemoteAudio.TryNormalizePath(value.GetString(), out string path, out _) ? path : null;
    }

    // This file contains only our small typed records. It stores a validated
    // storage-relative audio path, never a full media URL or a raw response.
    private static string IndexPath => Path.Combine(MeloongCore.Paths.Base, "PCL", "NeuroCatalog.v2.json");
    internal static NeuroCatalogSong[]? Cached(bool allowStale, CancellationToken token = default)
    {
        try {
            token.ThrowIfCancellationRequested();
            var file = new FileInfo(IndexPath);
            if (!file.Exists || file.Length is <= 0 or > 4194304 || (file.Attributes & FileAttributes.ReparsePoint) != 0) return null;
            var age = DateTime.UtcNow - file.LastWriteTimeUtc;
            if (!allowStale && (age < TimeSpan.Zero || age >= TimeSpan.FromHours(6))) return null;
            using var stream = file.OpenRead();
            var songs = System.Text.Json.JsonSerializer.Deserialize<NeuroCatalogSong[]>(stream);
            if (songs is not { Length: > 0 and <= MaxRecords }) return null;
            var seen = new HashSet<Guid>(songs.Length);
            foreach (var song in songs) {
                token.ThrowIfCancellationRequested();
                if (song == null || song.Id == Guid.Empty || !seen.Add(song.Id) ||
                    string.IsNullOrWhiteSpace(song.Title) || song.Title.Length > MaxText ||
                    song.Performer is null or { Length: > MaxCredits } || song.Artist is null or { Length: > MaxCredits } ||
                    song.Plays < 0 || song.Duration < 0 || !Enum.IsDefined(song.Singer) ||
                    !string.IsNullOrEmpty(song.AudioPath) && !MusicRemoteAudio.TryNormalizePath(song.AudioPath, out _, out _))
                    return null;
            }
            return songs;
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return null; }
    }

    internal static void Store(NeuroCatalogSong[] songs, CancellationToken token)
    {
        if (songs.Length == 0) return;
        token.ThrowIfCancellationRequested();
        string path = IndexPath, temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                System.Text.Json.JsonSerializer.Serialize(output, songs);
                if (output.Length > 4194304) return;
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, path, true);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            // Read-only installations can still browse the in-memory index.
        } finally {
            try { File.Delete(temp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    public void Dispose() => client.Dispose();
}

/// <summary>Builds the runtime descriptor for a catalogue row. Matched local files
/// win; otherwise the stable catalogue UUID addresses the approved online source.</summary>
internal static class NeuroCatalogPlayback {
    internal static MusicTrack? TrackFor(NeuroCatalogItem item) {
        var song = item.Song;
        var duration = TimeSpan.FromSeconds(Math.Max(0, song.Duration));
        string performer = song.Singer.ToString();
        if (item.IsLocal)
            return new MusicTrack(item.LocalFile!, Path.GetFileNameWithoutExtension(item.LocalFile!), song.Artist,
                MusicSourceType.Local, duration, null, performer);
        if (!MusicRemoteAudio.TryNormalizePath(song.AudioPath, out _, out Uri uri)) return null;
        return new MusicTrack(MusicTrack.OnlineKey(song.Id), song.Title, song.Artist,
            MusicSourceType.Online, duration, uri.AbsoluteUri, performer);
    }

    // Both the response and the disk cache have already checked AudioPath.
    // Leave descriptor allocation and the final source check to TrackFor.
    internal static bool IsPlayable(NeuroCatalogItem item) => item.IsLocal || !string.IsNullOrEmpty(item.Song.AudioPath);

    internal static bool IsCurrent(NeuroCatalogItem item) {
        var current = ModMusic.MusicCurrentPath;
        if (item.IsLocal) return string.Equals(current, item.LocalFile, StringComparison.OrdinalIgnoreCase);
        return IsPlayable(item) && MusicTrack.TryOnlineKey(current, out var id) && id == item.Song.Id;
    }
}

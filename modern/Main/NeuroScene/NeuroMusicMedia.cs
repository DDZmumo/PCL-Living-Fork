// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PCL;

/// <summary>Local metadata only. No player, shell thumbnail service or URI-based decoder.</summary>
internal static class NeuroMusicMedia
{
    const int MaxPictureBytes = 8 * 1024 * 1024, MaxTagBytes = 16 * 1024 * 1024, MaxSide = 240;
    static readonly SemaphoreSlim Workers = new(2);
    static readonly Cache<BitmapSource?> Covers = new(24, ReadCover, null);
    static readonly Cache<NeuroLyrics> Lyrics = new(8, ReadLyrics, NeuroLyrics.Empty);
    static readonly Cache<(string, string)> Tags = new(64, ReadTags, ("", ""));
    static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static Task<BitmapSource?> CoverAsync(string path) => Covers.Get(path);
    internal static Task<NeuroLyrics> LyricsAsync(string path) => Lyrics.Get(path);
    internal static Task<(string Title, string Artist)> TagsAsync(string path) => Tags.Get(path);

    internal static void Trim()
    {
        Covers.Clear();
        Lyrics.Clear();
        Tags.Clear();
    }

    // Cache by canonical file path, never by list index or display name. Share
    // in-flight work and discard queued requests evicted during fast scrolling.
    sealed class Cache<T>(int capacity, Func<string, T> load, T empty)
    {
        readonly Dictionary<string, (long Started, Task<T> Task)> items = new(StringComparer.OrdinalIgnoreCase);

        internal Task<T> Get(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return Task.FromResult(empty);
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) path = path[4..];
            if (!Path.IsPathFullyQualified(path) || path.Length < 4 || !char.IsAsciiLetter(path[0]) ||
                path[1] != ':' || path.IndexOf(':', 2) >= 0) return Task.FromResult(empty);
            try { path = Path.GetFullPath(path); }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { return Task.FromResult(empty); }

            lock (items) {
                long now = Environment.TickCount64;
                if (items.TryGetValue(path, out var existing)) {
                    if (!existing.Task.IsCompleted || now - existing.Started < 30_000) return existing.Task;
                    items.Remove(path);
                }
                if (items.Count >= capacity) items.Remove(System.Linq.Enumerable.MinBy(items, pair => pair.Value.Started).Key);
                Task<T>? work = null;
                work = Task.Run(async () => {
                    await Workers.WaitAsync().ConfigureAwait(false);
                    try {
                        lock (items) {
                            if (!items.TryGetValue(path, out var current) || current.Task != work) return empty;
                        }
                        return IsLocalDirectory(path) ? load(path) : empty;
                    } catch (Exception ex) when (ex is not OutOfMemoryException) {
                        // Unreadable or changing files must not interrupt playback.
                        return empty;
                    } finally {
                        Workers.Release();
                    }
                });
                items[path] = (now, work);
                return work;
            }
        }

        internal void Clear() { lock (items) items.Clear(); }
    }

    static bool IsLocalDirectory(string path)
    {
        if (new DriveInfo(path[..3]).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram)) return false;
        // Walk from the root to avoid following a directory junction to a share.
        for (int i = path.IndexOf('\\', 3); i >= 0; i = path.IndexOf('\\', i + 1))
            if ((File.GetAttributes(path[..i]) & FileAttributes.ReparsePoint) != 0) return false;
        return true;
    }

    static FileStream? Open(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists || (file.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0) return null;
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    }

    static BitmapSource? ReadCover(string path)
    {
        if (Sidecar(Path.ChangeExtension(path, null)) is { } own) return own;
        try {
            using var stream = Open(path);
            if (stream != null && ReadMetadata(stream) is { Length: > 0 } tag) {
                stream.Position = tag.Offset;
                if (Decode(stream, tag.Length) is { } art) return art;
            }
        } catch (Exception ex) when (ex is not OutOfMemoryException) { }
        string directory = Path.GetDirectoryName(path)!;
        return Sidecar(Path.Combine(directory, "cover")) ?? Sidecar(Path.Combine(directory, "folder"));
    }

    static BitmapSource? Sidecar(string basename)
    {
        foreach (string ext in new[] { ".jpg", ".png", ".jpeg" }) {
            try {
                using var stream = Open(basename + ext);
                if (stream is { Length: > 0 and <= MaxPictureBytes } &&
                    Decode(stream, (int)stream.Length) is { } image) return image;
            } catch (Exception ex) when (ex is not OutOfMemoryException) { }
        }
        return null;
    }

    static BitmapSource? Decode(Stream file, int length)
    {
        if (length is < 16 or > MaxPictureBytes) return null;
        byte[] bytes = new byte[length];
        file.ReadExactly(bytes);
        using var data = new MemoryStream(bytes, writable: false);
        const BitmapCreateOptions flags = BitmapCreateOptions.IgnoreColorProfile;
        // Only built-in JPEG/PNG decoders, and inspect dimensions before decoding pixels.
        BitmapDecoder decoder;
        if (bytes.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
            decoder = new PngBitmapDecoder(data, flags, BitmapCacheOption.None);
        else if (bytes[0] == 0xff && bytes[1] == 0xd8)
            decoder = new JpegBitmapDecoder(data, flags, BitmapCacheOption.None);
        else return null;
        var frame = decoder.Frames[0];
        int w = frame.PixelWidth, h = frame.PixelHeight;
        if (w is < 1 or > 8192 || h is < 1 or > 8192 || w * h > 16_777_216) return null;

        data.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = flags;
        image.StreamSource = data;
        if (w >= h) image.DecodePixelWidth = Math.Min(MaxSide, w);
        else image.DecodePixelHeight = Math.Min(MaxSide, h);
        image.EndInit();
        // Detach the thumbnail from the original stream and compressed bytes.
        var thumb = new WriteableBitmap(image);
        thumb.Freeze();
        return thumb;
    }

    static (string, string) ReadTags(string path)
    {
        using var stream = Open(path);
        if (stream == null) return ("", "");
        var tag = ReadMetadata(stream);
        return (tag.Title ?? "", tag.Artist ?? "");
    }

    struct Metadata
    {
        internal string? Title, Artist;
        internal long Offset;
        internal int Length;
    }

    // Only inspect small frame prefixes. Skip audio and image payloads until
    // the caller actually asks for the cover, even for multi-megabyte APICs.
    static Metadata ReadMetadata(FileStream file)
    {
        Span<byte> header = stackalloc byte[10];
        if (file.Length < header.Length) return default;
        file.ReadExactly(header);
        if (header.StartsWith("fLaC"u8)) return ReadFlac(file);
        if (!header.StartsWith("ID3"u8) || header[3] is < 2 or > 4 || (header[5] & 0x80) != 0) return default;
        int version = header[3], length = SyncSize(header[6..]);
        if (length is <= 0 or > MaxTagBytes || file.Length < length + 10) return default;
        long end = 10L + length;
        if ((header[5] & 0x40) != 0) {
            if (version == 2 || length < 4) return default;
            file.ReadExactly(header[..4]);
            int skip = version == 4 ? SyncSize(header) : BinaryPrimitives.ReadInt32BigEndian(header);
            if (skip is < 0 or > MaxTagBytes) return default;
            file.Position = (version == 4 ? 10L : 14L) + skip;
        }
        Metadata result = default;
        int headerSize = version == 2 ? 6 : 10;
        Span<byte> buffer = stackalloc byte[4096];
        for (int i = 0; i < 512 && file.Position <= end - headerSize; i++) {
            file.ReadExactly(header[..headerSize]);
            if (header[0] == 0) break;
            int size = version switch {
                2 => UInt24(header[3..]),
                3 => BinaryPrimitives.ReadInt32BigEndian(header[4..]),
                _ => SyncSize(header[4..])
            };
            long start = file.Position;
            if (size <= 0 || size > end - start) break;
            var id = header[..(version == 2 ? 3 : 4)];
            bool title = id.SequenceEqual("TIT2"u8) || id.SequenceEqual("TT2"u8);
            bool artist = id.SequenceEqual("TPE1"u8) || id.SequenceEqual("TP1"u8);
            bool picture = id.SequenceEqual("APIC"u8) || id.SequenceEqual("PIC"u8);
            if ((version == 2 || header[9] == 0) && (title || artist || picture)) {
                var data = buffer[..Math.Min(size, buffer.Length)];
                file.ReadExactly(data);
                if (picture) {
                    int index = version == 2 ? 4 : data[1..].IndexOf((byte)0) + 2;
                    // "-->" is a link to an external image, never embedded data.
                    if (index > 1 && index < data.Length && !data[1..].StartsWith("-->"u8) &&
                        (data[index] == 3 || result.Length == 0)) {
                        int step = data[0] is 1 or 2 ? 2 : 1;
                        for (int j = index + 1; j <= data.Length - step; j += step) {
                            if (data[j] != 0 || data[j + step - 1] != 0) continue;
                            int offset = j + step;
                            if (size - offset is > 0 and <= MaxPictureBytes) {
                                result.Offset = start + offset;
                                result.Length = size - offset;
                            }
                            break;
                        }
                    }
                } else {
                    string text = TextFrame(data);
                    if (title) result.Title = text;
                    else result.Artist = text;
                }
            }
            file.Position = start + size;
        }
        return result;
    }

    static Metadata ReadFlac(FileStream file)
    {
        file.Position = 4;
        Metadata result = default;
        Span<byte> header = stackalloc byte[4];
        for (int i = 0; i < 128 && file.Position <= file.Length - 4; i++) {
            file.ReadExactly(header);
            bool last = (header[0] & 128) != 0;
            long end = file.Position + UInt24(header[1..]);
            if (end > MaxTagBytes || end > file.Length) break;
            if ((header[0] & 127) == 6 && end - file.Position >= 32) {
                file.ReadExactly(header);
                bool front = BinaryPrimitives.ReadInt32BigEndian(header) == 3;
                for (int field = 0; field < 2; field++) {
                    if (file.Position > end - 4) return default;
                    file.ReadExactly(header);
                    int size = BinaryPrimitives.ReadInt32BigEndian(header);
                    if (size < 0 || size > end - file.Position) return default;
                    file.Position += size; // MIME type, description
                }
                if (file.Position > end - 20) return default;
                file.Position += 16; // width, height, depth, palette
                file.ReadExactly(header);
                int bytes = BinaryPrimitives.ReadInt32BigEndian(header);
                if (bytes is > 0 and <= MaxPictureBytes && bytes == end - file.Position && (front || result.Length == 0)) {
                    result = new Metadata { Offset = file.Position, Length = bytes };
                    if (front) break;
                }
            }
            if (last) break;
            file.Position = end;
        }
        return result;
    }

    static int UInt24(ReadOnlySpan<byte> data) => (data[0] << 16) | (data[1] << 8) | data[2];
    static int SyncSize(ReadOnlySpan<byte> data) =>
        (data[0] | data[1] | data[2] | data[3]) >= 128 ? -1 :
        (data[0] << 21) | (data[1] << 14) | (data[2] << 7) | data[3];

    static string TextFrame(ReadOnlySpan<byte> data)
    {
        var encoding = data[0] switch {
            0 => Encoding.Latin1,
            1 when data[1..].StartsWith(new byte[] { 0xfe, 0xff }) => Encoding.BigEndianUnicode,
            1 => Encoding.Unicode,
            2 => Encoding.BigEndianUnicode,
            _ => Encoding.UTF8
        };
        var text = encoding.GetString(data[1..]).Trim('\uFEFF', '\0', ' ', '\t', '\r', '\n');
        int end = text.IndexOf('\0');
        if (end >= 0) text = text[..end];
        return text.Length > 256 ? text[..256] : text;
    }

    static NeuroLyrics ReadLyrics(string path)
    {
        using var stream = Open(Path.ChangeExtension(path, ".lrc"));
        if (stream is not { Length: > 0 and <= 262144 }) return NeuroLyrics.Empty;
        byte[] bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        string text;
        if (bytes.AsSpan().StartsWith(new byte[] { 0xff, 0xfe })) text = Encoding.Unicode.GetString(bytes);
        else if (bytes.AsSpan().StartsWith(new byte[] { 0xfe, 0xff })) text = Encoding.BigEndianUnicode.GetString(bytes);
        else {
            try { text = StrictUtf8.GetString(bytes); }
            catch (DecoderFallbackException) {
                var chinese = CodePagesEncodingProvider.Instance.GetEncoding(54936) ?? Encoding.Default;
                text = chinese.GetString(bytes);
            }
        }
        return NeuroLyrics.Parse(text.TrimStart('\uFEFF'));
    }
}

internal sealed class NeuroLyrics
{
    internal static readonly NeuroLyrics Empty = new([], 0);
    readonly (long Milliseconds, string Line)[] lines;
    readonly int offset;

    NeuroLyrics((long, string)[] lines, int offset) => (this.lines, this.offset) = (lines, offset);

    internal static NeuroLyrics Parse(string text)
    {
        using var reader = new StringReader(text);
        var entries = new List<(long Milliseconds, string Line)>();
        int offset = 0;
        while (entries.Count < 8192 && reader.ReadLine() is { } line) {
            if (line.Length > 2048) continue;
            var rest = line.AsSpan().Trim();
            int first = entries.Count;
            while (entries.Count < 8192 && !rest.IsEmpty && rest[0] == '[') {
                int close = rest.IndexOf(']');
                if (close <= 0) break;
                var tag = rest[1..close].Trim();
                if (tag.StartsWith("offset:", StringComparison.OrdinalIgnoreCase)) {
                    if (int.TryParse(tag[7..].Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int delta))
                        offset = delta;
                } else if (TryTime(tag, out long ms)) {
                    entries.Add((ms, ""));
                } else if (entries.Count != first) break;
                rest = rest[(close + 1)..];
            }
            if (entries.Count == first) continue;
            string content = rest.Trim().ToString();
            for (int i = first; i < entries.Count; i++) entries[i] = (entries[i].Milliseconds, content);
        }
        return entries.Count == 0 ? Empty : new NeuroLyrics(entries.OrderBy(e => e.Milliseconds).ToArray(), offset);
    }

    static bool TryTime(ReadOnlySpan<char> value, out long ms)
    {
        ms = 0;
        int colon = value.IndexOf(':');
        if (colon is < 1 or > 6 || !int.TryParse(value[..colon], NumberStyles.None, CultureInfo.InvariantCulture, out int minutes))
            return false;
        var seconds = value[(colon + 1)..];
        int sep = seconds.IndexOfAny('.', ':', ',');
        var whole = sep < 0 ? seconds : seconds[..sep];
        if (whole.Length is < 1 or > 2 || !int.TryParse(whole, NumberStyles.None, CultureInfo.InvariantCulture, out int s) || s > 59)
            return false;
        int fraction = 0;
        if (sep >= 0) {
            var digits = seconds[(sep + 1)..];
            if (digits.Length is < 1 or > 3 || !int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int amount))
                return false;
            fraction = amount * (digits.Length == 1 ? 100 : digits.Length == 2 ? 10 : 1);
        }
        ms = (minutes * 60L + s) * 1000 + fraction;
        return true;
    }

    internal string At(TimeSpan time)
    {
        // A positive LRC offset advances the lyrics relative to the audio.
        long position = time.Ticks / TimeSpan.TicksPerMillisecond + offset;
        int low = 0, high = lines.Length;
        while (low < high) {
            int mid = (low + high) >> 1;
            if (lines[mid].Milliseconds <= position) low = mid + 1;
            else high = mid;
        }
        return low == 0 ? "" : lines[low - 1].Line;
    }
}

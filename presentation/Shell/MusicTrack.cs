// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;

namespace PCLLF.Presentation.Shell;

public enum MusicSourceType { Local, Online }

/// <summary>One queued track. Online identities are stable catalogue keys, never
/// temporary media URLs; AudioUrl is only held in memory for the active source.</summary>
public sealed class MusicTrack {
    public MusicTrack(string id, string title, string artist, MusicSourceType source, TimeSpan duration,
        string? audioUrl = null, string? performer = null) {
        Id = id ?? throw new ArgumentNullException(nameof(id));
        Title = string.IsNullOrWhiteSpace(title) ? id : title.Trim();
        Artist = artist ?? "";
        Source = source;
        Duration = duration < TimeSpan.Zero ? TimeSpan.Zero : duration;
        AudioUrl = audioUrl;
        Performer = performer;
    }
    public string Id { get; }
    public string Title { get; }
    public string Artist { get; }
    public MusicSourceType Source { get; }
    public TimeSpan Duration { get; }
    /// <summary>Approved HTTPS media URL for an online track. Never persisted in the library index.</summary>
    public string? AudioUrl { get; }
    public string? Performer { get; }

    public static string OnlineKey(Guid id) => "nk:" + id.ToString("D");

    public static bool TryOnlineKey(string? id, out Guid songId) {
        songId = Guid.Empty;
        if (string.IsNullOrEmpty(id) || id!.Length != 39 || !id.StartsWith("nk:", StringComparison.OrdinalIgnoreCase) ||
            !Guid.TryParse(id.Substring(3), out songId) || songId == Guid.Empty) {
            songId = Guid.Empty;
            return false;
        }
        return true;
    }
}

public sealed class MusicSourceResult {
    public MusicSourceResult(WaveStream reader, string? format = null) {
        Reader = reader ?? throw new ArgumentNullException(nameof(reader));
        Format = format;
    }
    public WaveStream Reader { get; }
    public string? Format { get; }
}

public interface IMusicSource {
    Task<MusicSourceResult> OpenAsync(MusicTrack track, CancellationToken cancellationToken);
}

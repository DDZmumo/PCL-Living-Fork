using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using MeloongCore;
using MeloongCore.Extensions;
using NAudio;
using NAudio.Wave;
using PCLCS;

namespace PCLLF.Presentation.Shell;

public enum MusicPlaybackState { Stop, Play, Pause }

/// <summary>LF's public fields remain the single authoritative state, read at their original call sites.</summary>
public sealed class MusicHost {
    public Func<List<string>?> All = null!, Waiting = null!;
    public Action<List<string>?> SetAll = null!, SetWaiting = null!;
    public Func<object?> Playback = null!;
    public Action<object?> SetPlayback = null!;
    public Func<string> BasePath = null!;
    public Func<string, bool> BooleanSetting = null!;
    public Func<string, int> IntegerSetting = null!;
    public Func<int, int, int> RandomInteger = null!;
    public Action<Action> Ui = null!, Thread = null!;
    public Action<Action, string, ThreadPriority> StartThread = null!;
    public Action RefreshSettings = null!;
    public Action<string, int, bool> Hint = null!;
}

// LF ModMusic.vb a3d54c9a898f79609b8715c0c4e4e06937ab974b (LF LICENCE).
// CE 1a7653127d578efdb2a9388999a3fdc67d9e49d5 ModMusic.cs was compared;
// LF's MediaFoundation fallback, volume timing, long device-failure wait and queue rules remain LF.
public sealed class MusicRuntime {
    private readonly MusicHost host;
    private readonly IMusicSource localSource;
    private readonly IMusicSource onlineSource;
    private Dictionary<string, MusicTrack> onlineTracks = new(StringComparer.OrdinalIgnoreCase);
    private int onlineRevision;
    private bool onlineDisabled;
    private int cacheLimit = 8;
    private MusicRewindStream? activeCache;
    private string current = "";
    public MusicRuntime(MusicHost host) : this(host, new LocalMusicSource(), new NeuroKaraokeMusicSource()) { }
    public MusicRuntime(MusicHost host, IMusicSource onlineSource) : this(host, new LocalMusicSource(), onlineSource) { }
    public MusicRuntime(MusicHost host, IMusicSource localSource, IMusicSource onlineSource) {
        this.host = host;
        this.localSource = localSource;
        this.onlineSource = onlineSource;
    }
    /// <summary>Name of the track in use (no extension), empty before anything has played.</summary>
    public string CurrentName => string.IsNullOrEmpty(current) ? "" : TrackName(current);
    /// <summary>Playback position of the track in use, 0–1.</summary>
    public double Progress { get; private set; }
    public long CacheBytes { get { lock (startGate) return activeCache?.CacheBytes ?? 0; } }
    public void SetCacheLimit(int mebibytes) {
        lock (startGate) {
            cacheLimit = Math.Clamp(mebibytes, 0, 32);
            activeCache?.SetCacheLimit(cacheLimit);
        }
    }
    public void ClearCache() { lock (startGate) activeCache?.ClearCache(); }
    // A selection never replaces the launcher's folder catalogue.
    private List<string>? selection;
    private List<string>? QueueTracks => selection ?? host.All();
    private bool playerClosed;
    public bool PlayerAvailable { get { lock (startGate) return !playerClosed && QueueTracks is { Count: > 0 }; } }
    public bool IsLoading {
        get { lock (startGate) return playbackRequest is { State: MusicPlaybackState.Play, HasSamples: false } request &&
            !request.Released.Task.IsCompleted; }
    }
    public int Count { get { lock (startGate) return QueueTracks?.Count ?? 0; } }
    public IReadOnlyList<string> Tracks { get { lock (startGate) return QueueTracks?.ToArray() ?? Array.Empty<string>(); } }
    public IReadOnlyList<string> Library { get { lock (startGate) return host.All()?.ToArray() ?? Array.Empty<string>(); } }
    public event Action<string>? TrackStarted;
    /// <summary>Full path of the track in use (empty before anything has played).</summary>
    public string CurrentPath => current;

    // The reader of the track in use, kept as object so no member touched before playback starts imports NAudio.
    private object? activeReader;
    // The first automatic start can be held (the glass shell holds it until its startup splash has finished).
    private readonly object startGate = new();
    private bool clearingLibrary;
    private int clearRevision;
    private PlaybackRequest? playbackRequest;
    private PlaybackRequest? parked;
    private bool gameActive, resumeAfterGame;
    private Task deviceReleased = Task.CompletedTask;
    private bool startHeld, startPending;

    private sealed class PlaybackRequest(string path, MusicPlaybackState state, Task previousDevice) {
        internal readonly string Path = path;
        internal readonly Task PreviousDevice = previousDevice;
        internal readonly TaskCompletionSource<bool> Released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly CancellationTokenSource Cancel = new();
        internal MusicPlaybackState State = state;
        internal bool Started;
        internal volatile bool HasSamples;
        internal bool Online;
        internal double? PendingSeek;
        internal TimeSpan SavedPosition, SavedDuration;
        internal void CancelWork() {
            try { Cancel.Cancel(); }
            catch (ObjectDisposedException) { }
        }
    }

    private void RetirePlayback() {
        var retiring = playbackRequest ?? parked;
        playbackRequest = null;
        parked = null;
        resumeAfterGame = false;
        startPending = false;
        retiring?.CancelWork();
        var playback = host.Playback();
        host.SetPlayback(null);
        activeReader = null;
        activeCache = null;
        if (playback is not null) {
            try { StopPlayback(playback); }
            catch (Exception error) { Logger.Warn(error, "停止背景音乐失败"); }
        }
    }
    /// <summary>Stop and dismiss the player without discarding the user's queue or library.
    /// The retiring worker still owns device disposal, just as it does during a track change.</summary>
    public void ClosePlayer() {
        lock (startGate) {
            clearRevision++; // Reject queue commits prepared before the close.
            playerClosed = true;
            activeCache?.SetCacheLimit(0);
            RetirePlayback();
            current = "";
            Progress = 0;
        }
        RefreshUi();
    }

    /// <summary>Holds the first automatic start (the track loads paused) until <see cref="ReleaseStart"/>.</summary>
    public void HoldStart() { lock (startGate) startHeld = true; }
    /// <summary>Releases a held first start: a track that was held back starts playing now.</summary>
    public void ReleaseStart() {
        PlaybackRequest? started = null;
        lock (startGate) {
            if (!startHeld) return;
            startHeld = false;
            if (!startPending) return;
            startPending = false;
            if (parked is { } saved) StartPlay(saved.Path, remember: false, restore: saved);
            else if (playbackRequest is { } request) {
                request.State = MusicPlaybackState.Play;
                if (host.Playback() is { } playback) {
                    PlayPlayback(playback);
                    if (!request.Started) started = request;
                    request.Started = true;
                }
            }
        }
        if (started != null) NotifyStarted(started);
        RefreshUi();
    }
    /// <summary>The most recent samples sent to the audio device (mono), for visualisation.</summary>
    public MusicSampleTap Samples { get; } = new();
    private readonly List<string> history = new();

    /// <summary>Elapsed and total time of the track in use (zero while nothing is loaded).</summary>
    public TimeSpan Position { get { lock (startGate) return playbackRequest?.Online != true && activeReader is { } reader
        ? ReaderPosition(reader) : (parked ?? playbackRequest)?.SavedPosition ?? TimeSpan.Zero; } }
    public TimeSpan Duration { get { lock (startGate) return playbackRequest?.Online != true && activeReader is { } reader
        ? ReaderDuration(reader) : (parked ?? playbackRequest)?.SavedDuration ?? TimeSpan.Zero; } }
    [MethodImpl(MethodImplOptions.NoInlining)] private static TimeSpan ReaderPosition(object reader) => ((WaveStream)reader).CurrentTime;
    [MethodImpl(MethodImplOptions.NoInlining)] private static TimeSpan ReaderDuration(object reader) => ((WaveStream)reader).TotalTime;
    [MethodImpl(MethodImplOptions.NoInlining)] private static void ReaderSeek(object reader, double fraction) {
        var stream = (WaveStream)reader;
        stream.CurrentTime = TimeSpan.FromMilliseconds(stream.TotalTime.TotalMilliseconds * Math.Clamp(fraction, 0, 1));
    }

    /// <summary>Moves the track in use to <paramref name="fraction"/> of its length.</summary>
    public void Seek(double fraction) {
        lock (startGate) {
            if (double.IsNaN(fraction)) return;
            if (playbackRequest is { Online: true } streaming) {
                // Do not wait for a decoder/network seek on the WPF dispatcher.
                streaming.PendingSeek = Progress = Math.Clamp(fraction, 0, 1);
                streaming.SavedPosition = TimeSpan.FromMilliseconds(streaming.SavedDuration.TotalMilliseconds * Progress);
                return;
            }
            if (activeReader is not { } reader) {
                if ((parked ?? playbackRequest) is { } waiting && waiting.SavedDuration > TimeSpan.Zero) {
                    Progress = Math.Clamp(fraction, 0, 1);
                    waiting.SavedPosition = TimeSpan.FromMilliseconds(waiting.SavedDuration.TotalMilliseconds * Progress);
                }
                return;
            }
            try { ReaderSeek(reader, fraction); Progress = Math.Clamp(fraction, 0, 1); }
            catch (Exception ex) { Logger.Warn(ex, "调整音乐播放进度失败"); }
        }
    }

    /// <summary>Like a player's "previous": back to the start after the first seconds, otherwise the track before.</summary>
    public void ControlPrevious() {
        lock (startGate) {
            while (Position.TotalSeconds <= 3 && history.Count > 0) {
                string previous = history[^1];
                history.RemoveAt(history.Count - 1);
                if (QueueTracks?.Contains(previous) != true || !IsPlayableTrack(previous)) continue;
                if (!string.IsNullOrEmpty(current)) Waiting.Insert(0, current);
                StartPlay(previous, remember: false);
                Hint("正在播放：" + TrackName(previous), 1);
                RefreshUi();
                return;
            }
            Seek(0);
            if (State == MusicPlaybackState.Pause) Resume();
        }
    }

    /// <summary>Plays <paramref name="path"/> from the list right away.</summary>
    public void PlayTrack(string path) {
        lock (startGate) {
            if (QueueTracks == null || !IsPlayableTrack(path)) return;
            int index = All.IndexOf(path);
            if (index < 0) return;
            if (host.BooleanSetting("UiMusicRandom")) host.Waiting()?.Remove(path);
            else host.SetWaiting(All.Skip(index + 1).ToList());
            StartPlay(path);
        }
        RefreshUi();
    }

    /// <summary>Play an ordered local selection without changing the scanned library.</summary>
    public bool PlayQueue(IReadOnlyList<string> paths, string first) => PrepareQueue(paths, first).Invoke();
    /// <summary>Play an ordered selection containing local files and/or approved online tracks.</summary>
    public bool PlayQueue(IReadOnlyList<MusicTrack> tracks, string first) => PrepareQueue(tracks, first).Invoke();

    // Validation can run on a worker. The returned operation reads preferences
    // and starts playback on the owning UI thread only after validation succeeds.
    public Func<bool> PrepareQueue(IReadOnlyList<string> paths, string first) {
        int revision;
        lock (startGate) {
            if (clearingLibrary) return static () => false;
            revision = clearRevision;
        }
        if (paths == null || LocalPath(first) is not { } target) return static () => false;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tracks = new List<string>();
        foreach (string path in paths)
            if (LocalPath(path) is { } file && seen.Add(file)) tracks.Add(file);
        int index = tracks.FindIndex(p => string.Equals(p, target, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return static () => false;
        return () => ApplyQueue(tracks, index, revision);
    }

    // Online entries are keyed by their stable catalogue UUID. The temporary
    // media URL is validated here and kept only in memory until the worker opens it.
    public Func<bool> PrepareQueue(IReadOnlyList<MusicTrack> tracks, string first) {
        int revision, preparedOnlineRevision;
        lock (startGate) {
            if (clearingLibrary) return static () => false;
            revision = clearRevision;
            preparedOnlineRevision = onlineRevision;
        }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var keys = new List<string>();
        var fresh = new Dictionary<string, MusicTrack>(StringComparer.OrdinalIgnoreCase);
        MusicTrack.TryOnlineKey(first, out var wanted);
        string? target = null;
        foreach (var track in tracks ?? Array.Empty<MusicTrack>()) {
            if (track == null) continue;
            string? key = null;
            if (track.Source == MusicSourceType.Online) {
                if (MusicTrack.TryOnlineKey(track.Id, out var songId) && MusicRemoteAudio.TryValidate(track.AudioUrl, out _)) {
                    key = MusicTrack.OnlineKey(songId);
                    if (!fresh.ContainsKey(key)) fresh.Add(key, track);
                    if (wanted == songId) target = key;
                }
            } else if (LocalPath(track.Id) is { } file) {
                key = file;
                if (string.Equals(file, first, StringComparison.OrdinalIgnoreCase)) target = file;
            }
            if (key != null && seen.Add(key)) keys.Add(key);
        }
        if (target == null) return static () => false;
        int index = keys.FindIndex(p => string.Equals(p, target, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return static () => false;
        return () => ApplyQueue(keys, index, revision, fresh, preparedOnlineRevision);
    }

    private bool ApplyQueue(List<string> tracks, int index, int revision,
        Dictionary<string, MusicTrack>? descriptors = null, int preparedOnlineRevision = 0) {
        lock (startGate) {
            if (clearingLibrary || revision != clearRevision) return false;
            if (descriptors is { Count: > 0 } && (onlineDisabled || preparedOnlineRevision != onlineRevision)) return false;
            if (index >= tracks.Count) return false;
            bool same = QueueTracks?.SequenceEqual(tracks, StringComparer.OrdinalIgnoreCase) == true;
            if (!same) history.Clear();
            onlineTracks = descriptors ?? new(StringComparer.OrdinalIgnoreCase);
            selection = tracks;
            var selected = tracks[index];
            if (host.BooleanSetting("UiMusicRandom")) {
                ListInit(false, selected);
                Waiting.Remove(selected);
            } else host.SetWaiting(tracks.Skip(index + 1).ToList());
            StartPlay(selected, remember: same);
        }
        RefreshUi();
        return true;
    }

    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase) {
        ".mp3", ".wav", ".flac", ".ogg", ".oga", ".opus", ".aac", ".m4a", ".wma", ".aif", ".aiff"
    };
    public static bool IsLocalTrack(string path) => LocalPath(path) != null;

    public bool IsOnlineTrack(string? id) => TryGetOnline(id, out _);
    public MusicTrack? FindTrack(string? id) => TryGetOnline(id, out var track) ? track : null;
    public string TrackName(string? id) {
        if (string.IsNullOrWhiteSpace(id)) return "";
        if (TryGetOnline(id, out var track)) return track.Title;
        return PathUtils.GetFileNameWithoutExtension(id);
    }

    private bool TryGetOnline(string? id, out MusicTrack track) {
        track = null!;
        if (id == null || id.Length != 39) return false;
        lock (startGate) return onlineTracks.TryGetValue(id, out track!);
    }

    private bool IsPlayableTrack(string? id) => TryGetOnline(id, out _) || LocalPath(id) != null;

    /// <summary>Registers validated online descriptors for queueing and display. Replaces
    /// stale descriptors for the same catalogue UUID, never accepting an arbitrary origin.</summary>
    public void RegisterTracks(IEnumerable<MusicTrack>? tracks) {
        if (tracks == null) return;
        lock (startGate) {
            if (onlineDisabled) return;
            foreach (var track in tracks) {
                if (track == null || track.Source != MusicSourceType.Online ||
                    !MusicTrack.TryOnlineKey(track.Id, out var songId) || !MusicRemoteAudio.TryValidate(track.AudioUrl, out _)) continue;
                onlineTracks[MusicTrack.OnlineKey(songId)] = track;
            }
        }
    }

    public void EnableOnline() { lock (startGate) onlineDisabled = false; }

    /// <summary>Stops online playback, cancels its pending request and removes every
    /// online entry from queues/history when the catalogue is switched off.</summary>
    public void DisableOnline() {
        lock (startGate) {
            onlineDisabled = true;
            onlineRevision++;
            bool onlineCurrent = MusicTrack.TryOnlineKey(current, out _);
            var active = parked ?? playbackRequest;
            if (onlineCurrent || active != null && MusicTrack.TryOnlineKey(active.Path, out _)) {
                RetirePlayback();
                current = "";
                Progress = 0;
            }
            selection?.RemoveAll(path => MusicTrack.TryOnlineKey(path, out _));
            if (selection is { Count: 0 }) selection = null;
            host.Waiting()?.RemoveAll(path => MusicTrack.TryOnlineKey(path, out _));
            history.RemoveAll(path => MusicTrack.TryOnlineKey(path, out _));
            onlineTracks = new(StringComparer.OrdinalIgnoreCase);
        }
        RefreshUi();
    }

    private static bool IsAudio(string path) {
        var extension = Path.GetExtension(path);
        if (AudioExtensions.Contains(extension)) return true;
        // The original library accepts mislabeled tracks. Preserve known
        // audio signatures without handing arbitrary files to Media Foundation.
        if (extension.ToLowerInvariant() is ".ini" or ".jpg" or ".txt" or ".cfg" or ".lrc" or ".db" or ".png") return false;
        try { return MusicFileReader.Detect(path) is "WAV" or "MP3" or "FLAC" or "Ogg Vorbis" or "Ogg Opus"; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    // Reject UNC, device namespaces, URIs, ADS and mapped network drives before
    // touching a file. Walk from the drive root so a junction cannot redirect
    // the next probe or the decoder to a network share.
    private static string? LocalPath(string? input, bool createFolder = false, bool requireAudio = true) {
        if (string.IsNullOrWhiteSpace(input) || input!.Length < 3 ||
            input[0] is not (>= 'A' and <= 'Z' or >= 'a' and <= 'z') ||
            input[1] != ':' || input[2] is not ('\\' or '/') || input.IndexOf(':', 2) >= 0) return null;
        try {
            var full = Path.GetFullPath(input);
            if (new DriveInfo(full.Substring(0, 3)).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.CDRom or DriveType.Ram))
                return null;
            int index = 3;
            while (index < full.Length) {
                int end = full.IndexOf(Path.DirectorySeparatorChar, index);
                string part = end < 0 ? full : full.Substring(0, end);
                FileAttributes attributes;
                try { attributes = File.GetAttributes(part); }
                catch (IOException error) when (createFolder && error is (FileNotFoundException or DirectoryNotFoundException)) {
                    attributes = Directory.CreateDirectory(part).Attributes;
                }
                if ((attributes & FileAttributes.ReparsePoint) != 0 ||
                    ((attributes & FileAttributes.Directory) != 0) != (createFolder || end >= 0)) return null;
                if (end < 0) break;
                index = end + 1;
            }
            return createFolder || !requireAudio || IsAudio(full) ? full : null;
        } catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException) {
            return null;
        }
    }

    private string? LibraryRoot() => LocalPath(Path.Combine(host.BasePath(), "PCL", "Musics"), createFolder: true);

    private static IEnumerable<string> LibraryFiles(string root, bool clearing) {
        var folders = new Queue<string>();
        folders.Enqueue(root);
        while (folders.Count > 0) {
            var folder = folders.Dequeue();
            FileSystemInfo[] entries;
            try { entries = new DirectoryInfo(folder).GetFileSystemInfos(); }
            catch (Exception error) when (!clearing && error is (IOException or UnauthorizedAccessException)) {
                Logger.Warn(error, "跳过无法读取的音乐文件夹");
                continue;
            }
            foreach (var item in entries) {
                if ((item.Attributes & FileAttributes.ReparsePoint) != 0) {
                    if (clearing) throw new IOException("音乐目录中存在链接或重解析点，已取消清空。");
                    continue;
                }
                if ((item.Attributes & FileAttributes.Directory) != 0) folders.Enqueue(item.FullName);
                else yield return item.FullName;
            }
        }
    }

    private List<string> ScanLibrary() => LibraryRoot() is { } folder
        ? LibraryFiles(folder, clearing: false).Where(IsAudio).ToList() : new List<string>();

    /// <summary>After confirmation, retire local playback and clear only the installation's music folder.
    /// Run off the UI thread. The deletion port never receives a path from a queue or playlist.</summary>
    public bool ClearLocalLibrary(Action<string> deleteFile) {
        if (deleteFile == null) throw new ArgumentNullException(nameof(deleteFile));
        var folder = LibraryRoot() ?? throw new IOException("无法安全访问本地音乐目录。");
        var prefix = folder + Path.DirectorySeparatorChar;
        bool Local(string path) => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        // Preflight the entire tree before stopping a player or deleting any file.
        var files = LibraryFiles(folder, clearing: true).ToArray();
        Task release;
        lock (startGate) {
            if (clearingLibrary) return false;
            clearingLibrary = true;
            clearRevision++;
            // An external track may be playing indefinitely. Wait only for
            // devices ahead of it, which could still have local files open.
            bool local = Local(current);
            release = local ? deviceReleased : (playbackRequest ?? parked)?.PreviousDevice ?? deviceReleased;
            if (local) {
                RetirePlayback();
                current = "";
                Progress = 0;
            }
            host.SetAll(new List<string>());
            selection?.RemoveAll(Local);
            if (selection is { Count: 0 }) selection = null;
            host.Waiting()?.RemoveAll(Local);
            history.RemoveAll(Local);
        }
        try {
            release.GetAwaiter().GetResult();
            foreach (var path in files) {
                if (!Local(path) || LocalPath(path, requireAudio: false) == null)
                    throw new IOException("音乐目录内容已更改，已停止清空。");
                deleteFile(path);
            }
            return true;
        } finally {
            lock (startGate) clearingLibrary = false;
            // A concurrent import or a failed delete can leave tracks behind.
            // Rescan without touching an external playback request or queue.
            RescanLibrary();
        }
    }

    /// <summary>Discover imported tracks without retiring the reader, moving playback or restarting a selection.</summary>
    public void RescanLibrary() {
        int revision;
        lock (startGate) {
            if (clearingLibrary) return;
            revision = clearRevision;
        }
        try {
            var tracks = ScanLibrary();
            lock (startGate) {
                if (clearingLibrary || revision != clearRevision) return;
                var old = host.All();
                host.SetAll(tracks);
                if (selection == null) {
                    if (host.BooleanSetting("UiMusicRandom") && old != null && host.Waiting() is { } pending) {
                        var known = new HashSet<string>(old, StringComparer.OrdinalIgnoreCase);
                        var valid = new HashSet<string>(tracks, StringComparer.OrdinalIgnoreCase);
                        var queue = pending.Where(valid.Contains).ToList();
                        queue.AddRange(LegacyBaseOperations.Shuffle(tracks.Where(path => !known.Contains(path)).ToList(), host.RandomInteger));
                        host.SetWaiting(queue);
                    } else Reshuffle();
                }
            }
            RefreshUi();
        } catch (Exception ex) { Logger.Error(ex, "刷新音乐库失败"); }
    }

    /// <summary>Re-deals the queue after the shuffle setting changed (the track in use keeps playing).</summary>
    public void Reshuffle() {
        lock (startGate) {
            if (QueueTracks is null) return;
            if (host.BooleanSetting("UiMusicRandom")) {
                ListInit(false, current);
                Waiting.Remove(current);
            } else {
                // Resume folder order after this track, including manual skips in repeat-one mode.
                host.SetWaiting(All.Skip(All.IndexOf(current) + 1).ToList());
            }
        }
    }
    private List<string> All => QueueTracks!;
    private List<string> Waiting => host.Waiting()!;
    private void Hint(string text, int type, bool log = true) => host.Hint(text, type, log);

    private void ListInit(bool forceReload, string? preventFirst = null) {
        try {
            if (forceReload || QueueTracks is null) {
                var tracks = ScanLibrary();
                selection = null;
                onlineTracks = new(StringComparer.OrdinalIgnoreCase);
                host.SetAll(tracks);
            }
            var queue = host.BooleanSetting("UiMusicRandom")
                ? LegacyBaseOperations.Shuffle(new List<string>(All), host.RandomInteger).ToList()
                : new List<string>(All);
            if (preventFirst is not null && queue.Count != 0 && (queue[0] ?? "") == preventFirst) {
                queue.RemoveAt(0); queue.Add(preventFirst);
            }
            host.SetWaiting(queue);
        } catch (Exception ex) {
            if (host.All() is null) host.SetAll(new List<string>());
            host.SetWaiting(new List<string>());
            Logger.Error(ex, "初始化音乐列表失败");
        }
    }
    private string? Dequeue() {
        if (Count == 0 || host.Waiting() is not { Count: > 0 }) ListInit(false);
        if (host.Waiting() is not { Count: > 0 } waiting) return null;
        string result = waiting[0];
        waiting.RemoveAt(0);
        if (waiting.Count == 0) ListInit(false, result);
        return result;
    }
    private void RefreshUi() => host.Ui(() => {
        try {
            host.RefreshSettings();
        } catch (Exception ex) { Logger.Error(ex, "刷新背景音乐 UI 失败"); }
    });

    public void ControlPause() {
        switch (State) {
            case MusicPlaybackState.Pause: Resume(); break;
            case MusicPlaybackState.Play: Pause(); break;
            default: Hint("音乐播放尚未开始！", 2); break;
        }
    }
    public void ControlNext() {
        lock (startGate) {
            if (Count == 1) {
                StartPlay(All[0]);
                Hint("重新播放：" + TrackName(current), 1);
            } else {
                string? address = Dequeue();
                if (address is null) Hint("没有可以播放的音乐！", 2);
                else { StartPlay(address); Hint("正在播放：" + TrackName(address), 1); }
            }
        }
        RefreshUi();
    }

    // A paused track can keep an initialized reader without briefly playing a sample.
    public MusicPlaybackState State {
        get { lock (startGate) return parked != null ? MusicPlaybackState.Pause :
            playbackRequest is { } request && !request.Released.Task.IsCompleted ? request.State : MusicPlaybackState.Stop; }
    }

    public void RefreshPlay(bool showHint, bool isFirstLoad = false) {
        try {
            lock (startGate) {
                if (clearingLibrary) return;
                ListInit(true);
                if (Count == 0) {
                    if (playbackRequest is null && parked is null) { if (showHint) Hint("未检测到可用的背景音乐！", 2); }
                    else { RetirePlayback(); if (showHint) Hint("背景音乐已清除！", 1); }
                    history.Clear();
                    current = "";
                    Progress = 0;
                } else {
                    string? address = Dequeue();
                    if (address is null) { if (showHint) Hint("没有可以播放的音乐！", 2); }
                    else {
                        StartPlay(address, isFirstLoad);
                        if (showHint) Hint("背景音乐已刷新：" + TrackName(address), 1, false);
                    }
                }
            }
            RefreshUi();
        } catch (Exception ex) { Logger.Error(ex, "刷新背景音乐播放失败"); }
    }
    // Call with startGate held so playback and the queue are coherent.
    private void StartPlay(string? address, bool isFirstLoad = false, bool remember = true, PlaybackRequest? restore = null) {
        if (string.IsNullOrEmpty(address)) return;
        RetirePlayback();
        playerClosed = false;
        Logger.Info($"播放开始：{address}");
        // The track left behind becomes "previous" (a short history, like a player's back button).
        if (remember && !string.IsNullOrEmpty(current) && current != address) {
            history.Add(current);
            if (history.Count > 50) history.RemoveAt(0);
        }
        current = address;
        bool autoStart = !isFirstLoad || host.BooleanSetting("UiMusicAuto");
        startPending = isFirstLoad && autoStart && startHeld;
        var state = autoStart && !startPending ? MusicPlaybackState.Play : MusicPlaybackState.Pause;
        var predecessor = deviceReleased;
        var request = new PlaybackRequest(address, state, predecessor);
        request.Online = TryGetOnline(address, out var onlineTrack);
        if (request.Online) request.SavedDuration = onlineTrack.Duration;
        if (restore != null) {
            request.SavedPosition = restore.SavedPosition;
            request.SavedDuration = restore.SavedDuration;
            request.Started = restore.Started;
        }
        Progress = Fraction(request.SavedPosition, request.SavedDuration);
        if (isFirstLoad && gameActive && host.BooleanSetting("UiMusicStop")) {
            parked = request;
            resumeAfterGame = autoStart;
            startPending = false;
            return;
        }
        playbackRequest = request;
        deviceReleased = request.Released.Task;
        try { host.StartThread(() => Loop(request), "Music", ThreadPriority.BelowNormal); }
        catch {
            deviceReleased = predecessor;
            playbackRequest = null;
            request.Cancel.Dispose();
            request.Released.TrySetResult(true);
            throw;
        }
    }
    public bool Pause() => SetPaused(true);
    public bool Resume() => SetPaused(false);

    // A watcher and the launch completion callback can report the same edge.
    // A game pause owns no audio device. The existing worker's finally block
    // disposes reader and output before any successor can acquire the device.
    public bool SetGameActive(bool playing) {
        lock (startGate) {
            if (gameActive == playing) return false;
            gameActive = playing;
            if (!host.BooleanSetting("UiMusicStop")) {
                resumeAfterGame = false;
                return host.BooleanSetting("UiMusicStart") && SetPaused(!playing);
            }
            if (playing) {
                clearRevision++;
                if (playbackRequest is not { } request || request.Released.Task.IsCompleted) return false;
                bool resume = request.State == MusicPlaybackState.Play || startPending;
                if (!request.Online && activeReader != null) {
                    try {
                        request.SavedDuration = ReaderDuration(activeReader);
                        request.SavedPosition = ReaderPosition(activeReader);
                    } catch (Exception ex) { Logger.Warn(ex, "保存背景音乐播放进度失败"); }
                }
                RetirePlayback();
                parked = request;
                resumeAfterGame = resume;
                Progress = Fraction(request.SavedPosition, request.SavedDuration);
            } else {
                if (!resumeAfterGame || parked is not { } saved) return false;
                resumeAfterGame = false;
                if (startHeld) { startPending = true; return false; }
                StartPlay(saved.Path, remember: false, restore: saved);
            }
        }
        RefreshUi();
        return true;
    }

    private bool SetPaused(bool paused) {
        var state = paused ? MusicPlaybackState.Pause : MusicPlaybackState.Play;
        PlaybackRequest request;
        lock (startGate) {
            if (parked is { } saved) {
                resumeAfterGame = startPending = false;
                if (paused) return false;
                StartPlay(saved.Path, remember: false, restore: saved);
                return true;
            }
            if (playbackRequest is not { } currentRequest || currentRequest.Released.Task.IsCompleted ||
                currentRequest.State == state) return false;
            request = currentRequest;
            request.State = state;
            startPending = false;
        }
        host.Thread(() => {
            bool firstPlay = false;
            lock (startGate) {
                if (!ReferenceEquals(playbackRequest, request) || request.State != state) return;
                if (host.Playback() is { } playback) {
                    if (paused) PausePlayback(playback);
                    else {
                        try { PlayPlayback(playback); }
                        catch { StopPlayback(playback); PlayPlayback(playback); }
                        firstPlay = !request.Started;
                        request.Started = true;
                    }
                }
            }
            if (firstPlay) NotifyStarted(request);
            RefreshUi();
        });
        return true;
    }

    private void NotifyStarted(PlaybackRequest request) {
        if (TrackStarted == null) return;
        host.Ui(() => {
            if (!IsCurrent(request)) return;
            try { TrackStarted?.Invoke(request.Path); }
            catch (Exception error) { Logger.Warn(error, "更新最近播放的音乐失败"); }
        });
    }
    private static double Fraction(TimeSpan position, TimeSpan duration) =>
        duration > TimeSpan.Zero ? Math.Clamp(position.TotalMilliseconds / duration.TotalMilliseconds, 0, 1) : 0;
    [MethodImpl(MethodImplOptions.NoInlining)] private static void PausePlayback(object playback) => ((WaveOutEvent)playback).Pause();
    [MethodImpl(MethodImplOptions.NoInlining)] private static void PlayPlayback(object playback) => ((WaveOutEvent)playback).Play();
    [MethodImpl(MethodImplOptions.NoInlining)] private static void StopPlayback(object playback) => ((WaveOutEvent)playback).Stop();

    // Passes samples through unchanged, copying them into the tap (only constructed inside Loop, after NAudio is loaded).
    private sealed class TapProvider : ISampleProvider {
        private readonly ISampleProvider source;
        private readonly MusicSampleTap tap;
        private readonly int generation;
        private PlaybackRequest? waiting;
        public TapProvider(ISampleProvider source, MusicSampleTap tap, int generation, PlaybackRequest request) {
            this.source = source;
            this.tap = tap;
            this.generation = generation;
            waiting = request;
        }
        public WaveFormat WaveFormat => source.WaveFormat;
        public int Read(float[] buffer, int offset, int count) {
            int read = source.Read(buffer, offset, count);
            // A player that is shutting down may still pull a buffer; its generation keeps those samples out of the new track.
            if (read > 0) {
                // WaveOut can already report Playing while the decoder is waiting
                // for the first frame. Publish readiness only to this request.
                if (waiting != null) {
                    waiting.HasSamples = true;
                    waiting = null;
                }
                tap.Write(generation, buffer, offset, read, source.WaveFormat.Channels);
            }
            return read;
        }
    }
    // Frames the device has actually played (its position counts bytes of the stream it was given).
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long PlayedFrames(object playback, int blockAlign) => ((WaveOutEvent)playback).GetPosition() / Math.Max(1, blockAlign);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Loop(PlaybackRequest request) {
        WaveOutEvent? wave = null;
        WaveStream? reader = null;
        string? format = null;
        Exception? failure = null;
        bool ended = false;
        int sampleGeneration = -1;
        try {
            request.PreviousDevice.GetAwaiter().GetResult();
            request.Cancel.Token.ThrowIfCancellationRequested();
            if (!IsCurrent(request)) return;
            MusicTrack? onlineTrack = null;
            if (!TryGetOnline(request.Path, out onlineTrack) && !IsLocalTrack(request.Path))
                throw new FileNotFoundException("音乐文件不可用。");
            request.Cancel.Token.ThrowIfCancellationRequested();
            MusicSourceResult opened;
            if (onlineTrack != null) {
                opened = onlineSource.OpenAsync(onlineTrack, request.Cancel.Token).GetAwaiter().GetResult();
            } else {
                var localTrack = new MusicTrack(request.Path, TrackName(request.Path), "", MusicSourceType.Local, TimeSpan.Zero);
                opened = localSource.OpenAsync(localTrack, request.Cancel.Token).GetAwaiter().GetResult();
            }
            reader = opened.Reader;
            format = opened.Format;
            request.Cancel.Token.ThrowIfCancellationRequested();
            if (request.Online) {
                var rewind = new MusicRewindStream(reader, 0);
                reader = rewind;
                lock (startGate) {
                    if (!ReferenceEquals(playbackRequest, request)) return;
                    rewind.SetCacheLimit(cacheLimit);
                    activeCache = rewind;
                }
            }
            TimeSpan restore;
            lock (startGate) restore = request.SavedPosition;
            if (restore > TimeSpan.Zero && reader.TotalTime > TimeSpan.Zero)
                reader.CurrentTime = restore <= reader.TotalTime ? restore : reader.TotalTime;
            request.Cancel.Token.ThrowIfCancellationRequested();
            wave = new WaveOutEvent { DeviceNumber = -1 };
            Exception? outputError = null;
            wave.PlaybackStopped += (_, args) => Volatile.Write(ref outputError, args.Exception);
            ISampleProvider source = reader.ToSampleProvider();
            sampleGeneration = Samples.Reset(source.WaveFormat.SampleRate);
            wave.Init(new TapProvider(source, Samples, sampleGeneration, request), false);
            int blockAlign = wave.OutputWaveFormat.BlockAlign;
            Samples.SetClock(sampleGeneration, () => PlayedFrames(wave, blockAlign));
            int previousVolume = Math.Clamp(host.IntegerSetting("UiMusicVolume"), 0, 1000);
#pragma warning disable CS0612, CS0618
            wave.Volume = previousVolume / 1000f;
#pragma warning restore CS0612, CS0618
            bool firstPlay = false;
            lock (startGate) {
                if (!ReferenceEquals(playbackRequest, request)) return;
                activeReader = reader;
                host.SetPlayback(wave);
                if (request.State == MusicPlaybackState.Play) {
                    wave.Play();
                    firstPlay = !request.Started;
                    request.Started = true;
                }
            }
            if (firstPlay) NotifyStarted(request);
            RefreshUi();
            while (true) {
                double? seek;
                lock (startGate) {
                    if (!ReferenceEquals(playbackRequest, request) || !ReferenceEquals(host.Playback(), wave)) break;
                    if (request.Started && request.State == MusicPlaybackState.Play && wave.PlaybackState == PlaybackState.Stopped) {
                        if (Volatile.Read(ref outputError) is { } error) throw error;
                        ended = true;
                        break;
                    }
                    seek = request.PendingSeek;
                    request.PendingSeek = null;
                }
                if (seek.HasValue) ReaderSeek(reader, seek.Value);
                int volume = Math.Clamp(host.IntegerSetting("UiMusicVolume"), 0, 1000);
                if (volume != previousVolume) {
                    previousVolume = volume;
#pragma warning disable CS0612, CS0618
                    wave.Volume = volume / 1000f;
#pragma warning restore CS0612, CS0618
                }
                // Decoder time reads and seeks can block. Never hold the UI-facing
                // gate during an online operation, or overwrite a newer drag target.
                var position = reader.CurrentTime;
                var duration = reader.TotalTime;
                lock (startGate) {
                    if (!ReferenceEquals(playbackRequest, request)) break;
                    if (request.PendingSeek == null) {
                        if (duration > TimeSpan.Zero) request.SavedDuration = duration;
                        request.SavedPosition = position;
                        Progress = Fraction(position, request.SavedDuration);
                    }
                }
                if (request.Cancel.Token.WaitHandle.WaitOne(100)) break;
            }
        } catch (Exception ex) { failure = ex; }
        finally {
            lock (startGate) {
                if (ReferenceEquals(host.Playback(), wave)) host.SetPlayback(null);
                if (ReferenceEquals(activeReader, reader)) activeReader = null;
                if (ReferenceEquals(activeCache, reader)) activeCache = null;
            }
            if (sampleGeneration >= 0) Samples.EndTrack(sampleGeneration);
            try { wave?.Dispose(); }
            catch (Exception error) { Logger.Warn(error, "释放背景音乐设备失败"); }
            try { reader?.Dispose(); }
            catch (Exception error) { Logger.Warn(error, "释放背景音乐文件失败"); }
            finally {
                request.Cancel.Dispose();
                request.Released.TrySetResult(true);
            }
        }

        if (!IsCurrent(request)) return;
        if (failure is not null) HandlePlaybackFailure(request, failure, reader is null ? format : null);
        else {
            if (ended) AdvanceAfterEnd(request);
            RefreshUi();
        }
    }

    private void AdvanceAfterEnd(PlaybackRequest request) {
        lock (startGate) {
            if (!ReferenceEquals(playbackRequest, request) || Count == 0) return;
            if (host.BooleanSetting("UiMusicRepeatOne") && !host.BooleanSetting("UiMusicRandom") && IsPlayableTrack(request.Path))
                StartPlay(request.Path, remember: false);
            else StartPlay(Dequeue());
        }
    }

    private bool IsCurrent(PlaybackRequest request) {
        lock (startGate) return ReferenceEquals(playbackRequest, request);
    }

    private void HandlePlaybackFailure(PlaybackRequest request, Exception error, string? format) {
        if (request.Online) {
            // Keep the user's queue intact. A disconnected player must not walk
            // the whole catalogue, issuing another failing request for every song.
            lock (startGate) {
                if (!ReferenceEquals(playbackRequest, request)) return;
                playbackRequest = null;
                parked = request;
                resumeAfterGame = false;
            }
            Logger.Info($"在线音乐已暂停（{error.GetType().Name}，0x{error.HResult:X8}）");
            RefreshUi();
            Hint(error is MmException ? "音频设备不可用，恢复后点击播放重试。" :
                error is TimeoutException ? "打开在线曲目超时，点击播放重试。" : "在线曲目播放中断，点击播放重试。", 2);
            return;
        }
        Logger.Warn(error, $"播放音乐出现内部错误（{request.Path}）");
        RefreshUi();
        if (error is MmException && error.Message.Contains("AlreadyAllocated")) {
            Hint("你的音频设备正被其他程序占用。请在关闭占用的程序后重启 PCL，才能恢复音乐播放功能！", 2);
            return;
        }
        if (error is MmException && (error.Message.Contains("NoDriver") || error.Message.Contains("BadDeviceId"))) {
            Hint("由于音频设备变更，音乐播放功能在重启 PCL 后才能恢复！", 2);
            return;
        }
        if (error.HResult == unchecked((int)0xC00D36C4) || format is not null && error is System.Runtime.InteropServices.COMException)
            Hint(MusicFileReader.FailureHint(request.Path, format), 2);
        else Logger.Error(error, $"播放音乐失败（{TrackName(request.Path)}）", LogBehavior.Toast);

        lock (startGate) {
            if (!ReferenceEquals(playbackRequest, request)) return;
            All.Remove(request.Path);
            Waiting.Remove(request.Path);
        }
        Thread.Sleep(2000);
        lock (startGate) {
            if (!ReferenceEquals(playbackRequest, request)) return;
            if (error is FileNotFoundException && selection == null) RefreshPlay(true);
            else StartPlay(Dequeue());
        }
    }
}

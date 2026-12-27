using PCLLF.Presentation.Shell;

namespace PCLLF.Native.Facade.Tests;

internal static class MusicControlChecks {
    internal static void Run(FixtureEnvironment environment) {
        CheckMusicReaders(environment);
        CheckModeButton();
        CheckManualTrackSelection(environment);
        CheckLocalQueue(environment.Root);
        CheckOnlineQueue(environment.Root);
        CheckRewindCache();
        environment.AssertNoForbiddenIo();
    }

    // Queue the worker delegates without running an output device. A memory
    // stream supplies the playback clock; all files are under the fixture root.
    internal static void CheckLocalQueue(string root) {
        var folder = Path.Combine(root, "queue-runtime");
        var device = new Transport();
        bool stop = true, start = false, random = false, repeat = false;
        bool Setting(string key) => key switch {
            "UiMusicStop" => stop, "UiMusicStart" => start,
            "UiMusicRandom" => random, "UiMusicRepeatOne" => repeat, _ => false
        };
        MusicRuntime Create(Transport transport) => new(new MusicHost {
            BasePath = () => folder, BooleanSetting = Setting, RandomInteger = (min, _) => min,
            All = () => transport.All, SetAll = value => transport.All = value,
            Waiting = () => transport.Queue, SetWaiting = value => transport.Queue = value,
            Playback = () => transport.Player, SetPlayback = value => transport.Player = value,
            Ui = work => work(), Thread = work => work(), StartThread = (work, _, _) => transport.Workers.Enqueue(work),
            RefreshSettings = () => { }, Hint = (_, _, _) => { }
        });
        var runtime = Create(device);
        var started = new List<string>();
        runtime.TrackStarted += started.Add;
        runtime.RescanLibrary();
        string music = Path.Combine(folder, "PCL", "Musics");
        string Add(string path) {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, "RIFF0000WAVE"u8.ToArray());
            return path;
        }
        string a = Add(Path.Combine(music, "A.wav"));
        string b = Add(Path.Combine(music, "subfolder", "B.renamed"));
        string external = Add(Path.Combine(folder, "outside.FLAC"));
        string invalid = Path.Combine(music, "playlist.m3u");
        File.WriteAllText(invalid, "https://example.invalid/file.mp3");
        string[] rejected = [invalid, "https://example.invalid/file.mp3", "file:///C:/music/a.mp3",
            @"\\example.invalid\share\a.mp3", "//example.invalid/share/a.mp3", @"\\?\C:\music\a.mp3",
            "a.mp3", a + ":stream.mp3", Path.Combine(music, "missing.wav")];
        Native.Check(!rejected.Any(MusicRuntime.IsLocalTrack), "Non-local, missing or non-audio music path accepted.");
        runtime.RescanLibrary();
        var library = runtime.Library;
        Native.Check(library.Count == 2 && library.Contains(a) && library.Contains(b) && device.Workers.Count == 0,
            "Library scan missed a nested track, read a playlist or started playback.");
        Native.Check(runtime.PlayQueue([b, invalid, external, a, b], b) &&
            runtime.Tracks.SequenceEqual([b, external, a]) && runtime.Library.SequenceEqual(library),
            "Custom queue changed the library, lost order or included duplicates.");
        Native.Check(!runtime.PlayQueue([a], invalid) && runtime.CurrentPath == b && device.Workers.Count == 1,
            "A rejected queue interrupted playback.");
        runtime.ControlNext();
        Native.Check(runtime.CurrentPath == external, "Next did not follow the selection.");
        runtime.ControlPrevious();
        Native.Check(runtime.CurrentPath == b, "Previous left the selection.");
        runtime.ControlNext();
        var playing = Native.Get(runtime, "playbackRequest")!;
        string c = Add(Path.Combine(music, "C.ogg"));
        runtime.RescanLibrary();
        Native.Check(runtime.Library.Count == 3 && runtime.Library.Contains(c) && library.Count == 2 &&
            ReferenceEquals(playing, Native.Get(runtime, "playbackRequest")) && runtime.Tracks.SequenceEqual([b, external, a]),
            "Rescanning after an import changed playback or mutated an earlier snapshot.");

        using var samples = new MemoryStream(new byte[16000 * 8]);
        using var reader = new NAudio.Wave.RawSourceWaveStream(samples, new NAudio.Wave.WaveFormat(8000, 16, 1));
        Native.Set(runtime, "activeReader", reader);
        runtime.Seek(.25);
        int workers = device.Workers.Count;
        Native.Check(runtime.SetGameActive(true) && !runtime.SetGameActive(true) &&
            runtime.State == MusicPlaybackState.Pause && Native.Get(runtime, "activeReader") == null &&
            Native.Get(runtime, "playbackRequest") == null && runtime.Position == TimeSpan.FromSeconds(2),
            "Game pause retained a decoder or lost its position.");
        runtime.Seek(.5);
        Native.Check(runtime.SetGameActive(false) && !runtime.SetGameActive(false) &&
            runtime.State == MusicPlaybackState.Play && runtime.CurrentPath == external &&
            runtime.Position == TimeSpan.FromSeconds(4) && runtime.Duration == TimeSpan.FromSeconds(8) &&
            device.Workers.Count == workers + 1, "Game exit dispatched duplicate workers or lost the seek point.");
        Native.Call(runtime.GetType(), "AdvanceAfterEnd", runtime, playing);
        Native.Check(runtime.CurrentPath == external, "Retired audio completion advanced the resumed queue.");
        runtime.Pause();
        runtime.SetGameActive(true);
        runtime.SetGameActive(false);
        Native.Check(runtime.State == MusicPlaybackState.Pause && device.Workers.Count == workers + 1,
            "Game exit restarted a manually paused track.");
        stop = false;
        runtime.SetGameActive(true);
        runtime.SetGameActive(false);
        Native.Check(runtime.State == MusicPlaybackState.Pause, "Keep-state policy changed playback.");
        start = true;
        Native.Check(runtime.SetGameActive(true) && runtime.State == MusicPlaybackState.Play &&
            runtime.SetGameActive(false) && runtime.State == MusicPlaybackState.Pause, "Play-during-game policy regressed.");
        runtime.Resume();
        repeat = true;
        Native.Call(runtime.GetType(), "AdvanceAfterEnd", runtime, Native.Get(runtime, "playbackRequest")!);
        Native.Check(runtime.CurrentPath == external, "Repeat-one left the custom queue.");
        repeat = false; random = true;
        runtime.Reshuffle();
        Native.Check(device.Queue!.Count == 2 && device.Queue.Contains(a) && device.Queue.Contains(b) &&
            started.Count == 0, "Shuffle leaked library tracks or a pending request entered listening history.");

        random = start = false; stop = true;
        var beforeClose = runtime.PrepareQueue([a, b], b);
        var queueBeforeClose = runtime.Tracks;
        Native.Check(runtime.PlayerAvailable && runtime.SetGameActive(true), "Expected a game-paused player.");
        runtime.ClosePlayer();
        runtime.RescanLibrary();
        Native.Check(!runtime.PlayerAvailable && runtime.CurrentPath.Length == 0 &&
            runtime.State == MusicPlaybackState.Stop && runtime.Progress == 0 && runtime.Position == TimeSpan.Zero &&
            !runtime.SetGameActive(false) && !runtime.Resume() && !beforeClose() &&
            runtime.Tracks.SequenceEqual(queueBeforeClose) && runtime.Library.Count == 3,
            "Closing lost the queue or revived a parked or pending track.");
        runtime.PlayTrack(external);
        Native.Check(runtime.PlayerAvailable && runtime.CurrentPath == external && runtime.State == MusicPlaybackState.Play,
            "Explicit playback did not reopen the closed player.");

        // Record the deletion port's inputs only. No music or fixture file is removed.
        var isolated = new Transport();
        var clearing = Create(isolated);
        var requested = new List<string>();
        var sibling = Add(Path.Combine(folder, "PCL", "Musics-backup", "keep.wav"));
        clearing.PlayQueue([external, a, b, sibling], external);
        object externalRequest = Native.Get(clearing, "playbackRequest")!;
        Native.Check(clearing.ClearLocalLibrary(requested.Add) &&
            ReferenceEquals(externalRequest, Native.Get(clearing, "playbackRequest")) &&
            clearing.Tracks.SequenceEqual([external, sibling]) && isolated.Queue!.SequenceEqual([sibling]) &&
            requested.Count == 4 && requested.ToHashSet().SetEquals([a, b, c, invalid]),
            "Clearing local music interfered with an external track or targeted another folder.");
        clearing.SetGameActive(true);
        requested.Clear();
        Native.Check(clearing.ClearLocalLibrary(requested.Add) && clearing.SetGameActive(false) &&
            clearing.CurrentPath == external && clearing.State == MusicPlaybackState.Play,
            "Clearing local music lost the parked external track.");

        var local = Create(new Transport());
        local.PlayQueue([a, external, b], a);
        object localRequest = Native.Get(local, "playbackRequest")!;
        var released = (TaskCompletionSource<bool>)Native.Get(localRequest, "Released")!;
        local.SetGameActive(true);
        requested.Clear();
        var clear = Task.Run(() => local.ClearLocalLibrary(requested.Add));
        try {
            Native.Check(SpinWait.SpinUntil(() => (bool)Native.Get(local, "clearingLibrary")!, 3000) &&
                !clear.IsCompleted && requested.Count == 0 && !local.PlayQueue([a], a),
                "Clearing did not wait for the decoder or allowed a competing local queue.");
        } finally { released.TrySetResult(true); }
        Native.Check(clear.Wait(3000) && clear.Result && requested.Count == 4 && !local.SetGameActive(false) &&
            local.State == MusicPlaybackState.Stop && local.CurrentPath == "" && local.Tracks.SequenceEqual([external]) &&
            new[] { a, b, c, invalid, external, sibling }.All(File.Exists),
            "Local music resumed after clearing or the fake deletion port touched an actual file.");
    }

    private static void CheckOnlineQueue(string root) {
        var transport = new Transport();
        var source = new FakeOnlineSource();
        bool random = false, repeat = false;
        bool Setting(string key) => key switch {
            "UiMusicRandom" => random, "UiMusicRepeatOne" => repeat,
            "UiMusicStop" => true, "UiMusicStart" => false, _ => false
        };
        var runtime = new MusicRuntime(new MusicHost {
            BasePath = () => root, BooleanSetting = Setting, RandomInteger = (min, _) => min,
            All = () => transport.All, SetAll = value => transport.All = value,
            Waiting = () => transport.Queue, SetWaiting = value => transport.Queue = value,
            Playback = () => transport.Player, SetPlayback = value => transport.Player = value,
            Ui = work => work(), Thread = work => work(), StartThread = (work, _, _) => transport.Workers.Enqueue(work),
            RefreshSettings = () => { }, Hint = (_, _, _) => { }
        }, source);

        Native.Check(MusicRemoteAudio.TryNormalizePath("audio/A B.mp3", out string path, out Uri uri) &&
            path == "audio/A%20B.mp3" && uri.AbsoluteUri == "https://storage.neurokaraoke.com/audio/A%20B.mp3",
            "Catalogue audio path did not encode onto the storage host.");
        Native.Check(MusicRemoteAudio.TryNormalizePath("/uploads/legacy.mp3", out path, out uri) &&
            path == "uploads/legacy.mp3" && uri.AbsoluteUri == "https://idk.neurokaraoke.com/uploads/legacy.mp3",
            "Legacy uploads did not resolve to the IDK host.");
        Native.Check(!MusicRemoteAudio.TryNormalizePath("https://evil.example/audio/x.mp3", out _, out _) &&
            !MusicRemoteAudio.TryNormalizePath("//evil.example/audio/x.mp3", out _, out _) &&
            !MusicRemoteAudio.TryNormalizePath("image/x.mp3", out _, out _) &&
            !MusicRemoteAudio.TryNormalizePath("audio/x.mp3?token=private", out _, out _) &&
            !MusicRemoteAudio.TryNormalizePath("audio/%2e%2e/audio/x.mp3", out _, out _) &&
            !MusicRemoteAudio.TryNormalizePath("audio/dir%2fsecret", out _, out _) &&
            !MusicRemoteAudio.TryValidate("https://storage.neurokaraoke.com/audio/x.mp3#frag", out _) &&
            !MusicRemoteAudio.TryValidate("http://storage.neurokaraoke.com/audio/x.mp3", out _) &&
            !MusicRemoteAudio.TryValidate("https://evil.example/audio/x.mp3", out _) &&
            !MusicRemoteAudio.TryValidate("https://storage.neurokaraoke.com/images/x.png", out _) &&
            !MusicRemoteAudio.TryValidate("https://user@storage.neurokaraoke.com/audio/x.mp3", out _) &&
            MusicRemoteAudio.TryValidate("https://storage.neurokaraoke.com/audio/x.mp3", out _) &&
            MusicRemoteAudio.TryValidate("https://idk.neurokaraoke.com/uploads/x.mp3", out _),
            "Remote audio origin allow-list accepted an unsafe or unsupported URL.");

        string key1 = MusicTrack.OnlineKey(Guid.Parse("11111111-1111-1111-1111-111111111111"));
        string key2 = MusicTrack.OnlineKey(Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var one = new MusicTrack(key1, "在线测试一", "Artist", MusicSourceType.Online, TimeSpan.FromSeconds(30),
            "https://storage.neurokaraoke.com/audio/one.mp3", "Neuro");
        var two = new MusicTrack(key2, "在线测试二", "Artist", MusicSourceType.Online, TimeSpan.FromSeconds(30),
            "https://storage.neurokaraoke.com/user-audio/two.mp3", "Evil");
        var bad = new MusicTrack(MusicTrack.OnlineKey(Guid.Parse("33333333-3333-3333-3333-333333333333")),
            "不安全", "", MusicSourceType.Online, TimeSpan.Zero, "https://evil.example/audio/x.mp3");
        Native.Check(MusicTrack.TryOnlineKey(key1, out Guid parsed) && parsed == Guid.Parse("11111111-1111-1111-1111-111111111111") &&
            !MusicTrack.TryOnlineKey("https://storage.neurokaraoke.com/audio/one.mp3", out _) &&
            !MusicTrack.TryOnlineKey("nk:not-a-guid", out _), "Online track identity was not a stable song UUID.");

        string localFile = Path.Combine(root, "online-mix.wav");
        File.WriteAllBytes(localFile, "RIFF0000WAVE"u8.ToArray());
        var local = new MusicTrack(localFile, "本地混合", "", MusicSourceType.Local, TimeSpan.Zero);
        Native.Check(!runtime.PlayQueue([bad], bad.Id) && runtime.Tracks.Count == 0 && runtime.CurrentPath == "",
            "An unsafe online track entered the queue.");
        Native.Check(runtime.PlayQueue([bad, local, one, two], key1) && runtime.Tracks.SequenceEqual([localFile, key1, key2]) &&
            runtime.CurrentPath == key1 && runtime.CurrentName == "在线测试一" && runtime.TrackName(key2) == "在线测试二" &&
            runtime.IsOnlineTrack(key1) && runtime.FindTrack(key1)?.Performer == "Neuro",
            "Mixed local/online queue lost order, identity or display metadata.");
        var firstRequest = Native.Get(runtime, "playbackRequest")!;
        Native.Call(runtime.GetType(), "AdvanceAfterEnd", runtime, firstRequest);
        Native.Check(runtime.CurrentPath == key2, "Natural track end did not advance to the next online track.");
        runtime.ControlNext();
        Native.Check(runtime.CurrentPath == localFile, "Next did not wrap the mixed online queue to its local first item.");
        runtime.ControlNext();
        Native.Check(runtime.CurrentPath == key1, "Next did not advance back to an online track.");
        repeat = true;
        var repeated = Native.Get(runtime, "playbackRequest")!;
        Native.Call(runtime.GetType(), "AdvanceAfterEnd", runtime, repeated);
        Native.Check(runtime.CurrentPath == key1 && !ReferenceEquals(repeated, Native.Get(runtime, "playbackRequest")),
            "Repeat-one did not replay the online track.");
        repeat = false;

        // A prepared selection may be discarded after a page change. Its
        // descriptors must not replace an active track before the commit.
        var replacement = new MusicTrack(key1, "Uncommitted title", "", MusicSourceType.Online,
            one.Duration, one.AudioUrl, "Evil");
        var extra = new MusicTrack(bad.Id, "Uncommitted track", "", MusicSourceType.Online,
            two.Duration, two.AudioUrl);
        var beforeGame = runtime.PrepareQueue([replacement, extra], extra.Id);
        Native.Check(runtime.CurrentName == one.Title && runtime.FindTrack(key1)?.Performer == one.Performer &&
            runtime.FindTrack(extra.Id) == null && runtime.Tracks.SequenceEqual([localFile, key1, key2]),
            "An uncommitted selection polluted the active queue or its metadata.");
        int workers = transport.Workers.Count;
        Native.Check(runtime.SetGameActive(true) && !beforeGame() && runtime.State == MusicPlaybackState.Pause &&
            runtime.CurrentPath == key1 && runtime.FindTrack(extra.Id) == null && transport.Workers.Count == workers,
            "A delayed queue commit displaced a game-paused request.");
        Native.Check(runtime.SetGameActive(false) && runtime.CurrentPath == key1 &&
            runtime.CurrentName == one.Title && transport.Workers.Count == workers + 1,
            "Game exit did not restore the previously committed online request.");

        var beforeOffline = runtime.PrepareQueue([replacement, extra], key1);
        var latest = Native.Get(runtime, "playbackRequest")!;
        var cancel = (CancellationTokenSource)Native.Get(latest, "Cancel")!;
        workers = transport.Workers.Count;
        runtime.DisableOnline();
        Native.Check(!beforeOffline() && runtime.FindTrack(key1) == null && runtime.FindTrack(extra.Id) == null &&
            transport.Workers.Count == workers, "A delayed commit resurrected online tracks after switching offline.");
        Native.Check(cancel.IsCancellationRequested && runtime.CurrentPath == "" && runtime.State == MusicPlaybackState.Stop &&
            runtime.Tracks.SequenceEqual([localFile]) && transport.Player == null && source.Calls == 0,
            "Disabling online playback did not cancel its worker or remove online queue entries.");
        while (transport.Workers.Count > 0) transport.Workers.Dequeue()();
        Native.Check(source.Calls == 0 && runtime.State == MusicPlaybackState.Stop,
            "A cancelled online request still opened its source after disabling online playback.");

        Native.Check(ReferenceEquals(Native.Get(runtime, "onlineSource"), source),
            "MusicRuntime did not retain its injected online source.");
        runtime.EnableOnline();
        Native.Check(!beforeOffline(), "Re-enabling online access revived a superseded queue.");
        source.Fail = true;
        Native.Check(runtime.PlayQueue([one, replacement, two], key1) && runtime.CurrentName == one.Title,
            "Duplicate identifiers replaced the first queued track.");
        Native.Check(runtime.IsLoading && runtime.Pause() && !runtime.IsLoading && runtime.Resume() && runtime.IsLoading,
            "The first-sample loading state did not follow pause and resume.");
        runtime.Seek(.5);
        Native.Check(runtime.Position == one.Duration / 2, "The pending seek did not use the duration snapshot.");
        transport.Workers.Dequeue()();
        Native.Check(!runtime.IsLoading && source.Calls == 1 && transport.Workers.Count == 0 &&
            runtime.State == MusicPlaybackState.Pause && runtime.Tracks.SequenceEqual([key1, key2]),
            "A failed stream removed tracks or automatically retried.");
        Native.Check(runtime.Resume() && runtime.CurrentPath == key1 && transport.Workers.Count == 1,
            "Manual retry did not reopen the failed track.");
        runtime.DisableOnline();
        transport.Workers.Dequeue()();
        Native.Check(source.Calls == 1, "Offline mode did not cancel the retry.");
        runtime.EnableOnline();
        Native.Check(runtime.PlayQueue([one, two], key1), "Could not prepare a pending online request.");
        runtime.ClosePlayer();
        transport.Workers.Dequeue()();
        Native.Check(!runtime.PlayerAvailable && !runtime.IsLoading && runtime.Tracks.SequenceEqual([key1, key2]) &&
            runtime.CurrentName == "" && source.Calls == 1 && runtime.CacheBytes == 0 && !runtime.Resume(),
            "A closed player retained its source or issued another request.");
    }

    private static void CheckRewindCache() {
        const int capacity = 1024 * 1024, block = 16384;
        var data = new byte[2 * capacity + block];
        new Random(127).NextBytes(data);
        using var memory = new MemoryStream(data, writable: false);
        using var source = new NAudio.Wave.RawSourceWaveStream(memory, new NAudio.Wave.WaveFormat(48000, 16, 2));
        var type = typeof(MusicRuntime).Assembly.GetType("PCLLF.Presentation.Shell.MusicRewindStream", true)!;
        using var stream = (NAudio.Wave.WaveStream)Activator.CreateInstance(type, Native.Flags, null, [source, 1], null)!;
        long Cached() => (long)Native.Property(type, "CacheBytes").GetValue(stream)!;
        var buffer = new byte[block + 16];
        void ReadBlock() {
            int start = checked((int)stream.Position);
            stream.ReadExactly(buffer, 8, block);
            Native.Check(stream.Position == start + block && buffer.AsSpan(8, block).SequenceEqual(data.AsSpan(start, block)),
                $"Rewind returned incorrect samples or position at {start}.");
        }

        for (int i = 0; i < capacity / block + 3; i++) ReadBlock();
        long high = source.Position;
        Native.Check(Cached() == capacity && high == capacity + 3 * block, "The rewind cache exceeded or lost its window.");
        stream.Position = capacity - block / 2;
        ReadBlock();
        Native.Check(source.Position == high, "Reading across the cache wrap touched the decoder.");
        long resume = stream.Position;
        Native.Call(type, "ClearCache", stream);
        Native.Check(Cached() == 0 && stream.Position == resume, "Clearing the cache skipped buffered audio.");
        ReadBlock();
        Native.Check(Cached() == block, "The empty cache did not refill.");
        stream.Position = 0;
        ReadBlock();
        Native.Check(source.Position == block, "A seek before the retained window replayed evicted samples.");
        Native.Call(type, "SetCacheLimit", stream, 0);
        ReadBlock();
        Native.Check(Cached() == 0 && source.Position == stream.Position, "Disabled rewind retained audio.");
        Native.Call(type, "SetCacheLimit", stream, 1);
        ReadBlock();
        Native.Check(Cached() == block, "Re-enabling rewind did not start a new cache.");
    }

    private static void CheckManualTrackSelection(FixtureEnvironment environment) {
        string[] tracks = new[] { "A.mp3", "B.mp3", "C.mp3", "D.mp3" }
            .Select(name => {
                string file = Path.Combine(environment.Root, name);
                File.WriteAllBytes(file, []);
                return file;
            }).ToArray();
        var (a, b, c, d) = (tracks[0], tracks[1], tracks[2], tracks[3]);
        bool random = false, repeat = false;
        bool Setting(string key) => key switch {
            "UiMusicRandom" => random,
            "UiMusicRepeatOne" => repeat,
            _ => false
        };
        var modern = new Transport();
        var modernRuntime = new MusicRuntime(new MusicHost {
            BasePath = () => environment.Root + Path.DirectorySeparatorChar,
            BooleanSetting = Setting, RandomInteger = (min, _) => min, Hint = (_, _, _) => { },
            All = () => modern.All, SetAll = value => modern.All = value,
            Waiting = () => modern.Queue, SetWaiting = value => modern.Queue = value,
            Playback = () => modern.Player, SetPlayback = value => modern.Player = value,
            Ui = _ => { }, Thread = work => work(), StartThread = (work, _, _) => modern.Workers.Enqueue(work)
        });
        Check(modernRuntime);

        void Check(MusicRuntime runtime) {
            const string label = "modern";
            void Reset() {
                modern.All = [.. tracks];
                modern.Queue = [b, c, d];
                modern.Workers.Clear();
            }
            (string Path, List<string> Queue) Capture() => (runtime.CurrentPath, modern.Queue!);
            void FinishCurrent() => Native.Call(runtime.GetType(), "AdvanceAfterEnd", runtime, Native.Get(runtime, "playbackRequest")!);

            // Sequential mode: picking C from [A, B, C, D] advances to D on Next, then wraps to A.
            random = false; repeat = false;
            Reset();
            runtime.PlayTrack(c);
            var afterPick = Capture();
            Native.Check(afterPick.Path == c && afterPick.Queue.SequenceEqual(new[] { d }),
                $"{label}: sequential PlayTrack(C) did not rebuild the queue to [D].");
            runtime.ControlNext();
            Native.Check(Capture().Path == d, $"{label}: Next after sequential PlayTrack(C) did not select D.");
            runtime.ControlNext();
            var wrapped = Capture();
            Native.Check(wrapped.Path == a && wrapped.Queue.SequenceEqual(new[] { b, c, d }),
                $"{label}: Next after D did not wrap cleanly to A.");

            // Sequential mode: track completion after picking C also advances to D, then wraps to A.
            Reset();
            runtime.PlayTrack(c);
            FinishCurrent();
            Native.Check(Capture().Path == d, $"{label}: natural track end after sequential PlayTrack(C) did not select D.");
            FinishCurrent();
            Native.Check(Capture().Path == a, $"{label}: natural track end after D did not wrap cleanly to A.");

            // Sequential mode: picking the last track D wraps to A on both Next and track end.
            Reset();
            runtime.PlayTrack(d);
            Native.Check(Capture().Queue.Count == 0, $"{label}: sequential PlayTrack(D) left stale tracks in the queue.");
            runtime.ControlNext();
            Native.Check(Capture().Path == a, $"{label}: Next after sequential PlayTrack(D) did not wrap to A.");
            Reset();
            runtime.PlayTrack(d);
            FinishCurrent();
            Native.Check(Capture().Path == a, $"{label}: natural track end after sequential PlayTrack(D) did not wrap to A.");

            // Repeat-one mode: natural end repeats C, manual Next advances sequentially to D.
            random = false; repeat = true;
            Reset();
            runtime.PlayTrack(c);
            Native.Check(runtime.Pause() && runtime.State == MusicPlaybackState.Pause &&
                runtime.Resume() && runtime.State == MusicPlaybackState.Play, "Unable to pause and resume a queued track.");
            var original = Native.Get(runtime, "playbackRequest")!;
            var history = (List<string>)Native.Get(runtime, "history")!;
            var previousHistory = history.ToArray();
            FinishCurrent();
            Native.Check(runtime.State == MusicPlaybackState.Play && runtime.Position == TimeSpan.Zero &&
                Capture().Path == c && Capture().Queue.SequenceEqual(new[] { d }) &&
                history.SequenceEqual(previousHistory), "Repeat-one changed the track, queue or history.");
            runtime.ControlNext();
            Native.Call(runtime.GetType(), "AdvanceAfterEnd", runtime, original);
            Native.Check(Capture().Path == d, "Completion of a retired track overrode a manual skip.");
            repeat = false;
            runtime.PlayTrack(c);
            FinishCurrent();
            Native.Check(Capture().Path == d, "Disabling repeat-one did not resume the queue.");

            // Shuffle mode: PlayTrack(C) removes only C and preserves the remaining shuffled queue.
            random = true; repeat = false;
            Reset();
            runtime.PlayTrack(c);
            var shuffled = Capture();
            Native.Check(shuffled.Path == c && shuffled.Queue.SequenceEqual(new[] { b, d }),
                $"{label}: shuffle PlayTrack(C) altered the remaining shuffled queue.");
            runtime.ControlNext();
            Native.Check(Capture().Path == b, $"{label}: Next after shuffle PlayTrack(C) did not consume the front of the shuffled queue.");
        }
    }

    private static void CheckMusicReaders(FixtureEnvironment environment) {
        // One second of stereo silence generated with FFmpeg anullsrc=r=16000:cl=stereo.
        string original = Path.Combine(AppContext.BaseDirectory, "assets", "silence.ogg");
        string path = Path.Combine(environment.Root, "音乐.mp3");
        string extensible = Path.Combine(environment.Root, "extensible.flac");
        using (var writer = new NAudio.Wave.WaveFileWriter(extensible, new NAudio.Wave.WaveFormatExtensible(48000, 24, 2))) {
            byte[] silence = new byte[4800 * 6];
            writer.Write(silence, 0, silence.Length);
        }
        var shell = typeof(MusicRuntime);
        var reader = shell.Assembly.GetType("PCLLF.Presentation.Shell.MusicFileReader", true)!;
        object?[] wavArgs = [extensible, null];
        using (var stream = (NAudio.Wave.WaveStream)Native.Call(reader, "Open", null, wavArgs)!) {
            var samples = NAudio.Wave.WaveExtensionMethods.ToSampleProvider(stream);
            Native.Check(wavArgs[1] as string == "WAV" && samples.WaveFormat.SampleRate == 48000 &&
                samples.WaveFormat.Channels == 2 && samples.Read(new float[1024], 0, 1024) == 1024,
                "Extensible WAV with a misleading suffix was not decoded to playable samples.");
        }
        // One second of mono silence, 44.1 kHz, encoded with libmp3lame at 32 kbps.
        string mp3 = Path.Combine(AppContext.BaseDirectory, "assets", "end-seek.mp3");
        object?[] mp3Args = [mp3, null];
        using (var stream = (NAudio.Wave.WaveStream)Native.Call(reader, "Open", null, mp3Args)!) {
            byte[] pcm = new byte[4096];
            Native.Check(mp3Args[1] as string == "MP3" && stream.Read(pcm, 0, pcm.Length) > 0,
                "Could not decode the MP3 fixture.");
            foreach (double fraction in new[] { 0.2, 0.0 }) {
                Native.Call(shell, "ReaderSeek", null, stream, 1.0);
                Native.Check(stream.CurrentTime == stream.TotalTime && stream.Position == stream.Length &&
                    stream.Read(pcm, 0, pcm.Length) == 0 && stream.CurrentTime == stream.TotalTime,
                    "Seeking MP3 to 100% kept the previous playback position.");
                Native.Call(shell, "ReaderSeek", null, stream, fraction);
                Native.Check(Math.Abs(stream.CurrentTime.TotalSeconds - stream.TotalTime.TotalSeconds * fraction) < 0.04 &&
                    stream.Read(pcm, 0, pcm.Length) > 0, "MP3 failed to resume after seeking back from EOF.");
            }
            Native.Call(shell, "ReaderSeek", null, stream, 0.99);
            Native.Check(stream.Position > stream.Length * 0.98 && stream.Position < stream.Length &&
                stream.Read(pcm, 0, pcm.Length) > 0, "MP3 seek skipped the last frame.");
        }
        File.Copy(original, path, overwrite: true);
        foreach (string file in new[] { original, path }) {
            object?[] args = [file, null];
            using var stream = (NAudio.Wave.WaveStream)Native.Call(reader, "Open", null, args)!;
            Native.Check(args[1] as string == "Ogg Vorbis" && stream.WaveFormat.SampleRate == 16000 &&
                stream.WaveFormat.Channels == 2 && stream.TotalTime == TimeSpan.FromSeconds(1),
                $"{shell.Assembly}: Vorbis detection or duration depended on file extension.");
            byte[] buffer = new byte[1024];
            stream.CurrentTime = TimeSpan.FromMilliseconds(500);
            Native.Check(stream.Position == stream.Length / 2 && stream.Read(buffer, 0, buffer.Length) > 0,
                "Vorbis playback could not resume at the saved position.");
            stream.CurrentTime = TimeSpan.FromMilliseconds(980);
            Native.Check(stream.Read(buffer, 0, buffer.Length) == 1024 &&
                stream.Read(buffer, 0, buffer.Length) == 1024 && stream.Read(buffer, 0, buffer.Length) == 512 &&
                stream.Read(buffer, 0, buffer.Length) == 0, "Vorbis reads must stop at the last frame after seeking.");
            stream.CurrentTime = TimeSpan.FromMilliseconds(995);
            Native.Check(stream.Read(buffer, 0, buffer.Length) == 640, "Repeated final-packet seek failed.");
            stream.Position = stream.Length;
            Native.Check(stream.Read(buffer, 0, buffer.Length) == 0, "Seeking to the end must return EOF.");
            stream.Position = 0;
            long total = 0;
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0 && total <= stream.Length) total += read;
            Native.Check(total == stream.Length, "Vorbis replay had an incorrect sample count.");
        }
        File.WriteAllBytes(path, "OggS"u8.ToArray());
        Native.Check(Native.Call(reader, "Detect", null, path) as string == "Ogg", "Truncated Ogg was mistaken for Vorbis.");
        byte[] opus = new byte[36];
        "OggS"u8.CopyTo(opus);
        opus[26] = 1;
        opus[27] = 8;
        "OpusHead"u8.CopyTo(opus.AsSpan(28));
        File.WriteAllBytes(path, opus);
        Native.Check(Native.Call(reader, "Detect", null, path) as string == "Ogg Opus", "Opus was mistaken for Vorbis.");
        Native.Check(((string)Native.Call(reader, "FailureHint", null, path, "Ogg Opus")!).Contains("Ogg Opus"),
            "Audio failure omitted the actual codec.");
        File.Delete(path);
    }

    private static void CheckModeButton() {
        var random = PCL.Settings.Get<bool>("UiMusicRandom");
        var repeat = PCL.Settings.Get<bool>("UiMusicRepeatOne");
        try {
            PCL.Settings.Set("UiMusicRandom", false);
            PCL.Settings.Set("UiMusicRepeatOne", false);
            using var view = new PCLLF.Wpf.Glass.GlassLauncherView();
            var player = new PCL.GlassMusicPlayer(view);
            var button = (System.Windows.Controls.Button)Native.Get(player, "_modeButton")!;
            var icons = new HashSet<string>();
            void CheckMode(string label, bool shuffle, bool loop) {
                Native.Check(button.ToolTip.ToString()!.StartsWith(label, StringComparison.Ordinal) &&
                    PCL.Settings.Get<bool>("UiMusicRandom") == shuffle && PCL.Settings.Get<bool>("UiMusicRepeatOne") == loop,
                    "Playback mode did not match its button: " + label);
                icons.Add(((System.Windows.Shapes.Path)button.Content).Data.ToString());
            }
            void Click() => button.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            CheckMode("顺序播放", false, false);
            Click(); CheckMode("随机播放", true, false);
            Click(); CheckMode("单曲循环", false, true);
            Click(); CheckMode("顺序播放", false, false);
            Native.Check(icons.Count == 3, "Each playback mode needs a distinct icon.");
        } finally {
            PCL.Settings.Set("UiMusicRandom", random);
            PCL.Settings.Set("UiMusicRepeatOne", repeat);
        }
    }

    private sealed class Transport {
        internal List<string>? All, Queue;
        internal object? Player;
        internal readonly Queue<Action> Workers = new();
    }

    private sealed class FakeOnlineSource : IMusicSource {
        internal int Calls;
        internal bool Fail;
        public Task<MusicSourceResult> OpenAsync(MusicTrack track, CancellationToken cancellationToken) {
            Interlocked.Increment(ref Calls);
            cancellationToken.ThrowIfCancellationRequested();
            if (Fail) throw new IOException("Simulated offline source");
            var data = new MemoryStream(new byte[16000 * 2]);
            var reader = new NAudio.Wave.RawSourceWaveStream(data, new NAudio.Wave.WaveFormat(8000, 16, 1));
            return Task.FromResult(new MusicSourceResult(reader, "WAV"));
        }
    }
}

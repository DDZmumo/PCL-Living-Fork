extern alias classicPresentation;
using System.Windows.Controls;
using PCLCS;
using PCLLF.Presentation.Shell;
using ClassicMusicHost = classicPresentation::PCLLF.Presentation.Shell.MusicHost;
using ClassicMusicRuntime = classicPresentation::PCLLF.Presentation.Shell.MusicRuntime;

namespace PCLLF.Native.Facade.Tests;

internal static class ShellMusicHandoffChecks {
    internal static void Run(FixtureEnvironment environment) {
        CheckMusicReaders(environment);
        CheckModeButton();
        string path = Path.Combine(environment.Root, "music-handoff.wav");
        File.WriteAllBytes(path, []);
        var (position, duration) = (TimeSpan.FromSeconds(13), TimeSpan.FromSeconds(180));
        string[] tracks = [path, "second.wav", "third.wav"];
        string[] queue = ["third.wav", "second.wav"];
        string[] history = ["second.wav"];
        var saved = new ShellMusicSnapshot(path, position, duration, ShellMusicState.Pause, tracks, queue, history, Task.CompletedTask);
        var modern = new Transport();
        var classic = new Transport();
        bool repeat = true;
        bool Setting(string key) => key == "UiMusicRepeatOne" && repeat;
        var modernRuntime = new MusicRuntime(new MusicHost {
            BooleanSetting = Setting, Hint = (_, _, _) => { },
            All = () => modern.All, SetAll = value => modern.All = value,
            Waiting = () => modern.Queue, SetWaiting = value => modern.Queue = value,
            Playback = () => modern.Player, SetPlayback = value => modern.Player = value,
            Ui = _ => { }, Thread = work => work(), StartThread = (work, _, _) => modern.Workers.Enqueue(work)
        });
        var classicRuntime = new ClassicMusicRuntime(new ClassicMusicHost {
            BooleanSetting = Setting, Hint = (_, _, _) => { },
            All = () => classic.All, SetAll = value => classic.All = value,
            Waiting = () => classic.Queue, SetWaiting = value => classic.Queue = value,
            Playback = () => classic.Player, SetPlayback = value => classic.Player = value,
            Ui = _ => { }, Thread = work => work(), StartThread = (work, _, _) => classic.Workers.Enqueue(work)
        });

        modernRuntime.RestoreShellAudio(saved);
        var leaving = modernRuntime.CaptureShellAudio();
        modernRuntime.SetShellAudioActive(false);
        classicRuntime.RestoreShellAudio(leaving);
        var received = classicRuntime.CaptureShellAudio();
        Native.Check(received.Path == path && received.Position == position && received.Duration == duration &&
                     received.State == ShellMusicState.Pause && received.Tracks.SequenceEqual(tracks) &&
                     received.Queue.SequenceEqual(queue) && received.History.SequenceEqual(history),
            "The classic player lost the paused track, its position or its queue during transfer.");
        Native.Check(!ReferenceEquals(classic.Queue, modern.Queue), "The two playback queues share a mutable list.");
        Native.Check(classicRuntime.Resume() && classicRuntime.CaptureShellAudio().State == ShellMusicState.Play,
            "A user resume while the player is still restoring was ignored.");

        // Switch back before the decoded track can open. Retired requests must release their predecessor
        // without opening the fixture as an audio stream or creating any WaveOut device.
        var returning = classicRuntime.CaptureShellAudio();
        classicRuntime.SetShellAudioActive(false);
        modernRuntime.SetShellAudioActive(true);
        modernRuntime.RestoreShellAudio(returning);
        var reopened = modernRuntime.CaptureShellAudio();
        Native.Check(reopened.State == ShellMusicState.Play && reopened.Position == position &&
                     reopened.Queue.SequenceEqual(queue), "Returning to the workbench restarted or reordered the track.");
        modernRuntime.SetShellAudioActive(false);
        using var started = new ManualResetEventSlim();
        Action targetWorker = classic.Workers.Dequeue();
        Task targetTask = Task.Run(() => { started.Set(); targetWorker(); });
        Native.Check(started.Wait(TimeSpan.FromSeconds(5)) && !targetTask.Wait(30),
            "The target audio worker did not wait for its source to release the device.");
        modern.Workers.Dequeue()();
        Native.Check(targetTask.Wait(TimeSpan.FromSeconds(5)),
            "The retired target worker did not finish when its predecessor released.");
        modern.Workers.Dequeue()();
        Native.Check(reopened.DeviceReleased.IsCompleted && modern.Player is null && classic.Player is null,
            "An inactive shell published a player after the switch was superseded.");

        classicRuntime.SetShellAudioActive(true);
        classicRuntime.RestoreShellAudio(saved with { State = ShellMusicState.Stop });
        Native.Check(classic.Workers.Count == 0 && classicRuntime.CaptureShellAudio().State == ShellMusicState.Stop,
            "A stopped source started playing when the replacement interface loaded.");
        modernRuntime.SetShellAudioActive(true);
        CheckRepeat(modernRuntime, modernRuntime.RestoreShellAudio, modernRuntime.CaptureShellAudio, modernRuntime.ControlNext);
        CheckRepeat(classicRuntime, classicRuntime.RestoreShellAudio, classicRuntime.CaptureShellAudio, classicRuntime.ControlNext);
        CheckManualTrackSelection(environment);
        CheckPlaylistUpdates(modernRuntime, classicRuntime, modern, saved);

        void CheckRepeat(object runtime, Action<ShellMusicSnapshot> restore, Func<ShellMusicSnapshot> capture, Action next) {
            repeat = true;
            restore(saved with { State = ShellMusicState.Play });
            void Finish(object request) => Native.Call(runtime.GetType(), "AdvanceAfterEnd", runtime, request);
            var original = Native.Get(runtime, "playbackRequest")!;
            Finish(original);
            var replay = capture();
            Native.Check(replay.Path == path && replay.Position == TimeSpan.Zero && replay.State == ShellMusicState.Play &&
                replay.Queue.SequenceEqual(queue) && replay.History.SequenceEqual(history), "Repeat-one consumed the next song or altered history.");
            next();
            Finish(original);
            Native.Check(capture().Path == queue[0], "Manual next or a retired completion unexpectedly repeated the old song.");
            repeat = false;
            restore(saved with { State = ShellMusicState.Play });
            Finish(Native.Get(runtime, "playbackRequest")!);
            Native.Check(capture().Path == queue[0], "Disabling repeat-one did not resume the queue.");
        }
        Console.WriteLine("PASS music mode cycle, natural repeat, manual skip and queue preservation in both players.");
        Console.WriteLine("PASS music handoff: both runtimes preserve track, position and queue, retire stale requests and keep stopped audio stopped.");
    }

    private static void CheckPlaylistUpdates(MusicRuntime runtime, ClassicMusicRuntime classic, Transport host, ShellMusicSnapshot saved) {
        // The hosts only enqueue workers. No audio device or user music directory is touched.
        var tracks = Enumerable.Range(0, 1000).Select(i => $@"playlist\album-{i}\track.wav").ToArray();
        tracks[0] = saved.Path;
        var initial = saved with { Tracks = tracks, Queue = tracks[1..], State = ShellMusicState.Play };
        runtime.RestoreShellAudio(initial);
        var original = runtime.Playlist;
        var stale = Native.Get(runtime, "playbackRequest")!;
        Native.Check(original.CurrentIndex == 0 && original.Tracks is IList<string> { IsReadOnly: true } &&
            original.Tracks is not string[] && ReferenceEquals(original.Tracks, runtime.Tracks) &&
            ReferenceEquals(original.Tracks, runtime.CaptureShellAudio().Tracks),
            "The player did not reuse an immutable folder snapshot.");

        using var view = new PCLLF.Wpf.Glass.GlassLauncherView();
        var player = new PCL.GlassMusicPlayer(view);
        var header = Native.Method(player.GetType(), "RefreshHeader").CreateDelegate<Action<MusicPlaylistSnapshot>>(player);
        var card = Native.Method(player.GetType(), "RefreshCard").CreateDelegate<Action<MusicPlaylistSnapshot>>(player);
        var list = (StackPanel)Native.Get(player, "_list")!;
        var mark = (System.Windows.Shapes.Path)Native.Get(player, "_mark")!;
        var place = (TextBlock)Native.Get(player, "_place")!;
        void Refresh() {
            var snapshot = runtime.Playlist;
            header(snapshot);
            card(snapshot);
        }
        Refresh();
        var rows = list.Children.Cast<Button>().ToArray();
        bool Unchanged() => rows.SequenceEqual(list.Children.Cast<Button>()) &&
            runtime.Playlist.Revision == original.Revision && ReferenceEquals(original.Tracks, runtime.Tracks);
        bool Active(int index) => ((Grid)rows[index].Content).Children.Contains(mark);
        Native.Check(rows.Length == 1000 && Active(0), "Initial music selection or playlist length was incorrect.");
        var playing = mark.Data;
        for (int i = 0; i < 10; i++) Refresh();
        const int refreshes = 256;
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < refreshes; i++) Refresh();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Native.Check(allocated < (long)refreshes * tracks.Length * IntPtr.Size && Unchanged(),
            $"Static playlist refresh allocated {allocated} B or replaced existing rows.");

        Native.Check(runtime.Pause(), "Could not pause the synthetic music request.");
        Refresh();
        Native.Check(Unchanged() && Active(0) && mark.Data.ToString() != playing.ToString() && place.Text.StartsWith("已暂停"),
            "Pause rebuilt the playlist or lost its selection indicator.");
        classic.RestoreShellAudio(runtime.CaptureShellAudio());
        var received = classic.Playlist;
        Native.Check(received.CurrentIndex == 0 && received.Tracks.SequenceEqual(tracks) &&
            ReferenceEquals(received.Tracks, classic.Tracks) && classic.Resume() &&
            classic.Playlist.Revision == received.Revision && ReferenceEquals(received.Tracks, classic.Tracks),
            "The classic player lost the ordered playlist or rebuilt it on resume.");
        var classicHost = (ClassicMusicHost)Native.Get(classic, "host")!;
        var dispatch = classicHost.Ui;
        try {
            var callbacks = new List<Action>();
            classicHost.Ui = callbacks.Add;
            var request = Native.Get(classic, "playbackRequest")!;
            foreach (double progress in new[] { .25, .25, .5 })
                Native.Call(classic.GetType(), "ReportClassicProgress", classic, request, progress);
            Native.Check(callbacks.Count == 2 && ReferenceEquals(callbacks[0], callbacks[1]),
                "Classic progress scheduled a duplicate or allocated a new callback for the same track.");
            classic.SetShellAudioActive(false);
            callbacks[0](); // A retired request must not touch the unbound classic button.
        } finally {
            classicHost.Ui = dispatch;
            classic.SetShellAudioActive(true);
        }

        runtime.PlayTrack(tracks[^1]);
        runtime.Reshuffle();
        Refresh();
        Native.Check(Unchanged() && !Active(0) && Active(999) && mark.Data.ToString() == playing.ToString() &&
            place.Text.Contains("1000 / 1000"), "Switching tracks rebuilt rows or did not move the selection.");
        runtime.RestoreShellAudio(initial);
        Native.Check(Unchanged(), "Restoring identical paths invalidated the folder snapshot.");
        runtime.RestoreShellAudio(initial with { Tracks = tracks.Reverse().ToArray(), Queue = [tracks[1], saved.Path] });
        var reordered = runtime.Playlist;
        Native.Check(reordered.Revision > original.Revision && reordered.CurrentIndex == 999 &&
            reordered.Tracks[0] == tracks[^1] && original.Tracks[0] == saved.Path, "Same-length reorder was lost or mutated a previous view.");
        bool Remove(object request) => (bool)Native.Call(runtime.GetType(), "RemoveFailedTrack", runtime, request)!;
        Native.Check(!Remove(stale) && runtime.Playlist.Revision == reordered.Revision,
            "A retired worker removed a track from the restored playlist.");
        Native.Check(Remove(Native.Get(runtime, "playbackRequest")!) && runtime.Playlist.Revision > reordered.Revision &&
            runtime.Playlist.CurrentIndex == -1 && runtime.Tracks.Count == 999 && reordered.Tracks.Count == 1000 &&
            runtime.CaptureShellAudio().Queue.SequenceEqual([tracks[1]]), "Failed music was not removed from both the playlist and queue.");
        host.All = [tracks[1], saved.Path];
        Refresh();
        Native.Check(list.Children.Count == 2 && ((Grid)((Button)list.Children[1]).Content).Children.Contains(mark),
            "Replacing the legacy folder list did not refresh the visible selection.");
        host.All = [saved.Path, tracks[1]];
        Refresh();
        Native.Check(list.Children.Count == 2 && ((Grid)((Button)list.Children[0]).Content).Children.Contains(mark),
            "A same-length legacy list replacement left a stale highlight.");
        Console.WriteLine($"PASS music playlist: {refreshes} stable header/card refreshes of 1000 tracks allocated {allocated} B, " +
            "0 rows replaced on pause or track change, reorder and failed-track eviction verified.");
    }

    private static void CheckManualTrackSelection(FixtureEnvironment environment) {
        string[] tracks = new[] { "A.mp3", "B.mp3", "C.mp3", "D.mp3" }
            .Select(name => {
                string file = Path.Combine(environment.Root, name);
                File.WriteAllBytes(file, []);
                return file;
            }).ToArray();
        var (a, b, c, d) = (tracks[0], tracks[1], tracks[2], tracks[3]);
        var initial = new ShellMusicSnapshot(a, TimeSpan.Zero, TimeSpan.Zero, ShellMusicState.Play,
            tracks, new[] { b, c, d }, Array.Empty<string>(), Task.CompletedTask);
        bool random = false, repeat = false;
        bool Setting(string key) => key switch {
            "UiMusicRandom" => random,
            "UiMusicRepeatOne" => repeat,
            _ => false
        };
        var modern = new Transport();
        var classic = new Transport();
        var modernRuntime = new MusicRuntime(new MusicHost {
            BasePath = () => environment.Root + Path.DirectorySeparatorChar,
            BooleanSetting = Setting, RandomInteger = (min, _) => min, Hint = (_, _, _) => { },
            All = () => modern.All, SetAll = value => modern.All = value,
            Waiting = () => modern.Queue, SetWaiting = value => modern.Queue = value,
            Playback = () => modern.Player, SetPlayback = value => modern.Player = value,
            Ui = _ => { }, Thread = work => work(), StartThread = (work, _, _) => modern.Workers.Enqueue(work)
        });
        var classicRuntime = new ClassicMusicRuntime(new ClassicMusicHost {
            BasePath = () => environment.Root + Path.DirectorySeparatorChar,
            BooleanSetting = Setting, RandomInteger = (min, _) => min, Hint = (_, _, _) => { },
            All = () => classic.All, SetAll = value => classic.All = value,
            Waiting = () => classic.Queue, SetWaiting = value => classic.Queue = value,
            Playback = () => classic.Player, SetPlayback = value => classic.Player = value,
            Ui = _ => { }, Thread = work => work(), StartThread = (work, _, _) => classic.Workers.Enqueue(work)
        });

        Check(modernRuntime, modernRuntime.RestoreShellAudio, modernRuntime.CaptureShellAudio, modernRuntime.PlayTrack, modernRuntime.ControlNext, "modern");
        Check(classicRuntime, classicRuntime.RestoreShellAudio, classicRuntime.CaptureShellAudio, classicRuntime.PlayTrack, classicRuntime.ControlNext, "classic");
        Console.WriteLine("PASS music manual selection: sequential PlayTrack advances from the selected track on Next and End in both runtimes.");

        void Check(object runtime, Action<ShellMusicSnapshot> restore, Func<ShellMusicSnapshot> capture,
            Action<string> playTrack, Action next, string label) {
            void FinishCurrent() => Native.Call(runtime.GetType(), "AdvanceAfterEnd", runtime, Native.Get(runtime, "playbackRequest")!);

            // Sequential mode: picking C from [A, B, C, D] advances to D on Next, then wraps to A.
            random = false; repeat = false;
            restore(initial);
            playTrack(c);
            var afterPick = capture();
            Native.Check(afterPick.Path == c && afterPick.Queue.SequenceEqual(new[] { d }),
                $"{label}: sequential PlayTrack(C) did not rebuild the queue to [D].");
            next();
            Native.Check(capture().Path == d, $"{label}: Next after sequential PlayTrack(C) did not select D.");
            next();
            var wrapped = capture();
            Native.Check(wrapped.Path == a && wrapped.Queue.SequenceEqual(new[] { b, c, d }),
                $"{label}: Next after D did not wrap cleanly to A.");

            // Sequential mode: track completion after picking C also advances to D, then wraps to A.
            restore(initial);
            playTrack(c);
            FinishCurrent();
            Native.Check(capture().Path == d, $"{label}: natural track end after sequential PlayTrack(C) did not select D.");
            FinishCurrent();
            Native.Check(capture().Path == a, $"{label}: natural track end after D did not wrap cleanly to A.");

            // Sequential mode: picking the last track D wraps to A on both Next and track end.
            restore(initial);
            playTrack(d);
            Native.Check(capture().Queue.Count == 0, $"{label}: sequential PlayTrack(D) left stale tracks in the queue.");
            next();
            Native.Check(capture().Path == a, $"{label}: Next after sequential PlayTrack(D) did not wrap to A.");
            restore(initial);
            playTrack(d);
            FinishCurrent();
            Native.Check(capture().Path == a, $"{label}: natural track end after sequential PlayTrack(D) did not wrap to A.");

            // Repeat-one mode: natural end repeats C, manual Next advances sequentially to D.
            random = false; repeat = true;
            restore(initial);
            playTrack(c);
            FinishCurrent();
            Native.Check(capture().Path == c, $"{label}: repeat-one end after PlayTrack(C) did not repeat C.");
            next();
            Native.Check(capture().Path == d, $"{label}: manual Next in repeat-one mode after PlayTrack(C) did not select D.");

            // Shuffle mode: PlayTrack(C) removes only C and preserves the remaining shuffled queue.
            random = true; repeat = false;
            restore(initial);
            playTrack(c);
            var shuffled = capture();
            Native.Check(shuffled.Path == c && shuffled.Queue.SequenceEqual(new[] { b, d }),
                $"{label}: shuffle PlayTrack(C) altered the remaining shuffled queue.");
            next();
            Native.Check(capture().Path == b, $"{label}: Next after shuffle PlayTrack(C) did not consume the front of the shuffled queue.");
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
        foreach (var shell in new[] { typeof(MusicRuntime), typeof(ClassicMusicRuntime) }) {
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
}

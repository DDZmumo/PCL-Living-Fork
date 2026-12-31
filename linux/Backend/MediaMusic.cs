// SPDX-License-Identifier: MPL-2.0
using NAudio.Wave;
using PCLLF.Desktop.Platform;
using PCLLF.Presentation.Shell;

namespace PCLLF.Desktop.Backend;

public static class MusicLibrary
{
    public static string Folder => Path.Combine(DesktopPaths.Data, "PCL", "Musics");
    public static IReadOnlyList<string> Extensions { get; } =
        [".mp3", ".wav", ".ogg", ".oga", ".flac", ".m4a", ".aac", ".wma", ".opus", ".aiff", ".aif"];
    public static StringComparer Paths => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static bool IsTrack(string? file) => !string.IsNullOrWhiteSpace(file) && Path.IsPathFullyQualified(file) &&
        !file.StartsWith(@"\\", StringComparison.Ordinal) && !file.StartsWith("//", StringComparison.Ordinal)
        && Extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase);

    public static string[] Scan(string? folder, IEnumerable<string> selected, CancellationToken token)
    {
        IEnumerable<string> LocalFiles()
        {
            if (!Directory.Exists(folder)) yield break;
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint
            };
            foreach (var file in Directory.EnumerateFiles(folder, "*", options))
            {
                token.ThrowIfCancellationRequested();
                if (IsTrack(file)) yield return file;
            }
        }
        return LocalFiles().Order(Paths).Concat(selected.Where(file => IsTrack(file) && File.Exists(file)))
            .Distinct(Paths).ToArray();
    }
}

// Queue order changes independently of the folder view. A manual skip overrides repeat-one.
public sealed class MusicQueue
{
    private readonly Stack<string> previous = new();
    private readonly Queue<string> upcoming = new();
    public IReadOnlyList<string> Tracks { get; private set; } = [];
    public string? Current { get; private set; }
    public MusicOrder Order { get; private set; }

    public void Replace(string[] paths, MusicOrder order)
    {
        Tracks = paths;
        if (Current == null || !paths.Contains(Current, MusicLibrary.Paths)) Current = null;
        previous.Clear();
        SetOrder(order);
    }

    public void SetOrder(MusicOrder order)
    {
        Order = Enum.IsDefined(order) ? order : MusicOrder.Sequential;
        upcoming.Clear();
        if (Order == MusicOrder.Shuffle)
        {
            var tracks = Tracks.Where(path => !MusicLibrary.Paths.Equals(Current, path)).ToArray();
            Random.Shared.Shuffle(tracks);
            foreach (var track in tracks) upcoming.Enqueue(track);
        }
        else if (Tracks.Count != 0)
        {
            int index = Current == null ? -1 : Tracks.TakeWhile(p => !MusicLibrary.Paths.Equals(p, Current)).Count();
            for (int i = 1; i <= Tracks.Count; i++) upcoming.Enqueue(Tracks[(index + i) % Tracks.Count]);
        }
    }

    public string Select(string track)
    {
        if (!Tracks.Contains(track, MusicLibrary.Paths)) throw new ArgumentException("曲目已不在列表中。");
        Remember(track);
        Current = track;
        SetOrder(Order);
        return track;
    }

    public string? Next(bool automatic = false)
    {
        if (Tracks.Count == 0 || automatic && Current != null && Order == MusicOrder.RepeatOne) return Current;
        if (upcoming.Count == 0) SetOrder(Order);
        if (!upcoming.TryDequeue(out var track)) return Current;
        Remember(track);
        return Current = track;
    }

    public string? Previous()
    {
        if (!previous.TryPop(out var track)) return Current ?? Next();
        Current = track;
        SetOrder(Order);
        return track;
    }

    private void Remember(string track)
    {
        if (previous.Count >= 100) previous.Clear();
        if (Current != null && !MusicLibrary.Paths.Equals(track, Current)) previous.Push(Current);
    }
}

public sealed class MusicSpectrum(MusicSampleTap samples)
{
    private const int Bits = 11, Length = 1 << Bits;
    private readonly float[] pcm = new float[Length];
    private readonly NAudio.Dsp.Complex[] spectrum = new NAudio.Dsp.Complex[Length];
    private readonly float[] window = Enumerable.Range(0, Length)
        .Select(i => (float)NAudio.Dsp.FastFourierTransform.HannWindow(i, Length)).ToArray();
    private (int Generation, long End)? last;

    public bool TryUpdate(Span<double> bands)
    {
        if (!samples.SnapshotIfChanged(pcm, .16, 0, ref last, out bool changed, out int rate) || !changed) return false;
        for (int i = 0; i < Length; i++) spectrum[i] = new() { X = pcm[i] * window[i] };
        NAudio.Dsp.FastFourierTransform.FFT(true, Bits, spectrum);
        double limit = Math.Clamp(15000d * Length / rate, 2, Length / 2);
        int count = bands.Length;
        int Bin(int band) => (int)Math.Pow(limit, band / (double)count);
        for (int i = 0; i < bands.Length; i++)
        {
            double power = 0;
            int first = Bin(i), end = Math.Max(first + 1, Bin(i + 1));
            for (int j = first; j < end; j++)
            {
                var bin = spectrum[j];
                power = Math.Max(power, bin.X * bin.X + bin.Y * bin.Y);
            }
            double target = Math.Clamp((10 * Math.Log10(power + 1e-10) + 78) / 65, 0, 1);
            bands[i] += (target - bands[i]) * (target > bands[i] ? .65 : .18);
        }
        return true;
    }
}

// A single consumer observes the latest transport state. Seek drags coalesce while
// the decoder is busy. Retain a pending wakeup even if it arrives before WaitAsync.
internal sealed class MusicCommands
{
    internal readonly record struct State(bool Paused, double? Seek, bool Stopped, bool Ended, Exception? Error);
    private readonly object gate = new();
    private TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private State state;
    internal MusicCommands() => changed.SetResult(); // initial play or pause, including commands received during open
    internal State Current { get { lock (gate) return state; } }

    internal void Pause(bool value)
    {
        lock (gate)
        {
            if (state.Paused == value) return;
            state = state with { Paused = value };
            changed.TrySetResult();
        }
    }

    internal void Seek(double value)
    {
        if (!double.IsFinite(value)) return;
        lock (gate)
        {
            state = state with { Seek = Math.Clamp(value, 0, 1) };
            changed.TrySetResult();
        }
    }

    internal void Stop()
    {
        lock (gate)
        {
            state = state with { Stopped = true };
            changed.TrySetResult();
        }
    }

    internal void DeviceStopped(Exception? error)
    {
        lock (gate)
        {
            state = state with { Ended = true, Error = error };
            changed.TrySetResult();
        }
    }

    internal async Task<State> WaitAsync()
    {
        Task next;
        lock (gate) next = changed.Task;
        await next.ConfigureAwait(false);
        lock (gate)
        {
            var command = state;
            state = state with { Seek = null };
            changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            return command;
        }
    }
}

// The UI only posts commands. Open, seek, pause and device disposal stay serialized off the UI thread.
public sealed class MediaMusic(Action<Action> dispatch, Action ended, Action<string> failed) : IDisposable
{
    public static bool Available => OperatingSystem.IsWindows();
    public static void OpenExternal(string path)
    {
        if (!MusicLibrary.IsTrack(path) || !File.Exists(path)) throw new IOException("未找到这首本地音乐。");
        var start = OperatingSystem.IsWindows()
            ? new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }
            : new System.Diagnostics.ProcessStartInfo(OperatingSystem.IsMacOS() ? "/usr/bin/open" : "xdg-open")
                { UseShellExecute = false, ArgumentList = { path } };
        System.Diagnostics.Process.Start(start)?.Dispose();
    }

    private sealed class Request(string path)
    {
        internal readonly string Path = path;
        internal readonly MusicCommands Commands = new();
        internal long Duration;
        internal long Position;
    }

    private Request? active;
    private Task release = Task.CompletedTask;
    private volatile float gain = .5f;
    public event Action? PositionChanged;
    public MusicSampleTap Samples { get; } = new();
    public int Volume { set => gain = Math.Clamp(value, 0, 1000) / 1000f; }
    public bool Loaded => active != null;
    public bool Playing => active is { } play && !play.Commands.Current.Paused;
    public TimeSpan Duration => active is { } play ? TimeSpan.FromTicks(Interlocked.Read(ref play.Duration)) : default;
    public TimeSpan Position => active is { } play ? TimeSpan.FromTicks(Interlocked.Read(ref play.Position)) : default;

    public void Play(string path)
    {
        if (!Available) throw new PlatformNotSupportedException("当前平台请使用系统播放器。");
        if (!MusicLibrary.IsTrack(path)) throw new IOException("请选择本地音频文件。");
        Stop();
        var request = active = new Request(path);
        var previous = release;
        release = Task.Run(async () =>
        {
            await previous.ConfigureAwait(false);
            string? failure = null;
            try
            {
                if (!request.Commands.Current.Stopped) await RunAsync(request).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                failure = $"无法播放「{Path.GetFileName(request.Path)}」，请检查音频设备或文件编码。{ex.GetBaseException().Message}";
            }
            if (!request.Commands.Current.Stopped)
                dispatch(() =>
                {
                    if (active != request) return;
                    active = null;
                    if (failure != null) failed(failure);
                    else ended();
                });
        });
    }

    public void Pause(bool paused) => active?.Commands.Pause(paused);
    public void Seek(double fraction) => active?.Commands.Seek(fraction);

    public void Stop()
    {
        if (active is not { } request) return;
        active = null;
        request.Commands.Stop();
    }

    public void Dispose() { Stop(); Samples.CaptureEnabled = false; }

    private async Task RunAsync(Request request)
    {
        using var reader = MusicFileReader.Open(request.Path, out _);
        if (request.Commands.Current.Stopped) return;
        var source = reader.ToSampleProvider();
        var generation = Samples.Reset(source.WaveFormat.SampleRate);
        try
        {
            using var device = new WaveOutEvent { DeviceNumber = -1, DesiredLatency = 160 };
            device.PlaybackStopped += (_, e) => request.Commands.DeviceStopped(e.Exception);
            var tap = new VolumeTap(this, source, generation, reader, request);
            device.Init(tap, false);
            Samples.SetClock(generation, () => device.GetPosition() / Math.Max(1, device.OutputWaveFormat.BlockAlign));
            Interlocked.Exchange(ref request.Duration, reader.TotalTime.Ticks);
            bool started = false;
            while (true)
            {
                var command = await request.Commands.WaitAsync().ConfigureAwait(false);
                if (command.Stopped) return;
                if (command.Ended)
                {
                    if (command.Error != null) throw new IOException("音频输出失败。", command.Error);
                    break;
                }
                if (command.Paused && device.PlaybackState == PlaybackState.Playing) device.Pause();
                if (command.Seek is double seek) tap.Seek(seek);
                if (!command.Paused && (!started || device.PlaybackState == PlaybackState.Paused))
                {
                    device.Play();
                    started = true;
                }
                // Initial duration, paused position and seeks do not depend on a UI timer.
                dispatch(() => { if (active == request) PositionChanged?.Invoke(); });
            }
        }
        finally { Samples.EndTrack(generation); }
    }

    // Software gain leaves the user's device and system mixer untouched.
    private sealed class VolumeTap(MediaMusic owner, ISampleProvider source, int generation, WaveStream reader,
        Request request) : ISampleProvider
    {
        private readonly object gate = new();
        public WaveFormat WaveFormat => source.WaveFormat;
        internal void Seek(double fraction)
        {
            lock (gate)
            {
                reader.CurrentTime = TimeSpan.FromTicks((long)(reader.TotalTime.Ticks * fraction));
                Interlocked.Exchange(ref request.Position, reader.CurrentTime.Ticks);
            }
        }

        public int Read(float[] buffer, int offset, int count)
        {
            int read;
            lock (gate)
            {
                read = source.Read(buffer, offset, count);
                Interlocked.Exchange(ref request.Position, reader.CurrentTime.Ticks);
            }
            float volume = owner.gain;
            for (int i = offset; i < offset + read; i++) buffer[i] *= volume;
            owner.Samples.Write(generation, buffer, offset, read, WaveFormat.Channels);
            return read;
        }
    }
}

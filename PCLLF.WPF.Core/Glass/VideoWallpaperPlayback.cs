// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System.Buffers;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32.SafeHandles;

namespace PCLLF.Wpf.Glass;

/// <summary>Presents the visible video and its shared frosted texture together from one decoded frame.</summary>
public sealed partial class VideoWallpaperPlayback : IDisposable {
    // One frame being presented and one being timed already live outside this queue.
    // Two more cover short scheduling jitter without pinning four extra RGB32 images.
    private const int BufferedFrameLimit = 2;
    private static readonly Duration NonBlockingLock = new(TimeSpan.Zero);
    private readonly object _gate = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly Stopwatch _clock = new();
    private readonly Dispatcher _dispatcher;
    private Opening? _opening;
    private readonly CancellationTokenSource _stopWorker = new();
    private readonly long _started = Stopwatch.GetTimestamp();
    // Opt-in aggregate timings only. No frame content, paths, per-frame messages or idle timer.
    private readonly FrameTimings? _timings = AppContext.TryGetSwitch("PCLLF.Rendering.MeasureVideo", out bool measure) && measure
        ? new FrameTimings() : null;
    internal string? TimingReport => _timings?.Report();
    internal int WorkerProcessId => _timings == null ? 0 : Volatile.Read(ref _timings.WorkerId);
    internal Action<long, long, double, double, int>? FrameSubmitted { get; set; }

    private sealed class FrameTimings {
        internal long ReadStarted, CopyStarted, Read, Copy, Sample, Blur, Write;
        internal double OpenMs, FirstReadMs, FirstFrameMs;
        internal bool Software;
        internal int Prepared, Presented, Sampled, Skipped, Superseded, Busy, Late;
        internal int WorkerId, Loops;
        internal long Sequence;

        internal string Report() {
            static double Mean(long elapsed, int count) => elapsed * 1000d / Stopwatch.Frequency / Math.Max(count, 1);
            return $"software={Software} openMs={OpenMs:F1} firstReadMs={FirstReadMs:F1} firstFrameMs={FirstFrameMs:F1} " +
                $"prepared={Prepared} submitted={Presented} skip={Skipped} replaced={Superseded} busy={Busy} late={Late} loops={Loops} " +
                $"read={Mean(Read, Prepared):F3} copy={Mean(Copy, Prepared):F3} sample={Mean(Sample, Sampled):F3} " +
                $"blur={Mean(Blur, Sampled):F3} write={Mean(Write, Presented):F3} ms/frame";
        }
    }
    private readonly Action<VideoWallpaperPlayback, Exception> _failed;
    private readonly Action _present;
    private readonly ImageDrawing _picture = new(), _frost = new();
    private readonly Queue<ScheduledFrame> _buffer = new(BufferedFrameLimit);
    private readonly VideoWallpaperBuffers _colorBuffers = new(BufferedFrameLimit + 3);
    private WriteableBitmap? _pictureBitmap, _frostBitmap;
    private FramePair? _pending;
    private bool _paused, _disposed, _queued, _decodeFailed, _presenterFinished, _releasePausedDecoder;
    private volatile bool _navigationActive;
    private volatile bool _needsFrost = true;
    private volatile int _limit;
    // Zero is reserved for unhosted readers and explicit cadence measurements.
    private volatile int _windowRate;

    internal int SampleCount => _timings == null ? 0 : Volatile.Read(ref _timings.Sampled);

    // Diagnostics may request a fixed cadence. Window budgets use source timestamps when no measurement override is active.
    internal int TestRateLimit {
        get => _limit;
        set => _limit = _timings != null && value is 15 or 20 or 30 ? value : 0;
    }

    public void SetFrostNeeded(bool visible) {
        _dispatcher.VerifyAccess();
        if (visible == _needsFrost || _disposed) return;
        _needsFrost = visible;
        if (!visible) { RetireGpu(); _frost.ImageSource = null; }
        // Do not expose a stale frost when the material becomes visible again.
        // Present will attach the next complete pair together on this Dispatcher.
    }
    private FrostParameters _parameters = new(0, 0, false, 24);
    private (int SourceWidth, (int Left, int Right)[] Samples) _frostColumns;

    private sealed record FrostParameters(double Width, double Height, bool Stretch, double Radius);
    private readonly record struct ScheduledFrame(long Offset, FramePair Pair);
    private sealed record FramePair(MediaFoundationVideoReader.Frame Color, byte[]? Frost, int Width, int Height,
        FrameTrace? Trace, GpuPair? Gpu);
    private sealed class FrameTrace(long sequence, int depth) {
        internal readonly long Sequence = sequence, QueuedAt = Stopwatch.GetTimestamp();
        internal readonly int Depth = depth;
        internal long TakenAt, PostedAt;
    }

    // Optional synchronous sink for layered scenes. The frame is borrowed for
    // this dispatcher call only; the decoder recycles it immediately afterwards.
    public delegate void FrameSink(ReadOnlySpan<byte> bgr32, int width, int height);
    private FrameSink? _sceneSink;

    // Only for the verified, limited-range BT.709 scene video. Other wallpapers
    // keep the system colour pipeline and independent synchronized frost output.
    public static VideoWallpaperPlayback PlayScene709(string path, Dispatcher dispatcher, bool paused,
        Action<VideoWallpaperPlayback, Exception> failed, FrameSink sink) =>
        new(path, dispatcher, paused, failed, default, null, sink);

    public ImageSource Source { get; }
    public ImageSource FrostedSource { get; }
    public event EventHandler? FirstFramePresented;

    public VideoWallpaperPlayback(string path, Dispatcher dispatcher, bool paused, Action<VideoWallpaperPlayback, Exception> failed)
        : this(path, dispatcher, paused, failed, default) { }

    public VideoWallpaperPlayback(string path, Dispatcher dispatcher, bool paused, Action<VideoWallpaperPlayback, Exception> failed,
        Size viewportPixels) : this(path, dispatcher, paused, failed, viewportPixels, null) { }

    internal VideoWallpaperPlayback(string path, Dispatcher dispatcher, bool paused, Action<VideoWallpaperPlayback, Exception> failed,
        Size viewportPixels, Action<bool>? beforeFirstRead, FrameSink? sceneSink = null) {
        _sceneSink = sceneSink;
        _needsFrost = sceneSink == null;
        _dispatcher = dispatcher;
        _failed = failed;
        _present = Present;
        _paused = paused;
        if (!paused) _clock.Start();
        Source = new DrawingImage(_picture);
        FrostedSource = new DrawingImage(_frost);
        WallpaperBlurCache.RegisterVideoFrame(FrostedSource);
        _opening = new Opening(this, path, viewportPixels, beforeFirstRead);
        var presenter = new Thread(ScheduleFrames) { IsBackground = true, Name = "视频壁纸播放" };
        presenter.Start();
        _opening.Start();
    }

    public void SetFrostViewport(double width, double height, bool stretch, double backgroundBlur) {
        var current = Volatile.Read(ref _parameters);
        double radius = Math.Sqrt(24 * 24 + backgroundBlur * backgroundBlur);
        if (current.Width != width || current.Height != height || current.Stretch != stretch || current.Radius != radius)
            Volatile.Write(ref _parameters, new(width, height, stretch, radius));
    }

    public void SetNavigationActive(bool active) => _navigationActive = active;

    // Pace before the full-resolution copy, frost pass and WPF upload, using the source clock.
    // Background sleep / performance mode remain stronger policies and stop playback altogether.
    public void SetWindowActivity(bool focused, bool playing, bool softwareRendering,
        PCLCS.VisualProfile profile = PCLCS.VisualProfiles.Default) =>
        _windowRate = PCLCS.VisualProfiles.VideoRate(profile, focused, playing, softwareRendering);

    // Compare source timestamps so 24/25/30 fps clips keep all their frames. Allow for rounded media timestamps.
    internal static bool ShouldPrepareFrame(bool navigating, long offset, long? previous) =>
        !navigating || InNewTimeSlot(30, offset, previous);

    // Select a source frame in each slot, without dropping 30 fps input to 15 fps at a 20 Hz limit.
    internal static bool InNewTimeSlot(int rate, long offset, long? previous) {
        if (previous == null || rate <= 0) return true;
        const long rounding = TimeSpan.TicksPerMillisecond;
        return (offset + rounding) * rate / TimeSpan.TicksPerSecond >
            (previous.Value + rounding) * rate / TimeSpan.TicksPerSecond;
    }

    public void SetPaused(bool paused) {
        lock (_gate) {
            if (_disposed || _paused == paused) return;
            _paused = paused;
            _releasePausedDecoder = false;
            if (paused) { _clock.Stop(); ReleasePending(); }
            else _clock.Start();
            SignalStateChange();
        }
        if (paused && DevComposition.VideoRequested) {
            if (_dispatcher.CheckAccess()) RetireGpu();
            else if (!_dispatcher.HasShutdownStarted) _dispatcher.InvokeAsync(() => { if (_paused) RetireGpu(); });
        }
    }

    // ReadSample can block inside a codec. Never release a COM reader from another
    // thread. A retired attempt retains only its own inputs until the native call returns.
    private sealed class Opening {
        private static readonly SemaphoreSlim Preferred = new(2, 2), Software = new(1, 1);
        private VideoWallpaperPlayback? _owner;
        private readonly VideoWallpaperBuffers _buffers;
        private readonly string _path;
        private readonly bool _scene709;
        private readonly Size _viewport;
        private bool _retryStarted, _preferredFailed, _softwareFailed;
        private readonly Action<bool>? _beforeRead;
        private readonly CancellationTokenSource _worker;
        private Timer? _deadline;

        internal Opening(VideoWallpaperPlayback owner, string path, Size viewport, Action<bool>? beforeRead) {
            _owner = owner;
            _buffers = owner._colorBuffers;
            _worker = owner._stopWorker;
            _path = path;
            _scene709 = owner._sceneSink != null;
            _viewport = viewport;
            _beforeRead = beforeRead;
        }

        internal void Start() {
            _deadline = new Timer(_ => TimeoutReached(), null, 1500, Timeout.Infinite);
            StartReader(false);
        }

        private void StartReader(bool software) {
            new Thread(() => ReadFirst(software)) { IsBackground = true, Name = "视频壁纸解码" }.Start();
        }

        internal void Cancel() {
            Interlocked.Exchange(ref _owner, null);
            _deadline?.Dispose();
        }

        private void TimeoutReached() {
            if (Volatile.Read(ref _owner) is not { } owner) return;
            lock (owner._gate) {
                if (_owner != owner) return;
                if (!_retryStarted) StartRecovery();
                else Fail(owner, new TimeoutException("视频壁纸首帧读取超时。"));
            }
        }

        // Called under _gate. Keep accepting the preferred frame until either reader wins.
        private void StartRecovery() {
            _retryStarted = true;
            _deadline!.Change(4500, Timeout.Infinite);
            Logger.Info("视频壁纸首帧未就绪，尝试软件解码。");
            StartReader(true);
        }

        private void Fail(VideoWallpaperPlayback owner, Exception error) {
            Cancel();
            _ = _worker.CancelAsync();
            owner._opening = null;
            owner.PostFailure(error);
        }

        private void CompleteFailure(bool software, Exception error) {
            if (Volatile.Read(ref _owner) is not { } owner) return;
            lock (owner._gate) {
                if (_owner != owner) return;
                if (software) _softwareFailed = true; else _preferredFailed = true;
                if (!_retryStarted && (error is TimeoutException or COMException)) StartRecovery();
                else if (!_retryStarted || _preferredFailed && _softwareFailed) Fail(owner, error);
            }
        }

        private void ReadFirst(bool software) {
            // Bound even abandoned native calls across rapid wallpaper changes.
            var slots = software ? Software : Preferred;
            if (!slots.Wait(0)) {
                CompleteFailure(software, new TimeoutException("视频解码器正在释放。"));
                return;
            }
            IWallpaperReader? reader = null;
            bool streaming = false;
            try {
                if (Volatile.Read(ref _owner) == null) return;
                long start = Stopwatch.GetTimestamp();
                reader = WallpaperReaderWorker.Open(_path, _viewport, _buffers, software, _worker.Token, _scene709);
                long opened = Stopwatch.GetTimestamp(), timestamp = 0;
                if (Volatile.Read(ref _owner) == null) return;
                _beforeRead?.Invoke(software);
                bool Accept(long time) { timestamp = time; return Volatile.Read(ref _owner) != null; }
                while (Volatile.Read(ref _owner) != null) {
                    if (!reader.Read(Accept, out var frame)) throw new InvalidDataException("视频没有可播放的画面。");
                    if (frame is not { } first) continue;
                    if (Volatile.Read(ref _owner) is not { } owner) { _buffers.Return(first.Buffer); return; }
                    lock (owner._gate) {
                        if (_owner != owner) { _buffers.Return(first.Buffer); return; }
                        Cancel();
                        if (!software && _retryStarted) _ = _worker.CancelAsync();
                        owner._opening = null;
                    }
                    if (owner._timings is { } stats) {
                        Volatile.Write(ref stats.WorkerId, reader.WorkerProcessId);
                        stats.OpenMs = Stopwatch.GetElapsedTime(start, opened).TotalMilliseconds;
                        stats.FirstReadMs = Stopwatch.GetElapsedTime(opened).TotalMilliseconds;
                        stats.Software = software;
                    }
                    slots.Release();
                    streaming = true;
                    owner.Decode(_path, _viewport, reader, first, timestamp, software);
                    return;
                }
            } catch (Exception error) when (Recoverable(error)) {
                CompleteFailure(software, error);
            } finally {
                if (!streaming) {
                    try { reader?.Dispose(); }
                    finally { slots.Release(); }
                }
            }
        }
    }

    private static bool Recoverable(Exception error) => error is System.ComponentModel.Win32Exception or COMException or InvalidDataException or IOException or UnauthorizedAccessException or
        NotSupportedException or DllNotFoundException or EntryPointNotFoundException or ArgumentException or InvalidOperationException or OverflowException or OutOfMemoryException;

    // Marshal maps E_NOTIMPL and E_NOINTERFACE to managed exceptions outside
    // COMException. Both are expected when a decoder cannot export a texture.
    internal static bool RecoverableImport(Exception error) =>
        error is NotImplementedException or InvalidCastException || Recoverable(error);

    private void Decode(string path, Size viewportPixels, IWallpaperReader? reader,
        MediaFoundationVideoReader.Frame firstFrame, long initialTime, bool software) {
        try {
            QueueFrame(firstFrame, 0);
            long? firstTimestamp = initialTime, resumeAfter = null;
            long lastTimestamp = initialTime;
            long? lastPreparedOffset = 0;
            long loopOffset = 0, previousOffset = 0, frameDuration = TimeSpan.TicksPerSecond / 60;
            Func<long, bool> shouldCopy = timestamp => {
                // A seek may land on an earlier keyframe. Do not replay frames already
                // timed or queued before the window was hidden.
                if (resumeAfter is long saved && timestamp <= saved) return false;
                resumeAfter = null;
                lastTimestamp = timestamp;
                bool first = firstTimestamp is null;
                long startTimestamp = firstTimestamp ??= timestamp;
                long offset = loopOffset + Math.Max(0, timestamp - startTimestamp);
                if (!first && offset > previousOffset) frameDuration = offset - previousOffset;
                previousOffset = offset;
                // Keep the media clock moving on dropped frames without copying their pixels.
                int rate = _limit;
                bool navigating = _navigationActive;
                if (rate == 0) {
                    rate = _windowRate;
                    // Protect the foreground transition even when the wallpaper normally runs at 60 fps.
                    if (navigating && rate > 30) rate = 30;
                }
                if (!(rate > 0 ? InNewTimeSlot(rate, offset, lastPreparedOffset)
                               : ShouldPrepareFrame(navigating, offset, lastPreparedOffset))) {
                    if (_timings != null) _timings.Skipped++;
                    return false;
                }
                if (_timings != null) _timings.CopyStarted = Stopwatch.GetTimestamp();
                lastPreparedOffset = offset;
                return true;
            };
            CompositionNative.Device? decoding = null, rejected = null;
            while (WaitForDecodeSlot(reader != null, out bool retire)) {
                if (retire) {
                    // Retire native reference frames and staging allocations off the UI thread.
                    reader!.Dispose();
                    reader = null;
                    decoding = rejected = null;
                    _colorBuffers.Trim();
                    if (firstTimestamp.HasValue) resumeAfter = lastTimestamp;
                    continue;
                }
                // Switch only after a working CPU startup. Request the very same
                // D3D11 adapter as the presenter and seek past already queued frames.
                var candidate = !software && DevComposition.ImportRequested ? _activeGpu?.Device : null;
                if (candidate != null && candidate == rejected) candidate = null;
                if (candidate != decoding) {
                    if (firstTimestamp.HasValue) resumeAfter = lastTimestamp;
                    reader?.Dispose();
                    reader = null;
                    decoding = null;
                    if (candidate != null) {
                        try {
                            reader = new MediaFoundationVideoReader(path, viewportPixels, _colorBuffers, device: candidate);
                            if (resumeAfter is > 0) reader.Seek(resumeAfter.Value);
                            decoding = candidate;
                        } catch (Exception e) when (RecoverableImport(e)) {
                            reader?.Dispose();
                            reader = null;
                            rejected = candidate;
                            _importFailures++;
                        }
                    }
                }
                if (reader == null) {
                    reader = WallpaperReaderWorker.Open(path, viewportPixels, _colorBuffers, software, _stopWorker.Token, _sceneSink != null);
                    if (_timings != null) Volatile.Write(ref _timings.WorkerId, reader.WorkerProcessId);
                    if (resumeAfter is > 0) reader.Seek(resumeAfter.Value);
                }
                if (_timings != null) _timings.ReadStarted = Stopwatch.GetTimestamp();
                MediaFoundationVideoReader.Frame? decoded;
                bool more;
                try { more = reader.Read(shouldCopy, out decoded); }
                catch (Exception e) when (decoding != null && RecoverableImport(e)) {
                    // Unsupported DXGI output, a type change or a retired device.
                    // Reopen without a manager once, keeping the original timeline.
                    _importFailures++;
                    rejected = decoding;
                    decoding = null;
                    reader.Dispose();
                    reader = null;
                    if (firstTimestamp.HasValue) resumeAfter = lastTimestamp;
                    continue;
                }
                if (!more) {
                    if (firstTimestamp is null) throw new InvalidDataException("视频没有可播放的画面。");
                    reader.Seek(0);
                    if (_timings != null) _timings.Loops++;
                    resumeAfter = null;
                    loopOffset = previousOffset + frameDuration;
                    firstTimestamp = null;
                    continue;
                }
                if (decoded is not { } color) continue;
                if (_timings != null) {
                    _timings.Read += _timings.CopyStarted - _timings.ReadStarted;
                    _timings.Copy += Stopwatch.GetTimestamp() - _timings.CopyStarted;
                    _timings.Prepared++;
                }
                QueueFrame(color, previousOffset);
            }
        } catch (Exception error) when (Recoverable(error)) {
            PostFailure(error);
        } finally { reader?.Dispose(); }
    }

    private void QueueFrame(MediaFoundationVideoReader.Frame color, long offset) {
        byte[]? blurPixels = null;
        bool transferred = false;
        try {
            double scale = Math.Min(1, Math.Min(320d / color.Width, 240d / color.Height));
            int width = Math.Max(1, (int)Math.Round(color.Width * scale));
            int height = Math.Max(1, (int)Math.Round(color.Height * scale));
            var gpu = _activeGpu;
            if (color.Device != null && color.Device != gpu?.Device) return;
            if (_needsFrost && gpu == null) {
                blurPixels = ArrayPool<byte>.Shared.Rent(width * height * 4);
                MakeFrost(color, blurPixels, width, height);
            }
            lock (_gate) {
                if (_disposed || _decodeFailed) return;
                var trace = _timings == null ? null : new FrameTrace(++_timings.Sequence, _buffer.Count + 1);
                var pair = new FramePair(color, blurPixels, width, height, trace, gpu);
                _buffer.Enqueue(new(offset, pair));
                transferred = true;
                Monitor.PulseAll(_gate);
            }
        } finally {
            if (!transferred) {
                color.Release(_colorBuffers);
                if (blurPixels is not null) ArrayPool<byte>.Shared.Return(blurPixels);
            }
        }
    }

    // The decoder thread owns the reader. Retain both displayed bitmaps and
    // the resume timestamp, just as for a long ordinary background interval.
    public void ReleasePausedDecoder() {
        lock (_gate) {
            if (_disposed || !_paused || _decodeFailed) return;
            _releasePausedDecoder = true;
            Monitor.PulseAll(_gate);
        }
    }

    private bool WaitForDecodeSlot(bool hasReader, out bool retire) {
        retire = false;
        lock (_gate) {
            while (!_disposed && !_decodeFailed) {
                if (_paused && hasReader) {
                    if ((_releasePausedDecoder || !Monitor.Wait(_gate, 5000)) && _paused && !_disposed && !_decodeFailed) {
                        // The two displayed WriteableBitmaps remain stable. Do not keep
                        // decoded frames and scratch buffers for a long background interval.
                        _releasePausedDecoder = false;
                        ReleaseBuffer();
                        retire = true;
                        return true;
                    }
                } else if (_paused || _buffer.Count >= BufferedFrameLimit) {
                    Monitor.Wait(_gate);
                } else return true;
            }
            return false;
        }
    }

    private bool TakeBufferedFrame(int required, out ScheduledFrame frame) {
        lock (_gate) {
            while (!_disposed && !_decodeFailed && (_paused || _buffer.Count < required)) Monitor.Wait(_gate);
            if (_disposed || _decodeFailed) { frame = default; return false; }
            frame = _buffer.Dequeue();
            if (frame.Pair.Trace is { } trace) trace.TakenAt = Stopwatch.GetTimestamp();
            Monitor.PulseAll(_gate);
            return true;
        }
    }

    private void ScheduleFrames() {
        try {
            // Show the first paired frame as soon as it is decoded, then fill the steady playback buffer.
            if (!TakeBufferedFrame(1, out var first)) return;
            bool firstTransferred = false;
            try { firstTransferred = Enqueue(first.Pair, firstFrame: true); }
            finally { if (!firstTransferred) Release(first.Pair); }

            // A slow dispatcher must still see the first frame before the next timed
            // frame can replace it. Cancellation and pausing wake this wait too.
            lock (_gate) {
                while (_pending != null && !_disposed && !_decodeFailed) Monitor.Wait(_gate);
            }
            using var timer = new PlaybackTimer(_wake);
            long? start = null;
            int consecutiveLateFrames = 0;
            while (TakeBufferedFrame(start is null ? BufferedFrameLimit : 1, out var video)) {
                bool transferred = false;
                try {
                    start ??= PlaybackTicks() - video.Offset;
                    long due = start.Value + video.Offset;
                    if (!WaitUntil(due, timer)) return;
                    // Skip occasional late frames. If decoding cannot catch the old clock, resync
                    // after a short burst so the wallpaper keeps updating as a paired texture.
                    long now = PlaybackTicks();
                    if (now - due > TimeSpan.TicksPerMillisecond * 50)
                    {
                        if (++consecutiveLateFrames < 3) {
                            if (_timings != null) _timings.Late++;
                            continue;
                        }
                        start = now - video.Offset;
                    }
                    consecutiveLateFrames = 0;
                    transferred = Enqueue(video.Pair);
                } finally { if (!transferred) Release(video.Pair); }
            }
        } catch (Exception error) when (error is InvalidOperationException or ArgumentException or DllNotFoundException or EntryPointNotFoundException) {
            PostFailure(error);
        } finally {
            lock (_gate) { _presenterFinished = true; _wake.Dispose(); }
        }
    }

    private void MakeFrost(MediaFoundationVideoReader.Frame color, byte[] pixels, int width, int height) {
        long start = _timings == null ? 0 : Stopwatch.GetTimestamp();
        var source = MemoryMarshal.Cast<byte, uint>(color.Buffer.Span);
        // Sample four points per output pixel before blurring to keep fine moving details from shimmering.
        if (_frostColumns.SourceWidth != color.Width || _frostColumns.Samples.Length != width) {
            _frostColumns = (color.Width, SampleColumns(color.Width, width));
        }
        SampleFrost(source, color.Width, color.Height, _frostColumns.Samples, height, pixels);
        var options = Volatile.Read(ref _parameters);
        var sigma = FrostSigma(options, color.Width, color.Height, width, height);
        long blur = _timings == null ? 0 : Stopwatch.GetTimestamp();
        WallpaperBlurCache.BlurPbgra32(pixels, width, height, sigma.X, sigma.Y);
        if (_timings != null) {
            _timings.Sampled++;
            _timings.Sample += blur - start;
            _timings.Blur += Stopwatch.GetTimestamp() - blur;
        }
    }

    internal static (int Left, int Right)[] SampleColumns(int sourceWidth, int width) {
        var columns = new (int Left, int Right)[width];
        for (int x = 0; x < width; x++)
            columns[x] = ((4 * x + 1) * sourceWidth / (4 * width), (4 * x + 3) * sourceWidth / (4 * width));
        return columns;
    }

    internal static void SampleFrost(ReadOnlySpan<uint> source, int stridePixels, int sourceHeight,
        (int Left, int Right)[] samples, int height, byte[] pixels) {
        int width = samples.Length;
        var target = MemoryMarshal.Cast<byte, uint>(pixels.AsSpan(0, width * height * 4));
        for (int y = 0; y < height; y++) {
            int topRow = ((4 * y + 1) * sourceHeight / (4 * height)) * stridePixels;
            int bottomRow = ((4 * y + 3) * sourceHeight / (4 * height)) * stridePixels;
            for (int x = 0; x < width; x++) {
                var (left, right) = samples[x];
                target[y * width + x] = AverageBgr32(source[topRow + left], source[topRow + right],
                    source[bottomRow + left], source[bottomRow + right]);
            }
        }
    }

    // Two 16-bit lanes keep the B/R sums independent. Round each channel once,
    // exactly like the four-tap byte sampler. The unused Bgr32 byte is not alpha.
    internal static uint AverageBgr32(uint a, uint b, uint c, uint d) {
        const uint rb = 0x00ff00ff, g = 0x0000ff00;
        uint redBlue = (a & rb) + (b & rb) + (c & rb) + (d & rb) + 0x00020002;
        uint green = (a & g) + (b & g) + (c & g) + (d & g) + 0x00000200;
        return 0xff000000 | ((redBlue >> 2) & rb) | ((green >> 2) & g);
    }

    private long PlaybackTicks() { lock (_gate) return _clock.Elapsed.Ticks; }

    private bool WaitUntil(long due, PlaybackTimer timer) {
        while (true) {
            long remaining;
            lock (_gate) {
                if (_disposed || _decodeFailed) return false;
                // Release a frame already held by the presentation thread, too. Enqueue
                // rechecks pause under the same gate; no half-frame reaches the dispatcher.
                if (_paused) return true;
                remaining = due - _clock.Elapsed.Ticks;
                if (remaining <= 0) return true;
            }
            timer.Wait(remaining);
        }
    }

    private bool Enqueue(FramePair pair, bool firstFrame = false) {
        lock (_gate) {
            if (_disposed || _paused || _decodeFailed || _dispatcher.HasShutdownStarted) return false;
            if (!_queued) {
                DispatcherPriority priority = firstFrame ? DispatcherPriority.Normal : DispatcherPriority.Render;
                if (_dispatcher.BeginInvoke(priority, _present).Status == DispatcherOperationStatus.Aborted) return false;
                _queued = true;
            }
            if (_timings != null && _pending != null) _timings.Superseded++;
            ReleasePending();
            if (pair.Trace is { } trace) trace.PostedAt = Stopwatch.GetTimestamp();
            _pending = pair;
            return true;
        }
    }

    private void Present() {
        FramePair? pair;
        lock (_gate) { pair = _pending; _pending = null; _queued = false; Monitor.PulseAll(_gate); }
        if (pair is null) return;
        if (pair.Gpu is { } gpu) { _ = PresentGpu(pair, gpu); return; }
        try {
            var color = pair.Color;
            if (_sceneSink is { } sink) {
                unsafe {
                    sink(new ReadOnlySpan<byte>(color.Buffer.Pixels.ToPointer(), color.Buffer.Size), color.Width, color.Height);
                }
                return;
            }
            bool frostVisible = _needsFrost;
            if (frostVisible && pair.Frost == null) return;
            if (!HasSize(_pictureBitmap, color.Width, color.Height) || frostVisible && !HasSize(_frostBitmap, pair.Width, pair.Height)) {
                // The initial textures have no readers. Fill them before publishing either plane.
                var initialPicture = new WriteableBitmap(color.Width, color.Height, 96, 96, PixelFormats.Bgr32, null);
                var initialFrost = frostVisible ? new WriteableBitmap(pair.Width, pair.Height, 96, 96, PixelFormats.Pbgra32, null) : null;
                WritePair(pair, initialPicture, initialFrost);
                bool first = _pictureBitmap is null;
                _pictureBitmap = initialPicture;
                _frostBitmap = initialFrost;
                _picture.Rect = _frost.Rect = new Rect(0, 0, color.Width, color.Height);
                _picture.ImageSource = initialPicture;
                _frost.ImageSource = initialFrost;
                if (first) {
                    if (_timings != null) _timings.FirstFrameMs = Stopwatch.GetElapsedTime(_started).TotalMilliseconds;
                    Logger.Info($"视频壁纸同步播放已就绪（{color.Width}×{color.Height}）");
                    FirstFramePresented?.Invoke(this, EventArgs.Empty);
                }
                return;
            }
            if (_videoOwner != null && _activeGpu == null && !_creatingGpu && CanCompose)
                _ = PrepareGpu(color.Width, color.Height, pair.Width, pair.Height);
            WriteableBitmap picture = _pictureBitmap!;
            WriteableBitmap? frost = frostVisible ? _frostBitmap : null;
            // If WPF is still using either buffer, keep both textures on the previous video frame.
            if (!picture.TryLock(NonBlockingLock)) { if (_timings != null) _timings.Busy++; return; }
            try {
                if (frost != null && !frost.TryLock(NonBlockingLock)) { if (_timings != null) _timings.Busy++; return; }
                try { WritePair(pair, picture, frost); }
                finally { frost?.Unlock(); }
            } finally { picture.Unlock(); }
            if (!_disposed && _picture.ImageSource != picture) _picture.ImageSource = picture;
            if (frost != null && _frost.ImageSource != frost && _needsFrost && !_disposed) _frost.ImageSource = frost;
        } catch (Exception error) when (Recoverable(error)) { Fail(error); }
        finally { Release(pair); }
    }

    private static bool HasSize(WriteableBitmap? bitmap, int width, int height) =>
        bitmap is not null && bitmap.PixelWidth == width && bitmap.PixelHeight == height;

    private void WritePair(FramePair pair, WriteableBitmap picture, WriteableBitmap? frost) {
        long start = _timings == null ? 0 : Stopwatch.GetTimestamp();
        var color = pair.Color;
        picture.WritePixels(new Int32Rect(0, 0, color.Width, color.Height), color.Buffer.Pixels, color.Buffer.Size, color.Width * 4, 0, 0);
        frost?.WritePixels(new Int32Rect(0, 0, pair.Width, pair.Height), pair.Frost!, pair.Width * 4, 0);
        RecordSubmission(pair, start);
    }

    private void RecordSubmission(FramePair pair, long start) {
        if (_timings != null) {
            _timings.Write += Stopwatch.GetTimestamp() - start;
            _timings.Presented++;
            if (pair.Trace is { } trace)
                FrameSubmitted?.Invoke(trace.Sequence, _timings.Presented,
                    Stopwatch.GetElapsedTime(trace.QueuedAt, trace.TakenAt).TotalMilliseconds,
                    Stopwatch.GetElapsedTime(trace.PostedAt, start).TotalMilliseconds, trace.Depth);
        }
    }

    private void Fail(Exception error) {
        lock (_gate) {
            if (_disposed || _decodeFailed) return;
            _decodeFailed = true;
            ReleasePending();
            ReleaseBuffer();
            SignalStateChange();
        }
        _failed(this, error);
    }

    private void Release(FramePair pair) {
        pair.Color.Release(_colorBuffers);
        if (pair.Frost != null) ArrayPool<byte>.Shared.Return(pair.Frost);
    }

    private void ReleasePending() { if (_pending is { } pair) Release(pair); _pending = null; }

    private void ReleaseBuffer() { while (_buffer.TryDequeue(out var frame)) Release(frame.Pair); }

    private void SignalStateChange() {
        Monitor.PulseAll(_gate);
        if (!_presenterFinished) _wake.Set();
    }

    private void PostFailure(Exception error) {
        if (!_dispatcher.HasShutdownStarted) _dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => Fail(error)));
    }

    public void Dispose() {
        lock (_gate) {
            if (_disposed) return;
            _disposed = true;
            _ = _stopWorker.CancelAsync();
            _opening?.Cancel();
            _opening = null;
            _clock.Stop();
            _colorBuffers.Dispose();
            ReleasePending();
            ReleaseBuffer();
            SignalStateChange();
        }
        if (_dispatcher.CheckAccess()) ClearTextures();
        else if (!_dispatcher.HasShutdownStarted) _dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(ClearTextures));
    }

    private void ClearTextures() {
        RetireGpu();
        if (_videoOwner != null) _videoOwner.LocationChanged -= MonitorChanged;
        _videoOwner = null;
        _picture.ImageSource = _frost.ImageSource = null;
        _sceneSink = null;
        _pictureBitmap = _frostBitmap = null;
    }

    // A per-player timer avoids changing the process-wide timer resolution for the rest of the launcher.
    private sealed class PlaybackTimer : WaitHandle {
        private readonly AutoResetEvent _control;
        private readonly WaitHandle[]? _handles;
        internal PlaybackTimer(AutoResetEvent control) {
            _control = control;
            const uint highResolution = 0x2, synchronizeAndModify = 0x00100002;
            SafeWaitHandle = CreateWaitableTimerExW(0, 0, highResolution, synchronizeAndModify);
            if (!SafeWaitHandle.IsInvalid) _handles = [control, this];
        }

        internal void Wait(long ticks) {
            if (ticks == long.MaxValue) { _control.WaitOne(); return; }
            long due = -ticks;
            if (_handles is not null && SetWaitableTimer(SafeWaitHandle, ref due, 0, 0, 0, false)) {
                WaitAny(_handles);
                return;
            }
            _control.WaitOne((int)Math.Clamp((ticks - 1) / TimeSpan.TicksPerMillisecond + 1, 1, int.MaxValue));
        }

        [DllImport("kernel32", ExactSpelling = true)]
        private static extern SafeWaitHandle CreateWaitableTimerExW(nint attributes, nint name, uint flags, uint access);
        [DllImport("kernel32", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWaitableTimer(SafeWaitHandle timer, ref long due, int period, nint callback, nint state, [MarshalAs(UnmanagedType.Bool)] bool resume);
    }
}

// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;

namespace PCLLF.Wpf.Glass;

internal interface IWallpaperReader : IDisposable {
    int WorkerProcessId => 0;
    bool Read(Func<long, bool> shouldCopy, out MediaFoundationVideoReader.Frame? frame);
    void Seek(long timestamp);
}

/// <summary>Only the recovery decoder runs out-of-process. The pipes carry commands
/// and timestamps. A single bounded shared frame is reused until the next request.</summary>
public sealed class WallpaperReaderWorker {
    public const string Command = "--lf-wallpaper-reader";
    private const int Capacity = 1920 * 1080 * 4;
    private const byte Next = 1, SeekTo = 2;
    private const int MaxDecoderProcessors = 4;
    private const int OperationTimeoutMs = 4000;
    private long _deadline;
    private WallpaperReaderWorker() { }

    public static int Run() {
        if (!Console.IsInputRedirected || !Console.IsOutputRedirected) return 1;
        var worker = new WallpaperReaderWorker();
        int result = 1;
        var thread = new Thread(() => {
            try {
                worker.Serve();
                result = 0;
            } catch (Exception) { /* The client detects a closed pipe and uses the WPF player. */ }
        }) { IsBackground = true, Name = "壁纸备用解码" };
        thread.Start();
        // Never release a COM reader from a second thread. Only this dedicated
        // worker exits on a stuck native call; an idle, paused video has no deadline.
        while (!thread.Join(250)) {
            long deadline = Volatile.Read(ref worker._deadline);
            if (deadline != 0 && Environment.TickCount64 >= deadline) return 2;
        }
        return result;
    }

    [DllImport("kernel32.dll")]
    private static extern bool QueryIdleProcessorCycleTime(ref uint bytes, [Out] ulong[] idle);

    // Bound software decoder fan-out on high-core machines before MF creates its
    // worker pool. Apply this inside the helper so direct and hosted starts agree.
    private static void SelectWorkers() {
        try {
            using var child = Process.GetCurrentProcess();
            ulong allowed = (ulong)(nuint)child.ProcessorAffinity;
            if (BitOperations.PopCount(allowed) <= MaxDecoderProcessors) return;
            ulong[] before = new ulong[64], after = new ulong[64];
            uint bytes = 64 * sizeof(ulong);
            if (!QueryIdleProcessorCycleTime(ref bytes, before)) return;
            Thread.Sleep(80);
            if (!QueryIdleProcessorCycleTime(ref bytes, after)) return;
            var available = Enumerable.Range(0, (int)bytes / sizeof(ulong))
                .Where(i => (allowed & (1UL << i)) != 0)
                .OrderByDescending(i => after[i] > before[i] ? after[i] - before[i] : 0)
                .Take(MaxDecoderProcessors);
            ulong mask = 0;
            foreach (int i in available) mask |= 1UL << i;
            if (BitOperations.PopCount(mask) >= 2) child.ProcessorAffinity = (nint)mask;
        } catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or
            EntryPointNotFoundException or NotSupportedException) { /* Leave the inherited processor mask intact. */ }
    }

    private unsafe void Serve() {
        using var input = new BinaryReader(Console.OpenStandardInput());
        using var reply = new BinaryWriter(Console.OpenStandardOutput());
        string path = input.ReadString();
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path)) return;
        var viewport = new Size(input.ReadDouble(), input.ReadDouble());
        using var map = MemoryMappedFile.OpenExisting(MapName(new Guid(input.ReadBytes(16))), MemoryMappedFileRights.Write);
        using var view = map.CreateViewAccessor(0, Capacity, MemoryMappedFileAccess.Write);
        using var buffers = new VideoWallpaperBuffers(1);
        Volatile.Write(ref _deadline, Environment.TickCount64 + OperationTimeoutMs);
        SelectWorkers();
        using var reader = new MediaFoundationVideoReader(path, viewport, buffers, software: true);
        byte* target = null;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref target);
        try {
            long time = 0;
            bool Accept(long timestamp) { time = timestamp; return true; }
            while (true) {
                Volatile.Write(ref _deadline, 0);
                int command = input.BaseStream.ReadByte();
                Volatile.Write(ref _deadline, Environment.TickCount64 + OperationTimeoutMs);
                if (command == SeekTo) { reader.Seek(input.ReadInt64()); continue; }
                if (command != Next) return;
                if (!reader.Read(Accept, out var next)) reply.Write(-1);
                else if (next is not { } frame) reply.Write(0);
                else {
                    try {
                        frame.Buffer.Span.CopyTo(new Span<byte>(target, Capacity));
                        reply.Write(frame.Width);
                        reply.Write(frame.Height);
                        reply.Write(time);
                    } finally { buffers.Return(frame.Buffer); }
                }
                reply.Flush();
            }
        } finally { view.SafeMemoryMappedViewHandle.ReleasePointer(); }
    }

    private static string MapName(Guid id) => "Local\\PCLLF-Wallpaper-" + id.ToString("N");

    internal static IWallpaperReader Open(string path, Size viewport, VideoWallpaperBuffers buffers,
        bool software, CancellationToken stop) {
        if (!software || Environment.ProcessPath is not { } exe ||
            Assembly.GetEntryAssembly()?.GetName().Name is not ("LivingPCL" or "PCLLF.Native.Facade.Tests") ||
            Path.GetFileName(exe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
            return new MediaFoundationVideoReader(path, viewport, buffers, software);
        return new Client(exe, path, viewport, buffers, stop);
    }

    private sealed class Client : IWallpaperReader {
        private readonly Process _process;
        public int WorkerProcessId => _process.Id;
        private readonly BinaryReader _response;
        private readonly BinaryWriter _commands;
        private readonly VideoWallpaperBuffers _buffers;
        private readonly MemoryMappedFile _map;
        private readonly MemoryMappedViewAccessor _frame;
        private readonly CancellationTokenRegistration _cancellation;
        private readonly CancellationToken _stop;

        internal Client(string exe, string path, Size viewport, VideoWallpaperBuffers buffers, CancellationToken stop) {
            _buffers = buffers;
            _stop = stop;
            var id = Guid.NewGuid();
            _map = MemoryMappedFile.CreateNew(MapName(id), Capacity);
            try {
                _frame = _map.CreateViewAccessor(0, Capacity, MemoryMappedFileAccess.Read);
                _process = Process.Start(new ProcessStartInfo(exe) {
                    ArgumentList = { Command }, UseShellExecute = false, CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden, RedirectStandardInput = true, RedirectStandardOutput = true
                }) ?? throw new IOException("无法启动壁纸备用解码器。");
                _cancellation = stop.Register(Stop);
                _commands = new BinaryWriter(_process.StandardInput.BaseStream);
                _response = new BinaryReader(_process.StandardOutput.BaseStream);
                _commands.Write(Path.GetFullPath(path));
                _commands.Write(viewport.Width);
                _commands.Write(viewport.Height);
                _commands.Write(id.ToByteArray());
                _commands.Flush();
            } catch {
                _cancellation.Dispose();
                if (_process != null) { Stop(); _process.Dispose(); }
                _frame?.Dispose();
                _map.Dispose();
                throw;
            }
        }

        private (int Width, int Height, long Timestamp) ReadHeader() {
            // An anonymous pipe can stay open while Windows is terminating a hung
            // native decoder. Bound this wait too, without touching the shared image
            // or calling the player's callback on the pipe reader thread.
            var reader = _response;
            var pending = Task.Run(() => {
                int width = reader.ReadInt32();
                return width is -1 or 0 ? (width, 0, 0L) : (width, reader.ReadInt32(), reader.ReadInt64());
            });
            try {
                return pending.WaitAsync(TimeSpan.FromMilliseconds(OperationTimeoutMs + 1000), _stop)
                    .GetAwaiter().GetResult();
            } catch (Exception error) when (error is TimeoutException or OperationCanceledException) {
                Stop();
                _ = pending.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                throw new IOException("壁纸备用解码器已超时或停止。", error);
            }
        }

        public unsafe bool Read(Func<long, bool> shouldCopy, out MediaFoundationVideoReader.Frame? frame) {
            frame = null;
            _commands.Write(Next);
            _commands.Flush();
            var (w, h, time) = ReadHeader();
            if (w == -1 || w == 0) return w == 0;
            if (w <= 0 || h <= 0 || WallpaperImageDecoder.OutputScale(w, h) < 1)
                throw new InvalidDataException("壁纸备用解码器返回了无效尺寸。");
            if (!shouldCopy(time)) return true;
            int bytes = checked(w * h * 4);
            byte* data = null;
            _frame.SafeMemoryMappedViewHandle.AcquirePointer(ref data);
            try {
                var buffer = _buffers.Rent(bytes);
                Buffer.MemoryCopy(data, (void*)buffer.Pixels, bytes, bytes);
                frame = new(buffer, w, h);
            } finally { _frame.SafeMemoryMappedViewHandle.ReleasePointer(); }
            return true;
        }

        public void Seek(long timestamp) {
            _commands.Write(SeekTo);
            _commands.Write(timestamp);
            _commands.Flush();
        }

        private void Stop() {
            try { if (!_process.HasExited) _process.Kill(); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }

        public void Dispose() {
            _cancellation.Dispose();
            try {
                _commands.Dispose();
                if (!_process.WaitForExit(500)) Stop();
            } finally {
                _response.Dispose();
                _process.Dispose();
                _frame.Dispose();
                _map.Dispose();
            }
        }
    }
}

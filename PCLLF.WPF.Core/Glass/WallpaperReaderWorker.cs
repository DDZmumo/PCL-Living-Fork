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
    private WallpaperReaderWorker() { }

    public static int Run() {
        if (!Console.IsInputRedirected || !Console.IsOutputRedirected) return 1;
        int result = 1;
        var thread = new Thread(() => {
            try {
                Serve();
                result = 0;
            } catch (Exception) { /* The client detects a closed pipe and uses the WPF player. */ }
        }) { IsBackground = true, Name = "壁纸备用解码" };
        thread.Start();
        thread.Join();
        return result;
    }

    [DllImport("kernel32.dll")]
    private static extern bool QueryIdleProcessorCycleTime(ref uint bytes, [Out] ulong[] idle);

    // Avoid concentrating fallback decoding on the same busy processors. Only the
    // new worker is adjusted, within its existing processor mask, before its first read.
    private static void SelectWorkers(Process child) {
        try {
            ulong allowed = (ulong)(nuint)child.ProcessorAffinity;
            if (BitOperations.PopCount(allowed) <= 2) return;
            ulong[] before = new ulong[64], after = new ulong[64];
            uint bytes = 64 * sizeof(ulong);
            if (!QueryIdleProcessorCycleTime(ref bytes, before)) return;
            Thread.Sleep(80);
            if (!QueryIdleProcessorCycleTime(ref bytes, after)) return;
            var available = Enumerable.Range(0, (int)bytes / sizeof(ulong))
                .Where(i => (allowed & (1UL << i)) != 0 && after[i] > before[i])
                .OrderByDescending(i => after[i] - before[i]).Take(8);
            ulong mask = 0;
            foreach (int i in available) mask |= 1UL << i;
            if (BitOperations.PopCount(mask) >= 2) child.ProcessorAffinity = (nint)mask;
        } catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or
            EntryPointNotFoundException or NotSupportedException) { /* Leave the inherited processor mask intact. */ }
    }

    private static unsafe void Serve() {
        using var input = new BinaryReader(Console.OpenStandardInput());
        using var reply = new BinaryWriter(Console.OpenStandardOutput());
        string path = input.ReadString();
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path)) return;
        var viewport = new Size(input.ReadDouble(), input.ReadDouble());
        using var map = MemoryMappedFile.OpenExisting(MapName(new Guid(input.ReadBytes(16))), MemoryMappedFileRights.Write);
        using var view = map.CreateViewAccessor(0, Capacity, MemoryMappedFileAccess.Write);
        using var buffers = new VideoWallpaperBuffers(1);
        using var reader = new MediaFoundationVideoReader(path, viewport, buffers, software: true);
        byte* target = null;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref target);
        try {
            long time = 0;
            bool Accept(long timestamp) { time = timestamp; return true; }
            while (true) {
                int command = input.BaseStream.ReadByte();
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
        bool software, CancellationToken stop, bool scene709 = false) {
        if (!software || Environment.ProcessPath is not { } exe ||
            Assembly.GetEntryAssembly()?.GetName().Name is not ("LivingPCL" or "PCLLF.Native.Facade.Tests") ||
            Path.GetFileName(exe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
            return new MediaFoundationVideoReader(path, viewport, buffers, software, scene709: scene709);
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

        internal Client(string exe, string path, Size viewport, VideoWallpaperBuffers buffers, CancellationToken stop) {
            _buffers = buffers;
            var id = Guid.NewGuid();
            _map = MemoryMappedFile.CreateNew(MapName(id), Capacity);
            try {
                _frame = _map.CreateViewAccessor(0, Capacity, MemoryMappedFileAccess.Read);
                _process = Process.Start(new ProcessStartInfo(exe) {
                    ArgumentList = { Command }, UseShellExecute = false, CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden, RedirectStandardInput = true, RedirectStandardOutput = true
                }) ?? throw new IOException("无法启动壁纸备用解码器。");
                _cancellation = stop.Register(Stop);
                SelectWorkers(_process);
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

        public unsafe bool Read(Func<long, bool> shouldCopy, out MediaFoundationVideoReader.Frame? frame) {
            frame = null;
            _commands.Write(Next);
            _commands.Flush();
            int w = _response.ReadInt32();
            if (w == -1 || w == 0) return w == 0;
            int h = _response.ReadInt32();
            if (w <= 0 || h <= 0 || WallpaperImageDecoder.OutputScale(w, h) < 1)
                throw new InvalidDataException("壁纸备用解码器返回了无效尺寸。");
            if (!shouldCopy(_response.ReadInt64())) return true;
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

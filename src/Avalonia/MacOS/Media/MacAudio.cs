// SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using PCLLF.Desktop.Backend;

namespace PCLLF.Host.MacOS;

internal static class MacAudio
{
    internal static IAudioOutput Create() => new QueuedAudioOutput(
        "AudioToolbox 输出 · WAV、Ogg Vorbis，其他格式（MP3、AAC、ALAC 等）取决于系统解码器。",
        (rate, channels) => new Output(rate, channels), path => new Input(path));

    private const string Audio = "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox";
    private const string Foundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    private static void Check(int status)
    {
        if (status != 0) throw new IOException($"AudioToolbox 错误 {status}。请检查音频设备或使用系统播放器。");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Format
    {
        internal double Rate;
        internal uint Id, Flags;
        internal int PacketBytes, PacketFrames, FrameBytes, Channels, Bits, Reserved;
        internal static Format Float32(int rate, int channels) => new()
        {
            Rate = rate, Id = 0x6c70636d, Flags = 1 | 8, // lpcm, Float32, packed and interleaved
            PacketBytes = channels * 4, PacketFrames = 1, FrameBytes = channels * 4, Channels = channels, Bits = 32
        };
    }

    private sealed class Input : IPcmDecoder
    {
        private nint file;
        public int SampleRate { get; }
        public int Channels { get; }
        public long Frames { get; }

        internal Input(string path)
        {
            var bytes = Encoding.UTF8.GetBytes(path);
            var url = CFURLCreateFromFileSystemRepresentation(0, bytes, bytes.Length, 0);
            if (url == 0) throw new IOException("无法读取音频路径。");
            try { Check(ExtAudioFileOpenURL(url, out file)); }
            finally { CFRelease(url); }
            try
            {
                int size = Marshal.SizeOf<Format>();
                Check(ReadFormat(file, 0x66666d74, ref size, out var format)); // ffmt
                Channels = format.Channels;
                SampleRate = checked((int)format.Rate);
                if (Channels is not (1 or 2) || SampleRate is < 8000 or > 384000)
                    throw new IOException("不支持此音频的声道数或采样率。");
                var pcm = Format.Float32(SampleRate, Channels);
                Check(ExtAudioFileSetProperty(file, 0x63666d74, Marshal.SizeOf<Format>(), in pcm)); // cfmt
                size = sizeof(long);
                Check(ReadFrames(file, 0x2366726d, ref size, out long frames)); // #frm
                Frames = frames;
            }
            catch { Dispose(); throw; }
        }

        public int Read(float[] samples, int frames)
        {
            var pin = GCHandle.Alloc(samples, GCHandleType.Pinned);
            try
            {
                var list = new BufferList { Count = 1, Buffer = new Buffer {
                    Channels = Channels, Bytes = checked(frames * Channels * 4), Data = pin.AddrOfPinnedObject()
                } };
                Check(ExtAudioFileRead(file, ref frames, ref list));
                return frames;
            }
            finally { pin.Free(); }
        }

        public long Seek(long frame) { Check(ExtAudioFileSeek(file, frame)); return frame; }
        public void Dispose()
        {
            if (file != 0) ExtAudioFileDispose(file);
            file = 0;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Buffer { internal int Channels, Bytes; internal nint Data; }
        [StructLayout(LayoutKind.Sequential)]
        private struct BufferList { internal int Count; internal Buffer Buffer; }

        [DllImport(Foundation)] private static extern nint CFURLCreateFromFileSystemRepresentation(nint allocator,
            byte[] data, nint length, byte isDirectory);
        [DllImport(Foundation)] private static extern void CFRelease(nint value);
        [DllImport(Audio)] private static extern int ExtAudioFileOpenURL(nint url, out nint file);
        [DllImport(Audio, EntryPoint = "ExtAudioFileGetProperty")]
        private static extern int ReadFormat(nint file, uint key, ref int size, out Format format);
        [DllImport(Audio, EntryPoint = "ExtAudioFileGetProperty")]
        private static extern int ReadFrames(nint file, uint key, ref int size, out long frames);
        [DllImport(Audio)] private static extern int ExtAudioFileSetProperty(nint file, uint key, int size, in Format format);
        [DllImport(Audio)] private static extern int ExtAudioFileRead(nint file, ref int frames, ref BufferList list);
        [DllImport(Audio)] private static extern int ExtAudioFileSeek(nint file, long offset);
        [DllImport(Audio)] private static extern int ExtAudioFileDispose(nint file);
    }

    private sealed class Output : IPcmQueue
    {
        private readonly Format format;
        private readonly Callback callback;
        private readonly ConcurrentQueue<nint> free = new();
        private nint queue;
        private int queued;
        public int QueuedFrames => Volatile.Read(ref queued);

        // Only the fixed prefix of AudioQueueBuffer is accessed. The queue owns
        // its memory and returns a buffer when its samples have been consumed.
        [StructLayout(LayoutKind.Sequential)]
        private struct QueueBuffer { public int Capacity; public nint Data; public int Size; }
        private static readonly int SizeOffset = Marshal.OffsetOf<QueueBuffer>(nameof(QueueBuffer.Size)).ToInt32();

        internal Output(int rate, int channels)
        {
            format = Format.Float32(rate, channels);
            callback = Return;
            Open();
        }

        private void Open() => Check(AudioQueueNewOutput(in format, callback, 0, 0, 0, 0, out queue));
        private void Return(nint context, nint source, nint buffer)
        {
            int bytes = Marshal.ReadInt32(buffer, SizeOffset);
            Interlocked.Add(ref queued, -bytes / format.FrameBytes);
            free.Enqueue(buffer);
        }

        public void Enqueue(float[] samples, int frames)
        {
            if (!free.TryDequeue(out var buffer))
                Check(AudioQueueAllocateBuffer(queue, checked(samples.Length * sizeof(float)), out buffer));
            var header = Marshal.PtrToStructure<QueueBuffer>(buffer);
            int bytes = checked(frames * format.FrameBytes);
            if (bytes > header.Capacity) throw new IOException("音频缓冲区不足。");
            Marshal.Copy(samples, 0, header.Data, bytes / sizeof(float));
            Marshal.WriteInt32(buffer, SizeOffset, bytes);
            Interlocked.Add(ref queued, frames);
            Check(AudioQueueEnqueueBuffer(queue, buffer, 0, 0));
        }

        public void SetPaused(bool paused) => Check(paused ? AudioQueuePause(queue) : AudioQueueStart(queue, 0));
        public void Clear() { Dispose(); Open(); }
        public void Dispose()
        {
            if (queue == 0) return;
            // Synchronous disposal prevents callbacks from an old track or seek
            // from adding stale buffers to the replacement queue.
            AudioQueueDispose(queue, 1);
            GC.KeepAlive(callback);
            queue = 0;
            free.Clear();
            queued = 0;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void Callback(nint context, nint queue, nint buffer);
        [DllImport(Audio)] private static extern int AudioQueueNewOutput(in Format format, Callback callback,
            nint context, nint loop, nint mode, uint flags, out nint queue);
        [DllImport(Audio)] private static extern int AudioQueueAllocateBuffer(nint queue, int capacity, out nint buffer);
        [DllImport(Audio)] private static extern int AudioQueueEnqueueBuffer(nint queue, nint buffer, int count, nint descriptions);
        [DllImport(Audio)] private static extern int AudioQueueStart(nint queue, nint startTime);
        [DllImport(Audio)] private static extern int AudioQueuePause(nint queue);
        [DllImport(Audio)] private static extern int AudioQueueDispose(nint queue, byte immediate);
    }
}

// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// Adapted from PCLLF.WPF.Core/Glass/MediaFoundationVideoReader.cs. No WPF or D3D host required.
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PCLLF.Desktop.Platform;

public static class MediaVideo
{
    public static bool Available => OperatingSystem.IsWindows();
    public static bool IsVideo(string? path) => Path.GetExtension(path)?.ToLowerInvariant() is
        ".mp4" or ".m4v" or ".mov" or ".webm" or ".mkv" or ".avi" or ".wmv";

    // The callback borrows one reusable, top-down BGRX buffer until it returns.
    // Reading and releasing the source must happen on the same MTA thread.
    public static void Run(string path, int edge, int fps, ManualResetEventSlim visible,
        Action<byte[], int, int> present, CancellationToken token)
    {
        if (!Available) throw new PlatformNotSupportedException("此平台暂不支持视频壁纸，请选择静态图片。");
        if (!IsVideo(path) || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") || path.StartsWith("//"))
            throw new IOException("请使用本地视频文件。");
        visible.Wait(token);
        using var source = new Source(path, Math.Clamp(edge, 640, 1920));
        var clock = new Stopwatch();
        long interval = TimeSpan.TicksPerSecond / Math.Clamp(fps, 1, 60);
        long? origin = null;
        long next = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (!visible.IsSet)
            {
                clock.Stop();
                visible.Wait(token);
                clock.Start();
            }
            if (source.Read(Due, present)) continue;
            if (!origin.HasValue) throw new InvalidDataException("视频中没有可播放的画面。");
            // A single-frame file must not spin the decoder while looping.
            if (token.WaitHandle.WaitOne(TimeSpan.FromTicks(interval))) token.ThrowIfCancellationRequested();
            source.Rewind();
            origin = null;
            next = 0;
        }

        bool Due(long timestamp)
        {
            if (!origin.HasValue) { origin = timestamp; clock.Restart(); }
            long elapsed = clock.Elapsed.Ticks;
            long position = checked(timestamp - origin.Value);
            if (position < next) return false;
            if (position - elapsed > TimeSpan.TicksPerSecond * 5 || elapsed - position > TimeSpan.TicksPerSecond)
            {
                // Discontinuous timestamps and slow decoders must not freeze or spin the wallpaper.
                origin = timestamp;
                elapsed = position = 0;
                clock.Restart();
            }
            long delay = position - elapsed;
            if (delay > 0 && token.WaitHandle.WaitOne(TimeSpan.FromTicks(delay))) token.ThrowIfCancellationRequested();
            next = Math.Max(position + interval - TimeSpan.TicksPerMillisecond, elapsed);
            return visible.IsSet;
        }
    }

    private sealed class Source : IDisposable
    {
        private const uint VideoStream = 0xffff_fffc;
        private static readonly Guid SizeKey = new("1652c33d-d6b2-4012-b834-72030849a37d");
        private static readonly Guid StrideKey = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
        private static readonly Guid Buffer2D = new("33ae5ea6-4316-436f-8ddd-d73d22f829ec");
        private nint reader;
        private int width, height, pitch;
        private bool comStarted, mediaStarted;
        private byte[] pixels = [];
        private readonly ReadSample read;

        internal Source(string path, int maxEdge)
        {
            try
            {
                Check(CoInitializeEx(0, 0));
                comStarted = true;
                Check(MFStartup(0x00020070, 0));
                mediaStarted = true;
                Check(MFCreateAttributes(out var attributes, 3));
                try
                {
                    var set = Method<SetUInt32>(attributes, 21); // IMFAttributes::SetUINT32
                    Check(set(attributes, new Guid("0f81da2c-b537-4672-a8b2-a681b17307a3"), 1)); // advanced processing
                    Check(set(attributes, new Guid("a634a91c-822b-41b9-a494-4de4643612b0"), 1)); // hardware transforms
                    Check(set(attributes, new Guid("9c27891a-ed7a-40e1-88e8-b22727a024ee"), 1)); // low latency
                    Check(MFCreateSourceReaderFromURL(Path.GetFullPath(path), attributes, out reader));
                }
                finally { Release(attributes); }
                var select = Method<SelectStream>(reader, 4);
                Check(select(reader, 0xffff_fffe, 0)); // mute and disable all streams
                Check(select(reader, VideoStream, 1));
                SetOutput(0, 0);
                ReadOutput();
                double scale = (double)maxEdge / Math.Max(width, height);
                if (scale < 1)
                {
                    try
                    {
                        SetOutput(Math.Max(2, (int)(width * scale / 2) * 2), Math.Max(2, (int)(height * scale / 2) * 2));
                    }
                    catch (COMException) when (width <= 1920 && height <= 1920) { SetOutput(0, 0); }
                    ReadOutput();
                }
                Allocate();
                read = Method<ReadSample>(reader, 9);
            }
            catch { Dispose(); throw; }
        }

        private void SetOutput(int w, int h)
        {
            Check(MFCreateMediaType(out var type));
            try
            {
                var set = Method<SetGuid>(type, 24);
                Check(set(type, new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), new Guid("73646976-0000-0010-8000-00aa00389b71")));
                Check(set(type, new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"), new Guid("00000016-0000-0010-8000-00aa00389b71")));
                if (w != 0) Check(Method<SetUInt64>(type, 22)(type, SizeKey, ((ulong)(uint)w << 32) | (uint)h));
                Check(Method<SetType>(reader, 7)(reader, VideoStream, 0, type));
            }
            finally { Release(type); }
        }

        private void ReadOutput()
        {
            Check(Method<GetTypeForStream>(reader, 6)(reader, VideoStream, out var type));
            try
            {
                Check(Method<GetUInt64>(type, 8)(type, SizeKey, out ulong size));
                width = checked((int)(size >> 32));
                height = checked((int)(size & uint.MaxValue));
                if (width <= 0 || height <= 0) throw new InvalidDataException("视频画面的尺寸无效。");
                if (Method<GetInt32>(type, 7)(type, StrideKey, out pitch) < 0)
                    Check(MFGetStrideForBitmapInfoHeader(22, (uint)width, out pitch));
            }
            finally { Release(type); }
        }

        private void Allocate()
        {
            if (width > 1920 || height > 1920) throw new NotSupportedException("系统解码器无法缩小这段视频，请选择 1080p 或更低分辨率的文件。");
            if (pixels.Length != width * height * 4) pixels = GC.AllocateUninitializedArray<byte>(width * height * 4);
        }

        internal bool Read(Func<long, bool> due, Action<byte[], int, int> present)
        {
            Check(read(reader, VideoStream, 0, 0, out uint flags, out long timestamp, out var sample));
            try
            {
                if ((flags & 1) != 0) throw new IOException("读取视频帧失败。");
                if ((flags & 0x20) != 0) { ReadOutput(); Allocate(); }
                if (sample == 0) return (flags & 2) == 0;
                if (!due(timestamp)) return true;
                Check(Method<Contiguous>(sample, 41)(sample, out var buffer));
                try { Copy(buffer); }
                finally { Release(buffer); }
            }
            finally { Release(sample); }
            present(pixels, width, height);
            return true;
        }

        private void Copy(nint buffer)
        {
            if (Marshal.QueryInterface(buffer, in Buffer2D, out var rows) >= 0)
            {
                try
                {
                    Check(Method<LockRows>(rows, 10)(rows, 1, out var top, out int step, out var start, out uint length));
                    try { CopyRows(start, top, length, step); }
                    finally { Check(Method<Unlock>(rows, 4)(rows)); }
                }
                finally { Release(rows); }
                return;
            }
            Check(Method<LockBuffer>(buffer, 3)(buffer, out var data, 0, out uint bytes));
            try { CopyRows(data, pitch < 0 ? data - (nint)pitch * (height - 1) : data, bytes, pitch); }
            finally { Check(Method<Unlock>(buffer, 4)(buffer)); }
        }

        private void CopyRows(nint start, nint top, uint length, int step)
        {
            int stride = width * 4;
            long first = top - start, last = first + (long)step * (height - 1);
            if (start == 0 || Math.Abs((long)step) < stride || Math.Min(first, last) < 0 || Math.Max(first, last) + stride > length)
                throw new InvalidDataException("视频解码缓冲区大小与画面不符。");
            if (stride == step) Marshal.Copy(top, pixels, 0, pixels.Length);
            else for (int y = 0; y < height; y++) Marshal.Copy(top + (nint)y * step, pixels, y * stride, stride);
        }

        internal void Rewind()
        {
            var position = new PropVariant { Type = 20 };
            Check(Method<Seek>(reader, 8)(reader, Guid.Empty, in position));
        }

        public void Dispose()
        {
            Release(reader);
            reader = 0;
            if (mediaStarted) { MFShutdown(); mediaStarted = false; }
            if (comStarted) { CoUninitialize(); comStarted = false; }
        }

        private static T Method<T>(nint target, int slot) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(target), slot * IntPtr.Size));
        private static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);
        private static void Release(nint target) { if (target != 0) Marshal.Release(target); }

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        private struct PropVariant { [FieldOffset(0)] public ushort Type; [FieldOffset(8)] public long Value; }

        private delegate int SetUInt32(nint target, in Guid key, uint value);
        private delegate int SetUInt64(nint target, in Guid key, ulong value);
        private delegate int GetUInt64(nint target, in Guid key, out ulong value);
        private delegate int GetInt32(nint target, in Guid key, out int value);
        private delegate int SetGuid(nint target, in Guid key, in Guid value);
        private delegate int SelectStream(nint reader, uint stream, int enabled);
        private delegate int SetType(nint reader, uint stream, nint reserved, nint type);
        private delegate int GetTypeForStream(nint reader, uint stream, out nint type);
        private delegate int ReadSample(nint reader, uint stream, uint control, nint actual, out uint flags, out long time, out nint sample);
        private delegate int Contiguous(nint sample, out nint buffer);
        private delegate int LockRows(nint rows, int flags, out nint top, out int pitch, out nint start, out uint length);
        private delegate int LockBuffer(nint buffer, out nint data, nint maxLength, out uint length);
        private delegate int Unlock(nint buffer);
        private delegate int Seek(nint reader, in Guid format, in PropVariant position);

        [DllImport("ole32")] private static extern int CoInitializeEx(nint reserved, int coinit);
        [DllImport("ole32")] private static extern void CoUninitialize();
        [DllImport("mfplat")] private static extern int MFStartup(int version, int flags);
        [DllImport("mfplat")] private static extern int MFShutdown();
        [DllImport("mfplat")] private static extern int MFCreateAttributes(out nint attributes, uint count);
        [DllImport("mfplat")] private static extern int MFCreateMediaType(out nint type);
        [DllImport("mfplat")] private static extern int MFGetStrideForBitmapInfoHeader(uint format, uint width, out int stride);
        [DllImport("mfreadwrite", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int MFCreateSourceReaderFromURL(string url, nint attributes, out nint reader);
    }
}

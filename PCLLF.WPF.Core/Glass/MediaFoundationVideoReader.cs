// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System.IO;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using System.Runtime.InteropServices;
using System.Windows;

namespace PCLLF.Wpf.Glass;

/// <summary>Decodes a local file to top-down RGB32 on one background thread.</summary>
internal sealed unsafe class MediaFoundationVideoReader : IWallpaperReader {
    private const uint AllStreams = 0xffff_fffe;
    private const uint VideoStream = 0xffff_fffc;
    private const uint Error = 0x1, EndOfStream = 0x2, CurrentTypeChanged = 0x20;
    private const uint Rgb32Format = 22;
    private static readonly Guid AdvancedVideoProcessing = new("0f81da2c-b537-4672-a8b2-a681b17307a3");
    private static readonly Guid LowLatency = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");
    private static readonly Guid DisableDxva = new("aa456cfd-3943-4a1e-a77d-1838c0ea2e35");
    private static readonly Guid HardwareTransforms = new("a634a91c-822b-41b9-a494-4de4643612b0");
    private static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid Subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d");
    private static readonly Guid DefaultStride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    private static readonly Guid VideoType = new("73646976-0000-0010-8000-00aa00389b71");
    private static readonly Guid Rgb32Type = new("00000016-0000-0010-8000-00aa00389b71");
    private static readonly Guid Buffer2D = new("33ae5ea6-4316-436f-8ddd-d73d22f829ec");
    private static readonly Guid Nv12Type = new("3231564e-0000-0010-8000-00aa00389b71");
    private bool _nv12;
    private nint _reader;
    private int _width, _height, _pitch;
    private bool _comStarted, _mediaStarted;
    private readonly VideoWallpaperBuffers _buffers;

    private readonly CompositionNative.Device? _device;
    private bool _deviceLease;
    internal readonly record struct Frame(VideoWallpaperBuffers.FrameBuffer? Pixels, int Width, int Height,
        CompositionNative.Device? Device = null, int Slot = -1) {
        internal VideoWallpaperBuffers.FrameBuffer Buffer => Pixels ?? throw new InvalidOperationException("Frame is GPU resident.");
        internal void Release(VideoWallpaperBuffers buffers) {
            if (Device != null) Device.Textures.Return(Slot);
            else buffers.Return(Buffer);
        }
    }

    internal MediaFoundationVideoReader(string path, Size viewportPixels, VideoWallpaperBuffers buffers, bool software = false,
        CompositionNative.Device? device = null, bool scene709 = false) {
        _device = device;
        _buffers = buffers;
        try {
            // The UI can retire its producer while ReadSample is blocking.
            // Keep the SafeHandle alive across the reader's entire MF session.
            device?.DangerousAddRef(ref _deviceLease);
            Check(CoInitializeEx(0, 0)); // COINIT_MULTITHREADED
            _comStarted = true;
            Check(MFStartup(0x00020070, 0));
            _mediaStarted = true;
            Check(MFCreateAttributes(out nint attributes, 4));
            try {
                if (device != null) Check(CompositionNative.ui_video_manager(device, attributes));
                SetUInt32(attributes, AdvancedVideoProcessing, 1);
                SetUInt32(attributes, HardwareTransforms, software ? 0u : 1u);
                if (software) SetUInt32(attributes, DisableDxva, 1);
                // MF_LOW_LATENCY avoids decoding a second deep queue in addition to
                // our timestamped presentation queue, particularly for UHD sources.
                SetUInt32(attributes, LowLatency, 1);
                Check(MFCreateSourceReaderFromURL(Path.GetFullPath(path), attributes, out _reader));
            } finally { Release(attributes); }
            var select = (delegate* unmanaged[Stdcall]<nint, uint, int, int>)Method(_reader, 4); // SetStreamSelection
            Check(select(_reader, AllStreams, 0));
            Check(select(_reader, VideoStream, 1));
            // Decode into the native 4:2:0 format when available. Frames
            // rejected by the playback clock then need no RGB conversion.
            _nv12 = scene709 && !software && device == null && Avx2.IsSupported;
            try { SetOutputSize(0, 0); }
            catch (COMException) when (_nv12) { _nv12 = false; SetOutputSize(0, 0); }
            ReadOutputType();
            var target = SelectOutputSize(_width, _height, viewportPixels);
            if (target != (_width, _height)) {
                var original = SelectOutputSize(_width, _height, default);
                try { SetOutputSize(target.Width, target.Height); }
                catch (COMException) when (target != original) { SetOutputSize(original.Width, original.Height); }
                ReadOutputType();
            }
            ValidateSize();
        } catch { Dispose(); throw; }
    }

    internal static (int Width, int Height) SelectOutputSize(int width, int height, Size viewportPixels) {
        double scale = WallpaperImageDecoder.OutputScale(width, height);
        if (viewportPixels.Width > 0 && double.IsFinite(viewportPixels.Width) &&
            viewportPixels.Height > 0 && double.IsFinite(viewportPixels.Height)) {
            // Cover the viewport without stretching one axis, and retain the existing maximum output size.
            double cover = Math.Max(viewportPixels.Width / width, viewportPixels.Height / height);
            // MF's resize transform processes every source sample, even ones we skip before WPF upload.
            // Let the compositor do modest downscales of already bounded frames. Keep the decoder
            // limit for UHD sources, portrait/square inputs and genuinely small viewports.
            if (scale < 1 || cover < .60) scale = Math.Min(scale, cover);
        }
        return scale >= 1 ? (width, height) :
            (Math.Max(2, (int)(width * scale / 2) * 2), Math.Max(2, (int)(height * scale / 2) * 2));
    }

    private void SetOutputSize(int width, int height) {
        Check(MFCreateMediaType(out nint type));
        try {
            SetGuid(type, MajorType, VideoType);
            SetGuid(type, Subtype, _nv12 ? Nv12Type : Rgb32Type);
            if (width != 0) {
                Guid key = FrameSize;
                ulong size = ((ulong)(uint)width << 32) | (uint)height;
                Check(((delegate* unmanaged[Stdcall]<nint, Guid*, ulong, int>)Method(type, 22))(type, &key, size)); // SetUINT64
            }
            Check(((delegate* unmanaged[Stdcall]<nint, uint, nint, nint, int>)Method(_reader, 7))(_reader, VideoStream, 0, type)); // SetCurrentMediaType
        } finally { Release(type); }
    }

    private void ReadOutputType() {
        nint type = 0;
        Check(((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Method(_reader, 6))(_reader, VideoStream, &type)); // GetCurrentMediaType
        try {
            Guid key = FrameSize;
            ulong size = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, Guid*, ulong*, int>)Method(type, 8))(type, &key, &size)); // GetUINT64
            _width = checked((int)(size >> 32));
            _height = checked((int)(size & uint.MaxValue));
            if (_width <= 0 || _height <= 0) throw new InvalidDataException("视频画面的尺寸无效。");
            if (_nv12) {
                if ((_width & 1) != 0 || (_height & 1) != 0) throw new InvalidDataException("NV12 视频尺寸无效。");
                return;
            }
            key = DefaultStride;
            uint pitch = 0;
            int result = ((delegate* unmanaged[Stdcall]<nint, Guid*, uint*, int>)Method(type, 7))(type, &key, &pitch); // GetUINT32
            if (result < 0) Check(MFGetStrideForBitmapInfoHeader(Rgb32Format, (uint)_width, out _pitch));
            else _pitch = unchecked((int)pitch);
        } finally { Release(type); }
    }

    private void ValidateSize() {
        if (WallpaperImageDecoder.OutputScale(_width, _height) < 1)
            throw new NotSupportedException("系统解码器未提供适合壁纸的画面尺寸。");
    }

    /// <summary>Transfers a buffer for an accepted frame. A null frame is a skipped sample or stream tick.</summary>
    public bool Read(Func<long, bool> shouldCopy, out Frame? frame) {
        frame = null;
        uint flags = 0;
        long timestamp = 0;
        nint sample = 0;
        Check(((delegate* unmanaged[Stdcall]<nint, uint, uint, nint, uint*, long*, nint*, int>)Method(_reader, 9))
            (_reader, VideoStream, 0, 0, &flags, &timestamp, &sample)); // ReadSample
        try {
            if ((flags & Error) != 0) throw new IOException("读取视频帧失败。");
            if ((flags & CurrentTypeChanged) != 0) { ReadOutputType(); ValidateSize(); }
            if (sample == 0) return (flags & EndOfStream) == 0;
            if (!shouldCopy(timestamp)) return true;
            if (_device != null) {
                int slot = _device.Textures.Rent();
                try {
                    Check(CompositionNative.ui_video_copy(_device, sample, slot, _width, _height));
                    frame = new(null, _width, _height, _device, slot);
                    return true;
                } catch { _device.Textures.Return(slot); throw; }
            }
            int stride = _width * 4;
            var pixels = _buffers.Rent(stride * _height);
            nint buffer = 0;
            try {
                Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Method(sample, 41))(sample, &buffer)); // ConvertToContiguousBuffer
                if (_nv12) CopyNv12(buffer, pixels);
                else CopyBuffer(buffer, pixels, stride);
                frame = new(pixels, _width, _height);
                return true;
            } catch { _buffers.Return(pixels); throw; }
            finally { Release(buffer); }
        } finally { Release(sample); }
    }

    private void CopyNv12(nint buffer, VideoWallpaperBuffers.FrameBuffer pixels) {
        nint data = 0;
        uint length = 0;
        // IMFMediaBuffer.Lock exposes the contiguous representation, without
        // the driver's surface padding. Refuse unexpected layouts.
        Check(((delegate* unmanaged[Stdcall]<nint, nint*, nint, uint*, int>)Method(buffer, 3))(buffer, &data, 0, &length));
        try {
            if (data == 0 || length != checked(_width * _height * 3 / 2))
                throw new InvalidDataException("NV12 视频缓冲区大小与画面不符。");
            ConvertScene709(new ReadOnlySpan<byte>((void*)data, (int)length),
                new Span<byte>((void*)pixels.Pixels, pixels.Size), _width, _height);
            GC.KeepAlive(pixels);
        } finally { Check(((delegate* unmanaged[Stdcall]<nint, int>)Method(buffer, 4))(buffer)); }
    }

    internal static void ConvertScene709(ReadOnlySpan<byte> input, Span<byte> output, int width, int height) {
        if (width <= 0 || height <= 0 || ((width | height) & 1) != 0 ||
            input.Length != checked(width * height * 3 / 2) || output.Length != checked(width * height * 4))
            throw new ArgumentException("Invalid scene frame extent.");
        // Limited-range BT.709. Two adjacent luma samples share one UV pair.
        static Vector256<int> Clamp(Vector256<int> channel) => Vector256.Min(Vector256.Create(255),
            Vector256.Max(Vector256<int>.Zero, channel >> 8));
        var cb = Vector128.Create((byte)0,0,2,2,4,4,6,6,0,0,0,0,0,0,0,0);
        var cr = Vector128.Create((byte)1,1,3,3,5,5,7,7,0,0,0,0,0,0,0,0);
        fixed (byte* src = input, dst = output) {
            for (int y = 0; y < height; y++) {
                var row = src + y * width;
                var uv = src + width * (height + y / 2);
                var rgb = dst + y * width * 4;
                int x = 0;
                if (Avx2.IsSupported) {
                    for (; x <= width - 8; x += 8) {
                        var chroma = Sse2.LoadScalarVector128((ulong*)(uv + x)).AsByte();
                        var u = Avx2.ConvertToVector256Int32(Ssse3.Shuffle(chroma, cb)) - Vector256.Create(128);
                        var v = Avx2.ConvertToVector256Int32(Ssse3.Shuffle(chroma, cr)) - Vector256.Create(128);
                        var luma = (Avx2.ConvertToVector256Int32(row + x) - Vector256.Create(16)) * 298 + Vector256.Create(128);
                        var result = Clamp(luma + u * 541) | (Clamp(luma - u * 55 - v * 136) << 8)
                            | (Clamp(luma + v * 459) << 16) | Vector256.Create(unchecked((int)0xff000000));
                        result.AsByte().Store(rgb + x * 4);
                    }
                }
                for (; x < width; x++) {
                    int luma = (row[x] - 16) * 298 + 128;
                    int u = uv[x & ~1] - 128, v = uv[x | 1] - 128;
                    rgb[x * 4] = (byte)Math.Clamp((luma + 541 * u) >> 8, 0, 255);
                    rgb[x * 4 + 1] = (byte)Math.Clamp((luma - 55 * u - 136 * v) >> 8, 0, 255);
                    rgb[x * 4 + 2] = (byte)Math.Clamp((luma + 459 * v) >> 8, 0, 255);
                    rgb[x * 4 + 3] = 255;
                }
            }
        }
    }

    private void CopyBuffer(nint buffer, VideoWallpaperBuffers.FrameBuffer pixels, int stride) {
        Guid key = Buffer2D;
        if (Marshal.QueryInterface(buffer, in key, out nint rows) >= 0) {
            try {
                nint top = 0, start = 0;
                int pitch = 0;
                uint length = 0;
                Check(((delegate* unmanaged[Stdcall]<nint, int, nint*, int*, nint*, uint*, int>)Method(rows, 10))
                    (rows, 1, &top, &pitch, &start, &length)); // IMF2DBuffer2::Lock2DSize, read-only
                try { CopyRows(start, top, length, pitch, pixels, stride); }
                finally { Check(((delegate* unmanaged[Stdcall]<nint, int>)Method(rows, 4))(rows)); }
                return;
            } finally { Release(rows); }
        }
        nint data = 0;
        uint lengthBytes = 0;
        Check(((delegate* unmanaged[Stdcall]<nint, nint*, nint, uint*, int>)Method(buffer, 3))(buffer, &data, 0, &lengthBytes)); // IMFMediaBuffer::Lock
        try {
            nint top = _pitch < 0 ? data - (nint)_pitch * (_height - 1) : data;
            CopyRows(data, top, lengthBytes, _pitch, pixels, stride);
        } finally { Check(((delegate* unmanaged[Stdcall]<nint, int>)Method(buffer, 4))(buffer)); }
    }

    private void CopyRows(nint start, nint top, uint length, int pitch, VideoWallpaperBuffers.FrameBuffer pixels, int stride) {
        long first = top - start, last = first + (long)pitch * (_height - 1);
        if (start == 0 || Math.Abs((long)pitch) < stride || Math.Min(first, last) < 0 || Math.Max(first, last) + stride > length)
            throw new InvalidDataException("视频解码缓冲区大小与画面不符。");
        var destination = (byte*)pixels.Pixels;
        if (pitch == stride) Buffer.MemoryCopy((void*)top, destination, pixels.Size, stride * _height);
        else for (int y = 0; y < _height; y++)
            Buffer.MemoryCopy((void*)(top + (nint)y * pitch), destination + y * stride, stride, stride);
        GC.KeepAlive(pixels);
    }

    public void Seek(long timestamp) {
        Guid timeFormat = Guid.Empty;
        var position = new PropVariant { Type = 20, Value = timestamp }; // VT_I8, zero in 100 ns units
        Check(((delegate* unmanaged[Stdcall]<nint, Guid*, PropVariant*, int>)Method(_reader, 8))(_reader, &timeFormat, &position)); // SetCurrentPosition
    }

    public void Dispose() {
        Release(_reader);
        _reader = 0;
        if (_mediaStarted) { _mediaStarted = false; MFShutdown(); }
        if (_comStarted) { _comStarted = false; CoUninitialize(); }
        if (_deviceLease) { _deviceLease = false; _device!.DangerousRelease(); }
    }

    private static nint Method(nint pointer, int slot) => (*(nint**)pointer)[slot];
    private static void Check(int result) => Marshal.ThrowExceptionForHR(result);
    private static void Release(nint pointer) { if (pointer != 0) Marshal.Release(pointer); }
    private static void SetUInt32(nint target, Guid key, uint value) =>
        Check(((delegate* unmanaged[Stdcall]<nint, Guid*, uint, int>)Method(target, 21))(target, &key, value));
    private static void SetGuid(nint target, Guid key, Guid value) =>
        Check(((delegate* unmanaged[Stdcall]<nint, Guid*, Guid*, int>)Method(target, 24))(target, &key, &value));

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant { [FieldOffset(0)] internal ushort Type; [FieldOffset(8)] internal long Value; }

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

// SPDX-License-Identifier: MPL-2.0
using System.Runtime.InteropServices;
using NAudio.Wave;
using PCLLF.Presentation.Shell;

namespace PCLLF.Desktop.Backend;

public sealed class QueuedAudioOutput(string formats, Func<int, int, IPcmQueue> createDevice,
    Func<string, IPcmDecoder>? decode = null) : IAudioOutput
{
    public string Formats => formats;
    internal IPcmQueue CreateDevice(int rate, int channels) => createDevice(rate, channels);

    // Skip Media Foundation and ACM entirely on non-Windows hosts, including
    // failures. Managed decoding keeps Vorbis and ordinary WAV usable offline.
    WaveStream IAudioOutput.OpenTrack(string path)
    {
        var format = MusicFileReader.Detect(path);
        if (format == "Ogg Vorbis") return new MusicFileReader.VorbisWaveStream(path);
        if (format == "WAV")
        {
            var wave = new WaveFileReader(path);
            if (wave.WaveFormat.Encoding is WaveFormatEncoding.Pcm or WaveFormatEncoding.IeeeFloat)
                return wave;
            wave.Dispose();
        }
        if (decode == null) throw new IOException("此格式需要额外的音频解码器，请使用系统播放器。");
        var decoder = decode(path);
        try
        {
            if (decoder.Frames <= 0 || decoder.SampleRate is < 8000 or > 384000 ||
                decoder.Channels is not (1 or 2)) throw new IOException("不支持此采样率或声道数。");
            return new DecodedTrack(decoder);
        }
        catch { decoder.Dispose(); throw; }
    }

    private sealed class DecodedTrack(IPcmDecoder decoder) : WaveStream
    {
        private long position;
        private float[] scratch = [];
        public override WaveFormat WaveFormat { get; } =
            WaveFormat.CreateIeeeFloatWaveFormat(decoder.SampleRate, decoder.Channels);
        public override long Length { get; } = checked(decoder.Frames * decoder.Channels * sizeof(float));
        public override long Position
        {
            get => position;
            set
            {
                long frame = Math.Clamp(value, 0, Length) / WaveFormat.BlockAlign;
                if (frame == decoder.Frames) { position = Length; return; }
                var result = decoder.Seek(frame);
                if (result < 0 || result > decoder.Frames) throw new IOException("音频定位失败。");
                position = result * WaveFormat.BlockAlign;
            }
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var span = buffer.AsSpan(offset, count);
            int frames = (int)(Math.Min(Length - position, count) / WaveFormat.BlockAlign);
            if (frames <= 0) return 0;
            int samples = frames * decoder.Channels;
            if (scratch.Length < samples) scratch = new float[samples];
            int read = decoder.Read(scratch, frames);
            if (read < 0 || read > frames) throw new IOException("无法解码这首音乐。");
            int bytes = read * WaveFormat.BlockAlign;
            MemoryMarshal.AsBytes(scratch.AsSpan(0, read * decoder.Channels)).CopyTo(span);
            position += bytes;
            return bytes;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) decoder.Dispose();
            base.Dispose(disposing);
        }
    }
}

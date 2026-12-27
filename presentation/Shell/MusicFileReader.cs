// SPDX-License-Identifier: MPL-2.0
using System;
using System.IO;
using System.Runtime.InteropServices;
using MeloongCore;
using NAudio.Wave;
using NVorbis;
using PCLCS;

namespace PCLLF.Presentation.Shell;

internal static class MusicFileReader {
    internal static WaveStream Open(string path, out string? format) {
        format = Detect(path);
        try {
            // AudioFileReader chooses by suffix. Bypass it for known mismatches.
            string extension = Path.GetExtension(path);
            switch (format) {
                case "Ogg Vorbis": return new VorbisWaveStream(path);
                case "WAV" when !extension.Equals(".wav", StringComparison.OrdinalIgnoreCase):
                    // ToSampleProvider only accepts PCM and IEEE float tags. Let Media
                    // Foundation normalize extensible or compressed WAV before playback.
                    var wav = new WaveFileReader(path);
                    if (wav.WaveFormat.Encoding is WaveFormatEncoding.Pcm or WaveFormatEncoding.IeeeFloat)
                        return wav;
                    wav.Dispose();
                    break;
                case "MP3":
                case null when extension.Equals(".mp3", StringComparison.OrdinalIgnoreCase):
                    return new Mp3WaveStream(path);
                case "FLAC" or "Ogg Opus" or "Ogg": break;
                default: return new AudioFileReader(path);
            }
        } catch (Exception ex) {
            Logger.Warn(ex, "加载音频文件失败，换用 MediaFoundationReader 重试");
        }
        return new MediaFoundationReader(path);
    }

    // The caller validates the URL against the approved remote audio allow-list.
    // Media Foundation streams the HTTP resource progressively and supports seeking.
    internal static WaveStream OpenRemote(string url) => new MediaFoundationReader(url);

    internal static string? Detect(string path) {
        // First Ogg packet follows the 27-byte page header and up to 255 segment sizes.
        byte[] header = new byte[27 + 255 + 8];
        using var file = File.OpenRead(path);
        ReadOnlySpan<byte> data = ReadHeader();
        // ID3 is metadata, not a codec. Check the bytes after its synchsafe length.
        if (data.Length >= 10 && data.StartsWith("ID3"u8) &&
            (data[6] | data[7] | data[8] | data[9]) < 128) {
            file.Position = 10 + (data[6] << 21) + (data[7] << 14) + (data[8] << 7) + data[9];
            data = ReadHeader();
        }
        if (data.StartsWith("OggS"u8)) {
            if (data.Length > 27 && data[26] > 0 && data.Length >= 27 + data[26]) {
                var packet = data[(27 + data[26])..];
                if (packet.StartsWith("\u0001vorbis"u8)) return "Ogg Vorbis";
                if (packet.StartsWith("OpusHead"u8)) return "Ogg Opus";
            }
            return "Ogg";
        }
        if (data.StartsWith("fLaC"u8)) return "FLAC";
        if (data.Length >= 12 && data.StartsWith("RIFF"u8) && data[8..].StartsWith("WAVE"u8)) return "WAV";
        if (data.Length >= 4 && data[0] == 0xff &&
            (data[1] & 0xe6) == 0xe2 && (data[1] & 0x18) != 0x08 &&
            (data[2] & 0xf0) != 0xf0 && (data[2] & 0x0c) != 0x0c) return "MP3";
        return null;

        ReadOnlySpan<byte> ReadHeader() {
            int count = 0, read;
            while (count < header.Length && (read = file.Read(header, count, header.Length - count)) > 0)
                count += read;
            return header.AsSpan(0, count);
        }
    }

    internal static string FailureHint(string path, string? format) => format is null
        ? LauncherText.Format("无法识别「{0}」的音频格式。请检查文件是否完整，或转换为 MP3、WAV、FLAC 或 Ogg Vorbis。", Path.GetFileName(path))
        : LauncherText.Format("无法解码「{0}」。检测到的格式为 {1}。请检查文件是否完整，或重新编码后再试。", Path.GetFileName(path), format);

    // NAudio 1.7.3 stops reading at EOF but leaves Position at the previous MP3
    // frame. Keep an explicit end position until playback seeks back into the file.
    private sealed class Mp3WaveStream(string path) : Mp3FileReader(path) {
        private readonly object gate = new();
        private long? tailPosition;
        private byte[]? scratch;

        public override long Position {
            get { lock (gate) return tailPosition ?? base.Position; }
            set {
                lock (gate) {
                    // TotalTime can round down to a fraction of a PCM frame.
                    int align = WaveFormat.BlockAlign;
                    if (value > Length - align) { tailPosition = Length; return; }
                    // Seeking directly to the last MP3 frame can return no PCM.
                    // Start two frames back and count bytes actually delivered,
                    // since base.Position includes buffered, unread samples.
                    long target = Math.Max(0L, value - value % align);
                    int tailBytes = 2 * 1152 * align;
                    long tail = Math.Max(0L, Length - tailBytes);
                    base.Position = Math.Min(target, tail);
                    tailPosition = null;
                    if (target >= tail) {
                        scratch ??= new byte[tailBytes];
                        long position = tail;
                        while (position < target) {
                            int read = base.Read(scratch, 0, (int)(target - position));
                            if (read == 0) { tailPosition = Length; return; }
                            position += read;
                        }
                        tailPosition = target;
                    }
                }
            }
        }

        public override int Read(byte[] buffer, int offset, int count) {
            lock (gate) {
                if (tailPosition == Length) return 0;
                int read = base.Read(buffer, offset, count);
                if (read == 0 && count > 0) tailPosition = Length;
                else if (tailPosition is long position) tailPosition = Math.Min(Length, position + read);
                return read;
            }
        }
    }

    // WaveStream uses decoded byte offsets. NVorbis seeks in frames and returns interleaved floats.
    private sealed class VorbisWaveStream : WaveStream {
        private readonly VorbisReader decoder;
        private readonly object gate = new();
        private bool atEnd;
        public override WaveFormat WaveFormat { get; }
        public override long Length { get; }

        internal VorbisWaveStream(string path) {
            var stream = File.OpenRead(path);
            try {
                decoder = new VorbisReader(stream, closeOnDispose: true);
                WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(decoder.SampleRate, decoder.Channels);
                Length = checked(decoder.TotalSamples * WaveFormat.BlockAlign);
            } catch {
                decoder?.Dispose();
                stream.Dispose();
                throw;
            }
        }

        public override long Position {
            get { lock (gate) return atEnd ? Length : decoder.SamplePosition * WaveFormat.BlockAlign; }
            set {
                lock (gate) {
                    // The exact end has no packet for NVorbis to seek to.
                    if (value >= Length) { atEnd = true; return; }
                    long frame = Math.Max(0L, value) / WaveFormat.BlockAlign;
                    if (frame != decoder.SamplePosition) SeekToFrame(frame);
                    atEnd = false;
                }
            }
        }

        private void SeekToFrame(long frame) {
            // A direct seek into a trimmed final packet can leave NVorbis 0.10.5
            // unable to advance. Decode forward by at most one maximum Vorbis block.
            long start = Math.Min(frame, Math.Max(0L, Length / WaveFormat.BlockAlign - 8192));
            decoder.SamplePosition = start;
            if (start == frame) return;
            Span<float> scratch = stackalloc float[1024];
            int remaining = (int)(frame - start) * WaveFormat.Channels;
            while (remaining > 0) {
                int count = Math.Min(remaining, scratch.Length);
                int read = decoder.ReadSamples(scratch[..(count - count % WaveFormat.Channels)]);
                if (read == 0) throw new InvalidDataException("Unexpected end of Ogg Vorbis audio.");
                remaining -= read;
            }
        }

        public override int Read(byte[] buffer, int offset, int count) {
            lock (gate) {
                // Reading past the final granule after a seek can stall NVorbis 0.10.5.
                long remaining = Length - decoder.SamplePosition * WaveFormat.BlockAlign;
                if (atEnd || remaining <= 0) return 0;
                int aligned = (int)Math.Min(remaining, count - count % WaveFormat.BlockAlign);
                if (aligned == 0) return 0;
                var samples = MemoryMarshal.Cast<byte, float>(buffer.AsSpan(offset, aligned));
                return decoder.ReadSamples(samples) * sizeof(float);
            }
        }

        protected override void Dispose(bool disposing) {
            if (disposing) lock (gate) decoder.Dispose();
            base.Dispose(disposing);
        }
    }
}

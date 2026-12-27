// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using NAudio.Wave;

namespace PCLLF.Presentation.Shell;

/// <summary>A bounded window of PCM already delivered to the player. The output thread
/// owns decoder I/O. Clearing or resizing never waits for a decoder read or seek.</summary>
internal sealed class MusicRewindStream : WaveStream {
    private const int PageSize = 64 * 1024;
    private readonly WaveStream source;
    private readonly object io = new(), cache = new();
    private byte[]?[] pages = Array.Empty<byte[]?>();
    private long start, end, cursor;

    internal MusicRewindStream(WaveStream source, int limitMiB) {
        this.source = source;
        start = end = cursor = source.Position;
        SetCacheLimit(limitMiB);
    }

    public override WaveFormat WaveFormat => source.WaveFormat;
    public override long Length => source.Length;
    public long CacheBytes { get { lock (cache) return end - start; } }

    public void ClearCache() {
        lock (cache) {
            Array.Clear(pages, 0, pages.Length);
            start = end;
        }
    }

    public void SetCacheLimit(int mebibytes) {
        int count = Math.Clamp(mebibytes, 0, 32) * (1024 * 1024 / PageSize);
        lock (cache) {
            if (pages.Length == count) return;
            pages = new byte[count][];
            start = end;
        }
    }

    public override long Position {
        get { lock (cache) return cursor; }
        set {
            lock (io) {
                long target = Math.Max(0, value);
                target -= target % WaveFormat.BlockAlign;
                lock (cache) {
                    if (target >= start && target <= end) {
                        cursor = target;
                        return;
                    }
                }
                SeekSource(target);
            }
        }
    }

    private void SeekSource(long target) {
        source.Position = target;
        long actual = source.Position;
        lock (cache) {
            Array.Clear(pages, 0, pages.Length);
            start = end = cursor = actual;
        }
    }

    public override int Read(byte[] buffer, int offset, int count) {
        if (buffer == null) throw new ArgumentNullException(nameof(buffer));
        if (offset < 0 || count < 0 || offset > buffer.Length - count) throw new ArgumentOutOfRangeException();
        lock (io) {
            int copied = 0;
            bool realign;
            lock (cache) {
                if (cursor >= start && cursor < end) {
                    copied = (int)Math.Min(count, end - cursor);
                    Transfer(cursor, buffer, offset, copied, write: false);
                    cursor += copied;
                }
                if (copied == count) return copied;
                realign = cursor != end;
            }
            // Clearing during replay drops the pages, never the playback position.
            if (realign) SeekSource(cursor);
            int read = source.Read(buffer, offset + copied, count - copied);
            lock (cache) {
                if (pages.Length > 0) Transfer(end, buffer, offset + copied, read, write: true);
                cursor = end += read;
                start = Math.Max(start, end - pages.Length * PageSize);
            }
            return copied + read;
        }
    }

    // Reuse small pages as the window wraps. A short listen never allocates the full limit.
    private void Transfer(long at, byte[] buffer, int offset, int count, bool write) {
        while (count > 0) {
            int slot = (int)(at / PageSize % pages.Length);
            int index = (int)(at % PageSize);
            int bytes = Math.Min(count, PageSize - index);
            if (write) Buffer.BlockCopy(buffer, offset, pages[slot] ??= new byte[PageSize], index, bytes);
            else Buffer.BlockCopy(pages[slot]!, index, buffer, offset, bytes);
            count -= bytes;
            offset += bytes;
            at += bytes;
        }
    }

    protected override void Dispose(bool disposing) {
        if (disposing) {
            SetCacheLimit(0);
            source.Dispose();
        }
        base.Dispose(disposing);
    }
}

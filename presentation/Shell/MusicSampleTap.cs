// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Threading;

namespace PCLLF.Presentation.Shell;

/// <summary>One mono sample history for the active playback device. No NAudio or WPF dependency.</summary>
public sealed class MusicSampleTap {
    // Allocate history only while visible. Disabling and re-enabling must never replay an old capture.
    private sealed class History {
        internal readonly float[] Ring = new float[1 << 16];
        internal long Start, End;
        internal int Revision, Track = -1;
    }

    // Serializes the player and changes to its device, never the consumer or an FFT.
    private readonly object gate = new();
    private long handed;
    private int generation;
    private Func<long>? clock;
    private volatile History? history;

    private bool spectrumCapture, rhythmCapture;
    public bool CaptureEnabled {
        get => history != null;
        set { spectrumCapture = value; UpdateCapture(); }
    }

    // Both consumers live on the UI dispatcher. Disabling a consumer must not
    // release the sample ring while the other still needs it.
    public void SetRhythmCapture(bool enabled) {
        if (rhythmCapture == enabled) return;
        rhythmCapture = enabled;
        UpdateCapture();
    }

    private void UpdateCapture() {
        if (spectrumCapture || rhythmCapture) history ??= new History();
        else history = null;
    }

    public int SampleRate { get; private set; } = 44100;

    internal int Reset(int sampleRate) {
        lock (gate) {
            handed = 0;
            clock = null;
            SampleRate = sampleRate > 0 ? sampleRate : 44100;
            return Interlocked.Increment(ref generation);
        }
    }

    internal void SetClock(int owner, Func<long> playedFrames) {
        lock (gate) { if (owner == generation) Volatile.Write(ref clock, playedFrames); }
    }

    internal void EndTrack(int owner) {
        lock (gate) {
            if (owner != generation) return;
            Interlocked.Increment(ref generation);
            clock = null;
            handed = 0;
        }
    }

    internal void Write(int owner, float[] buffer, int offset, int count, int channels) {
        channels = Math.Max(1, channels);
        lock (gate) {
            if (owner != generation) return;
            var capture = history;
            if (capture == null) { handed += count / channels; return; }
            Interlocked.Increment(ref capture.Revision);
            try {
                if (capture.Track != owner) {
                    capture.Track = owner;
                    capture.Start = handed;
                }
                var ring = capture.Ring;
                for (int index = offset; index + channels <= offset + count; index += channels) {
                    float sum = 0;
                    for (int channel = 0; channel < channels; ++channel) sum += buffer[index + channel];
                    ring[(int)(handed++ & (ring.Length - 1))] = sum / channels;
                }
                capture.End = handed;
            } finally { Interlocked.Increment(ref capture.Revision); }
        }
    }

    public bool Snapshot(float[] destination, double lagSeconds, int lead = 0) {
        (int Generation, long End)? position = null;
        return SnapshotIfChanged(destination, lagSeconds, lead, ref position, out _, out _);
    }

    // The device position can move independently of the producer. Do not call the device or copy
    // samples under the player lock. If the producer overlaps a read, discard it without waiting.
    public bool SnapshotIfChanged(float[] destination, double lagSeconds, int lead,
        ref (int Generation, long End)? position, out bool changed, out int rate) {
        changed = false;
        rate = 0;
        var capture = history;
        if (capture == null) return false;
        int track = Volatile.Read(ref generation);
        long playhead = -1;
        if (Volatile.Read(ref clock) is { } played) {
            try { playhead = played(); }
            catch { /* device may be closing */ }
        }
        int revision = Volatile.Read(ref capture.Revision);
        if ((revision & 1) != 0 || capture.Track != track) return false;
        long latest = capture.End;
        int sampleRate = SampleRate;
        long heard = playhead >= 0 ? playhead : latest - (long)(Math.Max(0, lagSeconds) * sampleRate);
        long end = Math.Min(heard + Math.Max(0, lead), latest);
        int length = destination.Length;
        var ring = capture.Ring;
        if (length > ring.Length || end - length < capture.Start || latest - (end - length) > ring.Length) return false;
        bool copy = position != (track, end);
        if (copy) {
            int offset = (int)((end - length) & (ring.Length - 1));
            int first = Math.Min(length, ring.Length - offset);
            Array.Copy(ring, offset, destination, 0, first);
            if (length > first) Array.Copy(ring, 0, destination, first, length - first);
        }
        Thread.MemoryBarrier();
        if (revision != Volatile.Read(ref capture.Revision) || track != Volatile.Read(ref generation) ||
            !ReferenceEquals(capture, history)) {
            if (copy) position = null;
            return false;
        }
        rate = sampleRate;
        changed = copy;
        position = (track, end);
        return true;
    }
}

// SPDX-License-Identifier: MPL-2.0
using NAudio.Wave;

namespace PCLLF.Desktop.Backend;

public sealed partial class MediaMusic
{
    // Reuse the same decoder, transport commands and sample tap as WaveOut.
    // Cap look-ahead at about 100 ms. Never touch a native handle from the
    // visualizer, or keep polling while music is paused.
    private async Task RunQueuedAsync(Request request, QueuedAudioOutput output, VolumeTap tap,
        WaveStream reader, int generation)
    {
        int rate = tap.WaveFormat.SampleRate, channels = tap.WaveFormat.Channels;
        if (rate is < 8000 or > 384000 || channels is not (1 or 2))
            throw new IOException("仅支持单声道或双声道音频。");
        using var device = output.CreateDevice(rate, channels);
        var buffer = new float[rate / 40 * channels];
        long sent = 0, played = 0;
        long lastProgress = Environment.TickCount64;
        Samples.SetClock(generation, () => Interlocked.Read(ref played));
        Interlocked.Exchange(ref request.Duration, reader.TotalTime.Ticks);
        bool paused = false, playing = false, end = false;
        while (true)
        {
            var change = paused ? await request.Commands.WaitAsync().ConfigureAwait(false) :
                request.Commands.TakePending();
            if (change is { } command)
            {
                if (command.Stopped) return;
                if (command.Seek is double seek)
                {
                    device.Clear();
                    playing = end = false;
                    tap.Seek(seek);
                }
                paused = command.Paused;
                if (playing && paused) { device.SetPaused(true); playing = false; }
                lastProgress = Environment.TickCount64;
                dispatch(() => { if (active == request) PositionChanged?.Invoke(); });
            }
            if (paused) continue;
            int queued = device.QueuedFrames;
            if (sent - queued != played)
            {
                Interlocked.Exchange(ref played, sent - queued);
                lastProgress = Environment.TickCount64;
            }
            if (end && queued == 0) return;
            if (!end && queued < rate * 3 / 40)
            {
                int count = tap.Read(buffer, 0, buffer.Length);
                if (count == 0) { end = true; continue; }
                if (count % channels != 0) throw new IOException("音频采样不完整。");
                device.Enqueue(buffer, count / channels);
                sent += count / channels;
                if (!playing) { device.SetPaused(false); playing = true; }
                continue;
            }
            if (!playing) { device.SetPaused(false); playing = true; }
            if (Environment.TickCount64 - lastProgress > 5000)
                throw new IOException("音频设备没有响应，请检查音频输出。");
            await Task.Delay(12).ConfigureAwait(false);
        }
    }
}

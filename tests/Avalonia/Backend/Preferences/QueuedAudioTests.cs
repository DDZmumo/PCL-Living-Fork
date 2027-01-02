// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class QueuedAudioTests
{
    private sealed class Device : IPcmQueue
    {
        internal readonly TaskCompletionSource Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Paused = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Clears;
        internal Action? Closing;
        internal volatile bool Consume;
        private int frames;
        public int QueuedFrames => Consume ? 0 : frames;
        public void Enqueue(float[] samples, int count)
        {
            Assert.True(count > 0 && count <= samples.Length);
            frames += count;
        }
        public void SetPaused(bool paused) => (paused ? Paused : Ready).TrySetResult();
        public void Clear() { frames = 0; Interlocked.Increment(ref Clears); }
        public void Dispose() { Closing?.Invoke(); Released.TrySetResult(); }
    }

    private sealed class Decoder : IPcmDecoder
    {
        public int Channels => 1;
        public int SampleRate => 8000;
        public long Frames => 8000;
        public int Read(float[] samples, int frames) => frames;
        public long Seek(long frame) => frame;
        public void Dispose() { }
    }

    [Fact]
    public async Task PauseSeekResumeAndNaturalEndReleaseNativeQueue()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".flac");
        try
        {
            File.WriteAllBytes(path, "fLaC"u8);
            var device = new Device();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var seeked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var player = new MediaMusic(action => action(), () => ended.TrySetResult(),
                message => ended.TrySetException(new IOException(message)),
                new QueuedAudioOutput("fixture", (_, _) => device, _ => new Decoder()));
            player.PositionChanged += () =>
            {
                if (player.Position == TimeSpan.FromSeconds(.75)) seeked.TrySetResult();
            };
            player.Play(path);
            await device.Ready.Task.WaitAsync(timeout.Token);
            player.Pause(true);
            await device.Paused.Task.WaitAsync(timeout.Token);
            player.Seek(.75);
            await seeked.Task.WaitAsync(timeout.Token);
            Assert.Equal(1, device.Clears);
            Assert.False(player.Playing);
            device.Consume = true;
            player.Pause(false);
            await ended.Task.WaitAsync(timeout.Token);
            Assert.True(device.Released.Task.IsCompleted);
            Assert.False(player.Loaded);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task RapidChangesWaitForTheRetiredDeviceAndSkipAbandonedRequests()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".flac");
        using var finish = new ManualResetEventSlim();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new Device { Closing = () => { closed.TrySetResult(); finish.Wait(timeout.Token); } };
        var last = new Device();
        int count = 0, callbacks = 0;
        try
        {
            File.WriteAllBytes(path, "fLaC"u8);
            using var player = new MediaMusic(action => action(), () => callbacks++, _ => callbacks++,
                new QueuedAudioOutput("fixture", (_, _) => Interlocked.Increment(ref count) == 1 ? first : last,
                    _ => new Decoder()));
            player.Play(path);
            await first.Ready.Task.WaitAsync(timeout.Token);
            player.Pause(true);
            await first.Paused.Task.WaitAsync(timeout.Token);
            for (int i = 0; i < 10; i++) player.Play(path);
            await closed.Task.WaitAsync(timeout.Token);
            Assert.Equal(1, count);
            finish.Set();
            await last.Ready.Task.WaitAsync(timeout.Token);
            Assert.True(first.Released.Task.IsCompletedSuccessfully);
            player.Dispose();
            await last.Released.Task.WaitAsync(timeout.Token);
            Assert.False(player.Loaded);
            Assert.Equal(2, count);
            Assert.Equal(0, callbacks);
        }
        finally { finish.Set(); File.Delete(path); }
    }

    [Fact]
    public void UnsupportedPortableFormatNeverOpensWindowsMediaFoundation()
    {
        var path = Path.GetTempFileName();
        try
        {
            IAudioOutput output = new QueuedAudioOutput("fixture", (_, _) => throw new InvalidOperationException());
            var error = Assert.Throws<IOException>(() => output.OpenTrack(path));
            Assert.Contains("系统播放器", error.Message);
        }
        finally { File.Delete(path); }
    }
}

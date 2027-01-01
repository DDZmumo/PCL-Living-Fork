// SPDX-License-Identifier: MPL-2.0
using System.Text.Json;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using PCLLF.Presentation.Shell;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class MediaTests
{
    [Fact]
    public void OldProfilesHaveUsableDefaultsAndResetKeepsTheLibrary()
    {
        var data = JsonSerializer.Deserialize<WorkspaceData>("{}")!;
        Assert.True(data.MusicAuto);
        Assert.True(data.IncludeMusicFolder);
        Assert.Equal(500, data.MusicVolume);
        data.MusicFiles.Add("retained.ogg");
        data.MusicVolume = 0;
        data.MusicMode = MusicOrder.Shuffle;
        data.MusicPolicy = MusicGamePolicy.PlayInGame;
        data.MusicVisualizer = true;
        data.ResetMusicSettings();
        Assert.Equal(500, data.MusicVolume);
        Assert.Equal("retained.ogg", Assert.Single(data.MusicFiles));
        Assert.Equal(MusicOrder.Sequential, data.MusicMode);
        Assert.Equal(MusicGamePolicy.Keep, data.MusicPolicy);
        Assert.False(data.MusicVisualizer);
    }

    [Fact]
    public void LibraryOnlyIncludesLocalAudioAndPreservesManualOrder()
    {
        var temp = Directory.CreateTempSubdirectory("PCLLF-media-");
        try
        {
            string Touch(string name)
            {
                var path = Path.Combine(temp.FullName, name);
                File.WriteAllBytes(path, []);
                return path;
            }
            var one = Touch("a.MP3");
            var two = Touch("b.flac");
            var other = Touch("notes.txt");
            Touch("video.mp4");
            var tracks = MusicLibrary.Scan(temp.FullName, [two, other, one], CancellationToken.None);
            Assert.Equal(new[] { one, two }, tracks);
            Assert.Equal(new[] { two, one }, MusicLibrary.Scan(null, [two, one, two], CancellationToken.None));
            Assert.False(MusicLibrary.IsTrack("https://example.invalid/music.mp3"));
            Assert.False(MusicLibrary.IsTrack("relative.mp3"));
            Assert.False(MusicLibrary.IsTrack(@"\\host\share\remote.ogg"));
            Assert.True(MediaVideo.IsVideo("sample.MKV"));
            Assert.False(MediaVideo.IsVideo("sample.mkv.png"));
            Assert.False(MediaVideo.IsVideo(null));
            Assert.False(new DesktopServices().Video.Available);
        }
        finally { temp.Delete(recursive: true); }
    }

    [Fact]
    public void ManualSkipOverridesRepeatAndPreviousRestoresHistory()
    {
        var queue = new MusicQueue();
        queue.Replace(["one", "two", "three"], MusicOrder.Sequential);
        Assert.Equal("one", queue.Next());
        Assert.Equal("two", queue.Next(true));
        queue.SetOrder(MusicOrder.RepeatOne);
        Assert.Equal("two", queue.Next(true));
        Assert.Equal("three", queue.Next());
        Assert.Equal("two", queue.Previous());
        Assert.Equal("three", queue.Next());
        Assert.Equal("one", queue.Next());
        queue.Replace(["two"], MusicOrder.Shuffle);
        Assert.Null(queue.Current);
        Assert.Equal("two", queue.Next());
        Assert.Equal("two", queue.Next(true));
        queue.Replace([], MusicOrder.Sequential);
        Assert.Null(queue.Next());
        Assert.Null(queue.Previous());
    }

    [Fact]
    public void ShuffleDoesNotReorderTheDisplayedListOrRepeatAcrossBoundary()
    {
        var queue = new MusicQueue();
        queue.Replace(["one", "two", "three"], MusicOrder.Shuffle);
        var first = Enumerable.Range(0, 3).Select(_ => queue.Next()).ToArray();
        Assert.Equal(3, first.Distinct().Count());
        Assert.NotEqual(first[^1], queue.Next());
        Assert.Equal(new[] { "one", "two", "three" }, queue.Tracks);
        queue.Select("two");
        queue.SetOrder(MusicOrder.Sequential);
        Assert.Equal("three", queue.Next());
    }

    [Fact]
    public void SharedReaderIdentifiesMislabeledSilentWaveWithoutAudioHardware()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".mp3");
        try
        {
            using (var writer = new BinaryWriter(File.Open(file, FileMode.CreateNew, FileAccess.Write)))
            {
                writer.Write("RIFF"u8); writer.Write(36 + 1600); writer.Write("WAVEfmt "u8);
                writer.Write(16); writer.Write((short)1); writer.Write((short)1);
                writer.Write(8000); writer.Write(16000); writer.Write((short)2); writer.Write((short)16);
                writer.Write("data"u8); writer.Write(1600); writer.Write(new byte[1600]);
            }
            using var stream = MusicFileReader.Open(file, out string? format);
            Assert.Equal("WAV", format);
            Assert.Equal(100, stream.TotalTime.TotalMilliseconds, 3);
            stream.Position = stream.Length;
            Assert.Equal(0, stream.Read(new byte[16], 0, 16));
            stream.Position = 0;
            Assert.Equal(16, stream.Read(new byte[16], 0, 16));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void SpectrumReadsOnlyNewActiveSamplesAndReleasesCapture()
    {
        var samples = new MusicSampleTap { CaptureEnabled = true };
        var generation = samples.Reset(44100);
        var spectrum = new MusicSpectrum(samples);
        double[] bins = new double[80];
        Assert.False(spectrum.TryUpdate(bins));
        samples.Write(generation, new float[16384], 0, 16384, 1);
        Assert.True(spectrum.TryUpdate(bins));
        Assert.All(bins, x => Assert.Equal(0, x));
        Assert.False(spectrum.TryUpdate(bins));
        samples.EndTrack(generation);
        samples.CaptureEnabled = false;
        Assert.False(spectrum.TryUpdate(bins));
    }

    [Fact]
    public async Task PausedTransportOnlyWakesForCommandsAndKeepsLatestSeek()
    {
        var commands = new MusicCommands();
        commands.Pause(true); // sent before the reader finished opening
        var initial = await commands.WaitAsync().WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(initial.Paused);
        var waiting = commands.WaitAsync();
        commands.Pause(true);
        commands.Seek(double.NaN);
        // Outlast the old 45 ms poll. The paused reader must not resume on a timer.
        await Task.Delay(120);
        Assert.False(waiting.IsCompleted);
        commands.Seek(.3);
        var seek = await waiting.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(seek.Paused);
        Assert.Equal(.3, seek.Seek);
        commands.Seek(.8);
        commands.Seek(1.2);
        Assert.Equal(1d, (await commands.WaitAsync().WaitAsync(TimeSpan.FromSeconds(2))).Seek);
        var resume = commands.WaitAsync();
        Assert.False(resume.IsCompleted);
        commands.Pause(false);
        var resumed = await resume.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(resumed.Paused);
        Assert.Null(resumed.Seek);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task StopAndDeviceCompletionWakePausedTransport(bool cancel, bool fail)
    {
        var commands = new MusicCommands();
        commands.Pause(true);
        await commands.WaitAsync().WaitAsync(TimeSpan.FromSeconds(2));
        var pending = commands.WaitAsync();
        var error = fail ? new IOException("output unavailable") : null;
        if (cancel) commands.Stop();
        else commands.DeviceStopped(error);
        var result = await pending.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(cancel, result.Stopped);
        Assert.Equal(!cancel, result.Ended);
        Assert.Same(error, result.Error);
    }
}

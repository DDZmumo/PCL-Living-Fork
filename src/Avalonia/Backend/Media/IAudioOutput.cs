// SPDX-License-Identifier: MPL-2.0
using NAudio.Wave;
using PCLLF.Presentation.Shell;

namespace PCLLF.Desktop.Backend;

public interface IAudioOutput
{
    string? Formats => null;
    WaveStream OpenTrack(string path) => MusicFileReader.Open(path, out _);
}

/// <summary>Creates a fresh device for one request and exposes its playback clock in frames.</summary>
public interface IWaveAudioOutput : IAudioOutput
{
    IWavePlayer Open(out Func<long> position);
}

// Interleaved Float32 frames. The device owns each enqueued copy until the
// native buffer is played or cleared. All operations run off the UI thread.
public interface IPcmQueue : IDisposable
{
    int QueuedFrames { get; }
    void Enqueue(float[] samples, int frames);
    void SetPaused(bool paused);
    void Clear();
}

public interface IPcmDecoder : IDisposable
{
    int SampleRate { get; }
    int Channels { get; }
    long Frames { get; }
    int Read(float[] samples, int frames);
    long Seek(long frame);
}

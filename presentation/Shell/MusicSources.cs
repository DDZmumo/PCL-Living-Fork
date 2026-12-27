// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;

namespace PCLLF.Presentation.Shell;

/// <summary>Opens a validated local file through the existing PCLLF decoder selection.</summary>
internal sealed class LocalMusicSource : IMusicSource {
    public Task<MusicSourceResult> OpenAsync(MusicTrack track, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        if (!MusicRuntime.IsLocalTrack(track.Id)) throw new FileNotFoundException("音乐文件不可用。");
        WaveStream reader = MusicFileReader.Open(track.Id, out string? format);
        return Task.FromResult(new MusicSourceResult(reader, format));
    }
}

/// <summary>Streams an approved NeuroKaraoke MP3 through Media Foundation. The
/// byte-range source supplies duration and seeking without downloading the song first.</summary>
internal sealed class NeuroKaraokeMusicSource : IMusicSource {
    // A cancelled native open can keep running. Only release its slot when it really exits.
    private static readonly SemaphoreSlim OpenSlots = new(2, 2);

    private static async Task<MediaFoundationReader> OpenBounded(Uri uri, CancellationToken token) {
        await OpenSlots.WaitAsync(token).ConfigureAwait(false);
        try {
            return await Task.Run(() => (MediaFoundationReader)MusicFileReader.OpenRemote(uri.AbsoluteUri), token)
                .ConfigureAwait(false);
        } finally { OpenSlots.Release(); }
    }

    public async Task<MusicSourceResult> OpenAsync(MusicTrack track, CancellationToken cancellationToken) {
        if (track.Source != MusicSourceType.Online || !MusicRemoteAudio.TryValidate(track.AudioUrl, out Uri uri))
            throw new InvalidDataException("在线音频地址不在允许的来源中。");
        cancellationToken.ThrowIfCancellationRequested();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        try {
            var reader = await AwaitReader(OpenBounded(uri, deadline.Token), deadline.Token).ConfigureAwait(false);
            return new MusicSourceResult(reader, "MP3");
        } catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) {
            throw new TimeoutException("打开在线曲目超时。");
        }
    }

    // Media Foundation opens a URL synchronously and exposes no cancellation
    // token. Stop waiting immediately when the queue switches; the abandoned
    // open owns no audio device, and a late result is disposed by continuation.
    private static async Task<MediaFoundationReader> AwaitReader(Task<MediaFoundationReader> work, CancellationToken token) {
        if (!token.CanBeCanceled) return await work.ConfigureAwait(false);
        if (work.IsCompleted) return Take(await work.ConfigureAwait(false), token);
        var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using (token.Register(() => cancelled.TrySetResult(true))) {
            if (await Task.WhenAny(work, cancelled.Task).ConfigureAwait(false) != work) {
                _ = work.ContinueWith(finished => {
                    if (finished.Status == TaskStatus.RanToCompletion) finished.Result.Dispose();
                    else _ = finished.Exception;
                }, TaskScheduler.Default);
                token.ThrowIfCancellationRequested();
            }
        }
        return Take(await work.ConfigureAwait(false), token);
    }

    private static MediaFoundationReader Take(MediaFoundationReader reader, CancellationToken token) {
        if (!token.IsCancellationRequested) return reader;
        reader.Dispose();
        token.ThrowIfCancellationRequested();
        throw new OperationCanceledException(token);
    }
}

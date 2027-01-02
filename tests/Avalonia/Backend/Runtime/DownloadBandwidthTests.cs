// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Linux.Tests;

public sealed class DownloadBandwidthTests
{
    private const int Chunk = 65536;

    [Fact]
    public async Task UnlimitedIsImmediateAndChangingRatesAffectsAnExistingStream()
    {
        var bandwidth = new DownloadBandwidth();
        using var file = bandwidth.BeginTransfer(default, TimeSpan.FromSeconds(10));
        Assert.Equal(Chunk, file.ReadSize(Chunk));
        var unlimited = file.PaceAsync(Chunk);
        Assert.True(unlimited.IsCompletedSuccessfully);
        await unlimited;
        bandwidth.SetLimit(1);
        Assert.Equal(4096, file.ReadSize(Chunk));
        bandwidth.SetLimit(1024);
        Assert.Equal(16384, file.ReadSize(Chunk));
        bandwidth.SetLimit(int.MaxValue);
        Assert.Equal(Chunk, file.ReadSize(Chunk));
        bandwidth.SetLimit(0);
        Assert.Equal(Chunk, file.ReadSize(Chunk));
    }

    [Fact]
    public async Task ParallelTransfersConsumeOneTotalAllowance()
    {
        var bandwidth = new DownloadBandwidth();
        using var a = bandwidth.BeginTransfer(default, TimeSpan.FromSeconds(10));
        using var b = bandwidth.BeginTransfer(default, TimeSpan.FromSeconds(10));
        using var c = bandwidth.BeginTransfer(default, TimeSpan.FromSeconds(10));
        var clock = Stopwatch.StartNew();
        bandwidth.SetLimit(256);
        await Task.WhenAll(a.PaceAsync(Chunk).AsTask(), b.PaceAsync(Chunk).AsTask(), c.PaceAsync(Chunk).AsTask())
            .WaitAsync(TimeSpan.FromSeconds(5));
        // 192 KiB at 256 KiB/s takes 750 ms. Three independent buckets would take 250 ms.
        Assert.True(clock.Elapsed >= TimeSpan.FromMilliseconds(700), clock.Elapsed.ToString());
    }

    [Fact]
    public async Task PacingDoesNotUseTheNetworkTimeoutButActiveTimeStillExpires()
    {
        var bandwidth = new DownloadBandwidth();
        using var file = bandwidth.BeginTransfer(default, TimeSpan.FromMilliseconds(300));
        bandwidth.SetLimit(256);
        await file.PaceAsync(Chunk);
        await file.PaceAsync(Chunk);
        Assert.False(file.Token.IsCancellationRequested);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Task.Delay(Timeout.InfiniteTimeSpan, file.Token).WaitAsync(TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public async Task RemovingTheLimitReleasesQueuedWorkers()
    {
        var bandwidth = new DownloadBandwidth();
        async Task Transfer()
        {
            using var file = bandwidth.BeginTransfer(default, TimeSpan.FromSeconds(10));
            await file.PaceAsync(Chunk);
        }
        bandwidth.SetLimit(256);
        var workers = Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Transfer()));
        Assert.False(workers.IsCompleted);
        bandwidth.SetLimit(0);
        await workers.WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task CancelingActiveAndQueuedWorkersDoesNotReserveFutureBandwidth()
    {
        var bandwidth = new DownloadBandwidth();
        using var cancel = new CancellationTokenSource();
        async Task Transfer(CancellationToken token)
        {
            using var file = bandwidth.BeginTransfer(token, TimeSpan.FromSeconds(10));
            await file.PaceAsync(Chunk);
        }
        bandwidth.SetLimit(256);
        var workers = Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Transfer(cancel.Token)));
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => workers.WaitAsync(TimeSpan.FromSeconds(2)));
        // Twelve canceled reservations would otherwise add three seconds of delay.
        await Transfer(default).WaitAsync(TimeSpan.FromSeconds(2));
    }
}

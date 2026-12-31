// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Security.Cryptography;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class DesktopJobQueueTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static DesktopJobQueue Queue(LauncherSession session, CancellationToken lifetime = default) =>
        new(title => new DesktopJob(session, title), lifetime);

    [Fact]
    public async Task WaitingAndRunningCancelsAreIndependentAndDrainBeforeNextReservation()
    {
        var session = new LauncherSession();
        var queue = Queue(session);
        var access = JobAccess.Install(Path.GetTempPath(), "same-name");
        var entered = Gate();
        var release = Gate();
        var first = queue.Enqueue(new("duplicate", async (progress, token) =>
        {
            progress.Report(new(3, 4, "a.jar") { RemainingFiles = 1 });
            entered.SetResult();
            await release.Task.WaitAsync(Timeout);
            token.ThrowIfCancellationRequested();
        }, Access: access));
        await entered.Task.WaitAsync(Timeout);
        var skipped = queue.Enqueue(new("duplicate", (_, _) => throw new IOException("must not start"), Access: access));
        int nextStarted = 0;
        var next = queue.Enqueue(new("duplicate", (_, _) =>
        {
            Interlocked.Increment(ref nextStarted);
            return Task.CompletedTask;
        }, Access: access));
        try
        {
            Assert.Equal(.25, queue.Overall);
            Assert.Equal("a.jar", first.Latest?.Label);
            Assert.Equal(1, first.Latest?.RemainingFiles);
            Assert.True(queue.Cancel(skipped));
            Assert.Equal(DesktopJobState.Canceled, skipped.State);
            Assert.True(skipped.Completion.IsCompleted);
            Assert.False(queue.Cancel(skipped));
            Assert.Equal(.375, queue.Overall);
            Assert.True(queue.Cancel(first));
            Assert.True(first.Cancelling);
            Assert.False(queue.Cancel(first));
            Assert.False(first.Completion.IsCompleted);
            Assert.True(session.Instances.IsAnyLocked);
            Assert.Equal(0, nextStarted);
        }
        finally { release.TrySetResult(); }
        await next.Completion.WaitAsync(Timeout);
        Assert.Equal(DesktopJobState.Canceled, first.State);
        Assert.Equal(DesktopJobState.Succeeded, next.State);
        Assert.Equal(1, nextStarted);
        Assert.False(session.Instances.IsAnyLocked);
        Assert.False(session.Tasks.HasActiveWork);
        Assert.Empty(queue.Pending);
    }

    [Fact]
    public async Task SlowCancellationCallbacksDoNotBlockDispatcherAndKeepReservationUntilDrained()
    {
        var session = new LauncherSession();
        var queue = Queue(session);
        var ready = Gate();
        var cancelling = Gate();
        var returned = Gate();
        using var release = new ManualResetEventSlim();
        var item = queue.Enqueue(new("slow", async (_, token) =>
        {
            token.Register(() =>
            {
                cancelling.SetResult();
                if (!release.Wait(Timeout)) returned.TrySetResult();
            });
            ready.SetResult();
            await cancelling.Task.WaitAsync(Timeout);
            token.ThrowIfCancellationRequested();
        }, Access: JobAccess.Install(Path.GetTempPath(), "slow")));
        try
        {
            await ready.Task.WaitAsync(Timeout);
            Assert.True(queue.Cancel(item));
            await cancelling.Task.WaitAsync(Timeout);
            Assert.False(returned.Task.IsCompleted);
            Assert.False(item.Completion.IsCompleted);
            Assert.True(session.Instances.IsAnyLocked);
        }
        finally { release.Set(); }
        await item.Completion.WaitAsync(Timeout);
        Assert.Equal(DesktopJobState.Canceled, item.State);
        Assert.False(session.Instances.IsAnyLocked);
    }

    [Fact]
    public async Task RetryUsesFreshAttemptAndDismissesOnlyItsFailure()
    {
        var session = new LauncherSession();
        var queue = Queue(session);
        int calls = 0;
        var other = queue.Enqueue(new("same", (_, _) => throw new IOException("Authorization: Bearer example.invalid.token")));
        await other.Completion.WaitAsync(Timeout);
        Assert.DoesNotContain("example.invalid.token", other.Error);
        var original = queue.Enqueue(new("same", (_, token) =>
        {
            if (++calls == 1) throw new IOException("first failure");
            token.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }));
        await original.Completion.WaitAsync(Timeout);
        Assert.Equal(2, session.Tasks.GetUpdates().Count);
        Assert.Equal("first failure", original.Error);
        var retry = Assert.IsType<DesktopJobItem>(queue.Retry(original));
        await retry.Completion.WaitAsync(Timeout);
        Assert.Null(queue.Retry(original));
        Assert.False(queue.Cancel(original));
        Assert.Equal(2, calls);
        Assert.Equal(DesktopJobState.Succeeded, retry.State);
        Assert.True(other.CanRetry);
        Assert.Single(session.Tasks.GetUpdates());
        queue.ClearHistory();
        Assert.Null(queue.Retry(other));
        Assert.Empty(session.Tasks.GetUpdates());
        Assert.Empty(queue.History);
    }

    [Fact]
    public async Task SuccessfulCommitCannotBeCanceledOrReplayedAfterRefreshFailure()
    {
        var queue = Queue(new());
        var finishing = Gate();
        var release = Gate();
        var item = queue.Enqueue(new("commit", (_, _) => Task.CompletedTask, async () =>
        {
            finishing.SetResult();
            await release.Task.WaitAsync(Timeout);
            throw new IOException("refresh failed");
        }));
        await finishing.Task.WaitAsync(Timeout);
        Assert.Equal(DesktopJobState.Finishing, item.State);
        Assert.False(queue.Cancel(item));
        release.SetResult();
        await item.Completion.WaitAsync(Timeout);
        Assert.Equal(DesktopJobState.Succeeded, item.State);
        Assert.Contains("refresh failed", item.Error);
        Assert.Null(queue.Retry(item));
    }

    [Fact]
    public async Task LifetimeCancellationNeverStartsWaitingJobsOrReportsALateCommitAsCanceled()
    {
        using var lifetime = new CancellationTokenSource();
        var session = new LauncherSession();
        var queue = Queue(session, lifetime.Token);
        var started = Gate();
        var release = Gate();
        var item = queue.Enqueue(new("commit", async (_, _) =>
        {
            started.SetResult();
            await release.Task.WaitAsync(Timeout);
        }));
        await started.Task.WaitAsync(Timeout);
        var waiting = queue.Enqueue(new("next", (_, _) => throw new IOException("must not start")));
        Assert.Throws<InvalidOperationException>(() =>
            queue.Enqueue(new("cleanup", (_, _) => Task.CompletedTask, Access: JobAccess.Cleanup)));
        lifetime.Cancel();
        release.SetResult();
        await waiting.Completion.WaitAsync(Timeout);
        Assert.Equal(DesktopJobState.Succeeded, item.State);
        Assert.Equal(DesktopJobState.Canceled, waiting.State);
        Assert.False(waiting.CanRetry);
        Assert.False(session.Tasks.HasActiveWork);
        Assert.Empty(queue.Pending);
    }

    [Fact]
    public async Task HistoryIsBoundedAndEvictionRetiresFailures()
    {
        var session = new LauncherSession();
        var queue = Queue(session);
        for (int i = 0; i < 42; i++)
        {
            var attempt = queue.Enqueue(new(i.ToString(), (_, _) => throw new IOException("read failed")));
            await attempt.Completion.WaitAsync(Timeout);
        }
        Assert.Equal(40, queue.History.Count);
        Assert.Equal("2", queue.History[^1].Title);
        Assert.Equal(40, session.Tasks.GetUpdates().Count);
        Assert.False(session.Tasks.HasActiveWork);
    }

    private sealed class LocalResponse(byte[] bytes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
    }

    [Fact]
    public async Task ByteCountsArePerAttemptAndDistinguishFileValidationFromNetworkData()
    {
        var folder = Directory.CreateTempSubdirectory("job-transfer-");
        try
        {
            var bytes = new byte[150_123];
            using var client = new HttpClient(new LocalResponse(bytes));
            var toolbox = new ToolboxDownload(client);
            var queue = Queue(new());
            var save = queue.Enqueue(new("download", (p, ct) =>
                toolbox.Save("https://example.invalid/item", folder.FullName, "item.bin", 1, p, ct)));
            await save.Completion.WaitAsync(Timeout);
            Assert.Equal(DesktopJobState.Succeeded, save.State);
            Assert.Equal(bytes.Length, save.Bytes.DownloadedBytes);
            Assert.Equal(bytes.Length, save.Bytes.WrittenBytes);
            Assert.Equal(0, save.Bytes.ReadBytes);
            Assert.Null(new Transfer(55, 100, "percent").RemainingFiles);
            var file = new Fetch("https://cdn.modrinth.com/data/item", Path.Combine(folder.FullName, "item.bin"),
                Convert.ToHexString(SHA256.HashData(bytes)), bytes.Length);
            var check = queue.Enqueue(new("cached", (p, ct) => Downloads.Batch([file], 2, p, ct)));
            await check.Completion.WaitAsync(Timeout);
            Assert.Equal(DesktopJobState.Succeeded, check.State);
            Assert.Equal(bytes.Length, check.Bytes.ReadBytes);
            Assert.Equal(0, check.Bytes.DownloadedBytes);
            Assert.Equal(0, check.Bytes.WrittenBytes);
            Assert.Equal(0, check.Latest?.RemainingFiles);
        }
        finally { folder.Delete(true); }
    }
}

// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Http.Headers;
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
            Assert.Empty(first.Stages);
            Assert.False(queue.Dismiss(first));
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
        Assert.True(original.Retired);
        Assert.Contains(original, queue.History);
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
    public async Task DismissRemovesOnlyTheSelectedSettledFailureAndItsCoreHandle()
    {
        var session = new LauncherSession();
        var queue = Queue(session);
        var first = queue.Enqueue(new("same", (_, _) => throw new IOException("first")));
        await first.Completion.WaitAsync(Timeout);
        var second = queue.Enqueue(new("same", (_, _) => throw new IOException("second"), Retryable: false));
        await second.Completion.WaitAsync(Timeout);
        var success = queue.Enqueue(new("same", (_, _) => Task.CompletedTask));
        await success.Completion.WaitAsync(Timeout);
        Assert.Equal(2, session.Tasks.GetUpdates().Count);
        int changes = 0;
        queue.Changed += _ => changes++;
        Assert.False(queue.Dismiss(success));
        Assert.False(Queue(new()).Dismiss(second));
        Assert.True(queue.Dismiss(second));
        Assert.False(queue.Dismiss(second));
        Assert.True(second.Retired);
        Assert.DoesNotContain(second, queue.History);
        Assert.Single(session.Tasks.GetUpdates());
        Assert.True(first.CanRetry);
        Assert.False(first.Retired);
        Assert.True(queue.Dismiss(first));
        Assert.False(first.CanRetry);
        Assert.Null(queue.Retry(first));
        Assert.Same(success, Assert.Single(queue.History));
        Assert.Empty(session.Tasks.GetUpdates());
        Assert.Equal(2, changes);
    }

    [Theory]
    [InlineData(DesktopJobState.Succeeded, TaskStageState.Succeeded)]
    [InlineData(DesktopJobState.Canceled, TaskStageState.Canceled)]
    [InlineData(DesktopJobState.Failed, TaskStageState.Failed)]
    public async Task ExplicitStagesAreStableSnapshotsAcrossFileReportsAndSettlement(
        DesktopJobState outcome, TaskStageState finalStage)
    {
        var queue = Queue(new());
        var ready = Gate();
        var release = Gate();
        IProgress<Transfer>? reporter = null;
        var attempt = queue.Enqueue(new("install", async (progress, token) =>
        {
            reporter = progress;
            progress.Report(new(0, 0, "index") { Stage = "Read metadata" });
            for (int i = 0; i <= 500; i++)
                progress.Report(new(i, 1000, $"asset-{i}.jar") { CountsFiles = true, Stage = "Download assets" });
            ready.SetResult();
            await release.Task.WaitAsync(Timeout);
            token.ThrowIfCancellationRequested();
            if (outcome == DesktopJobState.Failed) throw new IOException("failed");
        }));
        await ready.Task.WaitAsync(Timeout);
        var snapshot = attempt.Stages;
        try
        {
            Assert.Equal(2, snapshot.Count);
            Assert.Equal("Read metadata", snapshot[0].Name);
            Assert.Equal(TaskStageState.Succeeded, snapshot[0].State);
            Assert.Equal("Download assets", snapshot[1].Name);
            Assert.Equal(.5, snapshot[1].Progress);
            Assert.Equal("500 / 1000", snapshot[1].Detail);
            if (outcome == DesktopJobState.Canceled)
            {
                Assert.True(queue.Cancel(attempt));
                Assert.Equal(TaskStageState.Cancelling, attempt.Stages[^1].State);
            }
        }
        finally { release.TrySetResult(); }
        await attempt.Completion.WaitAsync(Timeout);
        Assert.Equal(outcome, attempt.State);
        Assert.Equal(finalStage, attempt.Stages[^1].State);
        Assert.Equal(TaskStageState.Running, snapshot[^1].State);
        reporter!.Report(new(1, 1, "late") { Stage = "After settlement" });
        Assert.Equal(2, attempt.Stages.Count);
        Assert.Equal("asset-500.jar", attempt.Latest?.Label);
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

    private sealed class PausedRanges : HttpMessageHandler
    {
        private readonly byte[] data = new byte[8 << 20];
        private int parts;
        internal readonly TaskCompletionSource Initial = Gate(), StartParts = Gate(), AllParts = Gate(), Finish = Gate();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.Headers.Range?.Ranges.Single() is not { } range)
            {
                Initial.SetResult();
                await StartParts.Task.WaitAsync(Timeout, token);
                var full = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
                full.Headers.ETag = new EntityTagHeaderValue("\"fixture\"");
                full.Headers.AcceptRanges.Add("bytes");
                return full;
            }
            if (Interlocked.Increment(ref parts) == 3) AllParts.SetResult();
            await Finish.Task.WaitAsync(Timeout, token);
            int from = (int)range.From!.Value, to = (int)range.To!.Value;
            var content = new ByteArrayContent(data, from, to - from + 1);
            content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, data.Length);
            return new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content };
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DownloadCountersFollowActualRequestsAndDrainAfterCancellation(bool cancel)
    {
        var folder = Directory.CreateTempSubdirectory("job-ranges-");
        var handler = new PausedRanges();
        using var client = new HttpClient(handler);
        var queue = Queue(new());
        var download = queue.Enqueue(new("download", (p, ct) => new ToolboxDownload(client)
            .Save("https://example.invalid/item", folder.FullName, "item.bin", 3, p, ct)));
        try
        {
            await handler.Initial.Task.WaitAsync(Timeout);
            Assert.Equal((1, 1), download.Bytes.DownloadThreads);
            handler.StartParts.SetResult();
            await handler.AllParts.Task.WaitAsync(Timeout);
            Assert.Equal((3, 3), download.Bytes.DownloadThreads);
            Assert.Equal(3, download.Bytes.ActiveThreads);
            Assert.Equal(3, download.Bytes.ThreadLimit);
            Assert.Equal(TaskStageState.Running, Assert.Single(download.Stages).State);
            Assert.True(queue.SetPaused(download, true));
            Assert.False(queue.SetPaused(download, true));
            handler.Finish.SetResult();
            Assert.True(download.Paused);
            Assert.False(download.Completion.IsCompleted);
            Assert.Equal(0, download.Bytes.WrittenBytes);
            Assert.False(File.Exists(Path.Combine(folder.FullName, "item.bin")));
            if (cancel) Assert.True(queue.Cancel(download));
            else Assert.True(queue.SetPaused(download, false));
            await download.Completion.WaitAsync(Timeout);
            Assert.Equal(cancel ? DesktopJobState.Canceled : DesktopJobState.Succeeded, download.State);
            Assert.Equal((0, 0), download.Bytes.DownloadThreads);
            Assert.Equal(cancel ? 0 : 8 << 20, download.Bytes.DownloadedBytes);
            Assert.False(download.CanPause || download.Paused);
            Assert.False(queue.SetPaused(download, true));
            Assert.Equal(cancel ? 0 : 1, folder.GetFileSystemInfos().Length);
            Assert.Equal(cancel ? TaskStageState.Canceled : TaskStageState.Succeeded, Assert.Single(download.Stages).State);
        }
        finally
        {
            if (download.Paused) queue.SetPaused(download, false);
            handler.StartParts.TrySetResult();
            handler.Finish.TrySetResult();
            await download.Completion.WaitAsync(Timeout);
            folder.Delete(true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PausingTheWorkerExcludesUserTimeAndHoldsTheInstanceUntilCancelOrCommit(bool cancel)
    {
        var session = new LauncherSession();
        var queue = Queue(session);
        var active = Gate();
        var checkpoint = Gate();
        var paused = Gate();
        bool committed = false;
        var operation = queue.Enqueue(new("fixture", async (_, ct) =>
        {
            using var budget = new DownloadBandwidth().BeginTransfer(ct, TimeSpan.FromMilliseconds(350));
            active.TrySetResult();
            await checkpoint.Task.WaitAsync(ct);
            var waiting = budget.Checkpoint(complete: true);
            Assert.False(waiting.IsCompleted);
            paused.TrySetResult();
            await waiting;
            committed = true;
        }, Access: JobAccess.Install(Path.GetTempPath(), "paused-fixture")));
        await active.Task.WaitAsync(Timeout);
        var queued = queue.Enqueue(new("next", (_, _) => Task.CompletedTask));
        try
        {
            Assert.False(queue.SetPaused(queued, true));
            Assert.True(queue.SetPaused(operation, true));
            checkpoint.SetResult();
            await paused.Task.WaitAsync(Timeout);
            await Task.Delay(425);
            Assert.True(session.Instances.IsAnyLocked);
            Assert.False(committed);
            Assert.Equal(DesktopJobState.Waiting, queued.State);
            if (cancel) Assert.True(queue.Cancel(operation));
            else Assert.True(queue.SetPaused(operation, false));
            await queued.Completion.WaitAsync(Timeout);
            Assert.Equal(!cancel, committed);
            Assert.Equal(cancel ? DesktopJobState.Canceled : DesktopJobState.Succeeded, operation.State);
            Assert.False(queue.SetPaused(operation, false));
            Assert.False(session.Instances.IsAnyLocked);
        }
        finally
        {
            checkpoint.TrySetResult();
            queue.Cancel(operation);
        }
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
            Assert.Equal((0, 0), check.Bytes.DownloadThreads);
            Assert.Equal(TaskStageState.Succeeded, Assert.Single(check.Stages).State);
            Assert.Equal(0, check.Bytes.WrittenBytes);
            Assert.Equal(0, check.Latest?.RemainingFiles);
        }
        finally { folder.Delete(true); }
    }
}

// SPDX-License-Identifier: MPL-2.0
namespace PCLLF.Desktop.Backend;

/// <summary>Byte counts for one attempt, inherited by its parallel download workers.</summary>
public sealed class DesktopTransfer
{
    private static readonly AsyncLocal<DesktopTransfer?> current = new();
    private long downloaded, read, written;
    private TaskCompletionSource? resume;
    private int readers;

    internal bool CanPause { get { lock (gate) return readers > 0; } }
    public bool Paused => Volatile.Read(ref resume) != null;

    internal bool SetPaused(bool value)
    {
        lock (gate)
        {
            if (readers == 0 || value == (resume != null)) return false;
            if (value) Volatile.Write(ref resume, new(TaskCreationOptions.RunContinuationsAsynchronously));
            else Interlocked.Exchange(ref resume, null)?.TrySetResult();
            return true;
        }
    }

    // Only the lifetime of a pausable stream participates. A stalled task may be
    // cancelled, but cannot publish or let a queued writer enter while paused.
    internal sealed class Reader : IDisposable
    {
        private DesktopTransfer? owner = current.Value;

        internal Reader()
        {
            if (owner is { } meter)
                lock (meter.gate) meter.readers++;
        }

        internal ValueTask Checkpoint(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return owner is { Paused: true } ? WaitAsync(token) : ValueTask.CompletedTask;
        }

        private async ValueTask WaitAsync(CancellationToken token)
        {
            while (owner is { } meter && Volatile.Read(ref meter.resume) is { } signal)
                await signal.Task.WaitAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
        }

        // Close the pause window under the same lock as SetPaused. No pause
        // command can win between the final checkpoint and file publication.
        internal async ValueTask CompleteAsync(CancellationToken token)
        {
            while (owner is { } meter)
            {
                await Checkpoint(token).ConfigureAwait(false);
                lock (meter.gate)
                {
                    if (meter.resume != null) continue;
                    Dispose();
                }
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref owner, null) is not { } meter) return;
            lock (meter.gate)
            {
                if (--meter.readers == 0)
                    Interlocked.Exchange(ref meter.resume, null)?.TrySetResult();
            }
        }
    }
    private readonly object gate = new();
    private int activeThreads, threadLimit;
    public long DownloadedBytes => Interlocked.Read(ref downloaded);
    public long ReadBytes => Interlocked.Read(ref read);
    public long WrittenBytes => Interlocked.Read(ref written);
    public (int Active, int Limit) DownloadThreads
    {
        get { lock (gate) return (activeThreads, threadLimit); }
    }
    public int ActiveThreads => DownloadThreads.Active;
    public int ThreadLimit => DownloadThreads.Limit;

    internal static IDisposable? BeginDownload() => new DownloadPool(1).Begin();

    // Count a pool's capacity once, and only while at least one request is in flight.
    // A cached file, a retry delay or verification of a completed file uses no network slot.
    internal sealed class DownloadPool(int limit)
    {
        private readonly DesktopTransfer? meter = current.Value;
        private int active;

        internal IDisposable? Begin()
        {
            if (meter == null) return null;
            lock (meter.gate)
            {
                if (active++ == 0) meter.threadLimit += limit;
                meter.activeThreads++;
            }
            return new Request(this);
        }

        private void End()
        {
            lock (meter!.gate)
            {
                meter.activeThreads--;
                if (--active == 0) meter.threadLimit -= limit;
            }
        }

        private sealed class Request(DownloadPool pool) : IDisposable
        {
            private DownloadPool? owner = pool;
            public void Dispose() => Interlocked.Exchange(ref owner, null)?.End();
        }
    }

    public static void Downloaded(long count)
    {
        if (count > 0 && current.Value is { } meter) Interlocked.Add(ref meter.downloaded, count);
    }
    public static void Read(long count)
    {
        if (count > 0 && current.Value is { } meter) Interlocked.Add(ref meter.read, count);
    }
    public static void Written(long count)
    {
        if (count > 0 && current.Value is { } meter) Interlocked.Add(ref meter.written, count);
    }

    internal async Task RunAsync(Func<Task> producer)
    {
        var previous = current.Value;
        current.Value = this;
        try { await producer().ConfigureAwait(false); }
        finally { current.Value = previous; }
    }
}

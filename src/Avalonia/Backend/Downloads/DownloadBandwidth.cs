// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;

namespace PCLLF.Desktop.Backend;

/// <summary>One aggregate byte budget across file downloads, including parallel batches.</summary>
public sealed class DownloadBandwidth
{
    public static DownloadBandwidth Shared { get; } = new();
    private readonly object gate = new();
    private readonly SemaphoreSlim turn = new(1, 1);
    private int bytesPerSecond;
    private double credit;
    private long last;

    internal DownloadBandwidth() { }

    public void SetLimit(int kibPerSecond)
    {
        int rate = kibPerSecond <= 0 ? 0 : Math.Clamp(kibPerSecond, 256, 102400) * 1024;
        lock (gate)
        {
            if (rate == bytesPerSecond) return;
            last = Stopwatch.GetTimestamp();
            credit = 0;
            Volatile.Write(ref bytesPerSecond, rate);
        }
    }

    private int Rate => Volatile.Read(ref bytesPerSecond);

    // Charge actual bytes, including partial reads. Only the first waiter runs a
    // timer. No worker reserves future capacity, so cancellation leaves no debt.
    private async ValueTask ConsumeAsync(int count, CancellationToken token)
    {
        await turn.WaitAsync(token).ConfigureAwait(false);
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int delay;
                lock (gate)
                {
                    int rate = bytesPerSecond;
                    if (rate == 0) return;
                    long now = Stopwatch.GetTimestamp();
                    // Allow one buffer or 50 ms of scheduling jitter, not an idle-time backlog.
                    credit = Math.Min(Math.Max(65536, rate / 20), credit + rate * Stopwatch.GetElapsedTime(last, now).TotalSeconds);
                    last = now;
                    if (credit >= count)
                    {
                        credit -= count;
                        return;
                    }
                    // Re-read a changed limit promptly even at the lowest rate.
                    delay = Math.Clamp((int)Math.Ceiling((count - credit) * 1000 / rate), 1, 20);
                }
                await Task.Delay(delay, token).ConfigureAwait(false);
            }
        }
        finally { turn.Release(); }
    }

    internal TransferBudget BeginTransfer(CancellationToken cancellation, TimeSpan timeout) => new(this, cancellation, timeout);

    internal sealed class TransferBudget : IDisposable
    {
        private readonly DownloadBandwidth owner;
        private readonly CancellationTokenSource deadline;
        private readonly TimeSpan timeout;
        private readonly Stopwatch active = new();
        private readonly DesktopTransfer.Reader reader;
        public CancellationToken Token => deadline.Token;

        internal TransferBudget(DownloadBandwidth owner, CancellationToken cancellation, TimeSpan timeout)
        {
            this.owner = owner;
            this.timeout = timeout;
            deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            active.Start();
            deadline.CancelAfter(timeout);
            reader = new();
        }

        // Bound read-ahead on slow links. Unlimited streams keep their original buffer size.
        public int ReadSize(int capacity)
        {
            int rate = owner.Rate;
            return rate == 0 ? capacity : Math.Min(capacity, rate / 64);
        }

        public ValueTask Checkpoint(bool complete = false)
        {
            var pending = complete ? reader.CompleteAsync(Token) : reader.Checkpoint(Token);
            return pending.IsCompletedSuccessfully ? pending : WaitAsync(pending);
        }

        public ValueTask PaceAsync(int count)
        {
            if (count is < 0 or > 65536) throw new ArgumentOutOfRangeException(nameof(count));
            if (count == 0 || owner.Rate == 0) return ValueTask.CompletedTask;
            var pending = owner.ConsumeAsync(count, deadline.Token);
            return pending.IsCompletedSuccessfully ? pending : WaitAsync(pending);
        }

        private async ValueTask WaitAsync(ValueTask pending)
        {
            // Pause only the attempt's own timer. Caller cancellation remains
            // linked throughout, and all network/disk work shares the original deadline.
            deadline.CancelAfter(Timeout.InfiniteTimeSpan);
            active.Stop();
            await pending.ConfigureAwait(false);
            TimeSpan remaining = timeout - active.Elapsed;
            if (remaining <= TimeSpan.Zero) deadline.Cancel();
            deadline.Token.ThrowIfCancellationRequested();
            active.Start();
            deadline.CancelAfter(remaining);
        }

        public void Dispose()
        {
            reader.Dispose();
            deadline.Dispose();
        }
    }
}

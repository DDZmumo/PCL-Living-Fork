// SPDX-License-Identifier: MPL-2.0
using PCLCS;
using PCLCS.Applications;

namespace PCLLF.Desktop.Backend;

public enum DesktopJobState { Waiting, Running, Finishing, Succeeded, Canceled, Failed }

public sealed record DesktopJobRequest(string Title, Func<IProgress<Transfer>, CancellationToken, Task> Work,
    Func<Task>? Complete = null, bool Retryable = true, JobAccess? Access = null)
{
    // Login, deletion and cleanup depend on a live confirmation or prompt and cannot wait in a queue.
    internal bool Exclusive => !Retryable || Access?.Operation is InstanceOperation.Cleanup or InstanceOperation.Delete;
}

/// <summary>Stable per-attempt identity. UI actions never address a task by its title or position.</summary>
public sealed class DesktopJobItem
{
    internal DesktopJobItem(DesktopJob producer, DesktopJobRequest request)
    {
        Producer = producer;
        Request = request;
        Title = request.Title;
    }

    internal DesktopJob Producer { get; }
    internal DesktopJobRequest? Request { get; set; }
    internal TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task Completion => Finished.Task;
    public string Title { get; }
    public DesktopJobState State { get; internal set; }
    public string? Error { get; internal set; }
    public DateTime? Ended { get; internal set; }
    public Transfer? Latest => Producer.Latest;
    public IReadOnlyList<TaskStage> Stages => Producer.Stages;
    public DesktopTransfer Bytes => Producer.Bytes;
    public bool Retired { get; private set; }
    public bool Cancelling => State == DesktopJobState.Running && Producer.CancellationRequested;
    public bool CanCancel => State == DesktopJobState.Waiting || State == DesktopJobState.Running && !Cancelling;
    public bool CanPause => State == DesktopJobState.Running && !Cancelling && Bytes.CanPause;
    public bool Paused => CanPause && Bytes.Paused;
    public bool CanRetry => Ended.HasValue && Request != null;
    public double? Fraction => State switch
    {
        DesktopJobState.Waiting => 0,
        DesktopJobState.Finishing or DesktopJobState.Succeeded => 1,
        _ => Latest is { Total: > 0 } value ? Math.Clamp((double)value.Done / value.Total, 0, 1) : null
    };

    internal void Retire()
    {
        if (Retired) return;
        Retired = true;
        Request = null;
        if (State == DesktopJobState.Failed) Producer.DismissFailure();
    }
}

/// <summary>
/// One owner (the shell synchronization context) edits both lists. DesktopJob runs the producer
/// on the pool and retains the core instance reservation until all its writes have drained.
/// Even different installations can share an assets or libraries directory, so start them in order.
/// </summary>
public sealed class DesktopJobQueue(Func<string, DesktopJob> create, CancellationToken lifetime)
{
    private readonly List<DesktopJobItem> pending = [];
    private readonly List<DesktopJobItem> history = [];
    private bool draining;
    private int succeeded;
    public IReadOnlyList<DesktopJobItem> Pending => pending;
    public IReadOnlyList<DesktopJobItem> History => history;
    public DesktopJobItem? Current => pending.FirstOrDefault();
    public double? Overall => Current?.Fraction is { } fraction ? (succeeded + fraction) / (succeeded + pending.Count) : null;
    public event Action<DesktopJobItem?>? Changed;

    public DesktopJobItem Enqueue(DesktopJobRequest request) => Enqueue(request, null);

    private DesktopJobItem Enqueue(DesktopJobRequest request, DesktopJobItem? previous)
    {
        lifetime.ThrowIfCancellationRequested();
        if (Current != null && (request.Exclusive || Current.Request!.Exclusive))
            throw new InvalidOperationException("请先等待当前任务结束。");
        var item = new DesktopJobItem(create(request.Title), request);
        previous?.Retire();
        if (pending.Count == 0) succeeded = 0;
        pending.Add(item);
        if (draining) Publish();
        else _ = DrainAsync();
        return item;
    }

    public DesktopJobItem? Retry(DesktopJobItem previous) =>
        history.Contains(previous) && previous.CanRetry ? Enqueue(previous.Request!, previous) : null;

    public bool Dismiss(DesktopJobItem item)
    {
        if (item.State != DesktopJobState.Failed || !item.Ended.HasValue || !history.Remove(item)) return false;
        item.Retire();
        Publish();
        return true;
    }

    public bool SetPaused(DesktopJobItem item, bool paused)
    {
        if (item != Current || !item.CanPause || !item.Bytes.SetPaused(paused)) return false;
        Publish();
        return true;
    }

    public bool Cancel(DesktopJobItem item)
    {
        if (!pending.Contains(item) || !item.CanCancel) return false;
        if (item.State == DesktopJobState.Waiting)
        {
            Settle(item, DesktopJobState.Canceled);
            item.Finished.TrySetResult();
        }
        else
        {
            if (!item.Producer.Cancel()) return false;
            Publish();
        }
        return true;
    }

    public void ClearHistory()
    {
        foreach (var item in history) item.Retire();
        history.Clear();
        Publish();
    }

    private async Task DrainAsync()
    {
        draining = true;
        while (Current is { } item)
        {
            var state = lifetime.IsCancellationRequested ? DesktopJobState.Canceled : await RunAsync(item);
            Settle(item, state);
            // Release ownership before waking a caller that can immediately enqueue a retry.
            bool done = Current == null;
            if (done) draining = false;
            item.Finished.TrySetResult();
            if (done) return;
        }
        draining = false;
    }

    private async Task<DesktopJobState> RunAsync(DesktopJobItem item)
    {
        var request = item.Request!;
        item.State = DesktopJobState.Running;
        try
        {
            var operation = item.Producer.RunAsync(request.Work, null, lifetime, request.Access);
            Publish();
            await operation;
        }
        catch (OperationCanceledException) when (item.Producer.CancellationRequested)
        {
            return DesktopJobState.Canceled;
        }
        catch (Exception ex)
        {
            item.Error = ErrorDetail(ex);
            return DesktopJobState.Failed;
        }

        // A producer that returned normally may already have published a file or instance.
        // A refresh failure or a late cancellation must not offer to replay that write.
        if (request.Complete != null && !lifetime.IsCancellationRequested)
        {
            item.State = DesktopJobState.Finishing;
            Publish();
            try { await request.Complete(); }
            catch (Exception ex)
            {
                item.Error = "后续处理失败 · " + ErrorDetail(ex);
            }
        }
        return DesktopJobState.Succeeded;
    }

    private static string ErrorDetail(Exception exception)
    {
        var error = exception.GetBaseException();
        try
        {
            var message = new LogExportBackend.LineSanitizer().Clean(error.Message);
            return message.Length > 2048 ? message[..2048] + "…" : message;
        }
        catch (Exception) { return error.GetType().Name; }
    }

    private void Settle(DesktopJobItem item, DesktopJobState state)
    {
        pending.Remove(item);
        if (state == DesktopJobState.Succeeded) succeeded++;
        item.State = state;
        item.Ended = DateTime.Now;
        if (state == DesktopJobState.Succeeded || item.Request!.Exclusive || lifetime.IsCancellationRequested)
            item.Request = null;
        history.Insert(0, item);
        if (history.Count > 40)
        {
            history[^1].Retire();
            history.RemoveAt(history.Count - 1);
        }
        Publish(item);
    }

    private void Publish(DesktopJobItem? finished = null)
    {
        // A detached view must never strand later requests or the shell's closing guard.
        try { Changed?.Invoke(finished); }
        catch (Exception error) { System.Diagnostics.Trace.TraceWarning("Task observer: {0}", error.GetType().Name); }
    }
}

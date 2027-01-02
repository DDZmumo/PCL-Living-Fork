// SPDX-License-Identifier: MPL-2.0
using PCLCS;
using PCLCS.Applications;

namespace PCLLF.Desktop.Backend;

// The instance directory and the effective game directory can be different.
public sealed partial record JobAccess(InstanceOperation Operation, params string[] Paths)
{
    internal DesktopBundle? Preparation { get; init; }
    public PackFeature? Feature { get; init; }

    internal void CheckPolicy()
    {
        if (Feature is { } feature) PackGuard.ThrowIfLocked(feature);
        switch (Operation)
        {
            case InstanceOperation.Install:
                if (Preparation == null || !ReferenceEquals(Preparation, DesktopBundle.Current) ||
                    !Paths.SequenceEqual(Preparation.PreparationAccess.Paths)) PackGuard.ThrowIfLocked(PackFeature.Create);
                break;
            case InstanceOperation.Delete: PackGuard.ThrowIfLocked(PackFeature.Delete); break;
            case InstanceOperation.Clone: PackGuard.ThrowIfLocked(PackFeature.Clone); break;
            case InstanceOperation.Restore: PackGuard.ThrowIfLocked(PackFeature.Restore); break;
        }
    }

    public static JobAccess Install(string root, string name) =>
        new(InstanceOperation.Install, Path.Combine(root, "versions", name));
    public static JobAccess Update(Instance game) => new(InstanceOperation.Update, game.Folder, game.Data);
    public static JobAccess Snapshot(Instance game) => new(InstanceOperation.Snapshot, game.Folder, game.Data);
    public static JobAccess Copy(Instance game, string name, bool restore = false) =>
        new(restore ? InstanceOperation.Restore : InstanceOperation.Clone, game.Folder, game.Data,
            Path.Combine(game.Root, "versions", name));
    public static JobAccess Delete(Instance game) => new(InstanceOperation.Delete, game.Folder);
    public static JobAccess Cleanup { get; } = new(InstanceOperation.Cleanup);
}

/// <summary>One producer per attempt. A retired handle cannot cancel a retry.</summary>
public sealed class DesktopJob(LauncherSession session, string title) : IProgress<Transfer>
{
    private static int sequence;
    private readonly int id = Interlocked.Increment(ref sequence);
    private readonly object cancelGate = new();
    private CancellationTokenSource? cancellation;
    private Task? cancelCallbacks;
    private CancellationToken token;
    private IProgress<Transfer>? observer;
    private Transfer? latest;
    private readonly List<TaskStage> completed = [];
    private Transfer? phase;
    private IReadOnlyList<TaskStage>? stages;
    private ApplicationTaskSnapshot? terminal;
    private ApplicationTaskHandle? handle;
    private int started;

    public bool CancellationRequested => token.IsCancellationRequested;
    public Transfer? Latest => Volatile.Read(ref latest);
    // Take a snapshot at the reader's cadence, not once per downloaded buffer.
    internal IReadOnlyList<TaskStage> Stages
    {
        get
        {
            lock (completed)
            {
                if (phase == null) return [];
                var state = terminal?.State switch
                {
                    ApplicationTaskState.Succeeded => TaskStageState.Succeeded,
                    ApplicationTaskState.Failed => TaskStageState.Failed,
                    ApplicationTaskState.CancellationRequested => TaskStageState.Canceled,
                    _ => CancellationRequested ? TaskStageState.Cancelling : TaskStageState.Running
                };
                if (stages == null || stages[^1].State != state)
                    stages = Array.AsReadOnly<TaskStage>([.. completed, Stage(phase, state)]);
                return stages;
            }
        }
    }

    private static TaskStage Stage(Transfer value, TaskStageState state) => new(value.Stage!, state,
        state == TaskStageState.Succeeded ? 1 : value.Total > 0 ? Math.Clamp((double)value.Done / value.Total, 0, 1) : null,
        value.CountsFiles ? $"{value.Done} / {value.Total}" : value.Label == value.Stage ? null : value.Label);

    public DesktopTransfer Bytes { get; } = new();
    public bool Cancel() => handle?.RequestCancellation() == true;
    public void DismissFailure()
    {
        if (handle != null) session.Tasks.DismissFailure(handle.OperationId);
    }

    private void RequestCancellation()
    {
        // RequestCancellation can be called on the dispatcher. Mark the token synchronously,
        // but never execute a producer's I/O cancellation callbacks on the window thread.
        lock (cancelGate)
            if (cancellation != null) cancelCallbacks ??= cancellation.CancelAsync();
    }

    void IProgress<Transfer>.Report(Transfer value)
    {
        lock (completed)
        {
            if (terminal != null) return;
            Volatile.Write(ref latest, value);
            if (!string.IsNullOrWhiteSpace(value.Stage))
            {
                if (phase != null && phase.Stage != value.Stage)
                    completed.Add(Stage(phase, TaskStageState.Succeeded));
                phase = value;
                stages = null;
            }
        }
        Volatile.Read(ref observer)?.Report(value);
    }

    private double Fraction => Volatile.Read(ref latest) is { Total: > 0 } p ? Math.Clamp((double)p.Done / p.Total, 0, 1) : 0;
    private ApplicationTaskSnapshot Read() => Volatile.Read(ref terminal) ??
        new(id, title, CancellationRequested ? ApplicationTaskState.CancellationRequested : ApplicationTaskState.Running,
            Fraction, workloadActive: true);

    public async Task RunAsync(Func<IProgress<Transfer>, CancellationToken, Task> work, IProgress<Transfer>? progress,
        CancellationToken lifetime, JobAccess? access = null)
    {
        if (Interlocked.Exchange(ref started, 1) != 0) throw new InvalidOperationException("请为重试创建新任务。");
        using var source = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        token = source.Token;
        lock (cancelGate) cancellation = source;
        observer = progress;
        InstanceReservation? lease = null;
        bool cleaning = false;
        var state = ApplicationTaskState.Failed;
        string? error = null;
        try
        {
            token.ThrowIfCancellationRequested();
            access?.CheckPolicy();
            session.Tasks.Refresh();
            if (access?.Operation == InstanceOperation.Cleanup)
            {
                cleaning = session.TryBeginCleanup();
                if (!cleaning) throw new IOException("请先等待游戏或其他任务结束。");
            }
            else if (access != null)
                lease = session.Instances.TryReserve(access.Operation, access.Paths) ?? throw new IOException("目标实例正在使用。");
            else if (session.IsCleaning) throw new IOException("正在清理，请稍后重试。");

            var tasks = new TaskApplicationService<DesktopJob>(job => job.Read(), job => job.RequestCancellation(), () => session.Tasks);
            handle = tasks.Track(this);
            Task Produce() => Bytes.RunAsync(() => work(this, token));
            await Task.Run(() => access != null ? access.RunReviewed(Produce) : Produce(), token).ConfigureAwait(false);
            // A normally returning producer has committed. Only a producer that
            // actually aborted can turn a late cancellation request into cancellation.
            state = ApplicationTaskState.Succeeded;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            state = ApplicationTaskState.CancellationRequested;
            throw;
        }
        catch (Exception e)
        {
            error = e.GetType().Name;
            throw;
        }
        finally
        {
            // A cancel request is not the end of an installer. Keep the lease until its
            // worker has drained and any temporary files have been cleaned up.
            Volatile.Write(ref observer, null);
            Task? callbacks;
            lock (cancelGate)
            {
                cancellation = null;
                callbacks = cancelCallbacks;
            }
            if (callbacks != null)
            {
                try { await callbacks.ConfigureAwait(false); }
                catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Cancellation callback: {0}", ex.GetType().Name); }
            }
            lease?.Dispose();
            if (cleaning) session.EndCleanup();
            lock (completed)
                Volatile.Write(ref terminal, new(id, title, state, state == ApplicationTaskState.Succeeded ? 1 : Fraction,
                    workloadActive: false, error, cancellationAllowed: false));
            session.Tasks.Refresh();
        }
    }
}

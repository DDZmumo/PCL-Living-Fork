// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using System.Runtime.CompilerServices;

namespace PCLCS.Applications;

/// <summary>Only the running producer can atomically verify and cancel its own generation.</summary>
public interface IApplicationTaskGeneration {
    /// <summary>A nonblocking counter that remains stable from admission through cleanup.</summary>
    long RunGeneration { get; }
    bool TryCancel(long generation);
}

/// <summary>Per-session view over real jobs. The same object registered by two shells has one operation ID.</summary>
public sealed class LauncherTaskRegistry : ITaskApplicationService {
    private sealed class Slot(IApplicationTaskGeneration? job, Func<ApplicationTaskSnapshot> read, Action cancel,
        Func<ApplicationTaskSnapshot, TaskDetails>? describe, Func<TaskNetworkSample>? network) {
        internal long Generation;
        internal long CurrentGeneration => job?.RunGeneration ?? 0;
        internal long SampleNumber;
        internal long CommittedSample;
        internal ApplicationTaskHandle Handle = null!;
        internal TaskUpdate? Last;
        internal List<InstanceReservation>? Work;

        internal void StartGeneration(long generation, long order, bool tracked) {
            Generation = generation;
            Last = null;
            Handle = new(read, () => {
                if (job != null) return job.TryCancel(generation);
                cancel();
                return true;
            }, order, describe, network) { Tracked = tracked };
        }
    }

    // Enqueue under the registry gate, drain outside it. Even a subscriber that
    // synchronously calls Refresh cannot overtake its own replay or a prior update.
    private sealed class Listener(LauncherTaskRegistry registry, Action<TaskUpdate> receive) : IDisposable {
        private readonly Queue<TaskUpdate> pending = new();
        private Action<TaskUpdate>? callback = receive;
        private bool draining;
        internal void Enqueue(TaskUpdate update, ref List<Listener>? ready) {
            pending.Enqueue(update);
            if (draining) return;
            draining = true;
            (ready ??= []).Add(this);
        }
        internal void Drain() {
            while (true) {
                TaskUpdate update;
                Action<TaskUpdate> notify;
                lock (registry.gate) {
                    if (callback == null || pending.Count == 0) { draining = false; return; }
                    notify = callback;
                    update = pending.Dequeue();
                }
                try { notify(update); }
                catch (Exception e) { System.Diagnostics.Trace.TraceWarning("Task observer: {0}", e.GetType().Name); }
            }
        }
        public void Dispose() {
            lock (registry.gate) {
                callback = null;
                pending.Clear();
                registry.listeners.Remove(this);
            }
        }
    }

    private readonly object gate = new();
    private readonly ConditionalWeakTable<object, Slot> known = new();
    private readonly HashSet<Slot> active = [];
    // Keep only the value snapshot. A failed task can capture a closed window
    // through producer callbacks, so retaining its loader graph is unsafe.
    private readonly Dictionary<Guid, TaskUpdate> failed = [];
    private readonly List<Listener> listeners = [];
    private long order, revision;
    private bool monitoring;
    private int commits;

    /// <summary>A decision entered after a handoff still blocks exit in the current shell.</summary>
    public bool HasBlockingCommit => Volatile.Read(ref commits) != 0;
    public IDisposable EnterCommit() {
        var lease = new CommitLease(this);
        Interlocked.Increment(ref commits);
        return lease;
    }

    private sealed class CommitLease(LauncherTaskRegistry registry) : IDisposable {
        private LauncherTaskRegistry? owner = registry;
        public void Dispose() {
            var current = Interlocked.Exchange(ref owner, null);
            if (current != null) Interlocked.Decrement(ref current.commits);
        }
    }

    private IEnumerable<TaskUpdate> Current() =>
        active.Select(item => item.Last).OfType<TaskUpdate>().Concat(failed.Values).Distinct().OrderBy(item => item.Revision);

    public IDisposable Subscribe(Action<TaskUpdate> receive, bool replay = false) {
        ArgumentNullException.ThrowIfNull(receive);
        var listener = new Listener(this, receive);
        List<Listener>? ready = null;
        lock (gate) {
            listeners.Add(listener);
            if (replay) foreach (var update in Current()) listener.Enqueue(update, ref ready);
        }
        Drain(ready);
        return listener;
    }

    private static void Drain(List<Listener>? ready) {
        if (ready != null) foreach (var listener in ready) listener.Drain();
    }

    private void Publish(TaskUpdate update, ref List<Listener>? ready) {
        foreach (var listener in listeners) listener.Enqueue(update, ref ready);
    }

    private bool EnsureGeneration(Slot slot, ref List<Listener>? ready) {
        long generation = slot.CurrentGeneration;
        if (slot.Handle != null && generation == slot.Generation) return false;
        if (slot.Last is { } previous && (failed.Remove(previous.OperationId) || active.Contains(slot)))
            Publish(previous with { Revision = ++revision, Removed = true }, ref ready);
        // Active membership and reservations belong to this producer, not to
        // the replaced handle. Older worker threads can still be draining.
        slot.StartGeneration(generation, ++order, active.Contains(slot));
        return true;
    }

    internal ApplicationTaskHandle? Find(object source) {
        lock (gate) return known.TryGetValue(source, out var slot) && slot.Generation == slot.CurrentGeneration
            ? slot.Handle : null;
    }

    internal ApplicationTaskHandle Bind(object source, Func<ApplicationTaskSnapshot> read, Action cancel,
        bool track, InstanceReservation? work, Func<ApplicationTaskSnapshot, TaskDetails>? describe,
        Func<TaskNetworkSample>? network) {
        Slot slot;
        List<Listener>? ready = null;
        bool start = false, sample;
        lock (gate) {
            slot = known.GetValue(source, key => new(key as IApplicationTaskGeneration, read, cancel, describe, network));
            bool changed = EnsureGeneration(slot, ref ready);
            if (work != null) (slot.Work ??= []).Add(work);
            if (track) {
                slot.Handle.Tracked = true;
                if (active.Add(slot) && !monitoring) start = monitoring = true;
            }
            sample = track || changed && active.Contains(slot);
        }
        if (start) _ = Task.Run(Watch);
        Drain(ready);
        if (sample) Sample(slot);
        lock (gate) return slot.Handle;
    }

    private async Task Watch() {
        // Worker.Stopped, final network drains and delayed cleanup don't all raise a
        // loader state transition. Poll only while the session has unsettled work.
        while (true) {
            await Task.Delay(100).ConfigureAwait(false);
            lock (gate) if (active.Count == 0) { monitoring = false; return; }
            Refresh();
        }
    }

    private void Sample(Slot slot) {
        List<Listener>? ready = null;
        ApplicationTaskHandle handle;
        long number;
        lock (gate) {
            if (!active.Contains(slot)) return;
            EnsureGeneration(slot, ref ready);
            handle = slot.Handle;
            number = ++slot.SampleNumber;
        }
        Drain(ready);
        TaskUpdate update;
        try { update = handle.ReadUpdate(); }
        catch (Exception error) {
            // A failed observation is not evidence of worker completion.
            System.Diagnostics.Trace.TraceWarning("Task sample: {0}", error.GetType().Name);
            return;
        }

        ready = null;
        lock (gate) {
            // Reading real producers can block. An older call that returns late
            // must never roll back a later sample, even an identical later sample.
            if (!active.Contains(slot) || handle != slot.Handle || number <= slot.CommittedSample ||
                slot.CurrentGeneration != slot.Generation) return;
            slot.CommittedSample = number;
            if (update.Snapshot.IsSettled) {
                active.Remove(slot);
                if (slot.Work != null) {
                    foreach (var lease in slot.Work) lease.Dispose();
                    slot.Work = null;
                }
            }
            if (slot.Last?.Matches(update) == true) return;
            slot.Last = update = update with { Revision = ++revision };
            // Settlement can precede the native timer's retirement pass or the
            // target window's Loaded event. Preserve the diagnostic atomically.
            if (update.IsVisible && update.Snapshot.IsSettled) failed[handle.OperationId] = update;
            else failed.Remove(handle.OperationId);
            Publish(update, ref ready);
        }
        Drain(ready);
    }

    public bool DismissFailure(Guid operationId) {
        List<Listener>? ready = null;
        lock (gate) {
            if (!failed.Remove(operationId, out var update)) return false;
            Publish(update with { Revision = ++revision, Removed = true }, ref ready);
        }
        Drain(ready);
        return true;
    }

    internal (double Total, int Count) ReadProgress(bool visibleOnly) {
        double total = 0;
        int count = 0;
        lock (gate) {
            foreach (var slot in active) {
                if (slot.Last?.Snapshot is not { IsSettled: false } current || visibleOnly && !current.Show) continue;
                total += current.Progress;
                count++;
            }
        }
        return (total, count);
    }

    internal HashSet<Func<TaskNetworkSample>> NetworkProviders() {
        lock (gate) return active.Select(item => item.Handle.Network).OfType<Func<TaskNetworkSample>>().ToHashSet();
    }

    public int SubscriberCount { get { lock (gate) return listeners.Count; } }
    public bool HasActiveWork { get { lock (gate) return active.Count != 0; } }

    public bool HasVisibleWork(bool ignoreCustomDownload = false, Guid? except = null) {
        lock (gate) return active.Any(item => item.Last is { Snapshot.Show: true } last && last.OperationId != except &&
            (!ignoreCustomDownload || !last.Snapshot.Name.Contains("自定义下载", StringComparison.Ordinal)));
    }
    public bool HasVisibleRows { get { lock (gate) return failed.Count > 0 || HasVisibleWork(); } }

    public void Refresh() {
        Slot[] slots;
        lock (gate) slots = active.ToArray();
        foreach (var slot in slots) Sample(slot);
    }
    public IReadOnlyList<ApplicationTaskHandle> GetTasks() {
        Refresh();
        lock (gate) return Array.AsReadOnly(active.Select(item => item.Handle).ToArray());
    }
    public IReadOnlyList<TaskUpdate> GetUpdates(bool refresh = true) {
        if (refresh) Refresh();
        lock (gate) return Array.AsReadOnly(Current().ToArray());
    }
}

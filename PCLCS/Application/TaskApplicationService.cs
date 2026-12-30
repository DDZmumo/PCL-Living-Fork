// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Collections.Generic;
using System.Linq;
using MeloongCore;

namespace PCLCS.Applications;

public interface ITaskApplicationService {
    IReadOnlyList<ApplicationTaskHandle> GetTasks();
}

/// <summary>An observer/command handle bound to the actual task object, also valid after its taskbar row is removed.</summary>
public sealed class ApplicationTaskHandle {
    private readonly Func<ApplicationTaskSnapshot> read;
    private readonly Func<bool> cancel;
    private readonly Func<ApplicationTaskSnapshot, TaskDetails>? describe;
    private int forwarded;
    public Guid OperationId { get; } = Guid.NewGuid();
    internal long Order { get; }
    internal volatile bool Tracked;
    internal Func<TaskNetworkSample>? Network { get; }
    public ApplicationTaskHandle(Func<ApplicationTaskSnapshot> read, Action cancel)
        : this(read, () => { cancel(); return true; }, 0, null, null) { }
    internal ApplicationTaskHandle(Func<ApplicationTaskSnapshot> read, Func<bool> cancel, long order,
        Func<ApplicationTaskSnapshot, TaskDetails>? describe, Func<TaskNetworkSample>? network) {
        this.read = read;
        this.cancel = cancel;
        this.describe = describe;
        Order = order;
        Network = network;
    }
    public ApplicationTaskSnapshot ReadSnapshot() => read();
    internal TaskUpdate ReadUpdate() {
        var snapshot = read();
        TaskDetails? details = null;
        if (snapshot.Show && describe != null) {
            try { details = describe(snapshot); }
            catch (Exception error) {
                // A stage list changing during enumeration must not hide the job or delay release.
                System.Diagnostics.Trace.TraceWarning("Task details: {0}", error.GetType().Name);
            }
        }
        return new(OperationId, 0, snapshot) { Order = Order, Details = details };
    }
    /// <summary>True means cancellation was forwarded; it does not prove worker completion or release any lease.</summary>
    public bool RequestCancellation() => RequestCancellation(allowWaiting: false);
    public bool RequestCancellation(bool allowWaiting) {
        var snapshot = read();
        if (!snapshot.CancellationAllowed || !snapshot.CanCancel && !(allowWaiting && snapshot.State == ApplicationTaskState.Waiting)) return false;
        if (Interlocked.CompareExchange(ref forwarded, 1, 0) != 0) return false;
        try {
            if (cancel()) return true;
            Interlocked.Exchange(ref forwarded, 0);
            return false;
        } catch {
            Interlocked.Exchange(ref forwarded, 0);
            throw;
        }
    }
}

public sealed class TaskApplicationService<TTask> : ITaskApplicationService where TTask : class {
    private readonly Func<TTask, ApplicationTaskSnapshot> read;
    private readonly Action<TTask> cancel;
    private readonly Func<LauncherTaskRegistry> registry;
    private readonly Func<TTask, ApplicationTaskSnapshot, TaskDetails>? describe;
    private readonly Func<TaskNetworkSample>? network;
    public TaskApplicationService(Func<TTask, ApplicationTaskSnapshot> read, Action<TTask> cancel,
        Func<LauncherTaskRegistry>? registry = null, Func<TTask, ApplicationTaskSnapshot, TaskDetails>? describe = null,
        Func<TaskNetworkSample>? network = null) {
        this.read = read;
        this.cancel = cancel;
        this.describe = describe;
        this.network = network;
        if (registry is null) {
            var local = new LauncherTaskRegistry();
            registry = () => local;
        }
        this.registry = registry;
    }
    // The legacy rows remain display-only. Retiring a row cannot retire active work.
    [Newtonsoft.Json.JsonIgnore]
    public ConcurrentList<TTask> RuntimeTasks { get; set; } = new();
    private IEnumerable<ApplicationTaskHandle> UnregisteredRows() => RuntimeTasks.Select(Observe).Where(handle => !handle.Tracked);
    public IReadOnlyList<ApplicationTaskHandle> GetTasks() => Array.AsReadOnly(UnregisteredRows()
        .Concat(registry().GetTasks()).Distinct().ToArray());

    public bool HasVisibleRows => registry().HasVisibleRows || UnregisteredRows().Any(handle =>
        handle.ReadSnapshot() is { Show: true } snapshot && (!snapshot.IsSettled || snapshot.State == ApplicationTaskState.Failed));

    private ApplicationTaskHandle Bind(TTask task, bool track, InstanceReservation? work = null) =>
        registry().Bind(task, () => read(task), () => cancel(task), track, work,
            describe == null ? null : snapshot => describe(task, snapshot), network);

    public ApplicationTaskHandle Observe(TTask task) => registry().Find(task) ?? Bind(task, false);
    internal void Track(TTask task, InstanceReservation reservation) => Bind(task, true, reservation);
    public ApplicationTaskHandle Track(TTask task) => Bind(task, true);
    /// <summary>Transfer legacy rows that were never explicitly registered before their taskbar is released.</summary>
    public void Retire(TTask task) {
        if (!Observe(task).Tracked) Track(task);
    }

    public IReadOnlyList<TaskUpdate> ReadRows() {
        Dictionary<Guid, TaskUpdate> rows = [];
        // Some compatibility callers insert directly into RuntimeTasks. Observe
        // those without reviving a dismissed failure from a lingering native row.
        foreach (var handle in UnregisteredRows()) rows[handle.OperationId] = handle.ReadUpdate();
        foreach (var update in registry().GetUpdates()) rows[update.OperationId] = update;
        return rows.Values.Where(update => update.IsVisible).OrderByDescending(update => update.Order).ToArray();
    }

    public double? ReadProgress(bool visibleOnly) {
        // This can run on each render. Only the compatibility rows not present
        // in the registry need an extra reading from their producer.
        var (total, count) = registry().ReadProgress(visibleOnly);
        foreach (var handle in UnregisteredRows()) {
            var snapshot = handle.ReadSnapshot();
            if (snapshot.IsSettled || visibleOnly && !snapshot.Show) continue;
            total += snapshot.Progress;
            count++;
        }
        return count == 0 ? null : Math.Clamp(total / count, 0, 1);
    }

    public bool DismissFailure(Guid operationId) {
        bool dismissed = registry().DismissFailure(operationId);
        var rows = RuntimeTasks;
        foreach (var task in rows) {
            var job = task as IApplicationTaskGeneration;
            long? generation = job?.RunGeneration;
            var handle = Observe(task);
            if (handle.OperationId != operationId ||
                handle.ReadSnapshot() is not { State: ApplicationTaskState.Failed, IsSettled: true }) continue;
            lock (rows.SyncRoot) {
                if (generation != job?.RunGeneration) return dismissed;
                for (int index = 0; index < rows.Count; index++) {
                    if (!ReferenceEquals(rows[index], task)) continue;
                    rows.RemoveAt(index);
                    return true;
                }
            }
        }
        return dismissed;
    }

    public TaskNetworkSample ReadNetwork() {
        var providers = registry().NetworkProviders();
        if (network != null) providers.Add(network);
        TaskNetworkSample total = default;
        foreach (var provider in providers) {
            var sample = provider();
            total = new(total.DownloadRate + sample.DownloadRate, total.RemainingFiles + Math.Max(0, sample.RemainingFiles),
                total.Estimated || sample.Estimated, total.ActiveThreads + sample.ActiveThreads, total.ThreadLimit + sample.ThreadLimit);
        }
        return total;
    }
}

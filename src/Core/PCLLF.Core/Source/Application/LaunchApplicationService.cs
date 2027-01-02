// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Diagnostics;
using System.Text;

namespace PCLCS.Applications;

public interface ILaunchApplicationService<TOptions> where TOptions : class {
    LaunchApplicationSnapshot ReadSnapshot();
    bool Start(TOptions? options = null);
    void RequestCancellation();
}

/// <summary>The sole storage for the existing launch slots. Only compatibility adapters should write these slots.</summary>
public sealed class LaunchRuntimeState<TOptions, TInstance, TTask, TOperation, TWatcher>
    where TOptions : class where TInstance : class where TTask : class where TOperation : class where TWatcher : class {
    public TOptions Options = null!;
    public TInstance? Target;
    public LaunchLifetime? Lifetime;
    public TTask Task = null!;
    public TOperation Operation = null!;
    public Process Process = null!;
    public TWatcher Watcher = null!;
    public Java Java = null!;
    public string Arguments = null!, CancellationHint = null!;
    public Encoding Encoding = null!;
}

public sealed class LaunchApplicationCommands<TOptions, TInstance> where TOptions : class where TInstance : class {
    public Func<bool> IsActive = null!;
    public Func<LaunchLifetime?>? CurrentLaunch;
    public Action ReportBusy = null!;
    public Func<bool>? CanStart;
    public Func<TInstance, LaunchLifetime?>? Reserve;
    public Func<TOptions?, TOptions?>? CaptureOptions;
    public Func<TOptions?, TInstance?> ResolveTarget = null!;
    public Func<TOptions?, bool> Start = null!;
    public Action Cancel = null!;
    public Func<LaunchApplicationSnapshot> Read = null!;
}

public sealed class LaunchApplicationService<TOptions, TInstance, TTask, TOperation, TWatcher> : ILaunchApplicationService<TOptions>
    where TOptions : class where TInstance : class where TTask : class where TOperation : class where TWatcher : class {
    private readonly LaunchApplicationCommands<TOptions, TInstance> commands;
    private int admitting;
    public LaunchApplicationService(LaunchApplicationCommands<TOptions, TInstance> commands) => this.commands = commands;
    [Newtonsoft.Json.JsonIgnore]
    public LaunchRuntimeState<TOptions, TInstance, TTask, TOperation, TWatcher> Runtime { get; private set; } = new();
    public LaunchApplicationSnapshot ReadSnapshot() => commands.Read();
    public bool Start(TOptions? options = null) {
        if (Interlocked.CompareExchange(ref admitting, 1, 0) != 0) { commands.ReportBusy(); return false; }
        var previous = Runtime;
        LaunchRuntimeState<TOptions, TInstance, TTask, TOperation, TWatcher>? attempt = null;
        LaunchLifetime? lifetime = null;
        try {
            if (commands.IsActive() || commands.CurrentLaunch?.Invoke() is not null) { commands.ReportBusy(); return false; }
            if (commands.CanStart?.Invoke() == false) return false;
            // A new attempt reuses the real root loader, not the previous session's process/operation references.
            if (commands.CaptureOptions != null) options = commands.CaptureOptions(options);
            var target = commands.ResolveTarget(options);
            if (target != null && commands.Reserve is not null && (lifetime = commands.Reserve(target)) is null) {
                commands.ReportBusy();
                return false;
            }
            Runtime = attempt = new() { Task = previous.Task, Target = target, Lifetime = lifetime };
            bool accepted = commands.Start(options);
            if (!accepted && Runtime.Process is null && !commands.IsActive()) Runtime = previous;
            return accepted;
        } catch {
            // The loader may already have accepted work before a later callback failed.
            // Its live callbacks must keep the same session instead of reading previous process/target slots.
            if (Runtime.Process is null && !commands.IsActive()) Runtime = previous;
            throw;
        }
        finally {
            if (lifetime is not null) {
                if (attempt is null) lifetime.EndLaunch();
                else _ = lifetime.DrainAsync(commands.IsActive, () => attempt.Process);
            }
            Volatile.Write(ref admitting, 0);
        }
    }
    public void RequestCancellation() {
        if (commands.CurrentLaunch?.Invoke() is { } current) {
            current.RequestCancellation();
            return;
        }
        if (!commands.IsActive()) return;
        if (Runtime.Lifetime is { } lifetime) lifetime.RequestCancellation();
        else commands.Cancel();
    }
}

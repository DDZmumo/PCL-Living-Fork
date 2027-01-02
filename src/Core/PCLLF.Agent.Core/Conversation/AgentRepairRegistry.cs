// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Runtime.CompilerServices;
using PCLLF.Agent.Core.Bridges;

namespace PCLLF.Agent.Core.Conversation;

/// <summary>Report text is an opaque identity, never a key that can be recreated by a model.</summary>
public sealed class AgentRepairRegistry
{
    private sealed record Attempt(WeakReference<ITrackedLauncherRepair> Owner, string PlanId);
    private readonly ConditionalWeakTable<string, ILauncherRepairSession> _reports = new();
    private readonly ConditionalWeakTable<Process, Attempt> _processes = new();

    public string Bind(string detail, ILauncherRepairSession repair)
    {
        string key = new(detail.AsSpan());
        _reports.Add(key, repair);
        return key;
    }

    public ILauncherRepairSession? ForReport(string? text) =>
        !string.IsNullOrEmpty(text) && _reports.TryGetValue(text, out var session) ? session : null;

    public void Started(Process process, ITrackedLauncherRepair owner, string planId) =>
        _processes.GetValue(process, _ => new Attempt(new(owner), planId));

    public void Failed(Process? process, string version, string game)
    {
        if (process is not null && _processes.TryGetValue(process, out var attempt) &&
            attempt.Owner.TryGetTarget(out var previous) && previous.Owns(version, game))
            previous.ReportFailure(attempt.PlanId);
    }
}

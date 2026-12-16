// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace PCLLF.Agent.Core.Security;

public enum AgentApprovalMode { Ask, Assisted, Full }

/// <summary>
/// Risk and approval tier for agent tool invocations.
/// </summary>
public enum AgentApprovalTier
{
    /// <summary>Read-only and safe diagnostic tools; execute without prompting.</summary>
    L0ReadOnly = 0,

    /// <summary>Scoped writes inside the workspace or reversible launcher preference changes.</summary>
    L1ScopedWrite = 1,

    /// <summary>High-risk operations: shell execution, outside-workspace writes, high-risk settings, account mutations, process termination.</summary>
    L2HighRisk = 2,
    Network = 3
}

/// <summary>
/// Decision returned by the host UI or policy gate for a tool action.
/// </summary>
public enum AgentApprovalOutcome
{
    ApprovedOnce = 0,
    ApprovedForSession = 1,
    Denied = 2
}

/// <summary>
/// Structured description presented to the user before executing an L1/L2 action.
/// </summary>
public sealed record AgentApprovalRequest(
    string ToolName,
    AgentApprovalTier Tier,
    string Summary,
    string? Detail = null,
    string? ScopeKey = null,
    bool ForcePrompt = false);

public sealed record AgentApprovalDecision(
    AgentApprovalOutcome Outcome,
    string? Reason = null)
{
    public bool IsApproved => Outcome is AgentApprovalOutcome.ApprovedOnce or AgentApprovalOutcome.ApprovedForSession;
}

/// <summary>
/// Host approval gate injected by Glass UI or tests to enforce L1/L2 confirmation.
/// </summary>
public interface IAgentApprovalGate
{
    Task<AgentApprovalDecision> RequestApprovalAsync(
        AgentApprovalRequest request,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Default policy gate: allows L0, remembers session-scoped approvals for L1, and requires an interactive callback for L1/L2.
/// </summary>
public sealed class SessionScopedApprovalGate : IAgentApprovalGate
{
    private readonly Func<AgentApprovalRequest, CancellationToken, Task<AgentApprovalDecision>>? _promptAsync;
    private readonly HashSet<string> _sessionApprovedKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();
    private AgentApprovalMode _mode;
    public AgentApprovalMode Mode
    {
        get { lock (_gate) return _mode; }
        set
        {
            lock (_gate)
            {
                if (_mode == value) return;
                _sessionApprovedKeys.Clear();
                _mode = value;
            }
        }
    }

    public SessionScopedApprovalGate(
        Func<AgentApprovalRequest, CancellationToken, Task<AgentApprovalDecision>>? promptAsync = null)
    {
        _promptAsync = promptAsync;
    }

    public async Task<AgentApprovalDecision> RequestApprovalAsync(
        AgentApprovalRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        // Policy only applies to tools actually enabled by the host. Path and credential
        // checks remain independent, even when the user opts into full access.
        // Conflict re-confirmations and restore-point failure overrides (ForcePrompt) always prompt explicitly.
        var mode = Mode;
        if (!request.ForcePrompt && (request.Tier == AgentApprovalTier.L0ReadOnly || mode == AgentApprovalMode.Full ||
            (mode == AgentApprovalMode.Assisted && (request.Tier == AgentApprovalTier.Network ||
                request.Tier == AgentApprovalTier.L1ScopedWrite &&
                request.ToolName is "settings_patch" or "mod_toggle" or "sys_open_path"))))
        {
            return new AgentApprovalDecision(AgentApprovalOutcome.ApprovedOnce);
        }

        // L2 high-risk operations and ForcePrompt requests never bypass prompting via session-wide auto-approval.
        if (!request.ForcePrompt && request.Tier == AgentApprovalTier.L1ScopedWrite && !string.IsNullOrWhiteSpace(request.ScopeKey))
        {
            lock (_gate)
            {
                if (_sessionApprovedKeys.Contains(request.ScopeKey))
                {
                    return new AgentApprovalDecision(AgentApprovalOutcome.ApprovedForSession);
                }
            }
        }

        if (_promptAsync is null)
        {
            return new AgentApprovalDecision(
                AgentApprovalOutcome.Denied,
                $"Operation '{request.ToolName}' ({request.Tier}) requires explicit user approval, but no approval handler is attached.");
        }

        AgentApprovalDecision decision = await _promptAsync(request, cancellationToken).ConfigureAwait(false);
        if (request.Tier == AgentApprovalTier.L1ScopedWrite
            && decision.Outcome == AgentApprovalOutcome.ApprovedForSession
            && !string.IsNullOrWhiteSpace(request.ScopeKey))
        {
            lock (_gate)
            {
                _sessionApprovedKeys.Add(request.ScopeKey);
            }
        }

        return decision;
    }
}

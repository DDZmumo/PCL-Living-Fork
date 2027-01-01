// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.ComponentModel;
using System.Text.Json;
using Microsoft.Extensions.AI;
using PCLLF.Agent.Core.Bridges;
using PCLLF.Agent.Core.Security;

namespace PCLLF.Agent.Core.Tools;

/// <summary>
/// Dedicated account &amp; credential management tools routed through PCLLF's AccountApplicationService.
/// Tokens, passwords, and raw ciphertext stay strictly inside local memory/registry and never enter LLM context.
/// </summary>
public sealed class LauncherAccountTools
{
    private readonly ILauncherAccountBridge _bridge;
    private readonly IAgentApprovalGate _approvalGate;

    public LauncherAccountTools(ILauncherAccountBridge bridge, IAgentApprovalGate approvalGate)
    {
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        _approvalGate = approvalGate ?? throw new ArgumentNullException(nameof(approvalGate));
    }

    public IReadOnlyList<AITool> CreateTools() =>
    [
        AIFunctionFactory.Create(ListAccountsAsync, "account_list", "List sanitized account metadata (active provider, saved Microsoft accounts, offline profiles, third-party skin sites). Never returns tokens or passwords."),
        AIFunctionFactory.Create(SwitchAccountAsync, "account_switch", "Switch active Minecraft account between saved Microsoft, offline, or skin-site profiles."),
        AIFunctionFactory.Create(ManageOfflineAccountAsync, "account_offline_manage", "Add, switch to, or remove an offline player name."),
        AIFunctionFactory.Create(StartMicrosoftSignInAsync, "account_ms_signin", "Launch PCLLF's local Microsoft OAuth sign-in flow (tokens are encrypted locally and never sent to the LLM)."),
        AIFunctionFactory.Create(SignOutMicrosoftAsync, "account_ms_signout", "Sign out a Microsoft account in PCLLF after explicit user confirmation."),
        AIFunctionFactory.Create(ManageSkinSiteAsync, "skin_site_manage", "Add, select, remove, or initiate local credential sign-in for a Yggdrasil / Authlib-Injector skin site."),
        AIFunctionFactory.Create(ResetCredentialsAsync, "account_credential_reset", "Reset corrupted local login cache for a specified provider after explicit L2 user confirmation.")
    ];

    public async Task<string> ListAccountsAsync(CancellationToken cancellationToken = default)
    {
        LauncherAccountsSnapshot snap = await _bridge.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        return AgentJson.Serialize(new
        {
            ok = true,
            activeProvider = snap.ActiveProvider,
            activeDisplayName = snap.ActiveDisplayName,
            accounts = snap.Accounts,
            offlineProfiles = snap.OfflineProfiles,
            skinSites = snap.SkinSites
        });
    }

    public async Task<string> SwitchAccountAsync(
        [Description("Provider: 'microsoft', 'offline', or 'skinsite'.")] string provider,
        [Description("Saved account display name, UUID, or skin-site profile name.")] string accountIdentifier,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(provider) || string.IsNullOrWhiteSpace(accountIdentifier))
        {
            return JsonError("Both provider and accountIdentifier are required.");
        }

        AgentApprovalDecision decision = await _approvalGate.RequestApprovalAsync(
            new AgentApprovalRequest(
                "account_switch",
                AgentApprovalTier.L1ScopedWrite,
                $"Switch active account to {provider}:{accountIdentifier}",
                ScopeKey: "account:switch"),
            cancellationToken).ConfigureAwait(false);

        if (!decision.IsApproved)
        {
            return JsonError(decision.Reason ?? "Account switch denied.");
        }

        LauncherAccountActionResult res = await _bridge.SwitchAccountAsync(provider.Trim(), accountIdentifier.Trim(), cancellationToken).ConfigureAwait(false);
        return AgentJson.Serialize(res);
    }

    public async Task<string> ManageOfflineAccountAsync(
        [Description("Action: 'add', 'select', or 'remove'.")] string action,
        [Description("Offline Minecraft player name.")] string playerName,
        CancellationToken cancellationToken = default)
    {
        if (action is not ("add" or "select" or "remove"))
        {
            return JsonError("Action must be 'add', 'select', or 'remove'.");
        }

        if (string.IsNullOrWhiteSpace(playerName))
        {
            return JsonError("playerName is required.");
        }

        AgentApprovalDecision decision = await _approvalGate.RequestApprovalAsync(
            new AgentApprovalRequest(
                "account_offline_manage",
                AgentApprovalTier.L1ScopedWrite,
                $"Offline profile {action}: '{playerName}'",
                ScopeKey: "account:offline"),
            cancellationToken).ConfigureAwait(false);

        if (!decision.IsApproved)
        {
            return JsonError(decision.Reason ?? "Offline profile action denied.");
        }

        LauncherAccountActionResult res = await _bridge.ManageOfflineProfileAsync(action, playerName.Trim(), cancellationToken).ConfigureAwait(false);
        return AgentJson.Serialize(res);
    }

    public async Task<string> StartMicrosoftSignInAsync(CancellationToken cancellationToken = default)
    {
        AgentApprovalDecision decision = await _approvalGate.RequestApprovalAsync(
            new AgentApprovalRequest(
                "account_ms_signin",
                AgentApprovalTier.L2HighRisk,
                "Launch Microsoft OAuth sign-in flow in PCLLF"),
            cancellationToken).ConfigureAwait(false);

        if (!decision.IsApproved)
        {
            return JsonError(decision.Reason ?? "Microsoft sign-in cancelled.");
        }

        LauncherAccountActionResult res = await _bridge.StartMicrosoftSignInAsync(cancellationToken).ConfigureAwait(false);
        return AgentJson.Serialize(res);
    }

    public async Task<string> SignOutMicrosoftAsync(
        [Description("Optional Microsoft account display name or UUID; omit for active Microsoft account.")] string? accountIdentifier = null,
        CancellationToken cancellationToken = default)
    {
        AgentApprovalDecision decision = await _approvalGate.RequestApprovalAsync(
            new AgentApprovalRequest(
                "account_ms_signout",
                AgentApprovalTier.L2HighRisk,
                $"Sign out Microsoft account '{accountIdentifier ?? "(active)"}'"),
            cancellationToken).ConfigureAwait(false);

        if (!decision.IsApproved)
        {
            return JsonError(decision.Reason ?? "Sign-out denied.");
        }

        LauncherAccountActionResult res = await _bridge.SignOutMicrosoftAsync(accountIdentifier, cancellationToken).ConfigureAwait(false);
        return AgentJson.Serialize(res);
    }

    public async Task<string> ManageSkinSiteAsync(
        [Description("Action: 'add', 'select', 'remove', or 'signin' (prompts user locally for credentials; never pass passwords to LLM).")] string action,
        [Description("Skin site display name.")] string? name = null,
        [Description("Yggdrasil / Authlib-Injector API URL (required for 'add').")] string? apiUrl = null,
        CancellationToken cancellationToken = default)
    {
        if (action is not ("add" or "select" or "remove" or "signin"))
        {
            return JsonError("Action must be 'add', 'select', 'remove', or 'signin'.");
        }

        if (action == "add" && string.IsNullOrWhiteSpace(apiUrl))
        {
            return JsonError("apiUrl is required when adding a skin site.");
        }

        AgentApprovalDecision decision = await _approvalGate.RequestApprovalAsync(
            new AgentApprovalRequest(
                "skin_site_manage",
                AgentApprovalTier.L2HighRisk,
                $"Skin site {action}: {name ?? apiUrl}",
                $"Name: {name}\nAPI URL: {apiUrl}"),
            cancellationToken).ConfigureAwait(false);

        if (!decision.IsApproved)
        {
            return JsonError(decision.Reason ?? "Skin site action denied.");
        }

        LauncherAccountActionResult res = await _bridge.ManageSkinSiteAsync(action, name?.Trim(), apiUrl?.Trim(), cancellationToken).ConfigureAwait(false);
        return AgentJson.Serialize(res);
    }

    public async Task<string> ResetCredentialsAsync(
        [Description("Provider cache to reset: 'microsoft', 'skinsite', or 'all'.")] string provider,
        CancellationToken cancellationToken = default)
    {
        if (provider is not ("microsoft" or "skinsite" or "all"))
        {
            return JsonError("provider must be 'microsoft', 'skinsite', or 'all'.");
        }

        AgentApprovalDecision decision = await _approvalGate.RequestApprovalAsync(
            new AgentApprovalRequest(
                "account_credential_reset",
                AgentApprovalTier.L2HighRisk,
                $"Reset saved local login cache for '{provider}' (requires re-login)."),
            cancellationToken).ConfigureAwait(false);

        if (!decision.IsApproved)
        {
            return JsonError(decision.Reason ?? "Credential reset denied.");
        }

        LauncherAccountActionResult res = await _bridge.ResetCredentialsAsync(provider, cancellationToken).ConfigureAwait(false);
        return AgentJson.Serialize(res);
    }

    private static string JsonError(string message) =>
        AgentJson.Serialize(new { ok = false, error = message });
}

// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using PCLCS;
using PCLCS.Agent;
using PCLLF.Agent.Core.Bridges;
using PCLLF.Agent.Core.Runtime;
using PCLLF.Agent.Core.Security;

namespace PCL;

/// <summary>
/// Windows platform bridge backed by PCLLF.WPF.Core's Job Object process-tree supervisor,
/// GlobalMemoryStatusEx, Configs.JavaList, Explorer reveal, and STA clipboard helpers.
/// </summary>
internal sealed class LauncherAgentPlatformBridge : ISystemPlatformBridge, IDisposable
{
    private readonly WindowsChildProcessJobObject _jobObject = new();

    public Task<SystemHardwareSnapshot> GetSystemInfoAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        (long? totalMb, long? availMb) = WindowsAgentPlatformHelpers.GetPhysicalMemoryMb();

        List<string> javas = new();
        try
        {
            lock (Configs.JavaList)
            {
                if (Configs.JavaList.Get() is { } list)
                {
                    foreach (Java j in list)
                    {
                        string ver = j.Version?.ToString() ?? "unknown";
                        javas.Add($"{j.JavaExePath} (v{ver})");
                    }
                }
            }
        }
        catch { }

        return Task.FromResult(new SystemHardwareSnapshot(
            OsDescription: RuntimeInformation.OSDescription,
            Architecture: RuntimeInformation.OSArchitecture.ToString(),
            CpuLogicalCores: Environment.ProcessorCount,
            TotalMemoryMb: totalMb,
            AvailableMemoryMb: availMb,
            DiscoveredJavaPaths: javas,
            ProxySummary: !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HTTPS_PROXY")) ||
                          !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HTTP_PROXY"))
                ? "已配置代理" : null));
    }

    public Task<bool> OpenPathInExplorerAsync(string fullPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(WindowsAgentPlatformHelpers.OpenInExplorer(fullPath));
    }

    public Task<string?> ReadClipboardTextAsync(CancellationToken cancellationToken = default) =>
        WindowsAgentPlatformHelpers.ReadClipboardTextAsync(cancellationToken);

    public Task WriteClipboardTextAsync(string text, CancellationToken cancellationToken = default) =>
        WindowsAgentPlatformHelpers.WriteClipboardTextAsync(text, cancellationToken);

    public void TrackChildProcess(Process process) => _jobObject.TryAttach(process);

    public void Dispose() => _jobObject.Dispose();
}

/// <summary>
/// Composition root in Main that wires all five PCLLF host bridges into PclAgentRuntime.
/// </summary>
internal static class LauncherAgentRuntimeHost
{
    private static readonly Lazy<LauncherAgentPlatformBridge> SharedPlatformBridge = new(() => new LauncherAgentPlatformBridge());

    internal static LauncherAgentHostBridges CreateBridges() => LauncherShellSession.UsesClassic
        ? ClassicAgentSession.CreateBridges(SharedPlatformBridge.Value)
        : new()
    {
        Workspace = new LauncherAgentWorkspaceBridge(),
        Settings = new LauncherAgentSettingsBridge(),
        Accounts = new LauncherAgentAccountBridge(),
        Diagnostics = new LauncherAgentDiagnosticsBridge(),
        WorldPreview = new LauncherWorldBridge(),
        Platform = SharedPlatformBridge.Value
    };

    internal static AgentContextBreakdown EstimateBaselineBreakdown(LauncherAgentConfig cfg)
    {
        PCLLF.Agent.Core.Workspace.AgentWorkspaceSnapshot snapshot;
        try
        {
            snapshot = CreateBridges().Workspace.GetWorkspaceSnapshot();
        }
        catch
        {
            snapshot = new PCLLF.Agent.Core.Workspace.AgentWorkspaceSnapshot(
                LauncherBaseDirectory: AppContext.BaseDirectory,
                SelectedGameDirectory: null,
                ActiveInstanceName: null,
                ActiveInstanceDirectory: null,
                Roots: Array.Empty<PCLLF.Agent.Core.Workspace.AgentWorkspaceRoot>());
        }

        var caps = new AgentPromptCapabilities(
            SystemShellEnabled: cfg.EnableSystemShellTools,
            WebSearchEnabled: cfg.EnableWebSearchTools,
            HostedWebSearchEnabled: cfg.EnableHostedWebSearch,
            SkillsEnabled: cfg.EnableAgentSkills,
            ConnectedMcpServers: null);

        return PclAgentRuntime.EstimateStaticBaseline(
            snapshot,
            caps,
            cfg.CustomInstructions,
            cfg.EnableAgentSkills ? [LauncherAgentConfigStore.SkillsDirectory] : null,
            includeBuiltInSkills: cfg.EnableAgentSkills);
    }

    internal static PclAgentRuntime CreateRuntime(
        AgentProviderConfig providerConfig,
        IAgentApprovalGate approvalGate,
        PclAgentOptions? options = null)
    {
        IChatClient chatClient = AgentProviderFactory.CreateChatClient(providerConfig);
        return CreateRuntime(chatClient, approvalGate, options);
    }

    internal static PclAgentRuntime CreateRuntime(
        IChatClient chatClient,
        IAgentApprovalGate approvalGate,
        PclAgentOptions? options = null)
    {
        return new PclAgentRuntime(
            chatClient,
            CreateBridges(),
            approvalGate,
            options ?? new PclAgentOptions());
    }
}

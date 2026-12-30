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
using PCLCS.Applications;
using PCLLF.Agent.Core.Bridges;
using PCLLF.Agent.Core.Runtime;
using PCLLF.Agent.Core.Security;

namespace PCL;

/// <summary>
/// Windows platform bridge backed by PCLLF.Platform.Windows' Job Object process-tree supervisor,
/// GlobalMemoryStatusEx, Configs.JavaList, Explorer reveal, and STA clipboard helpers.
/// </summary>
internal sealed class LauncherAgentPlatformBridge : ISystemPlatformBridge, IDisposable
{
    private readonly object _gate = new();
    private PCLCS.Platform.IChildProcessGroup? _jobObject;
    private bool _disposed;

    public Task<SystemHardwareSnapshot> GetSystemInfoAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var memory = LauncherApplicationServices.Session.Platform.PhysicalMemory();
        long? totalMb = (long?)(memory?.TotalPhysicalMemory / (1024UL * 1024));
        long? availMb = (long?)(memory?.AvailablePhysicalMemory / (1024UL * 1024));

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
        return Task.FromResult(WindowsSystemServices.OpenInExplorer(fullPath));
    }

    public Task<string?> ReadClipboardTextAsync(CancellationToken cancellationToken = default) =>
        WindowsAgentPlatformHelpers.ReadClipboardTextAsync(cancellationToken);

    public Task WriteClipboardTextAsync(string text, CancellationToken cancellationToken = default) =>
        WindowsAgentPlatformHelpers.WriteClipboardTextAsync(text, cancellationToken);

    public void TrackChildProcess(Process process)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _jobObject ??= LauncherApplicationServices.Session.Platform.CreateChildProcessGroup();
            _jobObject.TryAttach(process);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _jobObject?.Dispose();
            _jobObject = null;
        }
    }
}

/// <summary>
/// Composition root in Main that wires all five PCLLF host bridges into PclAgentRuntime.
/// </summary>
internal static class LauncherAgentRuntimeHost
{
    internal static AgentApplicationSession Current =>
        LauncherApplicationServices.Session.Agent as AgentApplicationSession ?? Bind(LauncherApplicationServices.Session);

    // Each factory supplies local adapters after binding the host. Activating a different
    // provider is the host's decision and never occurs just because a view was created.
    internal static AgentApplicationSession Bind(LauncherSession session)
    {
        var agent = (AgentApplicationSession)session.GetOrCreateAgent(() => new AgentApplicationSession(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PCL Living Fork", "Agent"),
            session.Platform.Credentials ?? throw new PlatformNotSupportedException("当前平台不能保存 Agent 凭据。"),
            static () => ModBase.Identify,
            new LauncherAgentPlatformBridge(),
            () => session.ActiveShell == ShellKind.Classic ? LauncherShellKind.Classic : LauncherShellKind.GlassWorkbench));
        agent.Register(LocalBridges(agent.Platform));
        return agent;
    }

    internal static LauncherAgentHostBridges CreateBridges() => LocalBridges(Current.Platform);

    private static LauncherAgentHostBridges LocalBridges(ISystemPlatformBridge platform) => new()
    {
        Workspace = new LauncherAgentWorkspaceBridge(),
        Settings = new LauncherAgentSettingsBridge(),
        Accounts = new LauncherAgentAccountBridge(),
        Diagnostics = new LauncherAgentDiagnosticsBridge(),
        WorldPreview = new LauncherWorldBridge(),
        RepairHost = new LauncherRepairService.LocalHost(),
        Platform = platform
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

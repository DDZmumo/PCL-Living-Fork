// SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.AI;
using PCLCS.Applications;
using PCLLF.Agent.Core.Runtime;
using PCLCS.Platform;
using PCLLF.Agent.Core.Bridges;

namespace PCLLF.Agent.Core.Conversation;

/// <summary>Owns the only runtime, archive and platform process group for one launcher.</summary>
public sealed class AgentApplicationSession : ILauncherAgentSession
{
    private readonly AgentBridgeRouter _router;
    private bool _disposed;

    public AgentApplicationSession(string directory, IUserCredentialProtection credentials, Func<string> legacyIdentity,
        ISystemPlatformBridge platform, Func<LauncherShellKind> activeShell,
        Func<AgentProviderConfig, IChatClient>? clientFactory = null)
    {
        _router = new AgentBridgeRouter(activeShell);
        Platform = platform;
        Configuration = new AgentConfigurationStore(directory, credentials, legacyIdentity);
        var history = new LauncherAgentChatHistoryStore(directory, credentials);
        Conversation = new AgentConversation(Configuration, history, _router.CreateBridges(platform), clientFactory);
    }

    public AgentConfigurationStore Configuration { get; }
    public ISystemPlatformBridge Platform { get; }
    public AgentConversation Conversation { get; }
    public AgentRepairRegistry Repairs { get; } = new();
    public ILauncherRepairHost RepairHost => _router.RepairHost;
    public bool IsBusy => Conversation.IsBusy;
    public bool BlocksSwitch => Conversation.BlocksSwitch;

    public void Register(LauncherAgentHostBridges localBridges)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _router.Register(localBridges);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Conversation.Dispose();
        (Platform as IDisposable)?.Dispose();
    }
}

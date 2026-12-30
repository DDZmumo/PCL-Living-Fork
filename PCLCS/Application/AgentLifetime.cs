// SPDX-License-Identifier: MPL-2.0
namespace PCLCS.Applications;

/// <summary>The host owns the optional conversation engine independently of any open page.</summary>
public interface ILauncherAgentSession : IDisposable {
    bool IsBusy { get; }
    bool BlocksSwitch { get; }
}

public sealed partial class LauncherSession {
    private readonly object agentGate = new();
    private ILauncherAgentSession? agent;

    public ILauncherAgentSession? Agent => Volatile.Read(ref agent);

    public ILauncherAgentSession GetOrCreateAgent(Func<ILauncherAgentSession> create) {
        ArgumentNullException.ThrowIfNull(create);
        lock (agentGate) {
            if (agent is null) Volatile.Write(ref agent,
                create() ?? throw new InvalidOperationException("Agent 服务初始化失败。"));
            return agent;
        }
    }
}

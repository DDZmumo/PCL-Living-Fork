// SPDX-License-Identifier: MPL-2.0
using PCLLF.Agent.Core.Bridges;
using PCLLF.Agent.Core.Workspace;

namespace PCLLF.Agent.Core.Conversation;

/// <summary>
/// Keeps the tool identities and approval scope stable for the entire model session. A command
/// starts on the active provider and completes there. Later commands use the new provider after
/// the host commits a switch. Registration during preparation never activates a candidate.
/// </summary>
internal sealed class AgentBridgeRouter(Func<LauncherShellKind> active) :
    ILauncherWorkspaceBridge, ILauncherSettingsBridge, ILauncherAccountBridge, ILauncherDiagnosticsBridge, IWorldPreviewBridge
{
    private readonly Dictionary<LauncherShellKind, LauncherAgentHostBridges> _providers = new();

    public void Register(LauncherAgentHostBridges bridges)
    {
        ArgumentNullException.ThrowIfNull(bridges.Workspace);
        ArgumentNullException.ThrowIfNull(bridges.Settings);
        ArgumentNullException.ThrowIfNull(bridges.Accounts);
        ArgumentNullException.ThrowIfNull(bridges.Diagnostics);
        ArgumentNullException.ThrowIfNull(bridges.WorldPreview);
        lock (_providers) _providers[bridges.Settings.ActiveShell] = bridges;
    }

    private LauncherAgentHostBridges Current
    {
        get
        {
            var selected = active();
            lock (_providers)
            {
                if (_providers.TryGetValue(selected, out var host)) return host;
                throw new InvalidOperationException("启动器界面尚未就绪。");
            }
        }
    }

    public LauncherAgentHostBridges CreateBridges(ISystemPlatformBridge platform) => new()
    {
        Workspace = this, Settings = this, Accounts = this, Diagnostics = this, WorldPreview = this, Platform = platform
    };

    public AgentWorkspaceSnapshot GetWorkspaceSnapshot() => Current.Workspace.GetWorkspaceSnapshot();
    public bool IsPathInLockedInstance(string path, out string? name) => Current.Workspace.IsPathInLockedInstance(path, out name);
    public Task<LauncherRestorePointInfo?> EnsureRestorePointAsync(string path, string reason, CancellationToken token) =>
        Current.Workspace.EnsureRestorePointAsync(path, reason, token);
    public Task<LauncherRestorePointOutcome> EnsureRestorePointDetailedAsync(string path, string reason, CancellationToken token) =>
        Current.Workspace.EnsureRestorePointDetailedAsync(path, reason, token);
    public bool TryAcquireInstanceWriteLock(string path, string reason, out IDisposable? lease, out string? name) =>
        Current.Workspace.TryAcquireInstanceWriteLock(path, reason, out lease, out name);

    public ILauncherRepairHost RepairHost => Current.RepairHost ??
        throw new InvalidOperationException("当前界面未提供依赖修复。");

    public LauncherShellKind ActiveShell => Current.Settings!.ActiveShell;
    public Task<string?> ResolveInstancePathAsync(string? id, CancellationToken token) =>
        Current.Settings!.ResolveInstancePathAsync(id, token);
    public Task<object?> GetSettingAsync(string key, string? id, CancellationToken token) =>
        Current.Settings!.GetSettingAsync(key, id, token);
    public Task SetSettingAsync(string key, object? value, string? id, CancellationToken token) =>
        Current.Settings!.SetSettingAsync(key, value, id, token);

    public Task<LauncherAccountsSnapshot> GetSnapshotAsync(CancellationToken token) => Current.Accounts!.GetSnapshotAsync(token);
    public Task<LauncherAccountActionResult> SwitchAccountAsync(string provider, string id, CancellationToken token) =>
        Current.Accounts!.SwitchAccountAsync(provider, id, token);
    public Task<LauncherAccountActionResult> ManageOfflineProfileAsync(string action, string name, CancellationToken token) =>
        Current.Accounts!.ManageOfflineProfileAsync(action, name, token);
    public Task<LauncherAccountActionResult> StartMicrosoftSignInAsync(CancellationToken token) =>
        Current.Accounts!.StartMicrosoftSignInAsync(token);
    public Task<LauncherAccountActionResult> SignOutMicrosoftAsync(string? id, CancellationToken token) =>
        Current.Accounts!.SignOutMicrosoftAsync(id, token);
    public Task<LauncherAccountActionResult> ManageSkinSiteAsync(string action, string? name, string? url, CancellationToken token) =>
        Current.Accounts!.ManageSkinSiteAsync(action, name, url, token);
    public Task<LauncherAccountActionResult> ResetCredentialsAsync(string provider, CancellationToken token) =>
        Current.Accounts!.ResetCredentialsAsync(provider, token);

    public Task<IReadOnlyList<LauncherInstanceSummary>> ListInstancesAsync(CancellationToken token) =>
        Current.Diagnostics!.ListInstancesAsync(token);
    public Task<LauncherModInspectionResult> InspectModsAsync(string? id, CancellationToken token) =>
        Current.Diagnostics!.InspectModsAsync(id, token);
    public Task<LauncherModInspectionResult> InspectModCandidatesAsync(string dependency, string? id, CancellationToken token) =>
        Current.Diagnostics!.InspectModCandidatesAsync(dependency, id, token);
    public Task<LauncherCrashAnalysisResult> AnalyzeCrashAsync(string? id, CancellationToken token) =>
        Current.Diagnostics!.AnalyzeCrashAsync(id, token);
    public Task<IReadOnlyList<LauncherRestorePointInfo>> ListRestorePointsAsync(string? id, CancellationToken token) =>
        Current.Diagnostics!.ListRestorePointsAsync(id, token);
    public Task<LauncherRestorePointInfo> CreateRestorePointAsync(string reason, string? id, CancellationToken token) =>
        Current.Diagnostics!.CreateRestorePointAsync(reason, id, token);
    public Task<string> ToggleModAsync(string name, bool enable, string? id, CancellationToken token) =>
        Current.Diagnostics!.ToggleModAsync(name, enable, id, token);
    public Task<IReadOnlyList<LauncherResourceSearchHit>> SearchResourcesAsync(
        string query, string resourceType, string? minecraftVersion, string? loader, int limit, CancellationToken token) =>
        Current.Diagnostics!.SearchResourcesAsync(query, resourceType, minecraftVersion, loader, limit, token);

    public Task<StructurePrediction?> FindAsync(WorldPreviewTarget query, string structure, CancellationToken token) =>
        Current.WorldPreview!.FindAsync(query, structure, token);
    public Task<bool> OpenAsync(WorldPreviewTarget query, CancellationToken token) =>
        Current.WorldPreview!.OpenAsync(query, token);
}

// SPDX-License-Identifier: MPL-2.0
namespace PCLLF.Agent.Core.Bridges;

/// <summary>Only the launcher holds the concrete files and the plan. No paths or model-supplied operations cross this interface.</summary>
public enum RepairStage { Ready, Planning, Preview, Applying, Verified, Unresolved, Starting, ProcessStarted, InGame, Failed, Undone }

public sealed record RepairSnapshot(
    string InstanceName,
    string Evidence,
    RepairStage Stage,
    string Message,
    string? PlanId = null,
    IReadOnlyList<string>? Changes = null,
    bool CanUndo = false,
    bool CanRetry = false);

public interface ILauncherRepairSession
{
    RepairSnapshot Snapshot { get; }
    event Action? Changed;
    Task PreviewAsync(CancellationToken token);
    Task ApplyAsync(string planId, CancellationToken token);
    Task UndoAsync(string planId, CancellationToken token);
    Task RelaunchAsync(string planId, CancellationToken token);
    void ConfirmInGame(string planId);
}

public interface ITrackedLauncherRepair : ILauncherRepairSession
{
    bool Owns(string versionDirectory, string gameDirectory);
    void ReportFailure(string planId);
}

/// <summary>Window-dependent checks and actions for a launcher-owned repair.</summary>
public interface ILauncherRepairHost
{
    void RequireWritable(string versionDirectory, string gameDirectory, string instanceName);
    Task<bool> ConfirmDownloadSearchAsync(CancellationToken token);
    void RefreshWarnings();
    Task<bool> RelaunchAsync(ITrackedLauncherRepair session, string versionDirectory, string gameDirectory, CancellationToken token);
}

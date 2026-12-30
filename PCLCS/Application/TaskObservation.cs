// SPDX-License-Identifier: MPL-2.0
namespace PCLCS.Applications;

public enum TaskStageState { Waiting, Running, AwaitingConfirmation, Succeeded, Failed, Cancelling, Canceled, Skipped, NotRun }
public enum TaskStageKind { Loader, PackUpdate, MmcImport }

public sealed record TaskStage(string Name, TaskStageState State, double? Progress, string? Detail = null, string? Key = null);

/// <summary>Transient information for both task managers. No loader, window or exception object crosses this boundary.</summary>
public sealed class TaskDetails {
    public TaskDetails(IEnumerable<TaskStage> stages, TaskStageKind kind = TaskStageKind.Loader,
        string? error = null, bool cancellationRequested = false, string? targetPath = null) {
        Stages = Array.AsReadOnly(stages.ToArray());
        Kind = kind;
        Error = error;
        CancellationRequested = cancellationRequested;
        TargetPath = targetPath;
    }

    public IReadOnlyList<TaskStage> Stages { get; }
    public TaskStageKind Kind { get; }
    [Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
    public string? Error { get; }
    public bool CancellationRequested { get; }
    [Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
    public string? TargetPath { get; }

    internal bool Matches(TaskDetails? next) => next != null && Kind == next.Kind && Error == next.Error &&
        CancellationRequested == next.CancellationRequested && TargetPath == next.TargetPath && Stages.SequenceEqual(next.Stages);
}

public sealed record TaskUpdate(Guid OperationId, long Revision, ApplicationTaskSnapshot Snapshot) {
    public long Order { get; init; }
    [Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
    public TaskDetails? Details { get; init; }
    public bool Removed { get; init; }
    public bool IsVisible => !Removed && Snapshot.Show && (!Snapshot.IsSettled || Snapshot.State == ApplicationTaskState.Failed);
    internal bool Matches(TaskUpdate other) => Snapshot.State == other.Snapshot.State &&
        Snapshot.WorkloadActive == other.Snapshot.WorkloadActive && Snapshot.Progress.Equals(other.Snapshot.Progress) &&
        Snapshot.ErrorType == other.Snapshot.ErrorType && Snapshot.Name == other.Snapshot.Name &&
        Snapshot.Show == other.Snapshot.Show && Snapshot.CancellationAllowed == other.Snapshot.CancellationAllowed &&
        (Details?.Matches(other.Details) ?? other.Details == null);
}

/// <summary>One network manager can serve many task rows. Count its measurements only once.</summary>
public readonly record struct TaskNetworkSample(long DownloadRate, int RemainingFiles, bool Estimated, int ActiveThreads, int ThreadLimit);

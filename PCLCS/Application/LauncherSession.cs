// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
namespace PCLCS.Applications;

/// <summary>Owned by one launcher host, independent of its current presentation.</summary>
public sealed partial class LauncherSession {
    public Platform.ILauncherPlatform Platform { get; }
    public LauncherSession(Platform.ILauncherPlatform? platform = null) {
        Platform = platform ?? new Platform.PortableLauncherPlatform();
        Updates = new(this);
    }
    public LauncherTaskRegistry Tasks { get; } = new();
    public LegacyMinecraftInstanceLocks Instances { get; } = new(new(LegacyMinecraftInstanceLocks.PathComparer));
    private InstanceReservation? cleanup;

    public void StartInstallation<T>(TaskApplicationService<T> service, T task, string target, Action start) where T : class =>
        StartInstallationBatch(service, task, [target], start);

    public void StartInstallationBatch<T>(TaskApplicationService<T> service, T task, string[] targets, Action start) where T : class {
        Tasks.Refresh();
        var lease = Instances.TryReserve(InstanceOperation.Install, targets) ?? throw new IOException("目标实例正在使用。");
        try {
            start();
        } catch {
            var snapshot = service.Observe(task).ReadSnapshot();
            if (snapshot.State == ApplicationTaskState.Running || snapshot.WorkloadActive == true &&
                snapshot.State != ApplicationTaskState.Waiting) service.Track(task, lease);
            else lease.Dispose();
            throw;
        }
        service.Track(task, lease);
    }

    public bool TryBeginCleanup() {
        var lease = Instances.TryReserve(InstanceOperation.Cleanup);
        if (lease is null) return false;
        try {
            // Retired taskbar rows can still own download streams or deferred commits.
            if (Tasks.GetTasks().Count != 0 || Tasks.HasBlockingCommit) return false;
            Volatile.Write(ref cleanup, lease);
            lease = null;
            return true;
        } finally { lease?.Dispose(); }
    }
    public bool IsCleaning => Instances.IsCleaning;
    public void EndCleanup() => Interlocked.Exchange(ref cleanup, null)?.Dispose();
}

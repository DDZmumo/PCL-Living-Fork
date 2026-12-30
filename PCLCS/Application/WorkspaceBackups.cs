// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
namespace PCLCS.Applications;

public sealed record BackupPoint(string Id, string World, DateTime Created, string Reason);
public sealed record RestoreResult(string Point, string? Undo);

/// <summary>Uses the LF backup format and its recovery journal in the explicitly initialized workspace.</summary>
public sealed class WorkspaceBackups {
    private readonly LauncherWorkspace workspace;
    private readonly LauncherSession session;
    private readonly WorldBackupEngine<LaunchLocation> engine;
    private readonly LaunchLocation target;
    private readonly BackupTarget binding;
    private readonly BackupDirectory storage;
    private readonly string? instance;
    public WorkspaceBackups(LauncherSession session, LauncherWorkspace workspace, string? instance = null) {
        this.workspace = workspace;
        this.session = session;
        this.instance = instance;
        workspace.Validate();
        string path = instance == null ? workspace.Root : workspace.Resolve("versions", instance);
        if (instance != null) MmcInstanceCapabilities.RequireLegacy(path, "存档备份");
        target = new(path, GameFolder(path));
        binding = new(path, target.Game, worlds: true);
        engine = new(new() {
            CaseSensitivePaths = !OperatingSystem.IsWindows(),
            RemoveExtendedPrefix = PathUtils.RemoveExtendedPrefix,
            ProfileAddress = name => workspace.Resolve(["backup-store", .. name.Split('/')]),
            GameFolder = item => item.Game, VersionPath = item => item.Version,
            Retention = _ => 0, AutoEnabled = _ => false,
            Watchers = () => [], UiBusy = () => false, Dispatch = action => action(), NotifyChanged = () => { },
            WorldLabel = folder => Path.GetFileName(folder), FormatSize = length => StringUtils.FormatByteSize(length),
            Warn = (error, text) => System.Diagnostics.Trace.TraceWarning("{0}: {1}", text, error.GetType().Name)
        });
        storage = new(engine.Store(target.Game));
        Validate(default);
    }

    private string GameFolder(string version) {
        if (instance == null) return workspace.Root;
        var (current, legacy) = BackupTarget.ReadIsolation(version);
        if (current != null) {
            if (!bool.TryParse(current, out bool isolated)) throw new IOException("版本隔离设置无效。");
            return isolated ? version : workspace.Root;
        }
        return int.TryParse(legacy, out int mode) && mode > 1 ? workspace.Root : version;
    }

    private void Validate(CancellationToken token) {
        token.ThrowIfCancellationRequested();
        workspace.Validate();
        if (session.Backups.IsChanging) throw new IOException("备份位置正在迁移。");
        if (instance != null) MmcInstanceCapabilities.RequireLegacy(target.Version, "存档备份");
        workspace.Check(target.Version);
        binding.Validate(target.Version, GameFolder(target.Version));
        storage.Validate(engine.Store(target.Game));
    }
    private InstanceReservation Enter(InstanceOperation operation, CancellationToken token) {
        Validate(token);
        if (operation == InstanceOperation.Snapshot && engine.HasPendingRecovery(target.Game)) operation = InstanceOperation.Restore;
        var lease = session.Backups.TryBegin(operation, target.Version, target.Game) ?? throw new IOException("实例正在使用。");
        try { Validate(token); return lease; }
        catch { lease.Dispose(); throw; }
    }

    public BackupPoint Capture(string world, CancellationToken token = default) {
        using var lease = Enter(InstanceOperation.Snapshot, token);
        _ = QuickPlayWorldRules.WorldPath(target.Game, world, (_, path) => workspace.Check(Path.Combine(path, "level.dat")));
        string id = engine.CaptureWorldWithProgress(target.Game, world, "手动备份", 0, token, null,
            validateRequest: () => Validate(token));
        return Read(id);
    }

    private BackupPoint Read(string id) {
        var value = engine.Metadata(target.Game, id);
        return new(id, value["world"]!.ToString(), value["created"]!.ToObject<DateTime>(), value["reason"]?.ToString() ?? "");
    }

    public IReadOnlyList<BackupPoint> History(CancellationToken token = default) {
        Validate(token);
        var points = engine.Points(target.Game).Select(item => {
            token.ThrowIfCancellationRequested();
            return Read(item["id"]!.ToString());
        }).ToArray();
        Validate(token);
        return points;
    }

    public RestoreResult Restore(string id, CancellationToken token = default) {
        using var lease = Enter(InstanceOperation.Restore, token);
        var undo = engine.RestoreWithProgress(target.Game, id, 0, token, null, validateRequest: () => Validate(token));
        return new(id, undo);
    }
}

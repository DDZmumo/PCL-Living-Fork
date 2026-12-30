// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
namespace PCLCS.Applications;

public sealed record BackupPoint(string Id, string World, DateTime Created, string Reason) {
    public string Scope { get; init; } = "shared";
}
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
    private readonly bool sharedByDefault;
    public WorkspaceBackups(LauncherSession session, LauncherWorkspace workspace, string? instance = null) {
        this.workspace = workspace;
        this.session = session;
        this.instance = instance;
        workspace.Validate();
        string path = instance == null ? workspace.Root : workspace.Resolve("versions", instance);
        if (instance != null) MmcInstanceCapabilities.RequireLegacy(path, "存档备份");
        target = new(path, instance == null ? workspace.Root :
            InstanceCatalogService.ResolveWorkspaceGameDirectory(workspace, path, out sharedByDefault));
        binding = new(path, target.Game, worlds: true);
        engine = new(new() {
            CaseSensitivePaths = !OperatingSystem.IsWindows(),
            RemoveExtendedPrefix = PathUtils.RemoveExtendedPrefix,
            ProfileAddress = name => workspace.Resolve(["backup-store", .. name.Split('/')]),
            GameFolder = item => item.Game, VersionPath = item => item.Version,
            Retention = _ => 0, AutoEnabled = _ => false,
            Watchers = () => [], UiBusy = () => false, Dispatch = action => action(), NotifyChanged = () => { },
            WorldLabel = folder => Path.GetFileName(folder), FormatSize = length => StringUtils.FormatByteSize(length),
            Hint = (message, _) => System.Diagnostics.Trace.TraceWarning("{0}", message),
            Warn = (error, text) => System.Diagnostics.Trace.TraceWarning("{0}: {1}", text, error.GetType().Name)
        });
        storage = new(engine.Store(target.Game));
        Validate(default);
    }

    private string GameFolder(string version) {
        if (instance == null) return workspace.Root;
        var game = InstanceCatalogService.ResolveWorkspaceGameDirectory(workspace, version, out bool automatic);
        if (automatic != sharedByDefault) throw new IOException("版本隔离设置已更改，请重新选择实例。");
        return game;
    }

    // The caller already owns both launch paths. Do not try to reserve them a second time.
    internal bool HasPendingRecovery(LaunchLocation expected, CancellationToken token) {
        Validate(token);
        if (!BackupDirectory.Same(target.Version, expected.Version) || !BackupDirectory.Same(target.Game, expected.Game))
            throw new IOException("游戏目录与备份目录不匹配。");
        return engine.HasPendingRecovery(target.Game);
    }

    private void Validate(CancellationToken token, BackupDirectory? restoringInstance = null) {
        token.ThrowIfCancellationRequested();
        workspace.Validate();
        if (session.Backups.IsChanging) throw new IOException("备份位置正在迁移。");
        if (instance != null) MmcInstanceCapabilities.RequireLegacy(target.Version, "存档备份");
        workspace.Check(target.Version);
        // Recreating the last isolated save changes automatic selection during
        // extraction. Keep both roots and the original isolation settings pinned.
        binding.Validate(target.Version, restoringInstance == null ? GameFolder(target.Version) : target.Game);
        storage.Validate(engine.Store(target.Game));
        restoringInstance?.Validate(engine.Store(target.Version));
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
        return Describe(engine.Metadata(target.Game, id), target.Game);
    }

    private BackupPoint Describe(JObject value, string game) =>
        new(value["id"]!.ToString(), value["world"]!.ToString(), value["created"]!.ToObject<DateTime>(),
            value["reason"]?.ToString() ?? "") { Scope = BackupDirectory.Same(game, workspace.Root) ? "shared" : "instance" };

    public IReadOnlyList<BackupPoint> History(CancellationToken token = default) {
        Validate(token);
        List<BackupPoint> points = [];
        void Add(string game) {
            foreach (var item in engine.Points(game)) {
                token.ThrowIfCancellationRequested();
                points.Add(Describe(item, game));
            }
        }
        Add(target.Game);
        if (sharedByDefault) {
            var original = new BackupDirectory(engine.Store(target.Version));
            Add(target.Version);
            original.Validate(engine.Store(target.Version));
        }
        Validate(token);
        return points.OrderByDescending(item => item.Created).ToArray();
    }

    public RestoreResult Restore(string id, CancellationToken token = default) {
        using var lease = Enter(InstanceOperation.Restore, token);
        string game = target.Game;
        BackupDirectory? original = null;
        // A removed last save can hide the only evidence for automatic isolation.
        // Never follow a path supplied by a manifest or search other versions.
        if (sharedByDefault && id.Length == 32 && Guid.TryParseExact(id, "N", out _) && HasPoint(target.Version)) {
            if (HasPoint(target.Game)) throw new IOException("两个存档目录中存在同名备份，请先确认存档位置。");
            game = target.Version;
            original = new BackupDirectory(engine.Store(game));
            _ = engine.Metadata(game, id);
            Validate(token);
        }
        var undo = engine.RestoreWithProgress(game, id, 0, token, null, validateRequest: () => Validate(token, original));
        return new(id, undo);

        bool HasPoint(string root) {
            var point = Path.Combine(engine.Store(root), "points", id);
            workspace.Check(point);
            return MmcInstancePaths.Attributes(point) != null;
        }
    }
}

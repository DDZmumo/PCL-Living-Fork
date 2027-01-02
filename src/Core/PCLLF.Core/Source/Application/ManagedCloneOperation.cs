// SPDX-License-Identifier: MPL-2.0
namespace PCLCS.Applications;

/// <summary>The launcher lease surrounds the MMC backend's own generation and transaction gates.</summary>
public sealed class ManagedCloneOperation : IDisposable {
    private readonly DirectoryBinding parent, source;
    private readonly BackupDirectory game;
    private readonly MmcInstanceCloneRequest request;
    private readonly InstanceReservation lease;
    private readonly Action released;
    private readonly object gate = new();
    private bool started, executing, disposed;

    internal ManagedCloneOperation(BackupApplicationService service, MmcInstanceInspection origin, string name,
        MmcInstanceCloneOptions options, Action released) {
        if (!origin.IsConsistent || origin.Definition == null || origin.Paths == null || origin.PrimarySha256 == null)
            throw new IOException(origin.Error ?? "MMC 实例需要先修复，再创建副本。");
        name = InstanceResourceNameRules.SafeName(name);
        string root = origin.Paths.InstanceRoot;
        parent = DirectoryBinding.Capture(Path.GetDirectoryName(root)!);
        source = DirectoryBinding.Capture(root);
        game = new(origin.Paths.GameRoot);
        request = new(root, Path.Combine(parent.LogicalPath, name), name,
            origin.Definition.InstanceId, origin.Definition.Generation, origin.PrimarySha256, options);
        this.released = released;
        lease = service.TryBegin(InstanceOperation.Clone, root, origin.Paths.GameRoot, request.TargetRoot)
            ?? throw new IOException("原版本、存档或目标目录正在使用。");
    }

    private void Validate() {
        parent.Validate();
        source.Validate();
        game.Validate();
        MmcInstancePaths.EnsureNoLinks(request.TargetRoot);
        if (Path.Exists(request.TargetRoot)) throw new IOException("副本目标已被其他操作占用。");
    }

    public MmcInstanceCloneResult Execute(CancellationToken token, IProgress<MmcInstanceCloneProgress>? progress, Action beforeDecision) {
        lock (gate) {
            if (disposed || started) throw new InvalidOperationException("克隆任务不能重复执行。");
            started = executing = true;
        }
        try {
            token.ThrowIfCancellationRequested();
            Validate();
            var result = new MmcInstanceCloneBackend().CloneAsync(request with {
                Checkpoint = (phase, _) => { if (phase != MmcInstanceCloneCheckpoint.FileCopied) Validate(); },
                TransactionCheckpoint = (phase, _) => {
                    if (phase != MmcTransactionCheckpoint.BeforeDecision) return;
                    Validate();
                    beforeDecision();
                }
            }, token, progress).GetAwaiter().GetResult();
            if (result.Status == MmcInstanceBackendStatus.Cancelled) throw new OperationCanceledException(token);
            if (result.Status != MmcInstanceBackendStatus.Succeeded || result.Paths is null)
                throw new IOException("MMC 副本未完成创建，现场已保留：" + result.Failure);
            return result;
        } finally {
            bool finish;
            lock (gate) { executing = false; finish = disposed; }
            if (finish) Release();
        }
    }

    public void Dispose() {
        lock (gate) {
            if (disposed) return;
            disposed = true;
            if (executing) return;
        }
        Release();
    }

    private void Release() { lease.Dispose(); released(); }
}

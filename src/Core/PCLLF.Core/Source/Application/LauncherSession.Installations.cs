// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
namespace PCLCS.Applications;

public sealed partial class LauncherSession {
    public InstallationSession Installations { get; } = new();
}

/// <summary>Lifetime of the installation producers shared by every shell in this process.</summary>
public sealed class InstallationSession {
    private readonly object tempGate = new();
    private bool cleaned;
    private bool downloadsCleared;
    private readonly ConcurrentDictionary<string, Network.LegacyNetworkIoCounter> downloads = new(StringComparer.OrdinalIgnoreCase);
    private Update? update;
    private readonly ConditionalWeakTable<object, PackUpdateStageProgress> stages = new();

    // The two frontends create separate temporary-folder adapters. A second
    // startup must neither clear live downloads nor race the initial cleanup.
    public void ClearTaskTempOnce(Action clear) {
        lock (tempGate) {
            if (cleaned) return;
            cleaned = true;
            clear();
        }
    }

    internal void ClearDownloadCacheOnce(Action clear) {
        lock (tempGate) {
            if (downloadsCleared) return;
            downloadsCleared = true;
            clear();
        }
    }

    // Identical files may still be shared by the native manager. Different
    // frontends cannot share their closed NetFile types, but must agree on the
    // one producer that is permitted to publish a physical path.
    internal IDisposable ClaimDownload(string path, Network.LegacyNetworkIoCounter producer) {
        while (!downloads.TryAdd(path, producer)) {
            if (!downloads.TryGetValue(path, out var prior)) continue;
            if (!prior.IsSealed || prior.Active != 0) throw new IOException("已有下载任务正在写入此文件。");
            if (downloads.TryUpdate(path, producer, prior)) break;
        }
        return new Download(this, path, producer);
    }

    private sealed class Download(InstallationSession session, string path, Network.LegacyNetworkIoCounter producer) : IDisposable {
        public void Dispose() => session.downloads.TryRemove(new KeyValuePair<string, Network.LegacyNetworkIoCounter>(path, producer));
    }

    public bool IsUpdating => Volatile.Read(ref update) is not null;
    internal IDisposable? TryBeginPackUpdate() {
        var operation = new Update(this);
        return Interlocked.CompareExchange(ref update, operation, null) is null ? operation : null;
    }

    private sealed class Update(InstallationSession session) : IDisposable {
        public void Dispose() => Interlocked.CompareExchange(ref session.update, null, this);
    }

    // The native loader and its generic arguments belong to the initiating
    // shell. The progress record contains only Core data.
    public void BindUpdateStages(object producer, PackUpdateStageProgress progress) => stages.Add(producer, progress);
    public bool TryReadUpdateStages(object producer, [NotNullWhen(true)] out PackUpdateStageProgress? progress) =>
        stages.TryGetValue(producer, out progress);
}

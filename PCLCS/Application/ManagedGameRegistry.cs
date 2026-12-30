// SPDX-License-Identifier: MPL-2.0
namespace PCLCS.Applications;

public sealed partial class LauncherSession {
    public ManagedGameRegistry ManagedGames { get; } = new();
}

/// <summary>
/// A managed launch owns its instance through verified exit, PostExit, pin release and
/// archival. The window that issued a close request need not be the one that receives it.
/// </summary>
public sealed class ManagedGameRegistry {
    private sealed record Entry(MmcRunningSession Session, LaunchLifetime? Lifetime);
    private readonly Dictionary<Guid, Entry> entries = [];
    private bool closeWhenIdle;

    public bool HasActive { get { lock (entries) return entries.Count != 0; } }

    public MmcRunningSession? Find(Guid id) {
        lock (entries) return entries.GetValueOrDefault(id)?.Session;
    }

    public void Register(MmcRunningSession session, LaunchLifetime? lifetime = null) {
        lock (entries) {
            if (entries.TryGetValue(session.Receipt.SessionId, out var entry)) {
                if (entry.Session == session && entry.Lifetime == lifetime) return;
                throw new InvalidOperationException("MMC 会话标识已被占用。");
            }
            entries.Add(session.Receipt.SessionId, new(session, lifetime));
        }
        try { lifetime?.RegisterManagedProcess(session.Process.Id); }
        catch {
            lock (entries) entries.Remove(session.Receipt.SessionId);
            throw;
        }
    }

    public bool KeepAliveWhileSessionsFinish() {
        lock (entries) {
            if (entries.Count == 0) return false;
            closeWhenIdle = true;
            return true;
        }
    }

    /// <returns>True exactly once when the last verified session owes the host a close request.</returns>
    public bool Complete(MmcRunningSession session) {
        Entry? entry;
        lock (entries) {
            if (!entries.TryGetValue(session.Receipt.SessionId, out entry) || entry.Session != session) return false;
            if (!session.IsSettled) throw new InvalidOperationException("MMC 会话尚未完成退出确认和资源释放。");
        }
        // Completing the launch can notify observers. Never call them under the registry gate.
        entry.Lifetime?.CompleteManagedProcess(session.Process.ExitCode);
        lock (entries) {
            if (entries.GetValueOrDefault(session.Receipt.SessionId) != entry) return false;
            entries.Remove(session.Receipt.SessionId);
            if (entries.Count != 0 || !closeWhenIdle) return false;
            closeWhenIdle = false;
            return true;
        }
    }
}

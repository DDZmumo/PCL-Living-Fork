// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;

namespace PCLCS.Applications;

public sealed partial class LauncherSession {
    private GameNotifications? notifications;

    public bool TryTakeGameNotice(ShellKind shell, [NotNullWhen(true)] out GameNotice? notice) {
        lock (shellGate) {
            if (!IsSwitching && ActiveShell == shell) return GameNotifications.TryTake(out notice);
            notice = null;
            return false;
        }
    }

    // A non-interactive host needs only GameChanged. Do not accumulate undeliverable
    // desktop notifications in CLI sessions.
    public GameNotifications GameNotifications {
        get {
            lock (GameGate) {
                if (notifications is null) {
                    notifications = new();
                    GameChanged += notifications.Observe;
                }
                return notifications;
            }
        }
    }
}

/// <summary>Immutable game facts, with no dependency on a shell's window, controls or instance types.</summary>
public abstract record GameNotice {
    public sealed record Activity : GameNotice;
    public sealed record CrashReported : GameNotice;
    public sealed record Ready(Guid SessionId, int Visibility) : GameNotice;
    public sealed record Ended(bool Last, bool AllNormal) : GameNotice;
    public sealed record Hint(string Text, LegacyLaunchHint Kind) : GameNotice;
    public sealed record Close : GameNotice;
    public sealed record Focus : GameNotice;
    public sealed record Analyze(string InstancePath, string GamePath,
        [property: Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore] Process Entry,
        [property: Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore] IReadOnlyList<string> LatestLog,
        IReadOnlyList<string> ExtraFiles) : GameNotice {
        public override string ToString() => "Minecraft crash analysis";
    }
}

/// <summary>
/// During a handoff both windows can receive a wakeup. Only the current window consumes
/// the pending facts, on its dispatcher, after success or rollback.
/// </summary>
public sealed class GameNotifications {
    private readonly ConcurrentQueue<GameNotice> pending = new();
    private int decisions;
    public event Action? Available;
    public bool HasDecision => Volatile.Read(ref decisions) != 0;
    public IDisposable BeginDecision() {
        Interlocked.Increment(ref decisions);
        return new Decision(this);
    }
    private sealed class Decision(GameNotifications owner) : IDisposable {
        private GameNotifications? current = owner;
        public void Dispose() {
            if (Interlocked.Exchange(ref current, null) is { } queue) Interlocked.Decrement(ref queue.decisions);
        }
    }

    internal void Observe(GameProcessSnapshot snapshot) {
        if (snapshot.ExitCode.HasValue) Post(new GameNotice.Ended(snapshot.LastGame, snapshot.AllNormal));
        else if (snapshot.FirstGame || snapshot.Change == GameProcessChange.ProcessesExited) Post(new GameNotice.Activity());
    }

    public void Post(GameNotice notice) {
        pending.Enqueue(notice);
        if (Available is not { } subscribers) return;
        foreach (Action signal in subscribers.GetInvocationList()) {
            try { signal(); }
            catch (Exception error) { Trace.TraceWarning("Game wakeup: {0}", error.GetType().Name); }
        }
    }

    internal bool TryTake([NotNullWhen(true)] out GameNotice? notice) => pending.TryDequeue(out notice);
}

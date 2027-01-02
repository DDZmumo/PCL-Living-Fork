// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
namespace PCLCS.Applications;

public sealed partial class LauncherSession {
    private readonly object shellGate = new();
    private ShellSwitch? transition;
    private ShellKind activeShell = ShellKind.Modern;

    public ShellKind ActiveShell { get { lock (shellGate) return activeShell; } }
    public bool IsSwitching { get { lock (shellGate) return transition != null; } }
    public event Action<ShellKind>? ActiveShellChanged;

    public void InitializeShell(ShellKind kind) {
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind));
        lock (shellGate) {
            if (transition != null) throw new InvalidOperationException("界面切换正在进行。");
            if (Updates.SwitchBlockReason is { } reason) throw new InvalidOperationException(reason);
            activeShell = kind;
        }
    }

    public ShellSwitch? TrySwitch(ShellKind target) => TrySwitch(target, out _);

    public ShellSwitch? TrySwitch(ShellKind target, out string? blocked) {
        if (!Enum.IsDefined(target)) throw new ArgumentOutOfRangeException(nameof(target));
        lock (shellGate) {
            blocked = null;
            if (transition != null || activeShell == target) return null;
            blocked = Updates.SwitchBlockReason;
            if (blocked != null) return null;
            return transition = new ShellSwitch(this, activeShell, target);
        }
    }

    public Task WaitForShellAsync(CancellationToken token) {
        lock (shellGate) return (transition?.Settled.Task ?? Task.CompletedTask).WaitAsync(token);
    }

    public sealed class ShellSwitch : IDisposable {
        private readonly LauncherSession session;
        internal readonly TaskCompletionSource Settled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ShellKind Source { get; }
        public ShellKind Target { get; }

        internal ShellSwitch(LauncherSession session, ShellKind source, ShellKind target) {
            this.session = session;
            Source = source;
            Target = target;
        }

        // Commit after the target has rendered and the preference is durable.
        // Dispose only after the old window is detached or rollback has completed.
        public void Commit() {
            lock (session.shellGate) {
                if (session.transition != this) throw new ObjectDisposedException(nameof(ShellSwitch));
                session.activeShell = Target;
            }
        }

        public void Dispose() {
            ShellKind selected;
            lock (session.shellGate) {
                if (session.transition != this) return;
                session.transition = null;
                selected = session.activeShell;
                Settled.TrySetResult();
            }
            if (session.ActiveShellChanged is not { } listeners) return;
            foreach (Action<ShellKind> listener in listeners.GetInvocationList()) {
                try { listener(selected); }
                catch (Exception error) { System.Diagnostics.Trace.TraceWarning("Shell observer: {0}", error.GetType().Name); }
            }
        }
    }
}

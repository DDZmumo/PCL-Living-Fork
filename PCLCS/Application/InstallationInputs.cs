// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
namespace PCLCS.Applications;

/// <summary>Transfer only the data displayed during a choice. Version URLs, loaders and controls stay with their owners.</summary>
public enum InstallationQuestionKind { Confirmation, Name, Destination, Archive, ProjectAddress, Version, PackPreview }

public sealed record InstallationVersion(string Id, string? Display, DateTime Released, int Channel,
    IReadOnlyList<string> Games, ModLoaders Loaders);

public sealed record InstallationQuestion(InstallationQuestionKind Kind, string Title) {
    public string Text { get; init; } = "";
    public string Accept { get; init; } = "确定";
    public string Decline { get; init; } = "";
    public bool IsWarning { get; init; }
    public bool Wait { get; init; }
    public IReadOnlyList<InstallationVersion> Versions { get; init; } = [];
    public PackInstallationPreview? Preview { get; init; }
}

public sealed record InstallationAnswer(int Button = 0, string? Value = null, DirectoryBinding? Folder = null,
    PackInstallationPreview.Decisions? Choices = null);

public sealed partial class LauncherSession {
    private readonly LinkedList<PendingInput> installationInputs = new();
    public event Action? InstallationInputRequired;

    private sealed class PendingInput(InstallationQuestion question, CancellationToken token) {
        internal InstallationQuestion Question { get; } = question;
        internal CancellationToken Cancellation { get; } = token;
        internal readonly TaskCompletionSource<InstallationAnswer> Answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal InstallationInput? Current;
        private int readers;
        private TaskCompletionSource? drained;
        internal Task Drained => drained?.Task ?? Task.CompletedTask;
        internal void BeginReading() {
            if (++readers == 1) drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        internal void EndReading() {
            if (--readers == 0) drained!.TrySetResult();
        }
    }

    public async Task<InstallationAnswer> RequestInstallationInputAsync(InstallationQuestion question, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        if (question.Kind == InstallationQuestionKind.Version) question = question with {
            Versions = Array.AsReadOnly(question.Versions.Select(version =>
                version with { Games = Array.AsReadOnly(version.Games.ToArray()) }).ToArray())
        };
        var pending = new PendingInput(question, token);
        void Activate(ShellKind shell) {
            lock (shellGate) {
                if (pending.Current != null && pending.Current.Shell != shell) pending.Current = null;
            }
        }
        lock (shellGate) {
            if (InstallationInputRequired == null && transition == null)
                throw new InvalidOperationException("安装操作需要用户确认，当前没有可接收请求的界面。");
            installationInputs.AddLast(pending);
            ActiveShellChanged += Activate;
        }
        try {
            NotifyInput();
            return await pending.Answer.Task.WaitAsync(token).ConfigureAwait(false);
        } finally {
            bool more;
            Task drained;
            lock (shellGate) {
                ActiveShellChanged -= Activate;
                installationInputs.Remove(pending);
                pending.Current = null;
                more = installationInputs.Count > 0;
                drained = pending.Drained;
            }
            if (more) NotifyInput();
            // A terminal answer or cancellation cannot remove the transaction
            // directory while either shell is still reading a staged archive.
            await drained.ConfigureAwait(false);
        }
    }

    private void NotifyInput() {
        if (InstallationInputRequired is not { } listeners) return;
        foreach (Action receive in listeners.GetInvocationList()) {
            try { receive(); }
            catch (Exception error) { System.Diagnostics.Trace.TraceWarning("Installation decision observer: {0}", error.GetType().Name); }
        }
    }

    public InstallationInput? TakeInstallationInput(ShellKind shell) {
        lock (shellGate) {
            if (transition != null || shell != activeShell) return null;
            foreach (var pending in installationInputs) {
                if (pending.Cancellation.IsCancellationRequested || pending.Answer.Task.IsCompleted) continue;
                if (pending.Current?.Shell == shell) return null;
                Action? release = null;
                if (pending.Question.Kind == InstallationQuestionKind.PackPreview) {
                    pending.BeginReading();
                    release = () => { lock (shellGate) pending.EndReading(); };
                }
                return pending.Current = new InstallationInput(this, shell, pending.Question, release);
            }
            return null;
        }
    }

    /// <summary>Closing the last presenter cancels a waiting worker. A shell replacement keeps the request alive.</summary>
    public void DetachInstallationInput(ShellKind shell) {
        lock (shellGate) {
            if (transition != null || activeShell != shell || InstallationInputRequired != null) return;
            foreach (var pending in installationInputs) pending.Answer.TrySetCanceled();
        }
    }

    private bool ResolveInput(InstallationInput request, InstallationAnswer? answer) {
        bool notify;
        lock (shellGate) {
            var pending = installationInputs.FirstOrDefault(item => ReferenceEquals(item.Current, request));
            if (pending == null || pending.Cancellation.IsCancellationRequested || pending.Answer.Task.IsCompleted) return false;
            pending.Current = null;
            if (transition == null && activeShell == request.Shell && answer != null) {
                if (request.Question.Kind == InstallationQuestionKind.Version && answer.Value is { } version &&
                    request.Question.Versions.Count(option => option.Id == version) != 1)
                    return pending.Answer.TrySetException(new IOException("所选整合包版本不属于本次操作。"));
                return pending.Answer.TrySetResult(answer);
            }
            notify = transition == null;
        }
        if (notify) NotifyInput();
        return false;
    }

    /// <summary>Only the current presentation can answer. Late responses from a retired window have no effect.</summary>
    public sealed class InstallationInput : IDisposable {
        private readonly LauncherSession owner;
        private Action? release;
        internal ShellKind Shell { get; }
        public InstallationQuestion Question { get; }
        internal InstallationInput(LauncherSession owner, ShellKind shell, InstallationQuestion question, Action? release) {
            this.owner = owner;
            Shell = shell;
            Question = question;
            this.release = release;
        }
        public bool Answer(InstallationAnswer answer) => owner.ResolveInput(this, answer);
        public void Dispose() {
            try { owner.ResolveInput(this, null); }
            finally { Interlocked.Exchange(ref release, null)?.Invoke(); }
        }
    }
}

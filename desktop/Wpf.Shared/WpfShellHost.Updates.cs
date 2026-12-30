// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using System.Windows;
using System.Windows.Threading;
using MeloongCore;
using PCLCS.Applications;

namespace PCLLF.Wpf.Shared;

/// <summary>Registered once per module. No window, dialog or control crosses the shell boundary.</summary>
public sealed class WpfUpdatePresentation {
    public required Func<string, LauncherUpdateSource, bool, bool, LauncherUpdateDecision> Prompt { get; init; }
    public required Action<string> NoUpdate { get; init; }
    public required Action<string> Failure { get; init; }
    public required Action<LauncherReleaseNotes, bool, bool> ReleaseNotes { get; init; }
    public required Action RefreshIndicator { get; init; }
    public required Func<bool> DownloadsActive { get; init; }
    public required Func<bool> DeletionActive { get; init; }
    public required Func<IDisposable?> ReserveShutdown { get; init; }
}

public sealed partial class WpfShellHost {
    private readonly Dictionary<ShellKind, WpfUpdatePresentation> updateViews = [];
    private int updateRefreshQueued;
    public CancellationToken UpdateCancellation { get; }

    public void RegisterUpdates(ShellKind kind, WpfUpdatePresentation view) {
        if (!Installed(kind)) throw new ArgumentOutOfRangeException(nameof(kind));
        updateViews.Add(kind, view);
    }

    // The service holds a decision from before selecting the view until the user has answered.
    // Both modules keep their own modal queues, message factories and splash controls.
    private WpfUpdatePresentation UpdateView(bool replacing = false) {
        if (!Session.Updates.BlocksShellSwitch || Session.Updates.IsReplacing != replacing || Session.IsSwitching ||
            active is not null && active.Kind != Session.ActiveShell)
            throw new InvalidOperationException("更新提示缺少当前窗口的使用权。");
        if (endPending || shutdown.IsCancellationRequested) throw new OperationCanceledException();
        return updateViews[Session.ActiveShell];
    }
    public LauncherUpdateDecision PromptForUpdate(string tag, LauncherUpdateSource source, bool startup, bool selected) =>
        UpdateView().Prompt(tag, source, startup, selected);
    public void ShowNoUpdate(string tag) => UpdateView().NoUpdate(tag);

    public async Task ShowUpdateFailureAsync(string reason) {
        using var decision = await Session.Updates.BeginDecisionAsync(UpdateCancellation).ConfigureAwait(false);
        UpdateView().Failure(reason);
    }

    public async Task ShowReleaseNotesAsync(LauncherReleaseNotes notes, bool automatic, ShellKind? preloadedBy) {
        using var decision = await Session.Updates.BeginDecisionAsync(UpdateCancellation).ConfigureAwait(false);
        UpdateView().ReleaseNotes(notes, automatic, preloadedBy == decision.Shell);
    }

    public void RefreshUpdateIndicator() {
        var dispatcher = (application ?? Application.Current)?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted || shutdown.IsCancellationRequested ||
            Interlocked.Exchange(ref updateRefreshQueued, 1) != 0) return;
        _ = RefreshAsync(dispatcher, UpdateCancellation);
    }

    private async Task RefreshAsync(Dispatcher dispatcher, CancellationToken token) {
        try {
            while (true) {
                await Session.WaitForShellAsync(token).ConfigureAwait(false);
                if (await dispatcher.InvokeAsync(() => {
                    if (Session.IsSwitching) return false;
                    Interlocked.Exchange(ref updateRefreshQueued, 0);
                    if (!endPending) updateViews[Session.ActiveShell].RefreshIndicator();
                    return true;
                }, DispatcherPriority.Normal, token).Task.ConfigureAwait(false)) return;
            }
        } catch (OperationCanceledException) { }
        catch (Exception error) { Logger.Warn(error, "刷新启动器更新提示失败"); }
        Interlocked.Exchange(ref updateRefreshQueued, 0);
    }

    public LauncherUpdateInstallActions UpdateInstallActions() => new(
        () => updateViews.Values.Any(view => view.DeletionActive()),
        () => {
            Session.Tasks.Refresh();
            return Session.Tasks.HasBlockingCommit || UpdateView(replacing: true).DownloadsActive();
        },
        ReserveUpdateShutdown,
        () => {
            if (application == null) throw new InvalidOperationException("更新时主窗口尚未就绪。");
            application.Dispatcher.Invoke(() => {
                if (!Session.Updates.IsReplacing || Session.IsSwitching || active?.Kind != Session.ActiveShell)
                    throw new InvalidOperationException("更新时主窗口已变化。");
                EndSession(confirm: false);
            });
        });

    private IDisposable? ReserveUpdateShutdown() {
        if (!Session.Updates.IsReplacing || active?.Kind != Session.ActiveShell || endPending || shutdown.IsCancellationRequested)
            throw new OperationCanceledException();
        // Both WPF assemblies have their own legacy deletion gate. A switch can have retired
        // the initiating module since download admission, so take all installed gates together.
        var reservation = new ShutdownReservations();
        try {
            foreach (var view in updateViews.Values) {
                if (view.ReserveShutdown() is not { } item) {
                    reservation.Dispose();
                    return null;
                }
                reservation.Add(item);
            }
            return reservation;
        } catch { reservation.Dispose(); throw; }
    }

    private sealed class ShutdownReservations : IDisposable {
        private readonly Stack<IDisposable> items = new();
        internal void Add(IDisposable item) => items.Push(item);
        public void Dispose() {
            while (items.TryPop(out var item)) item.Dispose();
        }
    }
}

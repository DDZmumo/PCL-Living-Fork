// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using PCLCS.Applications;

namespace PCL;

/// <summary>One subscription per mounted window. A hidden replacement observes
/// the same operation but cannot consume an authorization or diagnostic.</summary>
internal sealed class AccountLoginPresenter(FormMain window) {
#if PCLLF_CLASSIC
    private const ShellKind Shell = ShellKind.Classic;
#else
    private const ShellKind Shell = ShellKind.Modern;
#endif
    private static LauncherSession Session => LauncherApplicationServices.Session;
    private long seen;
    private bool attached;

    internal static void Attach(FormMain window) {
        var presenter = new AccountLoginPresenter(window);
        window.Loaded += presenter.Loaded;
        window.Closed += presenter.Closed;
    }

    private void Loaded(object sender, RoutedEventArgs args) {
        if (attached) return;
        attached = true;
        Session.Accounts.Updated += Refresh;
        Session.Accounts.PromptAvailable += Refresh;
        Session.ActiveShellChanged += Activated;
        Refresh();
    }
    private void Closed(object? sender, EventArgs args) {
        attached = false;
        Session.Accounts.Updated -= Refresh;
        Session.Accounts.PromptAvailable -= Refresh;
        Session.ActiveShellChanged -= Activated;
        window.Loaded -= Loaded;
        window.Closed -= Closed;
    }
    private void Activated(ShellKind shell) { if (shell == Shell) Refresh(); }
    private void Refresh() {
        if (!window.Dispatcher.HasShutdownStarted) window.Dispatcher.InvokeAsync(Apply);
    }
    private void Apply() {
        if (!attached || Session.IsSwitching || Session.ActiveShell != Shell || !ReferenceEquals(window, ModMain.FrmMain)) return;
        var status = Session.Accounts.ReadSnapshot();
        if (status == null || status.Version <= seen) return;
        seen = status.Version;
        if (status.Provider == AccountProvider.Microsoft) {
            if (Session.TakeAccountPrompt(Shell, status.Generation) is { } prompt) {
                if (prompt.Challenge is { } challenge) {
                    try { ModLaunch.CreateDevicePrompt(challenge); }
                    catch { challenge.Cancel(); throw; }
                } else if (prompt.Issue is { } issue) {
                    bool accepted = false;
                    try { accepted = ModLaunch.ShowAccountIssue(issue); }
                    finally { prompt.Answer(accepted); }
                }
            }
            if (Session.TakeAccountFailure(Shell, status.Generation) is { } failure) Report(failure);
        }
        bool successful = status.Task.State == ApplicationTaskState.Succeeded;
#if PCLLF_CLASSIC
        if (ModMain.FrmLaunchLeft is not { } launch) return;
        if (successful && status.Provider == AccountProvider.Microsoft &&
            Settings.Get<ModLaunch.McLoginType>("LoginType") == ModLaunch.McLoginType.Ms) {
            launch.RadioLoginType5.Checked = true;
            launch.RefreshPage(false, false);
            ModMain.FrmLoginMsSkin?.Reload(false);
            PageLaunchLeft.SkinMs.Start(IsForceRestart: true);
        }
        foreach (var panel in launch.PanInput.Children.OfType<ClassicAccountPanel>()) panel.Refresh();
#else
        if (successful && status.Provider == AccountProvider.Microsoft &&
            LauncherAccountSession.Current == ModLaunch.McLoginType.Ms) {
            LauncherAccountSession.RememberMicrosoftSelection();
            LauncherAccountSession.LoadActiveSkin(force: true);
        }
        FormMain.RefreshLaunchAccount(true, false);
#endif
    }

    internal static void Report(AccountLoginFailure failure) {
        if (failure.Network is { } network) MicrosoftLoginDialog.Report(network);
        else ModMain.Hint(LauncherText.Get(failure.Message), ModMain.HintType.Red);
    }
}

/// <summary>The stop command always addresses the request that supplied the displayed progress.</summary>
internal sealed class AccountLoginProgress {
    internal GlassTideProgress View { get; }
    private bool visible;
    private long? cancelGeneration;

    internal AccountLoginProgress(UIElement cover) {
        View = new GlassTideProgress(11, LauncherText.Get("取消登录")) { Margin = new Thickness(-16, -18, -16, -14), Covers = cover };
        View.StopRequested += (_, _) => {
            if (cancelGeneration is long generation) LauncherApplicationServices.Session.Accounts.RequestCancellation(generation);
        };
    }

    internal void Update(bool siteBusy, double siteProgress, string siteCaption) {
        var status = LauncherApplicationServices.Session.Accounts.ReadSnapshot();
        bool active = status is { Provider: AccountProvider.Microsoft or AccountProvider.Auth, Task.WorkloadActive: true };
        if (!siteBusy && !active && !visible) return;
        visible = siteBusy || active;
        cancelGeneration = active && !siteBusy && status!.Task.CanCancel ? status.Generation : null;
        View.CanStop = cancelGeneration != null;
        View.Covers!.IsHitTestVisible = !visible;
        if (siteBusy) { View.Update(true, siteProgress, siteCaption); return; }
        double progress = active ? status!.Task.Progress : 0;
        string caption = active && cancelGeneration == null ? "正在取消登录…" : progress >= .9 ? "即将完成" :
            status?.Provider == AccountProvider.Auth ? "正在验证外置登录角色" : "正在登录 Microsoft 账号";
        View.Update(active, progress, LauncherText.Get(caption));
    }
}

/// <summary>Both account pages submit the chosen input before scheduling the original provider loader.
/// The worker uses the host-owned request, independently of the lifetime of the initiating page.</summary>
public static partial class ModLaunch {
    internal static McLoginMs StoredMicrosoftInput() {
        lock (LauncherApplicationServices.Session.Accounts.SyncRoot) {
            var cache = Settings.AccountSnapshot("CacheMsV2");
            return new McLoginMs {
                UserName = cache["CacheMsV2Name"] as string ?? "",
                OAuthRefreshToken = cache["CacheMsV2OAuthRefresh"] as string ?? "",
                AccessToken = cache["CacheMsV2Access"] as string ?? "",
                Uuid = cache["CacheMsV2Uuid"] as string ?? "",
                ProfileJson = cache["CacheMsV2ProfileJson"] as string ?? ""
            };
        }
    }

    internal static bool TryStartMicrosoft(McLoginMs input, out Task<bool> completion, CancellationToken cancellation = default) {
        completion = Task.FromResult(false);
        var session = LauncherApplicationServices.Session;
        if (session.IsSwitching || LauncherApplicationServices.IsLaunchActive() || GlassSkinSites.HasPendingConsent ||
            LauncherApplicationServices.IsAccountOperationActive() || !InstanceLogin.Active.Allows(McLoginType.Ms)) return false;
        if (input.Picker != null) {
            if (!input.Picker.TryGetTarget(out var owner) || !owner.Current) return false;
        } else if (InstanceLogin.Picking != null) return false;
        if (string.IsNullOrEmpty(input.Uuid) && !string.IsNullOrEmpty(input.OAuthRefreshToken)) {
            var current = Settings.AccountSnapshot("CacheMsV2");
            if (string.Equals(current["CacheMsV2Name"] as string, input.UserName, StringComparison.OrdinalIgnoreCase) &&
                current["CacheMsV2OAuthRefresh"] as string == input.OAuthRefreshToken)
                input.Uuid = current["CacheMsV2Uuid"] as string ?? "";
        }
        string identity = string.IsNullOrEmpty(input.Uuid) ? input.UserName : input.Uuid;
        var request = session.Accounts.TryBegin(new(AccountProvider.Microsoft, identity), input.AccountGeneration, cancellation,
            selectionBound: input.Picker != null || input.AgentSwitch != null);
        if (request == null) return false;
        input.LoginAttempt = request;
        try {
            request.Token.ThrowIfCancellationRequested();
            McLoginMsLoader.Start(input, IsForceRestart: true);
            if (!ReferenceEquals(McLoginMsLoader.Input, input)) {
                request.Dispose();
                return false;
            }
            completion = AwaitMicrosoft(input, request);
            return true;
        } catch (Exception error) {
            request.Fail(error);
            request.Dispose();
            ReportStandaloneFailure(session, request);
            cancellation.ThrowIfCancellationRequested();
            return false;
        }
    }

    private static async Task<bool> AwaitMicrosoft(McLoginMs input, AccountRequest request) {
        var loader = McLoginMsLoader;
        var session = LauncherApplicationServices.Session;
        try {
            await Task.Run(() => loader.WaitForExit(StartIfNeeded: false)).ConfigureAwait(false);
        } catch (Exception error) {
            request.Fail(error);
        } finally {
            // Cancellation changes the loader state before the producer has exited.
            while (ReferenceEquals(loader.Input, input) && loader.HasActiveWorkload == true)
                await Task.Delay(10).ConfigureAwait(false);
            request.Dispose();
        }
        ReportStandaloneFailure(session, request);
        return ReferenceEquals(loader.Input, input) && loader.State == ModBase.LoadState.Finished &&
            session.Accounts.ReadSnapshot() is { Task.State: ApplicationTaskState.Succeeded } status &&
            status.Generation == request.Generation;
    }

    private static void ReportStandaloneFailure(LauncherSession session, AccountRequest request) {
        // An isolated account page can be hosted without a launcher window.
        // In the normal host only the active window consumes the diagnostic.
        if (!session.IsSwitching && !session.Accounts.HasPresenter && ModMain.FrmMain == null &&
            session.TakeAccountFailure(session.ActiveShell, request.Generation) is { } failure) AccountLoginPresenter.Report(failure);
    }
}

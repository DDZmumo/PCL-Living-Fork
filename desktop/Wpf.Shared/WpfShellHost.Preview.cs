// SPDX-License-Identifier: MPL-2.0
using System.IO;
using System.Windows;
using System.Windows.Threading;
using PCLCS;
using PCLCS.Applications;

namespace PCLLF.Wpf.Shared;

public sealed partial class WpfShellHost {
    // The separate preview is never a third persisted UiShellStyle. This host
    // continues to own its two factories, dispatcher and WPF switch transaction.
    private PreviewLink? preview;
    public bool HasPreview => preview != null;
    public void ReturnToPreview() => preview?.Park();

    public void ConnectPreview(ShellKind initial, TextReader commands, TextWriter replies) {
        if (!CanSwitch || !Installed(initial) || application != null || preview != null)
            throw new InvalidOperationException("需要尚未启动的双界面宿主。");
        preview = new PreviewLink(this, initial, commands, replies);
    }

    private sealed class PreviewLink(WpfShellHost owner, ShellKind initial, TextReader input, TextWriter output) {
        public ShellKind Initial { get; } = initial;
        public bool Parked { get; private set; }
        private bool changing = true;
        private bool connected = true;

        public bool CanOpen() {
            // Pack settings only become final during normal application startup.
            if (!PackGuard.ProtectsSetting("UiShellStyle")) return true;
            try { Reply("denied"); }
            catch (IOException) { }
            Disconnect();
            return false;
        }

        public async void Start(Dispatcher dispatcher) {
            try {
                // Do not tell the other process to hide until this is a real,
                // mounted product window. A splash screen is not a ready signal.
                while (owner.active is not { IsReady: true, Window.IsVisible: true, Window.IsLoaded: true })
                    await Task.Delay(60, owner.UpdateCancellation);
                await dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle);
                changing = false;
                Reply("active");
                while (connected && !owner.UpdateCancellation.IsCancellationRequested) {
                    // The Windows console reader can block synchronously even
                    // when ReadLineAsync is called. Never read on the dispatcher.
                    var command = await Task.Run(input.ReadLine);
                    if (command == null) break;
                    if (!Parked || command is not ("modern" or "classic")) continue;
                    await Resume(command == "classic" ? ShellKind.Classic : ShellKind.Modern);
                }
            } catch (OperationCanceledException) when (owner.UpdateCancellation.IsCancellationRequested) {
            } catch (Exception error) {
                MeloongCore.Logger.Warn(error, "预览窗口连接已结束");
            } finally {
                Disconnect();
            }
        }

        private string? Blocked(IWpfShell shell) {
            var session = owner.Session;
            if (owner.endPending || session.IsSwitching || session.Selection.IsPublishing ||
                session.Launching != null || session.HasRunningGames || session.IsCleaning ||
                session.Tasks.HasActiveWork || session.Tasks.HasBlockingCommit ||
                session.Accounts.IsBusy || session.Agent?.IsBusy == true ||
                !session.Multiplayer.ReadSnapshot().CanChangeComponent ||
                session.Updates.SwitchBlockReason != null || PackGuard.ProtectsSetting("UiShellStyle"))
                return "请先结束游戏、任务、登录、对话或联机，再切换到预览版。";
            if (!shell.IsReady || !shell.Window.IsEnabled ||
                shell.Window.OwnedWindows.OfType<Window>().Any(window => window.IsVisible))
                return "请先完成当前窗口的操作。";
            return shell.SwitchBlockReason();
        }

        public void Park() {
            if (!connected || changing || Parked || owner.active is not { } shell) return;
            if (Blocked(shell) is { } reason) {
                owner.modules[shell.Kind].Notify(reason, false);
                return;
            }
            changing = true;
            try {
                shell.SetActive(false);
                shell.Window.Hide();
                Parked = true;
                Reply("parked");
            } catch (Exception error) {
                Show(shell);
                owner.modules[shell.Kind].Notify(error.Message, true);
            } finally { changing = false; }
        }

        private void Show(IWpfShell shell) {
            Parked = false;
            shell.SetActive(true);
            shell.Window.Show();
            if (shell.Window.WindowState == WindowState.Minimized) shell.Window.WindowState = WindowState.Normal;
            shell.Window.Activate();
        }

        private async Task Resume(ShellKind kind) {
            changing = true;
            try {
                var shell = owner.active!;
                Show(shell);
                if (shell.Kind != kind && !await owner.SwitchAsync(kind)) {
                    // The native coordinator has already restored the old window.
                    // Keep it accessible, including any outstanding dialog.
                    Reply("fallback");
                } else Reply("active");
            } finally { changing = false; }
        }

        private void Reply(string status) {
            output.WriteLine("pcllf-preview:" + status);
            output.Flush();
        }

        private void Disconnect() {
            if (!connected) return;
            connected = false;
            owner.preview = null;
            if (!Parked || owner.UpdateCancellation.IsCancellationRequested || owner.active is not { } shell) return;
            // Never leave a headless WPF process holding the single-instance
            // lock. Restore normal shutdown checks if the caller went away.
            if (Blocked(shell) != null) { Show(shell); return; }
            // Classic runs its normal exit callback through the animation
            // timer. Resume it before requesting shutdown of the hidden HWND.
            Parked = false;
            shell.SetActive(true);
            owner.EndSession(false);
        }
    }
}

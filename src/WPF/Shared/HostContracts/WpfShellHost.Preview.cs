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
                    if (command == "activate") {
                        if (!Parked && !changing && owner.active is { Window: { IsVisible: true } window }) {
                            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                            var target = window.OwnedWindows.OfType<Window>().LastOrDefault(w => w.IsVisible) ?? window;
                            if (target.WindowState == WindowState.Minimized) target.WindowState = WindowState.Normal;
                            target.Activate();
                        }
                        continue;
                    }
                    if (command == "park") {
                        // A decision may also have arrived on the Avalonia side.
                        // Use the same vetoes as a manual return to the preview.
                        Park(requested: true);
                        continue;
                    }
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

        public void Park(bool requested = false) {
            if (!connected || Parked) return;
            if (changing || owner.active is not { } shell) {
                if (requested) Reply("attention");
                return;
            }
            if (Blocked(shell) is { } reason) {
                owner.modules[shell.Kind].Notify(reason, false);
                if (requested) Reply("attention");
                return;
            }
            changing = true;
            try {
                Hide(shell);
                Reply("parked");
            } catch (Exception error) {
                Show(shell);
                owner.modules[shell.Kind].Notify(error.Message, true);
                if (requested) Reply("attention");
            } finally { changing = false; }
        }

        private void Hide(IWpfShell shell) {
            shell.SetActive(false);
            shell.Window.Hide();
            Parked = true;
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
                if (shell.Kind != kind && Blocked(shell) != null) {
                    // A background operation may have started while WPF was parked.
                    // Keep the existing window available for a same-style resume.
                    Reply("busy");
                    return;
                }
                Show(shell);
                if (shell.Kind == kind || await owner.SwitchAsync(kind)) {
                    Reply("active");
                    return;
                }

                // The native transaction has rolled back. Preserve this window for
                // another attempt without claiming the requested style is visible.
                // A dialog that appeared during the transaction must stay reachable.
                if (Blocked(shell) != null) {
                    Reply("attention");
                    return;
                }
                try { Hide(shell); }
                catch (Exception error) {
                    Show(shell);
                    owner.modules[shell.Kind].Notify(error.Message, true);
                    Reply("attention");
                    return;
                }
                Reply("rejected");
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

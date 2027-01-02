// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Threading;
using PCLCS.Applications;
using PCLLF.Modern;

namespace PCLLF.Host.Windows;

// Only the Windows comparison package contains the companion. The private
// redirected streams carry window intents, never credentials or configuration.
internal sealed class WindowsWorkbenchLink(MainWindow window, Workbench vm, string companion)
{
    private Process? child;
    private InputElement? previousFocus;
    private string? openingNotice;
    private enum Stage { Here, Opening, InWpf, Recalling, BothVisible, Closed }
    private Stage stage;
    private readonly DispatcherTimer timeout = new() { Interval = TimeSpan.FromSeconds(45) };

    internal static void Attach(AppBuilder builder) =>
        Attach(builder, Path.Combine(AppContext.BaseDirectory, "Wpf", "LivingPCL.exe"));

    internal static void Attach(AppBuilder builder, string executable)
    {
        if (builder.Instance?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime lifetime) return;
        lifetime.Startup += (_, args) =>
        {
            if (lifetime.MainWindow is not MainWindow { DataContext: Workbench model } main) return;
            if (!model.SupportsWorkbenchPreview) return;
            new WindowsWorkbenchLink(main, model, executable).Connect();
            if (args.Args?.Contains("--workbenches") == true)
                Dispatcher.UIThread.Post(() => model.Go(Route.Appearance), DispatcherPriority.Loaded);
        };
    }

    internal void Connect()
    {
        vm.OpenWindowsShell = Open;
        window.Activated += (_, _) => RestoreFocus();
        timeout.Tick += (_, _) => Release("WPF 未在限定时间内就绪，已恢复预览窗口。");
        window.Closed += (_, _) =>
        {
            stage = Stage.Closed;
            vm.OpenWindowsShell = null;
            Release(null);
        };
    }

    private void Open(ShellKind target)
    {
        if (stage == Stage.BothVisible)
        {
            vm.Notify("请先处理 WPF 窗口中的操作，再从该窗口返回 Avalonia。");
            return;
        }
        if (stage != Stage.Here) return;
        if (window.WorkbenchSwitchBlockReason is { } reason)
        {
            vm.Notify(reason);
            return;
        }
        if (!vm.TrySave()) return;
        var style = target == ShellKind.Classic ? "classic" : "modern";
        try
        {
            stage = Stage.Opening;
            previousFocus = window.FocusManager?.GetFocusedElement() as InputElement;
            openingNotice = "正在打开" + (target == ShellKind.Classic ? " PCL 经典版…" : " WPF 现代版…");
            vm.Notify(openingNotice);
            window.IsEnabled = false;
            timeout.Start();
            if (child != null)
            {
                child.StandardInput.WriteLine(style);
                child.StandardInput.Flush();
                return;
            }
            if (!File.Exists(companion)) throw new FileNotFoundException("缺少配套的 WPF 双界面程序，请重新解压完整预览包。");
            var start = new ProcessStartInfo(companion) {
                WorkingDirectory = Path.GetDirectoryName(companion)!, UseShellExecute = false,
                RedirectStandardInput = true, RedirectStandardOutput = true
            };
            start.Environment["PCLLF_PREVIEW_SHELL"] = style;
            child = Process.Start(start) ?? throw new IOException("未能创建 WPF 窗口。");
            _ = Observe(child);
        }
        catch (Exception error) { Release("切换失败 · " + error.Message); }
    }

    private async Task Observe(Process process)
    {
        try
        {
            while (await process.StandardOutput.ReadLineAsync() is { } line)
            {
                if (child != process || stage == Stage.Closed) return;
                if (line == "pcllf-preview:denied")
                {
                    Release("当前整合包已锁定界面样式。");
                    return;
                }
                if (line == "pcllf-preview:parked" && stage is Stage.InWpf or Stage.BothVisible)
                {
                    // A manual return should also restore a minimized window.
                    // Only refresh if Avalonia actually left, preserving pending edits.
                    bool wasHidden = stage == Stage.InWpf;
                    Restore();
                    if (wasHidden) await vm.RefreshAsync();
                }
                else if (line == "pcllf-preview:parked" && stage == Stage.Recalling)
                {
                    timeout.Stop();
                    stage = Stage.Here;
                }
                else if (stage == Stage.Recalling && line == "pcllf-preview:attention")
                {
                    stage = Stage.BothVisible;
                    timeout.Stop();
                }
                else if (stage == Stage.Opening && line is "pcllf-preview:busy" or "pcllf-preview:rejected")
                {
                    Restore();
                    vm.Notify(line == "pcllf-preview:busy"
                        ? "原 WPF 窗口有待完成的操作，请先切回原界面处理。"
                        : "切换失败，已保留原 WPF 窗口。可重试或选择原界面。");
                }
                else if (stage == Stage.Opening && line is "pcllf-preview:active" or "pcllf-preview:attention")
                {
                    timeout.Stop();
                    ClearOpeningNotice();
                    if (window.TryParkWorkbench())
                    {
                        stage = Stage.InWpf;
                        window.ActivateCompanion = ActivateCompanion;
                        continue;
                    }

                    // Leave both dialogs reachable if WPF also needs a decision.
                    // Only an idle companion may be parked automatically.
                    bool recall = line == "pcllf-preview:active";
                    previousFocus = null;
                    Restore(recall ? Stage.Recalling : Stage.BothVisible);
                    if (window.WorkbenchSwitchBlockReason is { } reason) vm.Notify(reason);
                    if (recall)
                    {
                        timeout.Start();
                        process.StandardInput.WriteLine("park");
                        process.StandardInput.Flush();
                    }
                }
            }
            if (child == process) Release(stage == Stage.Opening ? "未能打开目标工作台，请检查 WPF 启动状态。" : null);
        }
        catch (Exception error)
        {
            if (child == process) Release("窗口连接已断开 · " + error.Message);
        }
    }

    private void ActivateCompanion()
    {
        if (stage != Stage.InWpf || child == null) return;
        try
        {
            child.StandardInput.WriteLine("activate");
            child.StandardInput.Flush();
        }
        catch (IOException error) { Release("窗口连接已断开 · " + error.Message); }
    }

    private void ClearOpeningNotice()
    {
        // A different notification may have arrived while WPF was loading.
        if (vm.Toast == openingNotice) vm.ToastVisible = false;
        openingNotice = null;
    }

    private void Restore(Stage next = Stage.Here)
    {
        timeout.Stop();
        window.ActivateCompanion = null;
        if (stage == Stage.Closed) return;
        stage = next;
        ClearOpeningNotice();
        window.IsEnabled = true;
        // Share the main window's restore request so a newer minimize or
        // handoff cancels the deferred native restore as well.
        window.RestoreWindow();
        window.OwnedWindows.LastOrDefault(w => w.IsVisible)?.Activate();
        RestoreFocus();
    }

    private void RestoreFocus()
    {
        // Win32 can activate after Show returns, or before Activate is called.
        // Apply the saved focus once, only to the original, still-mounted page.
        if (previousFocus == null || stage != Stage.Here || !window.IsActive || !window.IsVisible) return;
        var focus = previousFocus;
        if (!focus.IsEffectivelyEnabled || !focus.IsEffectivelyVisible || TopLevel.GetTopLevel(focus) != window ||
            focus.Focus(NavigationMethod.Tab))
            previousFocus = null;
    }

    private void Release(string? error)
    {
        var previous = child;
        child = null;
        if (previous != null)
        {
            try { previous.StandardInput.Close(); } catch (IOException) { }
            previous.Dispose();
        }
        // A parked companion can exit long after the user has returned.
        // Releasing it must not unminimize or steal focus from another app.
        if (stage != Stage.Here) Restore();
        if (error != null && stage != Stage.Closed) vm.Notify(error);
    }
}

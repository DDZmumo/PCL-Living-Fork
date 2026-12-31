// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using PCLCS.Applications;
using PCLLF.Modern;

namespace PCLLF.Host.Windows;

// Only the Windows comparison package contains the companion. The private
// redirected streams carry window intents, never credentials or configuration.
internal sealed class WindowsWorkbenchLink(MainWindow window, Workbench vm, string companion)
{
    private Process? child;
    private bool pending, away, closed;
    private readonly DispatcherTimer timeout = new() { Interval = TimeSpan.FromSeconds(45) };

    internal static void Attach(AppBuilder builder) =>
        Attach(builder, Path.Combine(AppContext.BaseDirectory, "Wpf", "LivingPCL.exe"));

    internal static void Attach(AppBuilder builder, string executable)
    {
        if (builder.Instance?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime lifetime) return;
        lifetime.Startup += (_, args) =>
        {
            if (lifetime.MainWindow is not MainWindow { DataContext: Workbench model } main) return;
            new WindowsWorkbenchLink(main, model, executable).Connect();
            if (args.Args?.Contains("--workbenches") == true)
                Dispatcher.UIThread.Post(() => model.Go(Route.Appearance), DispatcherPriority.Loaded);
        };
    }

    internal void Connect()
    {
        vm.OpenWindowsShell = Open;
        timeout.Tick += (_, _) => Release("WPF 未在限定时间内就绪，已恢复预览窗口。");
        window.Closed += (_, _) =>
        {
            closed = true;
            vm.OpenWindowsShell = null;
            Release(null);
        };
    }

    private void Open(ShellKind target)
    {
        if (pending || away || closed) return;
        if (!window.CanLeaveWorkbench)
        {
            vm.Notify("请先结束游戏、任务、对话或联机，再切换工作台。");
            return;
        }
        if (!vm.TrySave()) return;
        var style = target == ShellKind.Classic ? "classic" : "modern";
        try
        {
            pending = true;
            vm.Notify("正在打开" + (target == ShellKind.Classic ? " PCL 经典版…" : " WPF 现代版…"));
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
                if (child != process || closed) return;
                if (line == "pcllf-preview:denied")
                {
                    Release("当前整合包已锁定界面样式。");
                    return;
                }
                if (line == "pcllf-preview:parked" && away)
                {
                    Restore();
                    await vm.RefreshAsync();
                }
                else if (pending && line is "pcllf-preview:active" or "pcllf-preview:fallback")
                {
                    timeout.Stop();
                    pending = false;
                    away = true;
                    window.ParkWorkbench();
                }
            }
            if (child == process) Release(pending ? "未能打开目标工作台，请检查 WPF 启动状态。" : null);
        }
        catch (Exception error)
        {
            if (child == process) Release("窗口连接已断开 · " + error.Message);
        }
    }

    private void Restore()
    {
        timeout.Stop();
        pending = away = false;
        if (closed) return;
        window.IsEnabled = true;
        if (!window.IsVisible) window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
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
        Restore();
        if (error != null && !closed) vm.Notify(error);
    }
}

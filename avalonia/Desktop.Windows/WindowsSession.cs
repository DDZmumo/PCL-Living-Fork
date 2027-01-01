// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using PCLCS;
using PCLCS.Startup;
using PCLLF.Desktop.Platform;
using PCLLF.Modern;

namespace PCLLF.Host.Windows;

[SupportedOSPlatform("windows")]
internal sealed class WindowsSession : IDisposable
{
    private readonly LauncherSessionLease? lease;
    private readonly EventWaitHandle signal;
    private RegisteredWaitHandle? wait;
    private TrayIcon? tray;
    private bool disposed;
    private int activated;

    internal bool Secondary => lease == null;

    internal WindowsSession(string profile, bool waitForExit)
    {
        // A separate ModernOnly workspace must not steal activation from a
        // stable WPF launcher, a test or a launcher bundled with another pack.
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile)).ToUpperInvariant();
        string id = "PCLLF.Modern." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)));
        signal = new EventWaitHandle(false, EventResetMode.AutoReset, id + ".activate",
            new NamedWaitHandleOptions { CurrentSessionOnly = true, CurrentUserOnly = true });
        try
        {
            lease = LauncherSessionLease.TryAcquire([id + ".owner"], waitForExit ? 10000 : 0);
            if (Secondary) signal.Set();
        }
        catch { signal.Dispose(); throw; }
    }

    internal static WindowsSession? Enter(string[] args)
    {
        if (args is [MediaVideoWorker.Command]) return null;
        var host = new WindowsSession(DesktopPaths.Config, args is ["--wait", ..]);
        if (!host.Secondary) MainWindow.HostReady = host.Attach;
        return host;
    }

    private void Attach(MainWindow owner, Workbench vm)
    {
        void Restore()
        {
            if (disposed || vm.Lifetime.IsCancellationRequested) return;
            owner.ShowFromHost();
        }
        void TrayVisibility()
        {
            bool hidden = !owner.IsVisible && vm.Running && vm.ProcessActive && !vm.Launching;
            if (hidden && tray == null)
            {
                try
                {
                    var show = new NativeMenuItem(LauncherText.Get("显示启动器"));
                    show.Click += (_, _) => Restore();
                    var menu = new NativeMenu();
                    menu.Items.Add(show);
                    tray = new TrayIcon { IsVisible = false, Icon = owner.Icon, ToolTipText = "PCL Living Fork", Menu = menu };
                    tray.Clicked += (_, _) => Restore();
                }
                catch (Exception error) when (error is PlatformNotSupportedException or InvalidOperationException)
                { Trace.TraceWarning("Tray unavailable: {0}", error.GetType().Name); }
            }
            if (tray != null) tray.IsVisible = hidden;
        }
        owner.PropertyChanged += (_, e) =>
        {
            if (e.Property == Visual.IsVisibleProperty) TrayVisibility();
        };
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(Workbench.Running) or nameof(Workbench.ProcessActive)) TrayVisibility();
        };
        wait = ThreadPool.RegisterWaitForSingleObject(signal, (_, _) =>
        {
            // Multiple rapid invocations require one UI activation, even if
            // the first process hasn't yet finished creating its window.
            if (Interlocked.Exchange(ref activated, 1) != 0) return;
            Dispatcher.UIThread.Post(() =>
            {
                Interlocked.Exchange(ref activated, 0);
                Restore();
            }, DispatcherPriority.Normal);
        }, null, Timeout.Infinite, false);
        vm.RestartLauncher = () =>
        {
            var start = LauncherRestartCommand.Create(Environment.ProcessPath, Assembly.GetEntryAssembly()?.Location);
            if (Environment.GetCommandLineArgs().Contains("--software", StringComparer.OrdinalIgnoreCase))
                start.ArgumentList.Add("--software");
            using var replacement = Process.Start(start);
            if (replacement == null) throw new InvalidOperationException("No replacement process.");
        };
        owner.Closed += (_, _) =>
        {
            vm.RestartLauncher = null;
            tray?.Dispose();
            tray = null;
        };
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (!Secondary) MainWindow.HostReady = null;
        wait?.Unregister(null);
        tray?.Dispose();
        signal.Dispose();
        lease?.Dispose();
    }
}

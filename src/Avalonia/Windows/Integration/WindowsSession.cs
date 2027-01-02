// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using PCLCS;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using PCLLF.Modern;

namespace PCLLF.Host.Windows;

[SupportedOSPlatform("windows")]
internal sealed class WindowsSession : IDisposable
{
    internal DesktopSession Session { get; }
    private TrayIcon? tray;
    private bool disposed;

    internal bool Secondary => Session.Secondary;

    internal WindowsSession(string profile, bool waitForExit)
        : this(profile, waitForExit ? ["--wait"] : []) { }

    private WindowsSession(string profile, string[] args)
    {
        Session = new DesktopSession(profile, args);
        if (!Secondary || Session.Forwarded) return;
        // A preview installed before the pipe protocol can still restore its window.
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile)).ToUpperInvariant();
        string id = "PCLLF.Modern." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)));
        if (EventWaitHandle.TryOpenExisting(id + ".activate",
            new NamedWaitHandleOptions { CurrentSessionOnly = true, CurrentUserOnly = true }, out var signal))
        {
            using (signal) signal.Set();
        }
    }

    internal static WindowsSession? Enter(string[] args) =>
        args is [MediaVideoWorker.Command] ? null : new WindowsSession(DesktopPaths.Config, args);

    internal void Attach(MainWindow owner, Workbench vm)
    {
        if (vm.Services.Notifications is WindowsNotifications notifications)
        {
            notifications.Window = () => owner.TryGetPlatformHandle()?.Handle ?? 0;
            owner.Closed += (_, _) => notifications.Window = null;
        }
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
        owner.Closed += (_, _) =>
        {
            tray?.Dispose();
            tray = null;
        };
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        tray?.Dispose();
        Session.Dispose();
    }
}

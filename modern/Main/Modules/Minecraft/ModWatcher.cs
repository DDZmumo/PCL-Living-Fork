// LF desktop presentation adapter, original repository LICENCE.
using System;

namespace PCL;

public static partial class ModWatcher {
    private const PCLCS.Applications.ShellKind Kind = PCLCS.Applications.ShellKind.Modern;
    private static void BindActivity(DesktopWatcherHost host) {
        host.UpdateRecentWorldVisibility = FormMain.RefreshRecentWorldVisibility;
        host.RefreshRecentWorlds = FormMain.RefreshRecentWorlds;
        host.RefreshShutdownButton = new Action(() => PCL.ModMain.FrmMain.RefreshShutdownButton());
    }
}

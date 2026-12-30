// LF desktop presentation adapter, original repository LICENCE.
using System;

namespace PCL;

public static partial class ModWatcher {
    private const PCLCS.Applications.ShellKind Kind = PCLCS.Applications.ShellKind.Classic;
    private static void BindActivity(DesktopWatcherHost host) {
        host.UpdateRecentWorldVisibility = new Action(() => PCL.ModMain.FrmLaunchRight?.UpdateRecentWorldVisibility());
        host.RefreshRecentWorlds = new Action(() => PCL.ModMain.FrmLaunchRight?.RefreshRecentWorlds());
        host.RefreshShutdownButton = new Action(() => PCL.ModMain.FrmMain.BtnExtraShutdown.ShowRefresh());
    }
}

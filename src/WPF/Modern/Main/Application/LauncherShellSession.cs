// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.Windows;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Wpf.Shared;

namespace PCL;

/// <summary>Compatibility entry points for the workbench. Composition, switching and exit belong to the executable.</summary>
internal static partial class LauncherShellSession {
    internal static WpfShellHost? Host { get; set; }
    internal static bool CanSwitch => Host?.CanSwitch == true;
    internal static void RequestSwitch(int style) {
        if (style is 0 or 1) Host?.RequestSwitch((ShellKind)style);
    }

    internal static void OfferSwitchPreparation(bool classicMode) {
        if (Host is not { CanSwitch: true } host || host.Session.IsSwitching ||
            Application.Current?.MainWindow is not { IsVisible: true, WindowState: not WindowState.Minimized } window ||
            window.Dispatcher.HasShutdownStarted || LauncherActivity.For(window).Sleeping ||
            Environment.ProcessorCount < 4 || ModWatcher.HasRunningMinecraft) return;
        _ = host.PrepareAsync(classicMode ? ShellKind.Classic : ShellKind.Modern);
    }
}

// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace PCLLF.Modern;

public sealed partial class MainWindow
{
    private const double FoldedRail = 64, RailTravel = 104;
    private double railAllowance, railProgress;
    private static readonly bool CanPlaceWindow = !OperatingSystem.IsLinux() ||
        !Environment.GetCommandLineArgs().Contains("--wayland");

    private void SetRailWidth(double progress)
    {
        railProgress = progress;
        double width = Math.Clamp(FoldedRail + RailTravel * progress, 60, FoldedRail + RailTravel);
        Rail.Width = Math.Round(width * RenderScaling) / RenderScaling;
    }

    // The native window grows once per reveal. Its auto column holds the right-aligned
    // rail against the body while the spring changes only the painted rail's width.
    // Keep the allowance through a reversal, and across minimize / maximize until the
    // normal window is restored. Other window states have their own native bounds.
    private double NormalRailAllowance => WindowState == WindowState.Normal ? railAllowance : 0;
    internal double WorkspaceViewportWidth =>
        ClientSize.Width - Math.Max(NormalRailAllowance, Rail.Width - FoldedRail);

    private void ReserveRail()
    {
        if (!IsVisible || WindowState != WindowState.Normal || railAllowance > 0) return;
        // Native Wayland does not let clients place top-level windows. The auto column
        // still expands inside the existing window there and at the monitor's left edge.
        if (!CanPlaceWindow) return;
        var display = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (display == null || display.WorkingArea.Width <= 0) return;
        var origin = Position;
        double dpi = RenderScaling;
        int extra = Math.Min((int)Math.Round(RailTravel * dpi), origin.X - display.WorkingArea.X);
        if (extra <= 0) return;
        railAllowance = extra / dpi;
        WindowBody.ColumnDefinitions[0].MinWidth = FoldedRail + railAllowance;
        double current = ClientSize.Width;
        Position = new PixelPoint(origin.X - extra, origin.Y);
        Width = current + railAllowance;
    }

    private void ReleaseRail()
    {
        WindowBody.ColumnDefinitions[0].MinWidth = 0;
        if (railAllowance <= 0 || !IsVisible || WindowState != WindowState.Normal) return;
        // Use the current right edge and DPI: the window may have been moved or resized
        // while expanded. Only return pixels that are still above the ordinary minimum.
        var origin = Position;
        double dpi = RenderScaling;
        double current = ClientSize.Width;
        int returned = Math.Min((int)Math.Round(railAllowance * dpi),
            (int)Math.Round(current * dpi) - (int)Math.Ceiling(MinWidth * dpi));
        railAllowance = 0;
        if (returned <= 0) return;
        Width = current - returned / dpi;
        Position = new PixelPoint(origin.X + returned, origin.Y);
    }

    private void ConfigureRailPlacement(Workbench vm, Motion rail)
    {
        void Toggle(bool immediate)
        {
            if (vm.Expanded) ReserveRail();
            rail.To(vm.Expanded ? 1 : 0, immediate);
        }
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.Expanded)) Toggle(!vm.Data.Motion);
        };
        Opened += (_, _) => Toggle(true);
        PropertyChanged += (_, e) =>
        {
            if (e.Property != WindowStateProperty) return;
            // Native restore bounds arrive after the state notification.
            Dispatcher.UIThread.Post(() =>
            {
                if (displayClosed || !IsVisible || WindowState == WindowState.Minimized) return;
                FitWorkingArea();
                if (WindowState == WindowState.Normal && vm.Expanded) ReserveRail();
                WindowBody.ColumnDefinitions[0].MinWidth = FoldedRail + NormalRailAllowance;
                rail.To(vm.Expanded ? 1 : 0, true);
            }, DispatcherPriority.Loaded);
        };
    }
}

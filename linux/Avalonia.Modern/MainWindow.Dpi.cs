// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace PCLLF.Modern;

public sealed partial class MainWindow
{
    private Size preferredMinimum;
    private (PixelRect Work, double Scale, WindowState State)? lastMonitor;
    private bool changingBounds, workAreaQueued, displayClosed;
    private event Action? DisplayLayoutChanged;

    // Use physical coordinates throughout, including monitors left of or above the primary.
    // The window system has already scaled the native rectangle for the destination DPI.
    // Only the old rail inset is in DIP. Remove that inset before fitting the body, then
    // reserve the available space to its left. A second pass must give the same rectangle.
    internal static (Size Minimum, PixelRect Bounds, int RailPixels) FitWorkArea(
        PixelRect work, PixelRect window, double dpi, Size preferred, double oldRail, bool expand)
    {
        var minimum = new Size(Math.Min(preferred.Width, Math.Floor(work.Width / dpi)),
            Math.Min(preferred.Height, Math.Floor(work.Height / dpi)));
        int minWidth = Math.Min(work.Width, (int)Math.Ceiling(minimum.Width * dpi));
        int minHeight = Math.Min(work.Height, (int)Math.Ceiling(minimum.Height * dpi));
        int previous = Math.Clamp((int)Math.Round(oldRail * dpi), 0, Math.Max(0, window.Width - minWidth));
        int width = Math.Clamp(window.Width - previous, minWidth, work.Width);
        int height = Math.Clamp(window.Height, minHeight, work.Height);
        int left = Math.Clamp(window.X + previous, work.X, work.Right - width);
        int top = Math.Clamp(window.Y, work.Y, work.Bottom - height);
        int extra = expand ? Math.Min((int)Math.Round(RailTravel * dpi), left - work.X) : 0;
        return (minimum, new PixelRect(left - extra, top, width + extra, height), extra);
    }

    private void ConfigureDisplays()
    {
        preferredMinimum = new Size(MinWidth, MinHeight);
        var screens = Screens;
        void Changed(object? sender, EventArgs e) => QueueWorkAreaCheck();
        screens.Changed += Changed;
        PositionChanged += Changed;
        ScalingChanged += Changed;
        Resized += (_, e) =>
        {
            if (e.Reason == WindowResizeReason.DpiChange) QueueWorkAreaCheck();
        };
        Closed += (_, _) =>
        {
            displayClosed = true;
            screens.Changed -= Changed;
        };
    }

    // Like GlassShellIntegration, coalesce the platform's position, bounds and DPI
    // notifications. Do not pull the window away from a live move or resize gesture.
    private void QueueWorkAreaCheck()
    {
        if (workAreaQueued || changingBounds || displayClosed || !IsVisible || WindowState == WindowState.Minimized) return;
        workAreaQueued = true;
        Dispatcher.Post(() =>
        {
            workAreaQueued = false;
            FitWorkingArea();
        }, DispatcherPriority.Loaded);
    }

    private void FitWorkingArea()
    {
        if (changingBounds || displayClosed || !IsVisible || WindowState == WindowState.Minimized) return;
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        double dpi = RenderScaling;
        if (screen == null || dpi <= 0 || !double.IsFinite(dpi)) return;
        var work = screen.WorkingArea;
        // Ordinary moves within the same work area belong to the user, even when the
        // window straddles a display boundary. Fit only on an actual monitor change.
        if (work.Width <= 0 || work.Height <= 0 || lastMonitor == (work, dpi, WindowState)) return;
        if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
        lastMonitor = (work, dpi, WindowState);
        var current = new PixelRect(Position, new PixelSize((int)Math.Round(ClientSize.Width * dpi),
            (int)Math.Round(ClientSize.Height * dpi)));
        // During a closing spring the column must stay reserved. A fold completed while
        // hidden or maximized, however, returns that space on this first normal layout.
        bool expanded = DataContext is Workbench { Expanded: true } || (railAllowance > 0 && railProgress != 0);
        var fit = FitWorkArea(work, current, dpi, preferredMinimum, railAllowance, CanPlaceWindow && expanded);
        MinWidth = fit.Minimum.Width;
        MinHeight = fit.Minimum.Height;
        if (WindowState == WindowState.Normal)
        {
            railAllowance = fit.RailPixels / dpi;
            if (current.Width != fit.Bounds.Width) Width = fit.Bounds.Width / dpi;
            if (current.Height != fit.Bounds.Height) Height = fit.Bounds.Height / dpi;
            if (CanPlaceWindow && current.Position != fit.Bounds.Position) Position = fit.Bounds.Position;
        }
        WindowBody.ColumnDefinitions[0].MinWidth = FoldedRail + NormalRailAllowance;
        SetRailWidth(railProgress);
        DisplayLayoutChanged?.Invoke();
    }
}

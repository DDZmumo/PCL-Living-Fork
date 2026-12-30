// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using PCLCS.Applications;
using Screen = System.Windows.Forms.Screen;

namespace PCLLF.Wpf.Shared;

/// <summary>Each window resolves its own navigation controls and page name scopes.</summary>
public interface IShellFocusTarget {
    UIElement? FindFocusTarget(string name);
}

/// <summary>Shell bounds are in WPF units, excluding any transparent space reserved for a rail.</summary>
public static class ShellWindowPlacement {
    public static Rect CaptureBounds(Window window, double leftInset = 0) {
        var frame = window.WindowState == WindowState.Normal ? Rect.Empty : window.RestoreBounds;
        if (frame.IsEmpty || frame.Width <= 0 || frame.Height <= 0)
            frame = new Rect(window.Left, window.Top, window.ActualWidth, window.ActualHeight);
        var inset = Math.Clamp(leftInset, 0, Math.Max(0, frame.Width - 1));
        return new Rect(frame.Left + inset, frame.Top, frame.Width - inset, frame.Height);
    }

    // A disconnected display or a changed work area must not leave the title bar offscreen.
    // Keep the UI's own minimum size, including when the display is smaller than that minimum.
    public static Rect FitToWorkArea(Rect frame, Rect work, Size minimum) {
        double width = Math.Max(minimum.Width, Math.Min(frame.Width, work.Width));
        double height = Math.Max(minimum.Height, Math.Min(frame.Height, work.Height));
        double left = Math.Clamp(frame.Left, work.Left, Math.Max(work.Left, work.Right - width));
        double top = Math.Clamp(frame.Top, work.Top, Math.Max(work.Top, work.Bottom - height));
        return new Rect(left, top, width, height);
    }

    public static void Position(Window source, Window window, ShellSnapshot state) {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.ShowActivated = false;
        if (double.IsFinite(state.Width) && state.Width > 0) window.Width = Math.Max(window.MinWidth, state.Width);
        if (double.IsFinite(state.Height) && state.Height > 0) window.Height = Math.Max(window.MinHeight, state.Height);
        if (!double.IsFinite(state.Left) || !double.IsFinite(state.Top)) return;
        window.Left = state.Left;
        window.Top = state.Top;
        if (string.IsNullOrEmpty(state.MonitorId) || !double.IsFinite(window.Width) || !double.IsFinite(window.Height)) return;

        var sourceHandle = new WindowInteropHelper(source).Handle;
        var display = Screen.AllScreens.FirstOrDefault(screen =>
            string.Equals(screen.DeviceName, state.MonitorId, StringComparison.OrdinalIgnoreCase)) ?? Screen.FromHandle(sourceHandle);
        var area = display.WorkingArea;
        if (area.Width <= 0 || area.Height <= 0) return;
        var dpi = VisualTreeHelper.GetDpi(source);
        var work = new Rect(area.X / dpi.DpiScaleX, area.Y / dpi.DpiScaleY, area.Width / dpi.DpiScaleX, area.Height / dpi.DpiScaleY);
        var frame = FitToWorkArea(new Rect(state.Left, state.Top, window.Width, window.Height),
            work, new Size(window.MinWidth, window.MinHeight));
        window.Width = frame.Width;
        window.Height = frame.Height;
        window.Left = frame.Left;
        window.Top = frame.Top;

        // WPF initially converts Left and Top with the new HWND's DPI. On mixed-DPI desktops
        // that can create it on another display. Reposition the still-hidden HWND in physical
        // coordinates before Loaded measures the rail and before the host applies maximization.
        window.SourceInitialized += OnSourceInitialized;
        void OnSourceInitialized(object? sender, EventArgs args) {
            window.SourceInitialized -= OnSourceInitialized;
            var handle = new WindowInteropHelper(window).Handle;
            if (Screen.FromHandle(handle).DeviceName == display.DeviceName) return;
            const uint noActivateOrZOrder = 0x0010 | 0x0004;
            if (!SetWindowPos(handle, 0, (int)Math.Round(frame.X * dpi.DpiScaleX), (int)Math.Round(frame.Y * dpi.DpiScaleY),
                (int)Math.Round(frame.Width * dpi.DpiScaleX), (int)Math.Round(frame.Height * dpi.DpiScaleY), noActivateOrZOrder))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(nint handle, nint after, int x, int y, int width, int height, uint flags);

    internal static void RestoreFocus(Window window, string? name, UIElement? original = null) {
        bool Available(UIElement? element) => element is { Focusable: true, IsVisible: true, IsEnabled: true, IsHitTestVisible: true }
            && element != window && Window.GetWindow(element) == window;
        var candidate = original;
        if (!Available(candidate) && !string.IsNullOrEmpty(name))
            candidate = (window as IShellFocusTarget)?.FindFocusTarget(name) ?? window.FindName(name) as UIElement;
        if (Available(candidate)) Keyboard.Focus(candidate);
        if (!Available(Keyboard.FocusedElement as UIElement))
            window.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }
}

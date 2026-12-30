// SPDX-License-Identifier: MPL-2.0
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PCL;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Shared;
using PCLCS.Applications;
using Screen = System.Windows.Forms.Screen;

namespace PCLLF.Native.Facade.Tests;

// Local, opt-in multi-monitor fixture. All test windows are non-activating, fully transparent,
// hit-test disabled and owned by this isolated process. Never read desktop pixels.
internal static class DisplayHandoffChecks {
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint value);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")] private static extern bool EnableWindow(nint window, bool enabled);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint handle, nint after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] private static extern nint GetWindowLongPtrW(nint handle, int index);
    [DllImport("user32.dll")] private static extern nint SetWindowLongPtrW(nint handle, int index, nint value);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint dc, nint clip,
        MonitorCallback enumerate, nint data);
    private delegate bool MonitorCallback(nint monitor, nint dc, nint rect, nint data);
    internal static bool Enabled => Environment.GetEnvironmentVariable("PCLLF_RENDER_DISPLAYS") == "1";
    internal static void Configure() {
        if (Enabled && SetThreadDpiAwarenessContext(-4) == 0)
            throw new InvalidOperationException("Unable to select per-monitor awareness in the isolated child.");
    }
    private static void Prepare(Window window) {
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.WindowStyle = WindowStyle.None;
        window.ResizeMode = ResizeMode.NoResize;
        window.AllowsTransparency = true;
        window.Opacity = 0;
        window.IsHitTestVisible = false;
        window.Focusable = false;
        window.IsEnabled = false;
        window.Left = window.Top = -30000;
        window.SourceInitialized += (_, _) => {
            var handle = new WindowInteropHelper(window).Handle;
            const int style = -20;
            SetWindowLongPtrW(handle, style, GetWindowLongPtrW(handle, style) | 0x08000020);
            EnableWindow(handle, false);
        };
    }
    private static void Move(Window window, Point position) {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle != 0) SetWindowLongPtrW(handle, -20, GetWindowLongPtrW(handle, -20) | 0x08000020);
        EnableWindow(handle, false);
        Native.Check(handle != 0 && !IsWindowVisible(handle) && window.Opacity == 0 && !IsWindowEnabled(handle) && GetForegroundWindow() != handle &&
            !window.IsKeyboardFocusWithin && !window.IsHitTestVisible &&
            (GetWindowLongPtrW(handle, -20) & 0x08000020) == 0x08000020, $"Probe window is not isolated: {window.GetType().Name}, opacity {window.Opacity}, active {window.IsActive}, input {window.IsHitTestVisible}, style {GetWindowLongPtrW(handle, -20):X}.");
        Native.Check(SetWindowPos(handle, 0, (int)position.X, (int)position.Y, 0, 0, 0x215), "Move failed.");
        VisualAssetChecks.Drain();
        window.UpdateLayout();
        VisualAssetChecks.Observe(85);
        // WPF can report the hidden window as its dispatcher's active window while
        // Windows still reports disabled, hidden, no focus and no foreground activation.
        Native.Check(!IsWindowVisible(handle) && !IsWindowEnabled(handle) && GetForegroundWindow() != handle && !window.IsKeyboardFocusWithin,
            $"Unexpected probe state: visible={IsWindowVisible(handle)} active={window.IsActive} foreground={GetForegroundWindow()==handle} enabled={IsWindowEnabled(handle)}");
        var actual = VisualTreeHelper.GetDpi(window);
        Native.Check(Math.Abs(actual.PixelsPerInchX - GetDpiForWindow(handle)) <= .01, "WPF retained the previous monitor DPI.");
    }

    private static void CheckReplacement(Window source, Point origin, bool missingDisplay) {
        var handle = new WindowInteropHelper(source).Handle;
        var monitor = Screen.FromHandle(handle);
        var dpi = VisualTreeHelper.GetDpi(source);
        var snapshot = new ShellSnapshot {
            MonitorId = missingDisplay ? "disconnected" : monitor.DeviceName,
            Left = origin.X / dpi.DpiScaleX, Top = origin.Y / dpi.DpiScaleY, Width = 400, Height = 240
        };
        var next = new Window { Content = new Border() };
        Prepare(next);
        try {
            ShellWindowPlacement.Position(source, next, snapshot);
            next.Show();
            VisualAssetChecks.Drain();
            next.UpdateLayout();
            var target = new WindowInteropHelper(next).Handle;
            Native.Check(Screen.FromHandle(target).DeviceName == monitor.DeviceName &&
                GetDpiForWindow(handle) == GetDpiForWindow(target) && !next.ShowActivated &&
                Math.Abs(next.ActualWidth - snapshot.Width) < 1.1 && Math.Abs(next.ActualHeight - snapshot.Height) < 1.1,
                "replacement selected a different monitor or treated logical sizes as pixels");
        } finally {
            next.Close();
            VisualAssetChecks.Drain();
        }
    }

    internal static void Run(FormMain launcher) {
        List<Point> displays = [];
        EnumDisplayMonitors(0, 0, (_, _, bounds, _) => {
            var rectangle = new int[4];
            Marshal.Copy(bounds, rectangle, 0, 4);
            if (rectangle[2] - rectangle[0] >= 1000 && rectangle[3] - rectangle[1] >= 700)
                displays.Add(new Point(rectangle[0] + 100, rectangle[1] + 100));
            return true;
        }, 0);
        if (displays.Count < 2) throw new InvalidOperationException("This replay needs two active Windows display regions.");
        var display = new HashSet<uint>();
        var pixels = new byte[640 * 400 * 4];
        for (int i = 0; i < pixels.Length; i += 4) { pixels[i + 3] = 255; pixels[i + ((i/4)%640<320 ? 0 : 2)] = 255; }
        var source = BitmapSource.Create(640, 400, 96, 96, PixelFormats.Pbgra32, null, pixels, 2560);
        source.Freeze();
        var background = new Image { Source = source, Stretch = Stretch.Fill };
        var surface = new GlassSurface { Width = 280, Height = 168, WallpaperHost = background, WallpaperSource = source,
            Background = Brushes.Transparent, BlurRadius = 24 };
        var body = new Grid { Children = { background, surface } };
        var still = new Image { Stretch = Stretch.Fill };
        var scrim = new Border();
        var dialog = new Border { Width = 200, Height = 160 };
        var content = new Grid { Children = { body, still, scrim, dialog } };
        var host = new Window { Width = 640, Height = 400, Content = content };
        var popup = new Grid { Children = { new GlassSurface { Background = Brushes.Transparent, BlurRadius = 24 } } };
        var floating = new Window { Width = 144, Height = 80, Content = popup };
        var log = new MinecraftLaunchLogWindow(launcher, "DPI fixture");
        Prepare(host);
        Prepare(floating);
        Prepare(log);
        WallpaperPopupContext.SetEnable(popup, true);
        GlassMaterial.SetWallpaperHost(floating, background);
        GlassMaterial.SetWallpaperSource(floating, source);
        using var effects = new GlassModalEffects(host, body, body, scrim, dialog, null, still) { UseWorkspaceMaterial = true };
        using var report = new GlassMessageDialog(new ModMain.MyMsgBoxConverter {
            Title = "Minecraft 出现错误", Text = "local dpi check", Button1 = "确定"
        }, () => {}, _ => {});
        int captures = 0;
        effects.MeasureStage = (stage, _) => { if (stage == "capture") captures++; };
        try {
            host.Show();
            floating.Show();
            log.Show();
            VisualAssetChecks.Drain();
            host.Hide();
            floating.Hide();
            log.Hide();
            VisualAssetChecks.Drain();
            Move(host, displays[0]);
            Move(floating, displays[0] + new Vector(180, 140));
            Move(log, displays[1]);
            effects.SetMessage(report);
            VisualAssetChecks.Pump(() => still.Source is BitmapSource, "first mixed-DPI capture");
            int previous = 0;
            for (int i = 0; i < 6; i++) {
                var where = displays[i % 2];
                Move(host, where);
                if (i < 2) CheckReplacement(host, where, missingDisplay: i == 1);
                Move(floating, where + new Vector(200, 160));
                Move(log, displays[(i+1)%2]);
                var dpi = (int)GetDpiForWindow(new WindowInteropHelper(host).Handle);
                display.Add((uint)dpi);
                if (previous != 0 && previous != dpi) Native.Check(captures > i, "Report was not invalidated across DPI.");
                previous = dpi;
                var snap = (BitmapSource)still.Source;
                Native.Check(Math.Abs(snap.PixelWidth - body.ActualWidth * dpi / 192) <= 1 &&
                    Math.Abs(snap.Width - body.ActualWidth) < .01, "Wrong logical crop or physical report width.");
                AssertAligned(background, popup);
                Move(host, where + new Vector(19, 8));
                AssertAligned(background, popup);
                var frameHost = VisualTreeHelper.GetChild(VisualTreeHelper.GetChild(surface, 0), 0);
                Native.Check(Native.Get(frameHost, "Frame") != null, "No post-move material.");
                Console.WriteLine($"DISPLAY pass={i+1} dpi={dpi} logDpi={GetDpiForWindow(new WindowInteropHelper(log).Handle)} snapshot={snap.PixelWidth}x{snap.PixelHeight} captures={captures}");
            }
            Native.Check(display.Count >= 2, "No DPI transition observed.");
            effects.SetMessage(null);
            VisualAssetChecks.Pump(() => still.Source == null && body.Opacity == 1, "DPI report release");
            Native.Check(log.IsLoaded && !log.IsKeyboardFocusWithin, "Independent log was closed or activated.");
        } finally {
            effects.Dispose();
            WallpaperPopupContext.SetEnable(popup, false);
            floating.Close();
            log.Close();
            host.Close();
            VisualAssetChecks.Drain();
        }
        Console.WriteLine("PASS multi-monitor DPI, popup alignment within one pixel, report refresh and independent log shutdown.");
    }

    private static void AssertAligned(Image image, Grid popup) {
        var mirror = GlassMaterial.GetWallpaperHost(popup);
        Native.Check(mirror is Border && mirror.Dispatcher == image.Dispatcher && !ReferenceEquals(mirror, image),
            "A popup retained the original WPF element as its mirror.");
        var actual = mirror!.PointToScreen(new Point());
        var origin = image.PointToScreen(new Point());
        var actualEnd = mirror.PointToScreen(new Point(mirror.ActualWidth, mirror.ActualHeight));
        var end = image.PointToScreen(new Point(image.ActualWidth, image.ActualHeight));
        Native.Check((actual - origin).Length <= 1.01 && (actualEnd - end).Length <= 1.01,
            $"Popup drifted: {actual} / {origin}, {actualEnd} / {end}.");
    }
}

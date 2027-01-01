// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using Microsoft.Win32;
using PCLLF.Modern;
using PCLLF.Wpf.Glass;

namespace PCLLF.Host.Windows;

// Transparent parts of the modern shell are separate islands. A whole-window
// backdrop would also frost the gaps, clip the corners and change hit testing.
internal sealed class WindowsGlass : IDisposable
{
    private readonly MainWindow window;
    private readonly nint owner;
    [System.Runtime.InteropServices.DllImport("psapi.dll", ExactSpelling = true)]
    private static extern int EmptyWorkingSet(nint process);

    // Same one-shot action as the WPF host, limited to the launcher itself.
    internal static void TrimLauncher() => _ = EmptyWorkingSet(-1);

    [System.Runtime.InteropServices.DllImport("user32.dll", ExactSpelling = true)]
    private static extern int ShowWindow(nint hwnd, int command);

    // The managed property can already be Normal when Win32 has just finished
    // minimizing the HWND. A second property assignment would then be a no-op.
    // Only an explicit game return/close veto requests this, never a glass refresh.
    internal static void RestoreOwner(Window window)
    {
        if (!window.IsVisible || window.TryGetPlatformHandle() is not { Handle: not 0 } handle) return;
        if (GlassCompositionHost.IsIconic(handle.Handle)) _ = ShowWindow(handle.Handle, 9); // SW_RESTORE
        if (window is MainWindow { DesktopGlass: WindowsGlass glass }) glass.QueueSync();
    }

    private readonly WallpaperScene scene;
    private readonly GlassBackdropRecovery recovery;
    private readonly GlassBackdropSystemState system;
    private readonly GlassWindowRegion[] regions = new GlassWindowRegion[3];
    private GlassCompositionHost? composition;
    private GlassWin10AccentHost? accent;
    private nint monitor;
    private bool paused, disposed, busy, queued;
    private int visibilityGeneration;
    private double lastScaling;
    internal nint Handle => composition?.Handle ?? accent?.Handle ?? 0;
    internal bool Shown => Handle != 0 && GlassCompositionHost.IsWindowVisible(Handle);
    internal bool OwnerMinimized => GlassCompositionHost.IsIconic(owner);
    internal IReadOnlyList<GlassWindowRegion> Regions => regions;
    internal string Status { get; private set; } = "pending";

    internal static WindowsGlass? Attach(MainWindow window)
    {
        if (!OperatingSystem.IsWindows() || window.TryGetPlatformHandle() is not { Handle: not 0 } handle ||
            Wallpaper.Scene(window.DataContext as Workbench) is not { } wallpaper) return null;
        try { return new WindowsGlass(window, handle.Handle, wallpaper); }
        catch (Exception error) when (GlassBackdropRecovery.IsNativeFailure(error)) { return null; }
    }

    private WindowsGlass(MainWindow window, nint hwnd, WallpaperScene wallpaper)
    {
        this.window = window;
        owner = hwnd;
        scene = wallpaper;
        recovery = new(Dispatcher.UIThread, Apply);
        system = new(owner);
        monitor = GlassCompositionHost.MonitorFromWindow(owner, 2);
        paused = scene.Mode == 2;
        Win32Properties.AddWndProcHookCallback(window, WindowProc);
        window.LayoutUpdated += OnLayout;
        window.GlassTransformChanged += Sync;
        window.PropertyChanged += WindowChanged;
        scene.SettingsChanged += SettingsChanged;
        recovery.ApplyNow(GlassBackdropRefreshReason.WindowInitialized);
    }

    private void SettingsChanged()
    {
        if (paused == (scene.Mode == 2)) return;
        paused = scene.Mode == 2;
        recovery.ApplyNow(GlassBackdropRefreshReason.ExplicitRefresh);
    }

    private static bool TransparencyAllowed()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("EnableTransparency") is not 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { return false; }
    }

    private void Apply(GlassBackdropRefresh refresh)
    {
        if (disposed || busy) return;
        busy = true;
        try
        {
            if (refresh.Rebuild) Release();
            if (paused || system.EnergySaverEnabled || !TransparencyAllowed() ||
                Application.Current?.PlatformSettings?.GetColorValues().ContrastPreference == ColorContrastPreference.High)
            {
                Release();
                Status = "solid";
                window.SetGlassMode(DesktopGlassMode.Solid);
                return;
            }
            if (GlassCompositionHost.IsSupported)
            {
                composition ??= new(owner, QueueSync, () => recovery.Request(GlassBackdropRefreshReason.VirtualDesktop));
                Status = composition.EnsureEffectReady();
                if (!composition.HasBlurredEffectBrush)
                {
                    window.SetGlassMode(DesktopGlassMode.Wallpaper);
                    if (recovery.Retry(refresh)) Update(true);
                    else Release();
                    return;
                }
            }
            else if (GlassWin10AccentHost.IsSupported)
            {
                accent ??= new(owner, QueueSync);
                Status = "accent";
            }
            else { Release(); Status = "unsupported"; return; }
            Update(true);
            window.SetGlassMode(DesktopGlassMode.Native);
        }
        catch (Exception error) when (GlassBackdropRecovery.IsNativeFailure(error))
        {
            Release();
            Status = $"unavailable 0x{GlassBackdropRecovery.GetHResult(error):X8}";
            if (GlassBackdropRecovery.CanRetryFailure(error)) recovery.Retry(refresh);
        }
        finally { busy = false; }
    }

    private bool Visible() => !disposed && !paused && window.IsVisible && window.WindowState != WindowState.Minimized;
    private void Update(bool force)
    {
        var scale = window.RenderScaling;
        if ((Handle == 0 && accent == null) || !double.IsFinite(scale) || scale <= 0) return;
        bool changed = scale != lastScaling;
        for (int i = 0; i < regions.Length; i++)
        {
            var (bounds, radius, opacity) = window.GlassRegion(i);
            var next = new GlassWindowRegion(bounds, radius, opacity);
            if (regions[i] == next) continue;
            regions[i] = next;
            changed = true;
        }
        if (!changed && !force) return;
        lastScaling = scale;
        var device = Matrix.CreateScale(scale, scale);
        if (composition != null)
        {
            composition.SetRegions(regions, device);
            composition.SyncBounds(Visible, reserveLeftInset: true);
        }
        else accent?.SyncBounds(Visible, _ => regions, device, 1);
    }

    private void Sync() => SyncCore(true);
    private void OnLayout(object? sender, EventArgs args) => SyncCore(false);
    private void WindowChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (args.Property != Visual.IsVisibleProperty && args.Property != Window.WindowStateProperty) return;
        var generation = ++visibilityGeneration;
        Sync();
        // Native show/restore may finish after the managed state change. Recheck
        // even when the restored size is identical and no layout event follows.
        if (Visible())
        {
            QueueSync();
            recovery.Request(GlassBackdropRefreshReason.ExplicitRefresh);
            // DWM can finish hiding the companion HWND after both the managed
            // restore and its next layout pass. Reconcile once after the native
            // transition, still respecting a newer minimize and desktop cloaking.
            DispatcherTimer.RunOnce(() =>
            {
                if (generation != visibilityGeneration || !Visible() || OwnerMinimized || Shown ||
                    window.GlassMode != DesktopGlassMode.Native) return;
                Sync();
            }, TimeSpan.FromMilliseconds(480));
        }
    }
    private void SyncCore(bool force)
    {
        if (disposed || busy || composition == null && accent == null) return;
        busy = true;
        try { Update(force); }
        catch (Exception error) when (GlassBackdropRecovery.IsNativeFailure(error))
        {
            Release();
            Status = $"interrupted 0x{GlassBackdropRecovery.GetHResult(error):X8}";
            if (GlassBackdropRecovery.CanRetryFailure(error)) recovery.Request(GlassBackdropRefreshReason.CompositionFailure);
        }
        finally { busy = false; }
    }

    private void QueueSync()
    {
        if (queued || disposed) return;
        queued = true;
        Dispatcher.UIThread.Post(() => { queued = false; Sync(); }, DispatcherPriority.Loaded);
    }

    private nint WindowProc(nint hwnd, uint message, nint wParam, nint lParam, ref bool handled)
    {
        if (disposed || busy) return 0;
        var reason = system.ReadNotification((int)message, wParam, lParam);
        if (message == 0x0047)
        {
            var current = GlassCompositionHost.MonitorFromWindow(hwnd, 2);
            if (current != 0 && current != monitor) { monitor = current; reason |= GlassBackdropRefreshReason.Monitor; }
        }
        if (message is 0x031A or 0x001A) reason |= GlassBackdropRefreshReason.SystemPreferences;
        if ((reason & GlassBackdropRefreshReason.RebuildReasons) != 0) accent?.Suspend();
        if (reason != GlassBackdropRefreshReason.None) recovery.Request(reason);
        if (message is 0x0047 or 0x0018 or 0x0006 or 0x001C or 0x0005) Sync();
        if (message is 0x0047 or 0x02E0 or 0x0005) QueueSync();
        return 0;
    }

    private void Release()
    {
        window.SetGlassMode(DesktopGlassMode.Wallpaper);
        var old = composition;
        composition = null;
        old?.Dispose();
        var legacy = accent;
        accent = null;
        legacy?.Dispose();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        window.LayoutUpdated -= OnLayout;
        window.GlassTransformChanged -= Sync;
        window.PropertyChanged -= WindowChanged;
        scene.SettingsChanged -= SettingsChanged;
        Win32Properties.RemoveWndProcHookCallback(window, WindowProc);
        recovery.Dispose();
        system.Dispose();
        Release();
    }
}

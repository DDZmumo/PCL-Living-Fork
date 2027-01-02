// SPDX-License-Identifier: MPL-2.0
using System.Runtime.InteropServices;
using Avalonia.Threading;
using PCLLF.Modern;
using PCLLF.Wpf.Glass;

namespace PCLLF.Host.Windows;

internal sealed partial class WindowsGlass
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint window, int attribute, out uint value, int size);

    // DWMWA_CLOAKED can be true on a WS_VISIBLE, non-iconic window. In particular the
    // shell owns virtual-desktop cloaking. Never uncloak, move or activate the owner here.
    private static uint? Cloak(nint hwnd) => hwnd != 0 &&
        DwmGetWindowAttribute(hwnd, 14, out uint flags, sizeof(uint)) >= 0 ? flags : null;

    internal enum RecoveryAction { Hidden, WaitForOwner, Aligned, Reposition, Rebuild, UseWallpaper }

    internal readonly record struct Visibility(bool Visible, bool Iconic, uint? OwnerCloak,
        bool CompanionVisible, uint? CompanionCloak)
    {
        internal RecoveryAction Decide(int attempt)
        {
            if (!Visible || Iconic) return RecoveryAction.Hidden;
            if (OwnerCloak != 0) return RecoveryAction.WaitForOwner;
            if (CompanionVisible && CompanionCloak == 0) return RecoveryAction.Aligned;
            return attempt switch
            {
                0 => RecoveryAction.Reposition,
                1 => RecoveryAction.Rebuild,
                _ => RecoveryAction.UseWallpaper
            };
        }
    }

    internal Visibility Snapshot => new(Visible() && GlassCompositionHost.IsWindowVisible(owner), OwnerMinimized,
        Cloak(owner), Handle != 0 && GlassCompositionHost.IsWindowVisible(Handle), Cloak(Handle));

    private IDisposable? pendingVisibility;
    private void CancelVisibilityCheck()
    {
        visibilityGeneration++;
        pendingVisibility?.Dispose();
        pendingVisibility = null;
    }

    private void CheckAfterTransition()
    {
        CancelVisibilityCheck();
        if (!Visible()) return;
        var generation = visibilityGeneration;
        void Schedule(int attempt)
        {
            if (generation != visibilityGeneration || !Visible()) return;
            pendingVisibility = DispatcherTimer.RunOnce(() =>
            {
                if (generation != visibilityGeneration || !Visible()) return;
                pendingVisibility = null;
                if (window.GlassMode != DesktopGlassMode.Native) return;
                var state = Snapshot;
                switch (state.Decide(attempt))
                {
                    case RecoveryAction.Hidden:
                    case RecoveryAction.WaitForOwner:
                        // Let both native implementations hide their companions. The DWM
                        // uncloak hook still owns later resynchronization on a desktop switch.
                        Sync();
                        break;
                    case RecoveryAction.Reposition:
                        Sync();
                        break;
                    case RecoveryAction.Rebuild:
                        recovery.ApplyNow(GlassBackdropRefreshReason.VirtualDesktop);
                        break;
                    case RecoveryAction.UseWallpaper:
                        Release();
                        Status = $"wallpaper after restore · {state}";
                        return;
                    case RecoveryAction.Aligned:
                        return;
                }
                if (attempt < 2) Schedule(attempt + 1);
            }, TimeSpan.FromMilliseconds(attempt switch { 0 => 480, 1 => 360, _ => 600 }));
        }
        Schedule(0);
    }
}

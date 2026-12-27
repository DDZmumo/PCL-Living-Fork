// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using PCLLF.Wpf.Motion;

namespace PCLLF.Wpf.Glass;

public partial class GlassLauncherView
{
    readonly MatrixTransform _photoDrift = new(), _panelDrift = new(), _headingDrift = new(), _listDrift = new(),
        _switcherDrift = new(), _captionDrift = new(), _artDrift = new(), _iconDrift = new();

    void InitializeNeuroParallax()
    {
        // Keep the sidebar flip / width springs and both animated page slots intact.
        // GlassSurface watches these ancestor transforms to update its wallpaper sample.
        ((TransformGroup)SecondarySurface.RenderTransform).Children.Add(_panelDrift);
        PageHeading.RenderTransform = _headingDrift;
        PageScene.RenderTransform = _listDrift;
        Resources["NeuroPhotoDrift"] = _photoDrift;
        _sidebarPhoto.RenderTransform = _photoDrift;
        // The toggle moves upward inside the laid-out rail while the account
        // card opens. Follow it without moving the slot's upper clipping edge.
        _railPhoto.RenderTransform = new TransformGroup { Children = { _photoDrift, RailToggleShift } };
        _instanceArt.RenderTransform = _artDrift;
        InstanceImage.RenderTransform = _iconDrift;
        // The HWND hit regions, drag gaps, body notch and frosted slice must stay put.
        ThemeToggleGlyph.RenderTransform = _captionDrift;
        ((UIElement)MinimizeButton.Content).RenderTransform = _captionDrift;
        ((UIElement)CloseButton.Content).RenderTransform = _captionDrift;
    }

    internal void PresentNeuroParallax(double x, double y, double smooth, bool busy)
    {
        if (!IsLoaded || !IsVisible || _disposed) return;
        if (_state.ReduceMotion || !MotionPreferences.AllowsAnimation || SystemParameters.HighContrast) {
            ResetNeuroParallax();
            return;
        }
        if (busy || !IsEnabled || !IsHitTestVisible || IsSplashing || IsClosing || HoldsBackdrop ||
            _workspaceOpen || IsTransitioning || _keyboardInteraction || IsMouseCaptureWithin ||
            Mouse.LeftButton == MouseButtonState.Pressed || Mouse.RightButton == MouseButtonState.Pressed) return;

        if (!SecondarySurface.IsMouseOver && !_expanded && !_expansionMotion.IsRunning) {
            Shift(_panelDrift, 3.4);
        }
        // Inert decorations may still respond while controls hold their
        // position. Neither a photo nor the foreground icon is a hit target.
        Shift(_artDrift, -1.8);
        Shift(_iconDrift, 2.4);
        Shift(_photoDrift, 3.6);
        if (!WindowControlsSurface.IsMouseOver) Shift(_captionDrift, 1.8);
        if (_state.IsHome) {
            Shift(_listDrift, 0);
            if (PageContentHost.Content is PCL.GlassHomePage home) {
                var bar = home.ModeSwitcherBar;
                if (!ReferenceEquals(bar.RenderTransform, _switcherDrift)) bar.RenderTransform = _switcherDrift;
                if (!bar.IsMouseOver) Shift(_switcherDrift, 3.8);
            }
        } else {
            if (!PageHeading.IsMouseOver) Shift(_headingDrift, 3);
            if (!PageScene.IsMouseOver) Shift(_listDrift, 1.8);
        }

        void Shift(MatrixTransform transform, double depth)
        {
            var m = transform.Matrix;
            // Ease back to the camera after a hover. Write both axes at once and
            // stop invalidating the live backdrop once motion is subpixel.
            double dx = -x * depth - m.OffsetX, dy = -y * depth * .75 - m.OffsetY;
            if (Math.Abs(dx) < .02 && Math.Abs(dy) < .02) return;
            m.OffsetX += dx * smooth;
            m.OffsetY += dy * smooth;
            transform.Matrix = m;
        }
    }

    internal void ResetNeuroParallax()
    {
        _photoDrift.Matrix = _panelDrift.Matrix = _headingDrift.Matrix = _listDrift.Matrix = _switcherDrift.Matrix =
            _captionDrift.Matrix = _artDrift.Matrix = _iconDrift.Matrix = Matrix.Identity;
    }
}

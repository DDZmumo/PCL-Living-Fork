// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using PCLLF.Wpf.Motion;
using WindowMotion = PCL.WindowMotion;

namespace PCLLF.Wpf.Glass;

public partial class GlassLauncherView
{
    // Closing: the window buttons fade away, the body folds leftwards into the rail and vanishes, then the rail fades
    // out; the window closes once everything has gone. Each stage starts while the previous one is finishing.
    private bool _farewellActive;
    private DispatcherOperation _farewellDraw;
    private SpringMotion _byeControls, _byeBody, _byeRail;
    private Action _farewellDone;
    private IReadOnlyList<GlassWindowRegion> _farewellSurfaces = Array.Empty<GlassWindowRegion>();
    private IReadOnlyList<GlassWindowRegion> _farewellBackdrop = Array.Empty<GlassWindowRegion>();
    public bool IsClosing => _farewellActive;
    /// <summary>Raised each closing frame with how far the overlays above the interface should have faded (0..1).</summary>
    public event Action<double> FarewellOverlayFade;

    /// <summary>Plays the closing animation and then runs <paramref name="done"/>; false when it cannot play.</summary>
    public bool BeginFarewell(Action done)
    {
        if (_farewellActive) return true;
        if (_disposed || _splashActive || _splashRequested || !MotionPreferences.AllowsAnimation || !IsLoaded || BodyFrame.ActualWidth <= 0) return false;
        SettleRailForWindowMotion();
        _farewellSurfaces = GetSurfaceRegions();
        _farewellBackdrop = GetDesktopBackdropRegions();
        _farewellActive = true;
        _farewellDone = done;
        WindowMotion.Mark("close-start");
        _closeDeadline.Arm(Dispatcher, 3, () => CompleteFarewell(timedOut: true),
            () => FinishFarewell(snap: true, timedOut: false));
        FarewellOverlayFade?.Invoke(0);
        IsHitTestVisible = false;
        _byeControls = new SpringMotion(this, 0, _ => QueueFarewellDraw(), new SpringParameters(.28, 1));
        _byeBody = new SpringMotion(this, 0, _ => QueueFarewellDraw(), new SpringParameters(.46, 1));
        _byeRail = new SpringMotion(this, 0, _ => QueueFarewellDraw(), new SpringParameters(.5, 1)); // rolls up, then breathes out
        _byeControls.Retarget(1);
        RollFarewellGlitch();
        return true;
    }

    private void QueueFarewellDraw()
    {
        if (!_farewellActive || _farewellDone is null || _farewellDraw?.Status == DispatcherOperationStatus.Pending) return;
        _farewellDraw = Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
        {
            _farewellDraw = null;
            ApplyFarewell();
        }));
    }

    private void ApplyFarewell()
    {
        long measure = WindowMotion.Begin();
        if (!_farewellActive || _byeControls is null || _byeBody is null || _byeRail is null) return;
        double controls = Math.Clamp(_byeControls.Value, 0, 1), body = Math.Clamp(_byeBody.Value, 0, 1), rail = Math.Clamp(_byeRail.Value, 0, 1);
        if (controls > .6 && _byeBody.Target < 1) _byeBody.Retarget(1);
        if (body > .85 && _byeRail.Target < 1) _byeRail.Retarget(1);
        bool finished = rail >= 1;
        if (finished) controls = body = 1;
        // 1. The button capsule fades out (shrinking a little, like a bubble).
        WindowControlsSurface.Opacity = 1 - controls;
        if (WindowControlsSurface.RenderTransform is not ScaleTransform bubble)
        {
            WindowControlsSurface.RenderTransformOrigin = new Point(.5, .5);
            WindowControlsSurface.RenderTransform = bubble = new ScaleTransform();
        }
        bubble.ScaleX = bubble.ScaleY = 1 - .22 * controls;
        // The music dock and its playlist go the same way, at the same time.
        ApplyMusicFarewell(controls);
        // 2. The body folds towards the rail: its right edge travels left, its content fading near the end.
        double width = BodyFrame.ActualWidth * (1 - body);
        Rect visible = width <= .5 ? Rect.Empty : new Rect(0, 0, width, BodyFrame.ActualHeight);
        _farewellBodyClip.Rect = visible;
        _farewellBodyClip.RadiusX = _farewellBodyClip.RadiusY = BodyFrame.CornerRadius.TopLeft;
        BodyFrame.Clip = visible.IsEmpty ? Geometry.Empty : _farewellBodyClip;
        UiEffects.MotionOpacity(BodyContentRoot, 1 - Math.Clamp((body - .45) / .5, 0, 1), -.55);
        ApplyBodyFarewell(body, visible);
        // Dialogs, toasts and floating buttons sit above the body: they leave with the button capsule and the body.
        FarewellOverlayFade?.Invoke(Math.Max(controls, body));
        // 3. The rail rolls up into its header tile, which then breathes out.
        ApplyRailFarewell(rail);
        // Arrange the changed transforms before measuring them for both masks.
        UpdateLayout();
        int bodyIndex = -1;
        _farewellSurfaces = finished ? Array.Empty<GlassWindowRegion>() : GetFarewellSurfaces(visible, out bodyIndex);
        UpdateSurfaceMask(_farewellSurfaces);
        IReadOnlyList<GlassWindowRegion> blur = WallpaperImage.Source is null || bodyIndex < 0
            ? _farewellSurfaces
            : _farewellSurfaces.Where((_, index) => index != bodyIndex).ToArray();
        if (!blur.SequenceEqual(_farewellBackdrop)) { _farewellBackdrop = blur; RegionsChanged?.Invoke(this, EventArgs.Empty); }
        WindowMotion.Mark("close-frame", rail, measure);
        if (finished) CompleteFarewell(timedOut: false);
    }

    private void CompleteFarewell(bool timedOut) => FinishFarewell(snap: timedOut, timedOut: timedOut);

    private void FinishFarewell(bool snap, bool timedOut) {
        if (!_farewellActive || _farewellDone is not { } done || _disposed) return;
        StopFarewellFrames();
        if (snap) {
            // A minimized or stalled compositor may never have applied the final mask.
            _farewellSurfaces = _farewellBackdrop = Array.Empty<GlassWindowRegion>();
            Opacity = 0;
            RegionsChanged?.Invoke(this, EventArgs.Empty);
        }
        WindowMotion.Mark(timedOut ? "close-timeout" : "close-finish", 1);
        _farewellDraw = Dispatcher.BeginInvoke(DispatcherPriority.Normal, done);
    }

    /// <summary>Brings the interface back when closing was refused after the animation (e.g. a file operation still running).</summary>
    public void CancelFarewell()
    {
        if (!_farewellActive) return;
        _farewellActive = false;
        WindowMotion.Mark("close-cancel");
        Opacity = 1;
        _glitch?.Stop();
        StopFarewellFrames();
        WindowControlsSurface.Opacity = 1;
        WindowControlsSurface.RenderTransform = null;
        ApplyMusicFarewell(0);
        UiEffects.EndMotion(BodyContentRoot, 1);
        NavigationSurface.Opacity = 1;
        ResetFarewellDecor();
        FarewellOverlayFade?.Invoke(0);
        BodyFrame.Clip = null;
        _lastBodyClipKey = null;
        _farewellSurfaces = _farewellBackdrop = Array.Empty<GlassWindowRegion>();
        IsHitTestVisible = true;
        UpdateLayout();
        SyncSurfaceRegions();
        RegionsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void StopFarewellFrames()
    {
        _closeDeadline.Stop();
        if (_farewellDraw?.Status == DispatcherOperationStatus.Pending) _farewellDraw.Abort();
        _farewellDraw = null;
        _farewellDone = null;
        _byeControls?.Dispose();
        _byeBody?.Dispose();
        _byeRail?.Dispose();
        _byeControls = _byeBody = _byeRail = null;
    }

    private IReadOnlyList<GlassWindowRegion> GetFarewellSurfaces(Rect body, out int bodyIndex)
    {
        bodyIndex = -1;
        IReadOnlyList<GlassWindowRegion> surfaces = GetSurfaceRegions();
        if (surfaces.Count < 3) return Array.Empty<GlassWindowRegion>();
        var regions = new List<GlassWindowRegion>(surfaces.Count);
        if (NavigationSurface.Opacity > .001 && NavigationSurface.Clip is RectangleGeometry rail)
            regions.Add(new(NavigationSurface.TransformToAncestor(this).TransformBounds(rail.Rect),
                rail.RadiusX * (_railBreath?.ScaleX ?? 1), NavigationSurface.Opacity));
        if (!body.IsEmpty) {
            bodyIndex = regions.Count;
            regions.Add(new(BodyFrame.TransformToAncestor(this).TransformBounds(body), BodyFrame.CornerRadius.TopLeft, BodyContentRoot.Opacity));
        }
        if (WindowControlsSurface.Opacity > .001)
            regions.Add(surfaces[2] with {
                CornerRadius = surfaces[2].CornerRadius * ((ScaleTransform)WindowControlsSurface.RenderTransform).ScaleX,
                Opacity = WindowControlsSurface.Opacity
            });
        // The music dock and playlist (their regions already carry the fading opacity and shrinking bounds).
        for (int index = 3; index < surfaces.Count; index++)
            if (surfaces[index].Opacity > .001) regions.Add(surfaces[index]);
        return regions;
    }

    // The window tears while it folds away; the closing animation itself keeps its timing.
    private void RollFarewellGlitch()
    {
        try
        {
            if (!GlitchAllowed || !RollGlitch(s_glitchedAtStartup ? CloseGlitchChanceAfterStartup : CloseGlitchChance, "close")) return;
            _glitch?.Stop();
            Glitch.Play(TimeSpan.FromMilliseconds(560));
        }
        catch (Exception)
        {
            _glitch?.Stop();
        }
    }
}

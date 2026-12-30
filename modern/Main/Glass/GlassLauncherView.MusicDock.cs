// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using PCLLF.Wpf.Motion;
using GlassMusicSurface = PCL.GlassMusicSurface;

namespace PCLLF.Wpf.Glass;

public partial class GlassLauncherView
{
    // ---------- Bottom-right dock (music) ----------

    /// <summary>Content of the bottom-right dock's chrome (the music bar); null empties the dock.</summary>
    public void SetMusicDock(FrameworkElement content)
    {
        MusicDockSurface.Chrome.IsBackdropSurface = true;
        MusicDockSurface.Host.Content = content;
        MusicDockSurface.SizeChanged -= OnMusicDockSizeChanged;
        MusicDockSurface.SizeChanged += OnMusicDockSizeChanged;
    }

    internal double MusicDockReservedWidth
    {
        get {
            if (MusicDockSurface.Host.Content is not FrameworkElement bar || !double.IsFinite(bar.Width)) return 0;
            Thickness padding = MusicDockSurface.Chrome.Padding;
            Thickness border = MusicDockSurface.Chrome.BorderThickness;
            return (bar.Width + bar.Margin.Left + bar.Margin.Right + padding.Left + padding.Right + border.Left + border.Right) * MusicDockMaxScale;
        }
    }

    /// <summary>Shows or hides the dock (it protrudes from the corner only while shown) and refreshes the window shape.</summary>
    public void SetMusicDockVisible(bool visible)
    {
        if (_musicDockVisible == visible) return;
        _musicDockVisible = visible;
        if (visible) MusicDockSurface.Visibility = Visibility.Visible;
        _musicDockMotion ??= new SpringMotion(this, 0, ApplyMusicDock, new SpringParameters(.42, .78));
        _musicDockMotion.Retarget(visible ? 1 : 0, ShouldSnapMotion);
        _lastBodyClipKey = null;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(SyncSurfaceRegions));
    }

    private bool _musicDockVisible;
    private const double MusicDockMaxScale = 1.06;
    private double _musicDockContentOpacity = 1, _musicDockVeilOpacity = 1;
    private SpringMotion _musicDockMotion;
    private readonly ScaleTransform _musicDockScale = new(1, 1);
    // Closing: the music dock and its playlist leave with the window controls (a bubble shrinking about its centre).
    private readonly ScaleTransform _musicDockBye = new(1, 1), _musicPlaylistBye = new(1, 1);
    private TransformGroup _musicDockTransform;
    private double _musicDockByeOpacity = 1;
    private readonly System.Windows.Media.Effects.BlurEffect _musicDockVeil = new() { Radius = 0, RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance };

    // The dock grows out of (and shrinks back into) the window's bottom-right corner. The layout never moves for it:
    // the body is only notched around the dock, as around the window controls.
    private void ApplyMusicDock(double value)
    {
        double v = Math.Clamp(value, 0, 1);
        // The chrome (and the frost behind it) stays opaque and grows out of the corner, so the notch never shows the
        // window colour through a half-faded dock; only the controls fade.
        MusicDockSurface.Opacity = _musicDockByeOpacity;
        _musicDockContentOpacity = Math.Clamp(value * 1.4 - .3, 0, 1);
        MusicDockSurface.Host.Opacity = _musicDockContentOpacity * _musicDockVeilOpacity;
        MusicDockSurface.RenderTransformOrigin = new Point(1, 1);
        _musicDockTransform ??= new TransformGroup { Children = { _musicDockScale, _musicDockBye } };
        MusicDockSurface.RenderTransform = _musicDockTransform;
        _musicDockScale.ScaleX = _musicDockScale.ScaleY = Math.Max(.001, Math.Clamp(value, 0, MusicDockMaxScale));
        // The notch and window shape follow the scaled dock on every frame (they read its transformed bounds).
        if (MusicDockSurface.Visibility == Visibility.Visible) SyncSurfaceRegions();
        if (v < .01 && !_musicDockVisible) { MusicDockSurface.Visibility = Visibility.Collapsed; _lastBodyClipKey = null; SyncSurfaceRegions(); }
    }

    /// <summary>Veils the dock with a dialog's blur (0 = clear, 1 = fully under the veil).</summary>
    internal void SetMusicDockVeil(double progress, double blurRadius)
    {
        double p = Math.Clamp(progress, 0, 1);
        _musicDockVeil.Radius = blurRadius;
        MusicDockSurface.Chrome.Effect = blurRadius > .001 ? _musicDockVeil : null;
        _musicDockVeilOpacity = 1 - .35 * p;
        MusicDockSurface.Host.Opacity = _musicDockContentOpacity * _musicDockVeilOpacity;
        MusicDockSurface.IsHitTestVisible = p < .5;
    }

    internal const double MusicPlaylistGap = 8;
    private GlassMusicSurface _musicDockCompanion;

    // Fades and shrinks the dock and the playlist about their centres (0 = in place, 1 = gone).
    private void ApplyMusicFarewell(double progress)
    {
        double scale = 1 - .22 * progress;
        _musicDockByeOpacity = 1 - progress;
        if (MusicDockSurface.Visibility == Visibility.Visible)
        {
            _musicDockTransform ??= new TransformGroup { Children = { _musicDockScale, _musicDockBye } };
            if (!ReferenceEquals(MusicDockSurface.RenderTransform, _musicDockTransform)) MusicDockSurface.RenderTransform = _musicDockTransform;
            // RenderTransformOrigin is the bottom-right corner: the centre lies half the size up and to the left of it.
            _musicDockBye.CenterX = -MusicDockSurface.ActualWidth / 2;
            _musicDockBye.CenterY = -MusicDockSurface.ActualHeight / 2;
            MusicDockSurface.Opacity = _musicDockByeOpacity;
        }
        _musicDockBye.ScaleX = _musicDockBye.ScaleY = scale;
        if (_musicDockCompanion is { } playlist)
        {
            if (playlist.RenderTransform is TransformGroup group && !group.IsFrozen && !group.Children.Contains(_musicPlaylistBye)) group.Children.Add(_musicPlaylistBye);
            _musicPlaylistBye.CenterX = -playlist.ActualWidth / 2;
            _musicPlaylistBye.CenterY = -playlist.ActualHeight / 2;
            _musicPlaylistBye.ScaleX = _musicPlaylistBye.ScaleY = scale;
            // A shown playlist fades with the dock; when closing is cancelled, an open one (still hit-testable) comes back.
            if (playlist.Visibility == Visibility.Visible)
            {
                if (progress > 0) playlist.Opacity = Math.Min(playlist.Opacity, 1 - progress);
                else if (playlist.IsHitTestVisible) playlist.Opacity = 1;
            }
        }
    }

    internal void AddMusicDockCompanion(GlassMusicSurface companion)
    {
        if (MusicDockSurface.Parent is not Panel layer) return;
        _musicDockCompanion = companion;
        companion.Chrome.IsBackdropSurface = true;
        if (_systemWallpaper is not null) SetSystemWallpaperSurface(companion.Chrome, 24);
        Panel.SetZIndex(companion, Panel.GetZIndex(MusicDockSurface) + 1);
        layer.Children.Add(companion);
        companion.SizeChanged += OnSurfaceGeometryChanged;
        UpdateMusicPlaylistPlacement();
    }

    private void UpdateMusicPlaylistPlacement()
    {
        if (_musicDockCompanion is not { } playlist) return;
        var margin = new Thickness(0, 0, 0, MusicDockSurface.ActualHeight + MusicPlaylistGap);
        if (playlist.Margin != margin) playlist.Margin = margin;
        if (MusicDockSurface.ActualWidth > 0 && playlist.Width != MusicDockSurface.ActualWidth)
            playlist.Width = MusicDockSurface.ActualWidth;
    }

    private void OnMusicDockSizeChanged(object sender, SizeChangedEventArgs args)
    {
        UpdateMusicPlaylistPlacement();
        _lastBodyClipKey = null;
        SyncSurfaceRegions();
    }

    internal void RefreshMusicDockRegions() => SyncSurfaceRegions();

    /// <summary>The dock itself (for placing things above it).</summary>
    public FrameworkElement MusicDock => MusicDockSurface;

    internal Rect MusicOverlayBounds(Visual relativeTo)
    {
        Rect bounds = MusicDockShown ? Bounds(MusicDockSurface) : Rect.Empty;
        if (_musicDockCompanion is { IsVisible: true, ActualWidth: > 0, ActualHeight: > 0, Opacity: > .01 } playlist)
            bounds.Union(Bounds(playlist));
        return bounds;

        Rect Bounds(FrameworkElement surface) => surface.TransformToVisual(relativeTo).TransformBounds(new Rect(surface.RenderSize));
    }

    private bool MusicDockShown => MusicDockSurface.IsVisible && MusicDockSurface.ActualWidth > 0 && MusicDockSurface.ActualHeight > 0;
}

// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace PCLLF.Presentation.Controls;

/// <summary>
/// Frosted glass under a classic surface (a card, the sidebar): the window's background — whatever the background
/// canvas shows, tiled, aligned, blurred or playing a video — blurred again and clipped to the surface's rounded shape.
/// The surface's own colour is drawn over it. The window supplies its background canvas as an inherited property,
/// and each surface samples the portion behind it as the layout moves.
/// </summary>
public sealed class ClassicFrost : Canvas
{
    private const double BlurRadius = 22, BlurPadding = 30;
    private static readonly DependencyPropertyDescriptor BackgroundDescriptor =
        DependencyPropertyDescriptor.FromProperty(Panel.BackgroundProperty, typeof(Panel));

    public static readonly DependencyProperty BackdropProperty = DependencyProperty.RegisterAttached("Backdrop",
        typeof(Panel), typeof(ClassicFrost), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits,
            (element, _) => { if (element is ClassicFrost frost) frost.WatchBackdrop(); }));
    public static Panel? GetBackdrop(DependencyObject element) => (Panel?)element.GetValue(BackdropProperty);
    public static void SetBackdrop(DependencyObject element, Panel? value) => element.SetValue(BackdropProperty, value);

    private readonly Border _slice;
    private readonly VisualBrush _brush = new() { Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.Absolute,
        AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top };
    private readonly RectangleGeometry _clip = new();
    private CornerRadius _radius;
    private Panel? _backdrop;
    private ScrollContentPresenter? _viewport;
    private bool _attached;

    public ClassicFrost()
    {
        IsHitTestVisible = false;
        Clip = _clip;
        _slice = new Border {
            Background = _brush, Visibility = Visibility.Collapsed,
            Effect = new BlurEffect { Radius = BlurRadius, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance },
            CacheMode = new BitmapCache { RenderAtScale = .5, EnableClearType = false }
        };
        Children.Add(_slice);
        Loaded += (_, _) => Attach(true);
        Unloaded += (_, _) => Attach(false);
        IsVisibleChanged += (_, _) => Sync();
    }

    /// <summary>The surface's corner radius (the frost is clipped to it).</summary>
    public CornerRadius CornerRadius
    {
        get => _radius;
        set { _radius = value; Sync(); }
    }

    private void Attach(bool attach)
    {
        if (_attached == attach) return;
        _attached = attach;
        if (attach) {
            LayoutUpdated += OnLayoutUpdated;
            for (DependencyObject? parent = VisualTreeHelper.GetParent(this); parent is Visual; parent = VisualTreeHelper.GetParent(parent))
                if (parent is ScrollContentPresenter viewport) { _viewport = viewport; break; }
        } else {
            LayoutUpdated -= OnLayoutUpdated;
            _viewport = null;
        }
        WatchBackdrop();
    }

    private void WatchBackdrop()
    {
        Panel? backdrop = _attached ? GetBackdrop(this) : null;
        if (!ReferenceEquals(_backdrop, backdrop)) {
            if (_backdrop is not null) BackgroundDescriptor.RemoveValueChanged(_backdrop, OnBackgroundChanged);
            _backdrop = backdrop;
            if (_backdrop is not null) BackgroundDescriptor.AddValueChanged(_backdrop, OnBackgroundChanged);
        }
        Sync();
    }

    private void OnLayoutUpdated(object? sender, EventArgs args) => Sync();
    private void OnBackgroundChanged(object? sender, EventArgs args) => Sync();

    // Samples the part of the background behind this surface, with a margin so the blur has no faded edge.
    private void Sync()
    {
        if (!_attached || !IsVisible || SystemParameters.HighContrast || ActualWidth <= 0 || ActualHeight <= 0 ||
            _backdrop is not { IsLoaded: true, IsVisible: true, Background: not null } backdrop)
        {
            Hide();
            return;
        }
        var bounds = new Rect(RenderSize);
        if (_clip.Rect != bounds) _clip.Rect = bounds;
        double radius = Math.Max(0, _radius.TopLeft);
        if (_clip.RadiusX != radius) _clip.RadiusX = _clip.RadiusY = radius;
        Rect crop = bounds;
        crop.Inflate(BlurPadding, BlurPadding);
        Rect viewbox;
        try
        {
            if (_viewport is { } viewport && !TransformToVisual(viewport).TransformBounds(bounds).IntersectsWith(new Rect(viewport.RenderSize)))
            {
                Hide();
                return;
            }
            // A VisualBrush's absolute viewbox is in the space of the visual's parent (it includes the visual's offset).
            Visual space = VisualTreeHelper.GetParent(backdrop) as Visual ?? backdrop;
            viewbox = TransformToVisual(space).TransformBounds(crop);
        }
        catch (InvalidOperationException) { Hide(); return; } // not in the same window (yet)
        if (GetLeft(_slice) != crop.Left) SetLeft(_slice, crop.Left);
        if (GetTop(_slice) != crop.Top) SetTop(_slice, crop.Top);
        if (_slice.Width != crop.Width) _slice.Width = crop.Width;
        if (_slice.Height != crop.Height) _slice.Height = crop.Height;
        if (_brush.Viewbox != viewbox) _brush.Viewbox = viewbox;
        if (!ReferenceEquals(_brush.Visual, backdrop)) _brush.Visual = backdrop;
        _slice.Visibility = Visibility.Visible;
    }

    private void Hide()
    {
        if (_brush.Visual is not null) _brush.Visual = null;
        _slice.Visibility = Visibility.Collapsed;
    }
}

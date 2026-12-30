// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MeloongCore;
using PCLLF.Wpf.Glass;

namespace PCL;

internal sealed partial class GlassShellIntegration {
    private readonly Border _modalScrim = new() { Background = Brushes.Black, Opacity = 0, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
    private GlassModalEffects? _modalEffects;
    private Grid? _modalView;
    private GlassMessageDialog? _directMessage;
    private object? _lastActiveModal;
    private (Rect Body, Rect Controls, bool HasControls)? _lastModalClipKey;
    private bool _refreshingModal;

    // The crash banner sits between the scrim and the dialog, in space reserved above the card.
    private const double CrashBannerRoom = 190;
    private GlassCrashBanner? _crashBanner;

    internal bool HasDirectMessage => _directMessage is not null;
    internal bool CanPresentMessage => _modalView is not null && !_disposed;

    private void InitializeModalLayer() {
        var layer = _modalView = new Grid();
        SyncOverlayTint();
        Panel.SetZIndex(layer, 30);
        _root.Children.Add(layer);
        _modalEffects = new GlassModalEffects(_owner, _contentLayer, View.FindName("BodyFrame") as FrameworkElement ?? _contentLayer,
            _modalScrim, layer, View.FindName("ModalVideoFrost") as Border, View.FindName("CrashBodySnapshot") as Image) { UseWorkspaceMaterial = true };
        _modalEffects.Companion = (progress, blurRadius) => {
            View.SetMusicDockVeil(progress, blurRadius);
            if (progress > .01) _music?.CloseCard();
        };
        layer.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler(OnModalAction), true);
    }

    // Dialogs, toasts and floating actions are siblings of View. Share the same frozen
    // brush through their common parent, reading only View's own resources to avoid a loop.
    private void SyncOverlayTint() {
        if (View.Resources[GlassPanelTint.ResourceKey] is SolidColorBrush tint)
            _root.Resources[GlassPanelTint.ResourceKey] = tint;
        else _root.Resources.Remove(GlassPanelTint.ResourceKey);
    }

    private void OnModalAction(object sender, RoutedEventArgs args) => RefreshModalState();
    internal bool TryPresentMessage(ModMain.MyMsgBoxConverter request) {
        GlassMessageDialog? dialog = null;
        try {
            if (_modalView is null || _disposed) throw new OperationCanceledException("窗口已关闭。");
            if (request.Type == ModMain.MyMsgBoxType.Select && request.Content is not IReadOnlyList<DialogChoice>)
                throw new InvalidOperationException("选择弹窗需要使用选项数据。");
            dialog = new GlassMessageDialog(request, () => {
                if (Mouse.LeftButton == MouseButtonState.Pressed) _owner.DragMove();
            }, RemoveDirectMessage);
            _directMessage = dialog;
            _modalView.Children.Add(dialog);
            RefreshModalState();
            dialog.LogPresented();
        } catch (Exception error) {
            request.Dismiss(request.Type == ModMain.MyMsgBoxType.Login ? error : null);
            if (dialog is not null) {
                if (ReferenceEquals(_directMessage, dialog)) _directMessage = null;
                dialog.Dispose();
                _modalView?.Children.Remove(dialog);
            }
            Logger.Error(error, "打开弹窗失败", LogBehavior.Toast);
        }
        return true;
    }

    private void RemoveDirectMessage(GlassMessageDialog dialog) {
        if (!ReferenceEquals(_directMessage, dialog)) return;
        _directMessage = null;
        dialog.Dispose();
        _modalView?.Children.Remove(dialog);
        RefreshModalState();
        if (dialog.IsDeviceLogin) _owner.ShowWindowToTop();
    }

    internal bool HandleDirectMessageKey(Key key) {
        if (_directMessage is not { } dialog) return false;
        dialog.HandleKey(key);
        return true;
    }

    private void RefreshModalState() {
        if (_disposed || _refreshingModal || _modalEffects is null) return;
        if (_directMessage is null && !_modalEffects.HasActiveMessage) return;
        _refreshingModal = true;
        try {
            object? active = GlassModalState.IsOpen(_directMessage) ? _directMessage : null;
            if (ReferenceEquals(active, _lastActiveModal) && _modalEffects.HasActiveMessage == (active is not null)) {
                // Size and placement can still change while the same dialog remains open.
                if (active is not null) AlignModalToBody();
                return;
            }
            bool crash = GlassModalEffects.IsCrashReport(active);
            _resizeLayer.IsHitTestVisible = active is null;
            _lastActiveModal = active;
            if (active is not null) {
                AlignModalToBody();
            } else {
                _lastModalClipKey = null;
            }
            _modalEffects.SetMessage(active);
            RefreshCrashBanner(crash);
        } finally { _refreshingModal = false; }
    }

    private void RefreshCrashBanner(bool crash) {
        if (crash && _crashBanner is null) {
            _crashBanner = new GlassCrashBanner { VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 720, Height = CrashBannerRoom - 26 };
            Panel.SetZIndex(_crashBanner, 28);
            _root.Children.Add(_crashBanner);
            AlignModalToBody();
            _crashBanner.Play();
        } else if (!crash && _crashBanner is { } banner) {
            _crashBanner = null;
            banner.Dismiss(() => _root.Children.Remove(banner));
            AlignModalToBody();
        }
    }
    // Dialog and scrim occupy the main body only, so neither crosses the transparent gap beside the icon rail.
    private void AlignModalToBody() {
        if (View.FindName("BodyFrame") is not FrameworkElement body || !body.IsLoaded || _modalView is null) return;
        Rect bounds;
        try { bounds = body.TransformToAncestor(_root).TransformBounds(new Rect(body.RenderSize)); }
        catch (InvalidOperationException) { return; }
        var margin = new Thickness(bounds.Left, bounds.Top, Math.Max(0, _root.ActualWidth - bounds.Right), Math.Max(0, _root.ActualHeight - bounds.Bottom));
        if (_modalScrim.Margin != margin) _modalScrim.Margin = margin;
        Thickness dialogMargin = margin;
        if (_crashBanner is not null) {
            double bannerHeight = _crashBanner.Height, gap = 10;
            double bannerRoom = bannerHeight + gap + 12;
            // Reserve the banner's space independently of the card's measured size. A long report
            // otherwise alternates between filling the current inset and forcing a different one.
            dialogMargin = new Thickness(margin.Left, margin.Top + bannerRoom, margin.Right, margin.Bottom);
            double cardHeight = DialogCardHeight();
            double cardTop = bannerRoom + Math.Max(0, (bounds.Height - bannerRoom - cardHeight) / 2);
            double bannerTop = bounds.Top + cardTop - bannerHeight - gap;
            var bannerMargin = new Thickness(margin.Left + 32, bannerTop, margin.Right + 32, 0);
            if (_crashBanner.Margin != bannerMargin) _crashBanner.Margin = bannerMargin;
        }
        if (_modalView.Margin != dialogMargin) _modalView.Margin = dialogMargin;
        if (_modalScrim.CornerRadius != new CornerRadius(12)) _modalScrim.CornerRadius = new CornerRadius(12);
        if (View.FindName("WindowControlsSurface") is FrameworkElement controls && controls.ActualWidth > 0 && controls.ActualHeight > 0) {
            Rect localBody = new(0, 0, Math.Max(0, bounds.Width), Math.Max(0, bounds.Height));
            Rect controlsInBody = controls.TransformToAncestor(_root).TransformBounds(new Rect(controls.RenderSize));
            controlsInBody.Offset(-bounds.Left, -bounds.Top);
            if (_lastModalClipKey is { HasControls: true } cached && SameRect(cached.Body, localBody) && SameRect(cached.Controls, controlsInBody)) return;
            _lastModalClipKey = (localBody, controlsInBody, true);
            var cut = Geometry.Combine(
                new RectangleGeometry(localBody, 12, 12),
                new RectangleGeometry(controlsInBody, 12, 12), GeometryCombineMode.Exclude, null, .03, ToleranceType.Absolute);
            cut.Freeze();
            _modalScrim.Clip = cut;
        } else {
            if (_lastModalClipKey is { HasControls: false }) return;
            _lastModalClipKey = (Rect.Empty, Rect.Empty, false);
            _modalScrim.Clip = null;
        }
    }
    // The message owns the card directly. Read its live size without walking the entire dialog tree.
    private double DialogCardHeight() {
        if (_directMessage is not { } dialog) return 0;
        for (int i = 0; i < dialog.Children.Count; i++)
            if (dialog.Children[i] is GlassSurface card) return card.ActualHeight;
        return 0;
    }

    private static bool SameRect(Rect a, Rect b) =>
        Math.Abs(a.X - b.X) < 0.05 && Math.Abs(a.Y - b.Y) < 0.05 &&
        Math.Abs(a.Width - b.Width) < 0.05 && Math.Abs(a.Height - b.Height) < 0.05;
}

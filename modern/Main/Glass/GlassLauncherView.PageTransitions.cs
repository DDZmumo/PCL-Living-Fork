// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PCLLF.Wpf.Motion;

namespace PCLLF.Wpf.Glass;

public partial class GlassLauncherView
{
    // Page changes: a soft, slightly underdamped spring so the incoming page rises and settles rather than snapping.
    // Settle the subpixel tail (~0.17 DIP of travel) before the next quick navigation.
    // An almost-resting transform otherwise keeps every card updating and blocks composition.
    internal static readonly SpringParameters PageSpring = new(.46, .86, positionTolerance: .0051, velocityTolerance: .045);
    // Pages enter from the direction of travel through the navigation order (down the list: from below).
    internal const double PageRise = 22;
    internal const double PageExitTravel = 16;
    internal const double PageExitScale = .94;
    private const double PageExitEnd = .68;
    private const double PageEntryDelay = .34;
    private const double PageEntryFadeEnd = .86;

    // When the section changes, the original pages swap a moment later; titles wait for them so a new title never
    // sits over the previous section's content. The fallback releases them if nothing arrives.
    private bool _titlesPending;
    private DispatcherTimer _titleFallback;
    private double _pageDirection = 1;
    private readonly SpringMotion _pageMotion;
    private readonly SpringMotion _titleMotion;
    private PageSlot _currentPage, _alternatePage;
    private PagePose _entryStart, _exitStart;
    private double _entryDelay, _transitionDirection;
    private bool _awaitingPageContent;

    public ContentControl PageContentHost => _currentPage.Host;

    private void ApplyTitles()
    {
        string title = _state.IsHome ? string.Empty : (string.IsNullOrWhiteSpace(_state.PageTitle) ? NavigationTitle(_state.SelectedNavigationId) : _state.PageTitle);
        if (PageTitleText.Text != title) ChangePageTitle(title);
        UpdateHeaderLayout();
    }

    // The outgoing title rises and fades out on a ghost copy while the new one rises in from below.
    private TextBlock _titleGhost;
    private readonly TranslateTransform _titleIn = new(), _titleOut = new();
    private SpringMotion _titleSwapMotion;
    private void ChangePageTitle(string title)
    {
        string previous = PageTitleText.Text;
        PageTitleText.Text = title;
        if (ShouldSnapMotion || string.IsNullOrEmpty(previous) && string.IsNullOrEmpty(title)) { _titleSwapMotion?.Snap(1); return; }
        if (_titleGhost is null)
        {
            _titleGhost = new TextBlock { Style = PageTitleText.Style, FontFamily = PageTitleText.FontFamily, FontSize = PageTitleText.FontSize, FontWeight = PageTitleText.FontWeight,
                VerticalAlignment = PageTitleText.VerticalAlignment, TextTrimming = TextTrimming.CharacterEllipsis, IsHitTestVisible = false, RenderTransform = _titleOut };
            Grid.SetColumn(_titleGhost, Grid.GetColumn(PageTitleText));
            ((Panel)PageTitleText.Parent).Children.Add(_titleGhost);
            PageTitleText.RenderTransform = _titleIn;
            _titleSwapMotion = new SpringMotion(this, 1, ApplyTitleSwap, new SpringParameters(.32, .9)) { MaxFrameSeconds = TransitionFrameCap };
        }
        _titleGhost.Text = previous;
        _titleSwapMotion.Snap(0);
        _titleSwapMotion.Retarget(1);
    }
    private void ApplyTitleSwap(double value)
    {
        double outgoing = Math.Clamp(value / .45, 0, 1), incoming = Math.Clamp(value, 0, 1);
        if (_titleGhost != null)
        {
            _titleGhost.Opacity = 1 - outgoing;
            _titleOut.Y = -10 * outgoing;
            // Collapsed (not Hidden) once gone: the ghost shares the title's auto-sized cell, and a hidden ghost would
            // keep the frosted title backing at the previous, longer title's width.
            _titleGhost.Visibility = outgoing >= 1 ? Visibility.Collapsed : Visibility.Visible;
        }
        PageTitleText.Opacity = SmoothPageFade(incoming);
        _titleIn.Y = 12 * (1 - value);
    }

    private void HoldTitles()
    {
        _titlesPending = true;
        _titleFallback ??= new DispatcherTimer(TimeSpan.FromMilliseconds(700), DispatcherPriority.Normal, (_, _) => ReleaseTitles(), Dispatcher) { IsEnabled = false };
        _titleFallback.Stop();
        _titleFallback.Start();
    }

    private void ReleaseTitles()
    {
        _titleFallback?.Stop();
        if (!_titlesPending) return;
        _titlesPending = false;
        ApplyTitles();
    }

    private void ApplyTitleTransition(double value)
    {
        double p = Math.Clamp(value, 0, 1);
        NavigationButtons.Opacity = 1;
        NavigationButtons.Visibility = Visibility.Visible;
        NavigationButtons.IsHitTestVisible = true;
        BackTitlePanel.Opacity = p;
        BackTitleTranslation.X = -MotionTokens.LayerTravel * (1 - p);
        BackTitlePanel.Visibility = _state.CanGoBack || p > MotionTokens.VisibilityThreshold ? Visibility.Visible : Visibility.Collapsed;
        // The back button's slot grows and shrinks with it, so the title glides instead of jumping 40 px at the end.
        double slot = Math.Clamp(value, 0, 1.1);
        BackTitlePanel.Width = 36 * slot;
        BackTitlePanel.Margin = new Thickness(0, 0, 4 * slot, 0);
        BackTitlePanel.IsHitTestVisible = _state.CanGoBack;
    }

    private ComposedPageExit _composition;
    private PageSlot _composedExit;
    internal int CompositionCount => _composition?.CompletedSubmissions ?? 0;
    internal int RetainedEntrances { get; private set; }
    internal int RetainedExits { get; private set; }
    internal double CompositionCaptureMs => _composition?.CaptureMilliseconds ?? 0;

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == UiEffects.BackendProperty && IsLoaded) UpdatePageComposition();
    }

    private void UpdatePageComposition()
    {
        if (_disposed) return;
        if (DevComposition.RetainedPages && (!IsVisible || !UiEffects.CanUseShader(this)))
            ReleasePageLayers();
        if (!DevComposition.PageRequested) return;
        if (IsVisible && UiEffects.CanUseShader(this))
        {
            _composition ??= new ComposedPageExit();
            _ = _composition.PrepareAsync(this);
        }
        else
        {
            StopComposedExit();
            _composition?.Dispose();
            _composition = null;
        }
    }

    private void ReleasePageComposition()
    {
        StopComposedExit();
        ReleasePageLayers();
        _composition?.Dispose();
    }

    private void ReleasePageLayers()
    {
        _currentPage.EndLayer();
        _alternatePage.EndLayer();
    }

    private void BeginPageLayer(PageSlot slot, bool entering)
    {
        if (!DevComposition.RetainedPages || ShouldSnapMotion || !UiEffects.CanUseShader(this) ||
            slot.Host.Content is null or PCL.GlassHomePage { PreferFadeOnly: true } ||
            slot.LayerActive || slot.Host.Effect != null || !PageScene.IsVisible) return;
        var dpi = VisualTreeHelper.GetDpi(PageScene);
        double w = PageScene.ActualWidth * dpi.DpiScaleX, h = PageScene.ActualHeight * dpi.DpiScaleY;
        if (w is < 1 or > 4096 || h is < 1 or > 4096 || w * h > 4_000_000) return;
        slot.BeginLayer();
        if (entering) RetainedEntrances++; else RetainedExits++;
    }

    private void TryComposeExit(PageSlot slot)
    {
        if (DevComposition.RetainedPages)
        {
            BeginPageLayer(slot, entering: false);
            return;
        }
        if (_composition == null || _composedExit != null || slot.Pose != PagePose.Rest ||
            slot.Host.Content is null or PCL.GlassHomePage { PreferFadeOnly: true } ||
            !UiEffects.CanUseShader(slot.Host) || ShouldSnapMotion) return;
        // Sample the same spring and exit curve at 120 Hz. The compositor
        // interpolates these absolute times independently of Dispatcher stalls.
        var poses = new List<float>(96);
        var spring = new SpringValue(0, PageSpring);
        spring.Retarget(1);
        for (int i = 0; i <= 120; ++i) {
            double exit = Math.Clamp(spring.Value / PageExitEnd, 0, 1);
            var pose = PageExitPose(PagePose.Rest, exit);
            poses.Add((float)pose.Opacity);
            poses.Add((float)pose.Scale);
            poses.Add((float)pose.Offset);
            if (exit >= 1) break;
            spring.Advance(1d / 120);
        }
        if (!_composition.TryShow(slot.Host, poses.ToArray())) return;
        // DirectComposition advances through Dispatcher stalls. Let the
        // matching WPF spring catch up on its next tick while the overlay exists.
        _pageMotion.MaxFrameSeconds = null;
        _composedExit = slot;
        slot.Host.Opacity = 0;
    }

    private void StopComposedExit()
    {
        if (_composedExit is not { } old) return;
        _composedExit = null;
        _pageMotion.MaxFrameSeconds = TransitionFrameCap;
        _composition.Cancel();
        old.Restore();
    }

    private void ApplyExit(PageSlot slot, PagePose pose, double progress)
    {
        if (_composedExit == slot) {
            slot.TrackExit(pose);
            if (progress < 1 && _composition.IsAligned()) return;
            StopComposedExit();
            return;
        }
        slot.Apply(pose);
    }

    private void CapturePageTransitionStart()
    {
        _entryStart = _currentPage.Pose;
        _exitStart = _alternatePage.Pose;
        _transitionDirection = _pageDirection;
    }

    internal void BeginPageExit()
    {
        if (_awaitingPageContent || ShouldSnapMotion || PageContentHost.Content is null) return;
        // Keep the current projection mounted so a return can reverse from the pose already on screen.
        StopComposedExit();
        _awaitingPageContent = true;
        _currentPage.SetInputEnabled(false);
        CapturePageTransitionStart();
        _pageMotion.Snap(0);
        TryComposeExit(_currentPage);
        _pageMotion.Retarget(1);
    }

    public void SetPageContent(UIElement content)
    {
        if (content is FrameworkElement page) PCL.GlassPageLayout.Attach(page);
        bool restoring = ReferenceEquals(PageContentHost.Content, content);
        if (restoring && !_awaitingPageContent) return;
        double remainingDelay = _awaitingPageContent ? Math.Max(0, PageEntryDelay - _pageMotion.Value) : PageEntryDelay;
        bool continuingExit = _awaitingPageContent && !restoring && content != null && !ShouldSnapMotion &&
            !ReferenceEquals(_alternatePage.Host.Content, content);
        if (!continuingExit) StopComposedExit();
        _awaitingPageContent = false;
        ReleaseTitles();
        bool animate = !ShouldSnapMotion && content is not null;
        bool returning = content is not null && ReferenceEquals(_alternatePage.Host.Content, content);
        // If the replacement arrives mid-transition, keep whichever old page the user can still see.
        if (!restoring && (returning || animate && _currentPage.Host.Content is not null &&
            (_alternatePage.Host.Content is null || _currentPage.Pose.Opacity >= _alternatePage.Pose.Opacity)))
            (_currentPage, _alternatePage) = (_alternatePage, _currentPage);

        if (!restoring && !returning)
        {
            ReleasePage(_currentPage);
            _currentPage.Host.Content = content;
            _currentPage.Apply(animate ? new PagePose(0, MotionTokens.RevealScale, PageRise * _pageDirection) : PagePose.Rest);
        }
        Panel.SetZIndex(_currentPage.Host, 1);
        Panel.SetZIndex(_alternatePage.Host, 0);
        _currentPage.Host.Visibility = content is null ? Visibility.Hidden : Visibility.Visible;
        _currentPage.SetInputEnabled(content is not null);
        _alternatePage.SetInputEnabled(false);
        if (_alternatePage.Host.IsKeyboardFocusWithin && content is not null) _currentPage.Host.Focus();

        CapturePageTransitionStart();
        _entryDelay = !restoring && !returning && _exitStart.Opacity > MotionTokens.VisibilityThreshold && _alternatePage.Host.Content is not null ? remainingDelay : 0;
        if (!animate) { _pageMotion.Snap(1); return; }
        BeginPageLayer(_currentPage, entering: true);
        _pageMotion.Snap(0);
        if (!continuingExit && !restoring && !returning) TryComposeExit(_alternatePage);
        _pageMotion.Retarget(1);
    }

    private void ReleasePage(PageSlot page)
    {
        if (_composedExit == page) StopComposedExit();
        page.EndLayer();
        if (page.Host.Content is not UIElement content) return;
        page.Host.Content = null;
        page.Host.Visibility = Visibility.Hidden;
        page.SetInputEnabled(false);
        PageContentReleased?.Invoke(content);
    }

    private readonly record struct PagePose(double Opacity, double Scale, double Offset)
    {
        internal static readonly PagePose Rest = new(1, 1, 0);
    }

    private sealed class PageSlot
    {
        private readonly MatrixTransform _transform = new();
        internal ContentControl Host { get; }
        internal PagePose Pose { get; private set; } = PagePose.Rest;

        internal PageSlot(ContentControl host)
        {
            Host = host;
            host.RenderTransformOrigin = new Point(.5, .42);
            host.RenderTransform = _transform;
        }

        internal bool LayerActive { get; private set; }

        internal void BeginLayer()
        {
            // ShaderEffect already composites the live subtree. An additional BitmapCache
            // would rebuild a second full-size texture on every video wallpaper frame.
            LayerActive = true;
        }

        internal void EndLayer()
        {
            if (!LayerActive) return;
            LayerActive = false;
            UiEffects.EndMotion(Host, Pose.Opacity);
        }

        internal void TrackExit(PagePose pose) => Pose = pose;

        internal void Restore() => ApplyPose(Pose, true);
        internal void Apply(PagePose pose) => ApplyPose(pose, false);
        private void ApplyPose(PagePose pose, bool force)
        {
            // Avoid invalidating every wallpaper sample in a long preset while changing workspace.
            if (Host.Content is PCL.GlassHomePage { PreferFadeOnly: true })
                pose = new PagePose(pose.Opacity, 1, 0);
            // Every card samples its wallpaper relative to this transform. Publish the
            // entire pose once so no card recomputes against a partially updated scale.
            if (LayerActive)
                UiEffects.MotionOpacity(Host, pose.Opacity, .45);
            else if (Host.Opacity != pose.Opacity) Host.Opacity = pose.Opacity;
            if (force || Pose.Scale != pose.Scale || Pose.Offset != pose.Offset)
                _transform.Matrix = new Matrix(pose.Scale, 0, 0, pose.Scale, 0, pose.Offset);
            Pose = pose;
        }

        internal void SetInputEnabled(bool enabled)
        {
            Host.IsHitTestVisible = enabled;
            KeyboardNavigation.SetTabNavigation(Host, enabled ? KeyboardNavigationMode.Continue : KeyboardNavigationMode.None);
            KeyboardNavigation.SetDirectionalNavigation(Host, enabled ? KeyboardNavigationMode.Continue : KeyboardNavigationMode.None);
        }
    }

    private void ApplyPageTransition(double value)
    {
        double exit = Math.Clamp(value / PageExitEnd, 0, 1);
        if (_awaitingPageContent) ApplyExit(_currentPage, PageExitPose(_entryStart, exit), exit);
        else if (_currentPage.Host.Content is not null)
        {
            double travel = Math.Clamp((value - _entryDelay) / (1 - _entryDelay), 0, 1.10);
            double fade = Math.Clamp((value - _entryDelay) / (PageEntryFadeEnd - _entryDelay), 0, 1);
            _currentPage.Apply(new PagePose(
                _entryStart.Opacity + (1 - _entryStart.Opacity) * SmoothPageFade(fade),
                _entryStart.Scale + (1 - _entryStart.Scale) * travel,
                _entryStart.Offset * (1 - travel)));
        }
        if (value == 1 && _pageMotion is { IsRunning: false }) ReleasePageLayers();
        if (_alternatePage.Host.Content is null) return;
        ApplyExit(_alternatePage, PageExitPose(_exitStart, exit), exit);
        if (exit >= 1) ReleasePage(_alternatePage);
    }

    private PagePose PageExitPose(PagePose start, double exit)
    {
        double recede = 1 - (1 - exit) * (1 - exit);
        return new PagePose(start.Opacity * (1 - SmoothPageFade(exit)),
            start.Scale + (PageExitScale - start.Scale) * recede,
            start.Offset + (-PageExitTravel * _transitionDirection - start.Offset) * recede);
    }

    private static double SmoothPageFade(double value) => value * value * (3 - 2 * value);
}

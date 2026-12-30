// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;
using PCLLF.Wpf.Motion;
using WindowFigure = PCL.WindowFigure;

namespace PCLLF.Wpf.Glass;

public partial class GlassLauncherView
{
    public const double RailCollapsedWidth = 64;
    public const double RailExpandedWidth = 168;
    public const double RailExpandDelta = RailExpandedWidth - RailCollapsedWidth;
    public const double RailOvershootHeadroom = 12;

    private readonly SpringMotion _railExpandMotion;
    private readonly SpringMotion _navigationMotion;
    private readonly SpringMotion _navSelectionFade;
    // The rail settles with a small overshoot.
    private static readonly SpringParameters RailExpandSpring = new(.4, .78);
    private static readonly int[] NavigationOrder = { 0, 1, 10, 2, 3, 4 };
    private readonly Dictionary<Button, SpringMotion> _navigationHoverMotions = new();
    private bool _railExpanded;
    private readonly RectangleGeometry _railReveal = new();
    private readonly TextBlock[] _railLabels;
    private readonly (FrameworkElement Element, RectangleGeometry Clip)[] _railButtonClips;
    private double _railVisibleWidth = RailCollapsedWidth;
    private bool _railSliding;
    private bool _railPaintedExpanded;
    private double _leftExpansionAllowance;
    private bool _railExpansionAvailable = true;

    public bool IsRailExpanded => _railExpanded;
    public bool IsRailAnimating => _railExpandMotion.IsRunning;
    internal bool ReserveRailInset => IsRailAnimating && LeftExpansionAllowance > 0 && !IsClosing && !IsSplashing;
    public double LeftExpansionAllowance => _leftExpansionAllowance;

    public void SetLeftExpansionAllowance(double allowance)
    {
        double clamped = Math.Max(0, allowance);
        if (Math.Abs(_leftExpansionAllowance - clamped) < .01) return;
        _leftExpansionAllowance = clamped;
        NavigationColumn.Width = clamped > 0 ? new GridLength(RailCollapsedWidth + clamped) : GridLength.Auto;
        ApplyRailExpansion(_railExpandMotion.Value);
        SetAccountPopoverMargin(clamped);
        UpdateWorkspaceSize();
        SyncSurfaceRegions();
        ScheduleLayout();
    }

    internal void SetRailExpansionAvailable(bool available)
    {
        if (_railExpansionAvailable == available) return;
        _railExpansionAvailable = available;
        RailToggleButton.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        if (!available) SetRailExpanded(false, immediate: true);
        UpdateNavigationRows();
    }

    public void SetRailExpanded(bool expanded, bool immediate = false)
    {
        if (expanded && !_railExpansionAvailable) return;
        if (_railExpanded == expanded && !immediate) return;
        _railExpanded = expanded;
        string actionText = expanded ? LauncherText.Get("收起导航栏") : LauncherText.Get("展开导航栏");
        RailToggleButton.ToolTip = actionText;
        AutomationProperties.SetName(RailToggleButton, actionText);
        UpdateRailToolTips();
        _railExpandMotion.Retarget(expanded ? 1 : 0, immediate || ShouldSnapMotion);
        NotifyRegionsChanged();
    }

    private void UpdateRailToolTips()
    {
        bool showTips = !_railExpanded;
        foreach (Button button in new[] { NavLaunch, NavDownload, NavFavorites, NavLink, NavSettings, NavOther, RailToggleButton, AccountButton })
            ToolTipService.SetIsEnabled(button, showTips);
    }

    private static string NavigationTitle(int page) => LauncherText.Get(page switch
    {
        0 => "主页", 1 => "资源中心", 2 => "联机", 3 => "设置", 4 => "更多",
        5 => "选择实例", 6 => "任务管理", 7 => "实例管理", 8 => "资源详情", 9 => "帮助详情", 10 => "收藏",
        _ => "页面选项",
    });

    private void ApplyRailExpansion(double value)
    {
        double maxExtra = _leftExpansionAllowance > 0 ? _leftExpansionAllowance : RailExpandDelta + RailOvershootHeadroom;
        double width = Math.Clamp(RailCollapsedWidth + RailExpandDelta * value, RailCollapsedWidth - 4, RailCollapsedWidth + maxExtra);
        bool sliding = _leftExpansionAllowance > 0 && ((_railExpandMotion?.IsRunning ?? false) || value is not (0 or 1));
        double layoutWidth = sliding ? RailCollapsedWidth + maxExtra : width;
        if (sliding) {
            double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            width = Math.Round(width * dpi) / dpi;
            if (_railSliding && _railPaintedExpanded == _railExpanded && width == _railVisibleWidth &&
                layoutWidth == NavigationSurface.Width) return;
            value = (width - RailCollapsedWidth) / RailExpandDelta;
        }
        _railSliding = sliding;
        _railVisibleWidth = width;
        _railPaintedExpanded = _railExpanded;
        if (NavigationSurface.Width != layoutWidth) NavigationSurface.Width = layoutWidth;
        RailToggleRotation.Angle = 180 * value;
        RailPackShift.X = (width - layoutWidth) / 2;
        ApplyPackLetters(value);
        // Labels: expanding, they follow the growing width one after another from top to bottom (each slides in and
        // settles); collapsing, they all leave quickly in the first part of the travel so the rail shrinks clean.
        for (int index = 0; index < _railLabels.Length; index++)
        {
            TextBlock label = _railLabels[index];
            double progress = _railExpanded
                ? Math.Clamp((value - .14 - .045 * index) / .5, 0, 1)
                : Math.Clamp((value - .5) / .4, 0, 1);
            double remaining = 1 - progress;
            double eased = 1 - remaining * remaining * remaining;
            if (label.Opacity != eased) label.Opacity = eased;
            var shift = (TranslateTransform)label.RenderTransform;
            double x = 14 * (1 - eased);
            if (shift.X != x) shift.X = x;
            Visibility visibility = _railSliding || progress > MotionTokens.VisibilityThreshold ? Visibility.Visible : Visibility.Collapsed;
            if (label.Visibility != visibility) label.Visibility = visibility;
        }
        ApplyAccountCard(value);
        UpdateRailReveal();
        if (IsLoaded) SyncRailRegions();
    }

    private void OnRailSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ReferenceEquals(sender, NavigationSurface)) UpdateRailReveal();
        if (ReferenceEquals(sender, AccountCardSurface)) UpdateAccountReveal();
        SyncRailRegions();
    }

    private void SyncRailRegions()
    {
        if (!IsLoaded || _disposed) return;
        if (_leftExpansionAllowance <= 0 || _farewellActive || _splashActive || _depthActive) {
            SyncSurfaceRegions();
            return;
        }
        // Width, height and the card gap all settle in the same layout pass. Publishing
        // a mix of old and new rectangles briefly moves the native frost off the rail.
        if (!NavigationSurface.IsArrangeValid || !AccountCardSurface.IsArrangeValid || !RailPresentation.IsArrangeValid) {
            if (!_railLayoutPending) {
                _railLayoutPending = true;
                LayoutUpdated += OnRailLayoutUpdated;
            }
            return;
        }
        if (_railLayoutPending) return;
        var regions = GetSurfaceRegions();
        UpdateSurfaceMask(regions);
        NotifyRegionsChanged(regions);
    }

    private bool _railLayoutPending;
    private void OnRailLayoutUpdated(object sender, EventArgs args)
    {
        LayoutUpdated -= OnRailLayoutUpdated;
        _railLayoutPending = false;
        SyncRailRegions();
    }

    private void SettleRailForWindowMotion()
    {
        if (!_railExpandMotion.IsRunning) return;
        _railExpandMotion.Snap(_railExpanded ? 1 : 0);
        NavigationSurface.UpdateLayout(); // Splash and farewell capture the arranged rail as their starting shape.
    }

    private void UpdateRailReveal()
    {
        // Keep the last reveal until WPF arranges the resting width; the native region can
        // be queried synchronously between the Width assignment and that layout pass.
        bool awaitingLayout = ReferenceEquals(RailPresentation.Clip, _railReveal) &&
            !NavigationSurface.IsArrangeValid && Math.Abs(NavigationSurface.ActualWidth - NavigationSurface.Width) > 1;
        if (!_railSliding && !awaitingLayout) {
            if (RailPresentation.Clip is null) return;
            RailPresentation.Clip = null;
            RailPresentationOffset.X = 0;
            RailToggleShift.Y = RailPackShift.Y = 0;
            NavigationSurface.SetPaintWidth(null);
            foreach (var (element, _) in _railButtonClips) element.Clip = null;
            return;
        }
        // The rail is laid out once at maximum width. Slide its left edge and reveal the
        // corresponding part while the right edge stays aligned with the workspace.
        double hidden = NavigationSurface.ActualWidth - _railVisibleWidth;
        RailPresentationOffset.X = hidden;
        double shrink = _railSliding ? _accountHeight - AccountCardCollapsedHeight : 0;
        double visibleHeight = Math.Max(0, NavigationSurface.ActualHeight - shrink);
        RailToggleShift.Y = RailPackShift.Y = -shrink;
        _railReveal.Rect = new Rect(0, 0, _railVisibleWidth, visibleHeight);
        _railReveal.RadiusX = _railReveal.RadiusY = NavigationSurface.CornerRadius.TopLeft;
        if (!ReferenceEquals(RailPresentation.Clip, _railReveal)) RailPresentation.Clip = _railReveal;
        NavigationSurface.SetPaintSize(_railVisibleWidth, visibleHeight);
        foreach (var (element, clip) in _railButtonClips) {
            clip.Rect = new Rect(0, 0, Math.Max(0, element.ActualWidth - hidden), element.ActualHeight);
            if (!ReferenceEquals(element.Clip, clip)) element.Clip = clip;
        }
    }

    private int _styledNavigation = -2;
    private void SetSelectedNavigation(bool immediate)
    {
        int index = Math.Max(0, Array.IndexOf(NavigationOrder, _state.SelectedNavigationId));
        Button[] buttons = [NavLaunch, NavDownload, NavFavorites, NavLink, NavSettings, NavOther];
        TextBlock[] labels = [NavLaunchText, NavDownloadText, NavFavoritesText, NavLinkText, NavSettingsText, NavOtherText];
        Button selected = buttons[index];
        // The account page lives on its own card, outside the rail: while it is open the highlight simply fades out where
        // it is. The next page's highlight then fades in on its item instead of sliding back up from the account.
        if (_workspaceOpen)
        {
            index = -1;
            _navSelectionFade.Retarget(0, immediate);
        }
        else if (selected.ActualHeight > 0 && NavigationButtons.ActualHeight > 0)
        {
            bool hidden = _navSelectionFade.Target < .5;
            NavSelectionPresentation.Height = selected.ActualHeight;
            Rect slot = System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(selected);
            _navigationMotion.Retarget(slot.Top + (slot.Height - selected.ActualHeight) / 2, immediate || hidden);
            _navSelectionFade.Retarget(1, immediate);
        }
        for (int i = 0; i < buttons.Length; i++)
        {
            if (_styledNavigation != -2 && (_styledNavigation == index || (i != index && i != _styledNavigation)))
            {
                if (immediate) UpdateNavigationHover(buttons[i], true);
                continue;
            }
            FontWeight weight = i == index ? FontWeights.Medium : FontWeights.Normal;
            buttons[i].FontWeight = weight;
            labels[i].FontWeight = weight;
            AutomationProperties.SetItemStatus(buttons[i], i == index ? LauncherText.Get("当前页面") : string.Empty);
            buttons[i].SetResourceReference(Control.ForegroundProperty, i == index ? "GlassRailAccentBrush" : "GlassTextBrush");
            UpdateNavigationHover(buttons[i], immediate);
        }
        _styledNavigation = index;
    }

    private void UpdateNavigationHover(Button button, bool immediate = false)
    {
        if (_navigationHoverMotions.TryGetValue(button, out SpringMotion motion))
        {
            bool selected = AutomationProperties.GetItemStatus(button) == LauncherText.Get("当前页面");
            double target = button.IsEnabled && button.IsMouseOver ? (selected ? .45 : 1) : 0;
            motion.Retarget(target, immediate || _state.ReduceMotion || !button.IsLoaded);
        }
    }

    private static void ApplyNavigationHover(Button button, double value)
    {
        double progress = Math.Clamp(value, 0, 1);
        if (button.Template?.FindName("NavHoverLayer", button) is Border layer)
            layer.Opacity = progress;
        if (button.Template?.FindName("NavHoverTranslation", button) is TranslateTransform translation)
            translation.X = progress * 1.5;
    }

    internal void SetPackMode(bool active)
    {
        if (active && RailPackLetters.Children.Count == 0) {
            string caption = LauncherText.Get("整合包模式");
            var face = new Typeface(FontFamily, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
            var elements = System.Globalization.StringInfo.GetTextElementEnumerator(caption);
            while (elements.MoveNext()) {
                var text = new FormattedText(elements.GetTextElement(), System.Globalization.CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight, face, 19, Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip);
                var outline = text.BuildGeometry(new Point());
                outline.Freeze();
                var echo = new Path { Data = outline, StrokeThickness = .8, Opacity = .35,
                    RenderTransform = new TranslateTransform(2.5, 2.5) };
                echo.SetResourceReference(Shape.StrokeProperty, "GlassTextBrush");
                var ink = new Path { Data = outline };
                ink.SetResourceReference(Shape.FillProperty, "GlassTextBrush");
                RailPackLetters.Children.Add(new Grid {
                    Width = text.WidthIncludingTrailingWhitespace, Height = text.Height,
                    RenderTransform = new TranslateTransform(), Children = { echo, ink }
                });
            }
            AutomationProperties.SetName(RailPackMode, caption);
            ApplyPackLetters((_railVisibleWidth - RailCollapsedWidth) / RailExpandDelta);
        }
        RailPackMode.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyPackLetters(double expansion)
    {
        int count = RailPackLetters.Children.Count;
        if (count == 0) return;
        // Both directions meet at zero opacity. Scrubbing the rail spring also reverses the stagger.
        RailPackTurn.Angle = expansion >= .5 ? 0 : -90;
        double reveal = Math.Clamp((Math.Abs(expansion - .5) - .025) / .475, 0, 1);
        for (int i = 0; i < count; i++) {
            double delay = .65 * i / Math.Max(1, count - 1);
            double t = Math.Clamp((reveal - delay) / .35, 0, 1);
            var letter = RailPackLetters.Children[i];
            letter.Opacity = t * t * (3 - 2 * t);
            ((TranslateTransform)letter.RenderTransform).Y = 5 * (1 - letter.Opacity);
        }
    }

    private (int Active, int Limit) _downloadThreads;
    private SpringMotion _downloadPop;

    internal void SetDownloadThreads(int active, int limit)
    {
        if (_downloadThreads == (active, limit)) return;
        _downloadThreads = (active, limit);
        if (limit <= 0) {
            DownloadThreads.Visibility = Visibility.Collapsed;
            ThreadFigure.Data = null;
            AutomationProperties.SetName(DownloadThreads, "");
            _downloadPop?.Snap(1);
            return;
        }
        DownloadThreads.Visibility = Visibility.Visible;
        ThreadFigure.Data = WindowFigure.Create(ThreadFigure, active.ToString(), "/" + limit, "", classic: true);
        AutomationProperties.SetName(DownloadThreads, $"{ThreadCaption.Text} {active} / {limit}");
        if (!ShouldSnapMotion && IsLoaded) {
            _downloadPop ??= new SpringMotion(this, 1, v => DownloadThreadsPop.ScaleX = DownloadThreadsPop.ScaleY = v,
                new SpringParameters(.28, .55));
            _downloadPop.Snap(1.055);
            _downloadPop.Retarget(1);
        }
    }

    internal void UpdateNavigationRows()
    {
        if (ActualHeight <= 0) return;
        // Reserve the expanded account card even while collapsed. The spring only moves
        // the bottom controls, so navigation rows stay still throughout the transition.
        static double Vertical(Thickness value) => value.Top + value.Bottom;
        double available = ActualHeight - Vertical(WorkspaceGrid.Margin) - Vertical(NavigationSurface.BorderThickness)
            - NavigationRailContent.RowDefinitions[0].Height.Value - Vertical(NavigationViewport.Margin) - AccountCardGap
            - (_railExpansionAvailable
                ? AccountCardExpandedHeight + RailToggleButton.Height + Vertical(RailToggleButton.Margin)
                : AccountCardCollapsedHeight);
        int count = 0;
        foreach (UIElement child in NavigationButtons.Children)
            if (child is Button { Visibility: Visibility.Visible }) count++;

        // Below the minimum target size let the navigation list scroll, keeping the toggle fixed.
        const double minRow = 36;
        // Keep the same rounding allowance when the last row has to scroll.
        // Otherwise independent DPI rounding can put it a pixel over the toggle.
        double viewportBudget = Math.Max(0, available - 2);
        double height = Math.Clamp(Math.Floor(viewportBudget / Math.Max(1, count)), minRow, (double)Resources["WorkspaceNavRowHeight"]);
        NavigationViewport.MaxHeight = viewportBudget < count * minRow ? viewportBudget : double.PositiveInfinity;
        foreach (UIElement child in NavigationButtons.Children)
        {
            if (child is not Button button) continue;
            button.Height = Math.Min(42, height);
            var row = NavigationButtons.RowDefinitions[Grid.GetRow(button)];
            var size = new GridLength(button.Visibility == Visibility.Visible ? height : 0);
            if (row.Height != size) row.Height = size;
        }
    }
}

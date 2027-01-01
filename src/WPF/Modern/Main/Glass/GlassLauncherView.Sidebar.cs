// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;
using System.Windows.Threading;
using PCLLF.Wpf.Motion;

namespace PCLLF.Wpf.Glass;

public partial class GlassLauncherView
{
    private readonly SpringMotion _railMotion;
    private readonly SpringMotion _sidebarSelectionMotion;
    private bool _sidebarSelectionVisible;
    // Sidebar selection: a slightly underdamped spring so the overlay settles softly on the new row.
    private static readonly SpringParameters SelectionSpring = new(.3, .82);
    private string _sidebarSignature = string.Empty;
    private int _sidebarSelectedIndex = -1;
    private bool _hasSidebar;

    private void ApplySidebarLayout()
    {
        bool home = _shownSidebar.Home;
        SecondaryTitleText.Text = home ? LauncherText.Get("主页") : NavigationTitle(_shownSidebar.Page);
        SecondaryTitleText.FontSize = home ? 24 : 20;
        // On the home page the player stands in for the title: their head, name and how they sign in.
        HomeIdentity.Visibility = home ? Visibility.Visible : Visibility.Collapsed;
        SecondaryTitleText.Visibility = home ? Visibility.Hidden : Visibility.Visible;
        Visibility homeVisibility = home ? Visibility.Visible : Visibility.Hidden;
        PrimaryCard.Visibility = SelectInstanceButton.Visibility = InstanceSettingsButton.Visibility = ExpandButtonContainer.Visibility = homeVisibility;
        PrimaryCard.IsHitTestVisible = home;
        SecondaryContent.RowDefinitions[2].Height = new GridLength(home ? 52 : 12);
        ApplyExpansion(_expansionMotion.Value);
        ApplyRail(_railMotion.Value);
        WorkspaceHint.Visibility = home || _hasSidebar ? Visibility.Hidden : Visibility.Visible;
        SideRail.IsHitTestVisible = _hasSidebar && !home;
    }

    private UIElement _sidebarCustom;
    private global::PCL.GlassTideProgress _sidebarTide;

    internal void SetSidebarProgress(double? progress)
    {
        if (_sidebarLeaving) { _pendingSidebarProgress = () => SetSidebarProgress(progress); return; }
        if (_sidebarTide is null)
        {
            if (!progress.HasValue || SecondarySurface.Child is not Grid card) return;
            _sidebarTide = new global::PCL.GlassTideProgress(SecondarySurface.CornerRadius.TopLeft)
            {
                BackgroundOnly = true,
                Margin = new Thickness(-card.Margin.Left, 0, -card.Margin.Right, 0)
            };
            Grid.SetRowSpan(_sidebarTide, card.RowDefinitions.Count);
            card.Children.Insert(0, _sidebarTide);
        }
        _sidebarTide.Update(progress.HasValue, progress, string.Empty);
    }

    /// <summary>
    /// Page-specific content shown in the sidebar below its rows (for example the task manager's progress and rates).
    /// Pass null to remove it.
    /// </summary>
    public void SetSidebarCustom(UIElement custom)
    {
        if (_sidebarLeaving) { _pendingSidebarCustom = () => SetSidebarCustom(custom); return; }
        if (ReferenceEquals(_sidebarCustom, custom)) return;
        if (_sidebarCustom is not null) SidebarPanel.Children.Remove(_sidebarCustom);
        _sidebarCustom = custom;
        // Custom content is sized to the visible sidebar, so the sidebar itself must not scroll (it would only nudge it).
        SidebarScroller.VerticalScrollBarVisibility = custom is null ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        // Custom content may fill the sidebar: it is at least as tall as the visible area.
        if (custom is FrameworkElement fill && fill.ReadLocalValue(MinHeightProperty) == DependencyProperty.UnsetValue)
            fill.SetBinding(MinHeightProperty, new System.Windows.Data.Binding(nameof(ScrollViewer.ViewportHeight)) { Source = SidebarScroller });
        if (custom is not null) SidebarPanel.Children.Add(custom);
        UpdateSidebarAvailability();
    }

    public void SetSidebar(IEnumerable<GlassSidebarItem> items)
    {
        GlassSidebarItem[] list = (items ?? Enumerable.Empty<GlassSidebarItem>()).ToArray();
        if (_sidebarLeaving)
        {
            _pendingSidebarRows = () => ApplySidebarRows(list);
            if (list.Length > 0) ReleaseTitles();
            return;
        }
        ApplySidebarRows(list);
    }

    private void ApplySidebarRows(GlassSidebarItem[] list)
    {
        // Selection within the same rows controls the direction of the right-page transition.
        string signature = string.Join("\u001f", list.Select(item => item.Label));
        int selected = Array.FindIndex(list, item => item.IsSelected);
        bool newSection = signature != _sidebarSignature;
        if (!newSection && selected >= 0 && _sidebarSelectedIndex >= 0 && selected != _sidebarSelectedIndex)
            _pageDirection = selected > _sidebarSelectedIndex ? 1 : -1;
        _sidebarSignature = signature;
        _sidebarSelectedIndex = selected;

        // An empty interim list (the original left page swapping) is not the new section arriving.
        if (newSection && list.Length > 0) ReleaseTitles();
        if (!newSection && TryUpdateSidebarRows(list))
        {
            UpdateSidebarAvailability();
            UpdateSidebarSelection(ShouldSnapMotion);
            return;
        }
        SidebarPanel.Children.Clear();
        bool first = true;
        foreach (GlassSidebarItem item in list)
        {
            SidebarPanel.Children.Add(item.IsHeader ? SidebarHeader(item, first) : SidebarRow(item));
            first = false;
        }
        if (_sidebarCustom is not null) SidebarPanel.Children.Add(_sidebarCustom);
        UpdateSidebarAvailability();
        ScheduleLayout();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => UpdateSidebarSelection(ShouldSnapMotion)));
    }

    // A change of selection need not detach every button, focus scope and hover animation.
    // Keep the incoming actions even when two different contexts look identical.
    private sealed class SidebarEntry : Grid
    {
        internal GlassSidebarItem Item;
        internal TextBlock Label;

        internal bool Matches(GlassSidebarItem next)
        {
            if (Item.Label != next.Label || Item.IconData != next.IconData || Item.Image != next.Image ||
                Item.ToolTip != next.ToolTip || Item.IsEnabled != next.IsEnabled || Item.IsCommand != next.IsCommand ||
                (Item.ContextRequested is null) != (next.ContextRequested is null) ||
                Item.Actions.Count != next.Actions.Count) return false;
            for (int i = 0; i < Item.Actions.Count; i++)
                if (Item.Actions[i].IconData != next.Actions[i].IconData || Item.Actions[i].ToolTip != next.Actions[i].ToolTip)
                    return false;
            return true;
        }

        internal void Rebind(GlassSidebarItem next)
        {
            if (Item.IsSelected != next.IsSelected)
            {
                Tag = next.IsSelected ? SelectedRowTag : null;
                if (!next.IsCommand)
                {
                    if (next.IsSelected) Label.SetResourceReference(TextBlock.ForegroundProperty, "GlassAccentBrush");
                    else Label.ClearValue(TextBlock.ForegroundProperty);
                }
            }
            Item = next;
        }
    }

    private bool TryUpdateSidebarRows(GlassSidebarItem[] items)
    {
        if (_sidebarCustom != null || items.Length == 0 || SidebarPanel.Children.Count != items.Length) return false;
        for (int i = 0; i < items.Length; i++)
        {
            var child = SidebarPanel.Children[i];
            var item = items[i];
            if (item.IsHeader)
            {
                if (item.HeaderContent != null || child is not TextBlock caption || caption.Text != item.Label) return false;
            }
            else if (child is not SidebarEntry row || !row.Matches(item)) return false;
        }
        for (int i = 0; i < items.Length; i++)
            if (SidebarPanel.Children[i] is SidebarEntry row) row.Rebind(items[i]);
        return true;
    }

    // iOS-style spring for the sidebar flip: response 0.42 s, damping 0.8 (a short, soft settle with a hint of overshoot).
    private static readonly SpringParameters SidebarFlipSpring = new(.42, .8);
    private readonly ScaleTransform _sidebarFlipScale = new();
    private readonly TranslateTransform _sidebarFlipOffset = new();
    private SpringMotion? _sidebarFlipMotion;
    private (bool Home, int Page) _shownSidebar = (true, 0);
    private (bool Home, int Page) RequestedSidebar => (_state.IsHome, _state.IsHome ? 0 : _state.SelectedNavigationId);
    private bool _sidebarLeaving;
    private DispatcherOperation _sidebarSwap;
    private Action _pendingSidebarRows, _pendingSidebarCustom, _pendingSidebarProgress;
    private double _sidebarFlipOpacity = 1, _secondaryWorkspaceOpacity = 1;

    private void ClearPendingSidebar() =>
        _pendingSidebarRows = _pendingSidebarCustom = _pendingSidebarProgress = null;

    private void StartSidebarFlip()
    {
        bool immediate = ShouldSnapMotion || !IsVisible || !MotionPreferences.AllowsAnimation;
        if (RequestedSidebar == _shownSidebar)
        {
            if (_sidebarLeaving)
            {
                _sidebarSwap?.Abort();
                _sidebarSwap = null;
                ClearPendingSidebar();
                _sidebarLeaving = false;
                UpdateSidebarInput();
                _sidebarFlipMotion?.Retarget(0, immediate);
            }
            else if (immediate) _sidebarFlipMotion?.Snap(0);
            return;
        }
        if (immediate)
        {
            PresentSidebar();
            _sidebarFlipMotion?.Snap(0);
            return;
        }
        if (_sidebarLeaving) return; // The pending replacement follows the latest destination.
        _sidebarLeaving = true;
        UpdateSidebarInput();
        _sidebarFlipMotion ??= new SpringMotion(this, 0, ApplySidebarFlip, SidebarFlipSpring) { MaxFrameSeconds = TransitionFrameCap };
        // An interrupted entrance exits back toward its current edge.
        double direction = Math.Abs(_sidebarFlipMotion.Value) > MotionTokens.VisibilityThreshold ? Math.Sign(_sidebarFlipMotion.Value) : -_pageDirection;
        _sidebarFlipMotion.Retarget(direction);
    }

    private void ApplySidebarFlip(double value)
    {
        double progress = Math.Clamp(value / PageExitEnd, -1, 1);
        double opacity = 1 - SmoothPageFade(Math.Abs(progress));
        _sidebarFlipOffset.Y = PageRise * progress;
        _sidebarFlipScale.ScaleX = _sidebarFlipScale.ScaleY = MotionTokens.RevealScale + (1 - MotionTokens.RevealScale) * opacity;
        _sidebarFlipOpacity = opacity;
        ApplySecondarySurfaceOpacity();
        if (_sidebarLeaving && opacity == 0 && _sidebarSwap is null)
            _sidebarSwap = Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
            {
                _sidebarSwap = null;
                if (_disposed || !_sidebarLeaving) return;
                PresentSidebar();
                _sidebarFlipMotion!.Snap(PageExitEnd * _pageDirection);
                _sidebarFlipMotion.Retarget(0, ShouldSnapMotion);
            }));
    }

    private void ApplySecondarySurfaceOpacity() => SecondarySurface.Opacity = _sidebarFlipOpacity * _secondaryWorkspaceOpacity;

    private void PresentSidebar()
    {
        _sidebarSwap?.Abort();
        _sidebarSwap = null;
        var pending = (Rows: _pendingSidebarRows, Custom: _pendingSidebarCustom, Progress: _pendingSidebarProgress);
        ClearPendingSidebar();
        _sidebarLeaving = false;
        _shownSidebar = RequestedSidebar;
        ApplySidebarLayout();
        pending.Custom?.Invoke();
        pending.Rows?.Invoke();
        pending.Progress?.Invoke();
        UpdateSidebarInput();
    }

    private void UpdateSidebarInput()
    {
        bool enabled = !_workspaceOpen && !_sidebarLeaving;
        SecondaryContent.IsHitTestVisible = enabled;
        KeyboardNavigation.SetTabNavigation(SecondaryContent, enabled ? KeyboardNavigationMode.Continue : KeyboardNavigationMode.None);
        if (!enabled && SecondaryContent.IsKeyboardFocusWithin) Keyboard.ClearFocus();
    }

    private const string SelectedRowTag = "SidebarSelectedRow";

    // Category caption: small secondary text that groups the rows below it (Fluent NavigationView header style).
    private FrameworkElement SidebarHeader(GlassSidebarItem item, bool first)
    {
        if (item.HeaderContent is not null) return item.HeaderContent;
        var caption = new TextBlock
        {
            Text = item.Label ?? string.Empty, FontSize = 12, Margin = new Thickness(12, first ? 2 : 10, 12, 4),
            TextTrimming = TextTrimming.CharacterEllipsis, Style = (Style)Resources["GlassText"],
        };
        caption.SetResourceReference(TextBlock.ForegroundProperty, "GlassSecondaryTextBrush");
        AutomationProperties.SetHeadingLevel(caption, AutomationHeadingLevel.Level3);
        return caption;
    }

    private FrameworkElement SidebarRow(GlassSidebarItem item)
    {
        var button = new Button
        {
            Style = (Style)Resources["GlassButton"],
            Height = SidebarRowLayout.Height,
            MinHeight = SidebarRowLayout.Height,
            Padding = new Thickness(SidebarRowLayout.HorizontalInset, SidebarRowLayout.VerticalInset,
                SidebarRowLayout.HorizontalInset, SidebarRowLayout.VerticalInset),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            IsEnabled = item.IsEnabled,
            ToolTip = SidebarRowLayout.Hint(item.Label, item.ToolTip),
        };
        AutomationProperties.SetName(button, item.Label ?? string.Empty);
        AutomationProperties.SetHelpText(button, item.ToolTip ?? string.Empty);
        var contents = new StackPanel { Orientation = Orientation.Horizontal };
        if (item.Image != null)
        {
            contents.Children.Add(new Image { Source = item.Image, Width = 17, Height = 17, Margin = new Thickness(0, 0, 10, 0), Stretch = Stretch.Uniform });
        }
        else if (SidebarGlyph(item.IconData, SidebarRowLayout.IconSize) is Path path)
        {
            path.Margin = new Thickness(0, 0, SidebarRowLayout.IconSpacing, 0);
            contents.Children.Add(path);
        }
        var label = new TextBlock { Text = item.Label ?? string.Empty, FontSize = item.IsCommand ? SidebarRowLayout.CommandSize : SidebarRowLayout.LabelSize, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Style = (Style)Resources["GlassText"] };
        if (item.IsCommand) label.SetResourceReference(TextBlock.ForegroundProperty, "GlassSecondaryTextBrush");
        else if (item.IsSelected) label.SetResourceReference(TextBlock.ForegroundProperty, "GlassAccentBrush");
        contents.Children.Add(label);
        button.Content = contents;
        var row = new SidebarEntry { Item = item, Label = label, Margin = new Thickness(0, 0, 0, 2), Tag = item.IsSelected ? SelectedRowTag : null };
        button.Click += (_, _) => row.Item.Invoked?.Invoke();
        if (item.ContextRequested != null)
            button.MouseRightButtonUp += (_, args) => { args.Handled = true; row.Item.ContextRequested?.Invoke(button); };
        row.Children.Add(button);
        if (item.Actions.Count > 0)
        {
            // Accessories (refresh, configure) appear while the row is hovered or keyboard-focused, like the original list.
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, SidebarRowLayout.AccessoryInset, 0), Opacity = 0 };
            for (int i = 0; i < item.Actions.Count; i++)
            {
                int index = i;
                var action = item.Actions[index];
                var accessory = new Button { Style = (Style)Resources["GlassCircleButton"], Width = SidebarRowLayout.AccessorySize, Height = SidebarRowLayout.AccessorySize, MinHeight = SidebarRowLayout.AccessorySize, Padding = new Thickness(6), ToolTip = action.ToolTip, Content = SidebarGlyph(action.IconData, SidebarRowLayout.AccessoryIcon) };
                AutomationProperties.SetName(accessory, $"{item.Label}：{action.ToolTip}");
                accessory.Click += (_, _) => {
                    var current = row.Item.Actions[index];
                    if (current.TargetInvoked is { } invoke) invoke(accessory);
                    else current.Invoked?.Invoke();
                };
                actions.Children.Add(accessory);
            }
            row.Children.Add(actions);
            void Reveal() => actions.Opacity = SidebarRowLayout.RevealAccessory(row.IsMouseOver, row.IsKeyboardFocusWithin) ? 1 : 0;
            row.MouseEnter += (_, _) => Reveal();
            row.MouseLeave += (_, _) => Reveal();
            row.IsKeyboardFocusWithinChanged += (_, _) => Reveal();
        }
        return row;
    }

    private static Path SidebarGlyph(string data, double size)
    {
        Geometry geometry = GetCachedGlyph(data);
        if (geometry == null) return null;
        var path = new Path { Data = geometry, Width = size, Height = size, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
        path.SetResourceReference(Shape.FillProperty, "GlassTextBrush");
        return path;
    }

    private void UpdateSidebarAvailability()
    {
        _hasSidebar = SidebarPanel.Children.Count > 0;
        WorkspaceHint.Visibility = _hasSidebar || _shownSidebar.Home ? Visibility.Hidden : Visibility.Visible;
        if (_hasSidebar && !_shownSidebar.Home) SideRail.Visibility = Visibility.Visible;
        SideRail.IsHitTestVisible = _hasSidebar && !_shownSidebar.Home;
        _railMotion.Retarget(_hasSidebar ? 1 : 0, ShouldSnapMotion || _sidebarFlipMotion?.IsRunning == true);
    }

    private void ApplyRail(double value)
    {
        double p = Math.Clamp(value, 0, 1);
        RailTranslation.X = 0;
        RailTranslation.Y = -MotionTokens.RailTravel * (1 - p);
        SideRail.Opacity = p;
        SideRail.Visibility = _shownSidebar.Home || p < MotionTokens.VisibilityThreshold && !_hasSidebar ? Visibility.Hidden : Visibility.Visible;
    }

    private void UpdateSidebarSelection(bool immediate)
    {
        if (_disposed) return;
        FrameworkElement selected = SidebarPanel.Children.OfType<FrameworkElement>().FirstOrDefault(row => Equals(row.Tag, SelectedRowTag));
        if (selected is null || selected.ActualHeight <= 0)
        {
            _sidebarSelectionVisible = false;
            SidebarSelection.Opacity = 0;
            return;
        }
        // Layout offset, not TranslatePoint: rows may still carry their entrance rise (a render transform).
        double target = VisualTreeHelper.GetOffset(selected).Y + VisualTreeHelper.GetOffset(SidebarPanel).Y;
        SidebarSelection.Height = selected.ActualHeight;
        // The first appearance lands in place; later changes slide on the spring.
        _sidebarSelectionMotion.Retarget(target, immediate || !_sidebarSelectionVisible);
        _sidebarSelectionVisible = true;
        SidebarSelection.Opacity = 1;
    }
}

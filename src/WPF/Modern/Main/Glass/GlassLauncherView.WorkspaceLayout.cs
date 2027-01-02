// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Windows;
using System.Windows.Media;
using PCLLF.Wpf.Motion;

namespace PCLLF.Wpf.Glass;

public partial class GlassLauncherView
{
    private const double CompactWorkspaceWidth = 900, StandardWorkspaceWidth = 960;
    private bool IsCompactViewport => ActualWidth - _leftExpansionAllowance < StandardWorkspaceWidth;
    private double WorkspaceWidthProgress => ActualWidth <= 0 ? 1 : Math.Clamp(
        (ActualWidth - _leftExpansionAllowance - CompactWorkspaceWidth) / (StandardWorkspaceWidth - CompactWorkspaceWidth), 0, 1);
    internal const double FloatingActionRightInset = 24;
    private double WorkspaceInset => 16 + 8 * WorkspaceWidthProgress;

    private double Radius(string resource) => ((CornerRadius)Resources[resource]).TopLeft;

    private double SecondaryWidth(bool wide) => wide ? 284 + 20 * WorkspaceWidthProgress : 230 + 24 * WorkspaceWidthProgress;

    private readonly ScaleTransform _secondaryWidthScale = new();
    // Undo the width stretch for what the glass holds, so text and icons keep their shape while the edge moves.
    private readonly ScaleTransform _secondaryContentUnstretch = new(), _accountContentUnstretch = new();
    private readonly TranslateTransform _mainColumnWidthOffset = new();
    private SpringMotion _columnMotion;
    private double _columnTarget = double.NaN;

    private void SetSecondaryColumnWidth(double width, bool animate)
    {
        if (Math.Abs(_columnTarget - width) < .01) return;
        double current = _columnMotion?.Value ?? SecondaryColumn.Width.Value;
        _columnTarget = width;
        // Lay the columns out once. Render transforms keep the sidebar edge and right page aligned as it moves.
        SecondaryColumn.Width = new GridLength(width);
        if (!animate)
        {
            if (_columnMotion is not null) _columnMotion.Snap(width);
            else ApplySecondaryColumnWidth(width);
            return;
        }
        _columnMotion ??= new SpringMotion(this, current, ApplySecondaryColumnWidth, SidebarFlipSpring) { MaxFrameSeconds = TransitionFrameCap };
        _columnMotion.Retarget(width);
        ApplySecondaryColumnWidth(_columnMotion.Value);
    }

    private void ApplySecondaryColumnWidth(double width)
    {
        double offset = width - _columnTarget;
        double surfaceWidth = _columnTarget - SecondarySurface.Margin.Left - SecondarySurface.Margin.Right;
        double scale = 1 + offset / Math.Max(1, surfaceWidth);
        _secondaryWidthScale.ScaleX = scale;
        _mainColumnWidthOffset.X = AccountSceneTranslation.X = offset;
        // Only the glass stretches. Its contents are scaled back about their left edge, and their layout width follows
        // the moving edge (a negative right margin lets them grow past the target slot), so nothing jumps to its final
        // position on the first frame. Only the sidebar re-lays out; the page column keeps its one layout pass.
        double unstretch = 1 / Math.Max(.05, scale);
        _secondaryContentUnstretch.ScaleX = _accountContentUnstretch.ScaleX = unstretch;
        // SecondaryContent scales about its RenderTransformOrigin (.5): shift the centre back to its left edge.
        _secondaryContentUnstretch.CenterX = -SecondaryContent.RenderTransformOrigin.X * SecondaryContent.ActualWidth;
        double extra = Math.Abs(offset) < .5 ? 0 : Math.Round(offset);
        SetRightMargin(SecondaryContent, SecondaryContentInset - extra);
        SetRightMargin(AccountSideHost, -extra);
    }

    private const double SecondaryContentInset = 12;

    private static void SetRightMargin(FrameworkElement element, double right)
    {
        Thickness margin = element.Margin;
        if (Math.Abs(margin.Right - right) < .5) return;
        element.Margin = new Thickness(margin.Left, margin.Top, right, margin.Bottom);
    }

    private void UpdateWorkspaceSize()
    {
        double inset = WorkspaceInset;
        // Keep the content width stable when the floating actions appear.
        double right = FloatingActionRightInset + PCL.GlassFloatingAction.Diameter + 8 - WorkspaceGrid.Margin.Right - BodyFrame.BorderThickness.Right;
        var margin = new Thickness(inset, 0, right, 24);
        if (MainContentGrid.Margin != margin) MainContentGrid.Margin = margin;
        SetRightMargin(AccountSceneHost, right);
        SetSecondaryColumnWidth(SecondaryWidth(_state.IsHome || _workspaceOpen), animate: false);
        UpdateHeaderLayout();
    }

    private void UpdateHeaderLayout()
    {
        bool hasPageHeading = !_state.IsHome;
        double inset = WorkspaceInset;
        var height = new GridLength(hasPageHeading ? 88 : 60);
        if (PageHeaderRow.Height != height) PageHeaderRow.Height = height;
        var alignment = hasPageHeading ? VerticalAlignment.Top : VerticalAlignment.Center;
        if (PageHeading.VerticalAlignment != alignment) PageHeading.VerticalAlignment = alignment;
        // Page headings share one baseline below the caption while retaining its click area.
        var margin = new Thickness(inset, hasPageHeading ? 40 : 0, 100, 0);
        if (PageHeading.Margin != margin) PageHeading.Margin = margin;
    }
}

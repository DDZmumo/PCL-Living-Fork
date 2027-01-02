// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace PCLCS;

public sealed partial class ResourcePageController<TInstance, TEntry, TOnline> {
    private bool toolbarLayoutActive;
    private void ApplyResourceLayout() {
        View.CardList.Title = " ";
        if (View.SortHeader is not null) {
            View.SortHeader.Margin = View.ToolbarWrapsContent ? new Thickness(0, 0, 0, 3) : new Thickness(15, 13, 15, 0);
            View.PanFilter.Margin = new Thickness(0);
            View.PanResourceList.Margin = View.ToolbarWrapsContent ? new Thickness(4, 0, 4, 0) : new Thickness(20, 7, 18, 22);
        } else {
            View.PanFilter.Margin = new Thickness(15, 13, 0, 0);
            View.PanResourceList.Margin = new Thickness(20, 48, 18, 22);
        }
        if (View.SortControl is not null) {
            View.SortControl.IsEnabled = true;
            View.SortControl.ToolTip = SortToolTip;
        }
        RefreshResourceToolbar();
    }

    public void RefreshResourceToolbar() {
        if (View.ToolbarWrapsContent) return;
        Grid grid = View.PanManageButtons;
        if (toolbarLayoutActive || grid.ActualWidth <= 0) return;
        toolbarLayoutActive = true;
        try {
            // These are the resource toolbar MyButton children, in XAML order.
            List<FrameworkElement> buttons = new[] { View.BtnOpenFolder.Element, View.BtnImportFile.Element,
                View.BtnDownload.Element, View.BtnSelectAll.Element, View.BtnBackupAll.Element }
                .Where(button => button.Visibility == Visibility.Visible).ToList();
            // Measure the translated captions before assigning columns. A short label like
            // Select all should not take as much space as a long installation command.
            foreach (var button in buttons) button.Measure(new Size(double.PositiveInfinity, 35));
            int columns = 1;
            for (int candidate = Math.Min(buttons.Count, grid.ColumnDefinitions.Count); candidate >= 1; candidate--) {
                double[] widths = new double[candidate];
                for (int index = 0; index < buttons.Count; index++) {
                    FrameworkElement button = buttons[index];
                    widths[index % candidate] = Math.Max(widths[index % candidate], button.DesiredSize.Width);
                }
                if (widths.Sum() <= grid.ActualWidth) { columns = candidate; break; }
            }
            for (int index = 0; index < grid.ColumnDefinitions.Count; index++) {
                grid.ColumnDefinitions[index].SharedSizeGroup = null;
                grid.ColumnDefinitions[index].Width = index < columns ? GridLength.Auto : new GridLength(0);
            }
            grid.RowDefinitions.Clear();
            int rowCount = (int)Math.Ceiling(buttons.Count / (double)columns);
            for (int index = 0; index < rowCount; index++) grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(45) });
            for (int index = 0; index < buttons.Count; index++) {
                Grid.SetColumn(buttons[index], index % columns);
                Grid.SetRow(buttons[index], index / columns);
                buttons[index].Height = 35;
                buttons[index].VerticalAlignment = VerticalAlignment.Top;
            }
            grid.Height = Math.Max(35, rowCount * 45 - 10);
        } finally { toolbarLayoutActive = false; }
    }

}

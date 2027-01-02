// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using PCLCS;

namespace PCL;

public static partial class ModLauncherUpdate
{
    private static void RefreshDeferredUpdateButton() => ModMain.FrmMain?.RefreshGlassShell();

    internal sealed class UpdatePromptView : StackPanel, IGlassDialogContent
    {
        public double PreferredWidth => 570;
        internal readonly ComboBox SourcePicker = new() {
            Style = GlassDialogControls.Style("GlassPresentationComboBox"),
            Width = 240, Height = 30, MinHeight = 30, HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(18, 0, 0, 0)
        };
        internal UpdateSource SelectedSource => SourcePicker.SelectedIndex == 1 ? UpdateSource.GitHub : UpdateSource.Cnb;

        internal UpdatePromptView(string Tag, UpdateSource Source)
        {
            Children.Add(new TextBlock {
                Style = GlassDialogControls.Style("GlassPresentationTextStyle"), Text = UpdateVersionText(Tag),
                Margin = new Thickness(2, 0, 2, 18), LineHeight = 24
            });
            SourcePicker.Items.Add(LauncherText.Get("CNB（国内）"));
            SourcePicker.Items.Add("GitHub Releases");
            SourcePicker.SelectedIndex = (int)Source;
            AutomationProperties.SetName(SourcePicker, LauncherText.Get("本次下载源"));
            var row = new DockPanel { Margin = new Thickness(2, 0, 2, 16) };
            row.Children.Add(new TextBlock {
                Style = GlassDialogControls.Style("GlassPresentationTextStyle"),
                Text = LauncherText.Get("本次下载源"), VerticalAlignment = VerticalAlignment.Center
            });
            row.Children.Add(SourcePicker);
            Children.Add(row);
            var note = new TextBlock {
                Text = LauncherText.Get("下载源选择仅本次生效。下载并校验完成后，启动器将自动替换并重新启动。"),
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 2, 0)
            };
            note.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary");
            Children.Add(note);
        }
    }
}

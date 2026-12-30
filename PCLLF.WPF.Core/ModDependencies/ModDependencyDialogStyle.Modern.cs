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
using System.Windows.Media;

namespace PCLCS;

internal static class ModDependencyDialogStyle {
    internal const double GraphNodeWidth = 200;
    internal static bool HasGraphLead => true;
    // Keep the dialog wide enough for all three lanes even when one is empty.
    internal static double GraphWidth(double canvasWidth) => Math.Max(900, canvasWidth + 84);

    internal const double CheckWidth = 900, CheckMinHeight = 260, CheckMaxHeight = 580, CheckHeaderHeight = 120;
    internal const string PrimaryText = "GlassPresentationText", SecondaryText = "GlassPresentationSecondary";

    internal static void StyleChoice(RadioButton radio) =>
        radio.SetResourceReference(FrameworkElement.StyleProperty, "GlassPresentationRadioBox");

    internal static FrameworkElement CheckSummary(string title, IEnumerable<string> actions, bool fixable, bool canDisable) {
        ModDependencyTone tone = fixable ? ModDependencyTone.Caution : ModDependencyTone.Danger;
        return ModDependencyVisuals.Lead("!", tone, title, actions.Select(action => ModDependencyVisuals.Chip(action, tone)),
            canDisable ? "只列出模拟检查后未发现新增依赖问题的方案，确认后将再次检查。" :
            fixable ? "可补全、可启用的前置能由启动器处理，其余问题需要手动调整。" : null);
    }

    internal static Border FindingCard(ImageSource? icon, string? title, string? reason, bool warning, string? path) =>
        ModDependencyVisuals.Card(icon, title, reason, warning ? ModDependencyTone.Danger : ModDependencyTone.Accent, null, path);
}

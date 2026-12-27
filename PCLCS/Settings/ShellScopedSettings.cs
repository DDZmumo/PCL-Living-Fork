// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Collections.Generic;

namespace PCLCS;

/// <summary>
/// Preserve the existing Glass-prefixed storage keys for workbench preferences.
/// Unprefixed values still supply the first-run migration defaults.
/// </summary>
public static class ShellScopedSettings
{
    public const string WorkbenchPrefix = "Glass";

    /// <summary>The appearance and home display preferences stored with the workbench prefix.</summary>
    public static readonly IReadOnlyList<string> Keys = [
        "UiPanelOpacity", "UiLauncherTheme", "UiLauncherTransparent",
        "UiBackgroundMode", "UiBackgroundColorful", "UiBackgroundOpacity", "UiBackgroundBlur", "UiBackgroundSuit",
        "UiCustomType", "UiCustomPreset", "UiCustomNet", "LaunchRecentWorlds",
        "UiMusicVolume", "UiMusicRandom", "UiMusicRepeatOne", "UiMusicAuto", "UiMusicStart", "UiMusicStop",
        "UiMusicVisualizerEnabled", "UiMusicVisualizerStyle"
    ];

    private static readonly HashSet<string> Scoped = new(Keys, StringComparer.Ordinal);

    public static bool IsScoped(string key) => Scoped.Contains(key);

    /// <summary>The workbench's own copy of <paramref name="key"/>.</summary>
    public static string WorkbenchKey(string key) => WorkbenchPrefix + key;
}

// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
namespace PCL;

/// <summary>Persistence contract for the workbench's primary navigation placement.</summary>
internal static class GlassNavigationPlacement
{
    internal const string SettingKey = "UiGlassNavigationPlacement";
    internal const int Sidebar = 0;
    internal const int TopBar = 1;

    internal static bool TopBarSelected => Settings.Get<int>(SettingKey) == TopBar;
}

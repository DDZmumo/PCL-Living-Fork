// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
namespace PCL;

/// <summary>Persistence contract for the workbench's primary navigation placement.</summary>
internal static class GlassNavigationPlacement
{
    internal const string SettingKey = "UiGlassNavigationPlacement";
    internal const string IntegrationSettingKey = "UiGlassNavigationIntegration";
    internal const int Sidebar = 0;
    internal const int TopBar = 1;
    internal const int Independent = 0;
    internal const int Integrated = 1;
    internal const int IntegratedWithDivider = 2;

    internal static bool TopBarSelected => Settings.Get<int>(SettingKey) == TopBar;
    internal static int IntegrationStyle => Math.Clamp(Settings.Get<int>(IntegrationSettingKey), Independent, IntegratedWithDivider);
}

// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;

namespace PCL;

/// <summary>Compatibility access to the configuration owned by this launcher's Agent session.</summary>
internal static class LauncherAgentConfigStore
{
    internal static AgentConfigurationStore Storage => LauncherAgentRuntimeHost.Current.Configuration;
    internal static LauncherAgentConfig Current => Storage.Current;
    internal static string SkillsDirectory => Storage.SkillsDirectory;
    internal static string McpConfigFilePath => Storage.McpConfigFilePath;
    internal static void Save(LauncherAgentConfig config) => Storage.Save(config);
    internal static void ResetToDefaults() => Storage.ResetToDefaults();
    internal static event Action? Changed
    {
        add => Storage.Changed += value;
        remove => Storage.Changed -= value;
    }
}

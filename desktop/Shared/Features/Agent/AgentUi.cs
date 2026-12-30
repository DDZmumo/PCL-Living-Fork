// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.Windows.Controls;
using PCLLF.Agent.Core.Bridges;

namespace PCL;

/// <summary>Commands for the local window hosting this view.</summary>
internal static class AgentUi
{
    internal static ILauncherWorkspaceBridge CreateWorkspace() => new LauncherAgentWorkspaceBridge();
    internal static string? InstanceName => ModMinecraft.McInstanceSelected?.Name;
    internal static void OpenSettings() => ModMain.FrmMain?.PageChange(FormMain.PageType.Other, FormMain.PageSubType.OtherAgent);

    internal static void Hint(string text, ModMain.HintType type = ModMain.HintType.Blue) => ModMain.Hint(text, type);

#if PCLLF_CLASSIC
    internal static bool HasModalHost => ModMain.FrmMain is { IsLoaded: true } main && main.FindName("PanMsg") is Panel;
#else
    internal static bool HasModalHost => ModMain.FrmMain is { IsLoaded: true };
#endif

    internal static int MyMsgBox(string text, string title, string first, string second = "", bool IsWarn = false) =>
        ModMain.MyMsgBox(text, title, first, second, IsWarn: IsWarn);
}

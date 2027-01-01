// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using PCLLF.Agent.Core.Runtime;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using static PCLLF.Modern.WorkspaceControls;
using static PCLLF.Modern.WorkspaceLayout;
using static PCLLF.Modern.WorkspacePage;

namespace PCLLF.Modern;

internal sealed partial class LivingPage : WorkspacePage
{
    internal static string SkillDirectory => Path.Combine(DesktopPaths.Data, "skills");

    internal static Task<IReadOnlyList<AgentSkillSummary>> FindSkills(CancellationToken ct) =>
        Task.Run(() => PclAgentSkillsCatalog.DiscoverSkillsSummaryAsync([SkillDirectory], cancellationToken: ct), ct);
}

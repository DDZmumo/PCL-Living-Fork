// SPDX-License-Identifier: MPL-2.0
using Avalonia.Controls;
using Avalonia.Threading;
using PCLCS;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class WorkspaceLayout : WorkspacePage
{
    internal bool RestartBlocked => Pages.Worlds.InWorldPreview || Pages.Living.Busy;
}

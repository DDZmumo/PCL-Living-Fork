// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using PCLLF.Agent.Core.Runtime;
using static PCLLF.Modern.WorkspaceControls;
using static PCLLF.Modern.WorkspaceLayout;
using static PCLLF.Modern.WorkspacePage;

namespace PCLLF.Modern;

internal sealed partial class LivingPage : WorkspacePage
{
    internal static readonly string[] Efforts = ["自动", "低", "中", "高", "超高", "最高"];
    internal static readonly string[] Approvals = ["请求批准", "帮我批准", "完全访问"];
    internal static readonly string[] ApprovalIcons =
    [
        "M6 13 V6 Q7.5 4 9 6 V11 V3 Q10.5 1 12 3 V11 V4 Q13.5 2 15 4 V12 V7 Q16.5 5 18 7 V15 Q18 22 12 22 Q8 22 5 17 L2 12 Q2 9 6 13 Z",
        "M12 2 L21 6 V12 C21 17 17 20 12 22 C7 20 3 17 3 12 V6 Z M8 12 L11 15 L16 9",
        "M12 2 L21 6 V12 C21 17 17 20 12 22 C7 20 3 17 3 12 V6 Z M12 7 V13 M12 16 V16.4"
    ];
}

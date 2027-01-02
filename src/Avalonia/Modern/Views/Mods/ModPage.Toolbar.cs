// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using PCLCS;
using static PCLLF.Modern.WorkspaceControls;
using static PCLLF.Modern.ModPages;
using static PCLLF.Modern.WorkspacePage;

namespace PCLLF.Modern;

internal sealed partial class ModPage
{
    private int sortIndex;
    private readonly TextBlock updateCount = SingleLine("", 14, true);
    private readonly GlassPanel updateBanner = new() { Padding = new Thickness(12, 7), IsVisible = false };
    private bool dismissed;

    private static Control Mark(string geometry, int size = 15)
    {
        var mark = Glyph(Filled(geometry));
        mark.Margin = default;
        FitGlyph(mark, size);
        return mark;
    }

    private static string FilterIcon(Filter key) => key switch
    {
        Filter.Enabled => LegacyBaseIcons.IconButtonCheck,
        Filter.Disabled => WorkbenchIcons.DisableIcon,
        Filter.Update => UpdateIcon,
        Filter.Duplicate => WorkbenchIcons.Copy,
        Filter.Locked => LockIcon,
        _ => LegacyBaseIcons.IconButtonList
    };


}

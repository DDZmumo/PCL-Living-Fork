// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using PCLCS;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private sealed partial class ModPage
    {
        // Geometry shared with GlassSelectionDock, ResourceLockArtwork and LocalResourceUi.
        private const string UpdateIcon = "M640 768H384l-32-32V509H213L190 454l298-298h45l298 298L810 509h-138v226z m-224-64h192V477l32-32h93L512 223 290 445H384l32 32zM352 831h320v64h-320z";
        private const string LockBody = " M5,10 H19 Q21,10 21,12 V20 Q21,22 19,22 H5 Q3,22 3,20 V12 Q3,10 5,10 Z M5,12 V20 H19 V12 Z M11,14 H13 V18 H11 Z";
        private const string LockIcon = "M6,10 V7 A6,6 0 0 1 18,7 V10 H16 V7 A4,4 0 0 0 8,7 V10 Z" + LockBody;
        private const string UnlockIcon = "M6,10 V7 A6,6 0 0 1 18,7 H16 A4,4 0 0 0 8,7 V10 Z" + LockBody;
        private int sortIndex;
        private readonly TextBlock updateCount = SingleLine("", 14, true);
        private readonly GlassPanel updateBanner = new() { Padding = new Thickness(12, 7), IsVisible = false };
        private bool dismissed;

        private static Control Mark(string geometry, int size = 15)
        {
            var mark = Glyph(Filled(geometry));
            mark.Margin = default;
            mark.Width = mark.Height = size;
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
}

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
        private const string Descending = "M3 15L0 12L1.4 10.6L2 11.2V1H4V11.2L4.6 10.6L6 12Z M8 2H16V4H8Z M8 7H14V9H8Z M8 12H12V14H8Z";
        private const string Ascending = "M3 1L0 4L1.4 5.4L2 4.8V15H4V4.8L4.6 5.4L6 4Z M8 2H12V4H8Z M8 7H14V9H8Z M8 12H16V14H8Z";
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

        private static StackPanel Label(string geometry, string caption, int size = 14, bool bold = false)
        {
            var line = Row(Mark(geometry, size), SingleLine(caption, 13, bold));
            line.Spacing = 6;
            return line;
        }

        private Button SortButton()
        {
            string[] labels = ["添加时间 · 倒序", "添加时间 · 正序", "文件名 · A→Z", "文件名 · Z→A"];
            var menu = new ContextMenu { Classes = { "folderMenu" }, Placement = PlacementMode.Bottom };
            Button button = null!;
            button = host.Btn("排序", () => menu.Open(button));
            button.ContextMenu = menu;
            button.VerticalAlignment = VerticalAlignment.Top;
            bool compact = false;
            void Update()
            {
                string title = LauncherText.Get(labels[sortIndex]);
                string glyph = sortIndex is 0 or 3 ? Descending : Ascending;
                button.Content = compact ? Mark(glyph, 16) : Label(glyph, title, 16);
                button.Padding = new Thickness(compact ? 8 : 14, 4);
                ToolTip.SetTip(button, title);
                AutomationProperties.SetName(button, title);
            }
            menu.ItemsSource = labels.Select((label, index) =>
                host.Menu(label, Filled(index is 0 or 3 ? Descending : Ascending), () =>
                {
                    sortIndex = index;
                    Update();
                    Fill(true);
                    return Task.CompletedTask;
                })).ToArray();
            scroll.SizeChanged += (_, e) =>
            {
                bool narrow = e.NewSize.Width < 570;
                if (compact == narrow) return;
                compact = narrow;
                Update();
            };
            Update();
            return button;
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

        private void UpdateBanner()
        {
            var view = host.Btn("查看", () => { filter = Filter.Update; Fill(true); });
            var close = host.Symbol(Filled(LegacyBaseIcons.IconButtonCross), "关闭", () =>
            {
                dismissed = true;
                updateBanner.IsVisible = false;
            });
            close.Width = close.Height = 24;
            var leading = Leading(Mark(LegacyBaseIcons.IconButtonArrowUp, 22), updateCount, 9);
            updateBanner.Child = Pair(leading, Row(view, updateAll, close));
        }
    }
}

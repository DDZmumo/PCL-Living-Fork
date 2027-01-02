// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using PCLCS;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using static PCLLF.Desktop.Backend.LibraryFiles;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal abstract partial class WorkspacePage
{
    internal MenuItem Menu(string title, string path, Func<Task> action)
    {
        var glyph = Glyph(path);
        glyph.Margin = default;
        glyph.Width = glyph.Height = 15;
        var item = new MenuItem { Header = LauncherText.Get(title), Icon = glyph };
        item.Click += async (_, _) => await Guard(action);
        return item;
    }

    internal void RequireIdle()
    {
        if (vm.Running || vm.Working) throw new InvalidOperationException("请先退出游戏并等待任务结束。");
    }
}

// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using PCLCS;
using PCLLF.Desktop.Backend;
using static PCLLF.Modern.WorkspaceControls;
using static PCLLF.Modern.ResourcePages;
using static PCLLF.Modern.WorkspacePage;

namespace PCLLF.Modern;

internal sealed partial class ModPages : WorkspacePage
{
    internal ModPages(WorkspacePages pages) : base(pages) { }

    internal void LocalModsPage(Instance game) => new ModPage(this, game).Show();
}

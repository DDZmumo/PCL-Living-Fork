// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using PCLCS;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using SkiaSharp;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal abstract partial class WorkspacePage
{
    internal bool ResourceMotion => Data.Motion && Data.VisualMode != 2;
}

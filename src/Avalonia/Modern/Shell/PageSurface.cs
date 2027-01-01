// SPDX-License-Identifier: MPL-2.0
using Avalonia.Controls;

namespace PCLLF.Modern;

/// <summary>Slots for the mounted document, replaced on navigation. The deck survives transitions.</summary>
internal sealed class PageSurface
{
    internal Grid Deck { get; } = new();
    internal StackPanel Body { get; set; } = null!;
    internal ScrollViewer Viewer { get; set; } = null!;
    internal Grid Document { get; set; } = null!;
    internal Grid? Columns { get; set; }
    internal double SidebarWidth { get; set; }
    internal Func<bool>? Escape { get; set; }
    internal Action? CancelSelection { get; set; }
    internal Action? Find { get; set; }
    internal Action? ScrollHome { get; set; }
    internal GlassPanel? BackToTop { get; set; }
    internal SemaphoreSlim IconSlots { get; } = new(4);
}

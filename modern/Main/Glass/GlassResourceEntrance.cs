// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections;
using System.Windows;
using System.Windows.Controls;
using PCLLF.Wpf.Motion;

namespace PCL;

/// <summary>First-screen entrance for the compact instance lists, before their first layout pass.</summary>
internal sealed class GlassResourceEntrance
{
    private readonly ScrollViewer _scroll;
    private readonly StaggeredEntrance.RowSequence _sequence = new();

    internal GlassResourceEntrance(ScrollViewer scroll)
    {
        _scroll = scroll;
        scroll.ScrollChanged += (_, e) => {
            if (e.VerticalChange != 0 && e.VerticalOffset > 0) Stop();
        };
        scroll.Unloaded += (_, _) => Stop();
    }

    internal void Stop() => _sequence.Stop();

    internal void Play(IEnumerable rows)
    {
        Stop();
        if (!MotionPreferences.AllowsAnimation) return;
        // Row height is a lower bound. Use the host height when the loading panel still
        // occupies the viewport. Never force synchronous layout or enumerate the whole list.
        double height = _scroll.ViewportHeight;
        if (height <= 0) height = Window.GetWindow(_scroll)?.ActualHeight ?? 0;
        int limit = height > 0 ? (int)Math.Ceiling(height / GlassPageLayout.CompactResourceRowHeight) + 1 : 16;
        int count = 0;
        foreach (var child in rows)
        {
            if (child is not UIElement { Visibility: Visibility.Visible } row) continue;
            _sequence.Append(row, limit);
            if (++count >= limit) break;
        }
    }
}

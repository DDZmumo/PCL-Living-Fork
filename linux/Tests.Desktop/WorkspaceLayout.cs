// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PCLLF.Modern;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    // Reference measurements from the modern WPF GlassLauncherView at 125% DPI.
    // Keep independent values here: comparing Avalonia pages only to each other
    // would not detect a common shift of the viewport or a third centered gutter.
    private static async Task CheckWpfLayout(Window window, Workbench vm, WorkspaceHost host)
    {
        T Part<T>(string style) where T : Control => host.GetVisualDescendants().OfType<T>()
            .Single(c => c.IsEffectivelyVisible && c.Classes.Contains(style));
        Rect Box(Control c) => new(c.TranslatePoint(default, window)!.Value, c.Bounds.Size);
        void Near(double actual, double expected, string role, double tolerance = 1.6) =>
            Check(Math.Abs(actual - expected) <= tolerance,
                $"{vm.Page} at {window.Bounds.Width:F1}: {role} observed {actual:F2}, expected {expected:F2} DIP");
        var sizes = new[]
        {
            (Width: 980, Height: 620, Left: 355.2, Full: 547.2, Column: 535.2),
            (Width: 1110, Height: 740, Left: 355.2, Full: 677.6, Column: 665.6),
            (Width: 1360, Height: 840, Left: 359.2, Full: 920.0, Column: 800.0)
        };
        foreach (var reference in sizes)
        {
            var viewport = SetTestViewport(window, reference.Width, reference.Height);
            var size = reference;
            if (viewport.Width < reference.Width)
            {
                // Interpolate the fixed margins and centered cap from the WPF
                // samples when the monitor cannot fit the full reference window.
                var margin = sizes[1].Width - sizes[1].Full;
                var full = Math.Min(sizes[2].Full, viewport.Width - margin);
                size.Left = sizes[1].Left + (viewport.Width - margin - full) / 2;
                size.Full = full;
                size.Column = Math.Min(sizes[2].Column, full - (sizes[1].Full - sizes[1].Column));
            }
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            Near(window.Bounds.Width, viewport.Width, "window width");
            Near(window.Bounds.Height, viewport.Height, "window height");
            foreach (var page in new[] { Route.GameOptions, Route.GameAccount, Route.GameJava, Route.Overview,
                         Route.Clone, Route.Export, Route.Saves, Route.Packs, Route.Shaders, Route.InstanceSchematics,
                         Route.Screenshots, Route.Launch, Route.Language, Route.About })
            {
                vm.Go(page);
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                var frame = Part<Grid>("workspaceBody");
                var column = Part<StackPanel>("workspaceColumn");
                var bounds = Box(frame);
                var content = Box(column);
                var sidebar = Part<ScrollViewer>("sidebarScroll");
                var title = Part<TextBlock>("sidebarTitle");
                Near(Box(title).X, 124, "secondary title left");
                Near(Box(sidebar).Top, 105.6, "sidebar viewport");
                Near(Box(Part<TextBlock>("pageTitle")).Center.Y, 68.4, "heading baseline");
                Near(bounds.Top, 98.4, "page top");
                var fullWidth = page == Route.Export ? Math.Min(830, size.Full) : size.Full;
                Near(bounds.Width, fullWidth, "page width");
                Near(bounds.Left, size.Left + (size.Full - fullWidth) / 2, "page left");
                var expected = page switch
                {
                    Route.GameJava => size.Full - (column.Bounds.Height > bounds.Height ? 12 : 0),
                    Route.Language => size.Full - 50,
                    Route.About => Math.Min(800, size.Full - 10),
                    _ => size.Column
                };
                Near(content.Width, expected, "content width");
                var left = page switch
                {
                    Route.Language => 25,
                    Route.About => (size.Full - 10 - expected) / 2,
                    _ => 0
                };
                Near(content.Left, bounds.Left + left, "content left");
                if (page is Route.GameOptions or Route.Launch or Route.GameAccount or Route.Packs or Route.Saves or Route.Overview)
                {
                    var card = column.GetVisualDescendants().OfType<GlassPanel>().First(c => c.IsEffectivelyVisible);
                    Near(Box(card).Top, page switch
                    {
                        Route.GameOptions or Route.Launch => 145.6,
                        Route.GameAccount => 110.4,
                        Route.Saves => 123.2,
                        _ => 108.0
                    }, "first card top", 2);
                }
                if (page == Route.GameOptions)
                {
                    var cards = column.GetVisualDescendants().OfType<GlassPanel>().Where(c => c.IsEffectivelyVisible).ToArray();
                    Near(Box(cards[1]).Top, 289, "startup options card", 2);
                    Near(Box(cards[2]).Top, 592, "memory card after four settings", 2);
                }
                if (page == Route.Packs)
                {
                    var origin = Box(title).Y;
                    sidebar.ScrollToEnd();
                    await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                    Near(Box(title).Y, origin, "scrolling moved sidebar heading", .1);
                    Check(Box(title).Bottom <= Box(sidebar).Top, "sidebar heading overlaps navigation");
                    Snapshot(window, $"alignment-packs-{viewport.Width}");
                }
                if (page is Route.GameOptions or Route.GameAccount or Route.GameJava or Route.Export)
                    Snapshot(window, $"alignment-{page}-{viewport.Width}");
            }
            Console.WriteLine($"PASS modern WPF layout reference {viewport.Width}x{viewport.Height}, heading, sidebar and 14 page columns");
        }
    }
}

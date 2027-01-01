// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PCLLF.Modern;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    // Reference measurements from the modern WPF GlassLauncherView at 125% DPI.
    // Keep independent values here: comparing Avalonia pages only to each other
    // would not detect a common shift of the viewport or a third centered gutter.
    private static (double Left, double Full, double Column) WpfColumns(double width)
    {
        switch (width)
        {
            case 980: return (355.2, 547.2, 535.2);
            case 1110: return (355.2, 677.6, 665.6);
            case 1360: return (359.2, 920, 800);
        }
        // GlassLauncherView.WorkspaceLayout grows the secondary column by
        // 24 DIP and the inset by 8 between 900 and 960. The right edge is
        // fixed at 78 DIP until the page reaches its centered 920 DIP cap.
        double left = 323 + 32 * Math.Clamp((width - 900) / 60, 0, 1);
        // Below the normal window minimum the desktop host preserves 332 DIP
        // for content until its secondary rail reaches 148 DIP (675 wide).
        if (width < 733) left = Math.Max(265, width - 332 - 78);
        double room = width - left - 78;
        double full = Math.Min(920, room);
        return (left + (room - full) / 2, full, Math.Min(800, full - 12));
    }

    private static async Task CheckWpfLayout(Window window, Workbench vm, WorkspaceHost host)
    {
        T Part<T>(string style) where T : Control => host.GetVisualDescendants().OfType<T>()
            .Single(c => c.IsEffectivelyVisible && c.Classes.Contains(style));
        Rect Box(Control c) => new(c.TranslatePoint(default, window)!.Value, c.Bounds.Size);
        void Near(double actual, double expected, string role, double tolerance = 1.6) =>
            Check(Math.Abs(actual - expected) <= tolerance,
                $"{vm.Page} at {window.Bounds.Size}: {role} observed {actual:F2}, expected {expected:F2} DIP");
        Size[] targets =
        [
            new(980, 620), new(1110, 740), new(1360, 840),
            new(760, 540), new(810, 620), new(900, 620), new(930, 620), new(960, 620)
        ];
        var widths = new HashSet<double>();
        foreach (var group in targets.GroupBy(t => TestViewport(window, t.Width, t.Height)))
        {
            var viewport = SetTestViewport(window, group.First().Width, group.First().Height);
            Check(viewport == group.Key, "monitor changed while measuring layout");
            var size = WpfColumns(viewport.Width);
            // Keep existing filenames on full displays. A width-limited screen
            // can fit distinct heights at the same width, so preserve both.
            string suffix = widths.Add(viewport.Width) ? $"{viewport.Width}" : $"{viewport.Width}x{viewport.Height}";
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            Near(window.Bounds.Width, viewport.Width, "window width");
            Near(window.Bounds.Height, viewport.Height, "window height");
            foreach (var page in new[] { Route.GameOptions, Route.GameAccount, Route.GameJava, Route.Overview,
                         Route.Clone, Route.Export, Route.Saves, Route.Packs, Route.Shaders, Route.InstanceSchematics,
                         Route.Screenshots, Route.Launch, Route.Language, Route.About })
            {
                vm.Go(page);
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                if (page == Route.Export) await WaitForExportCatalog(window, host);
                Check(vm.Page == page, $"layout navigation failed for {page}");
                var frame = Part<Grid>("workspaceBody");
                var column = Part<StackPanel>("workspaceColumn");
                var bounds = Box(frame);
                var content = Box(column);
                var sidebar = Part<ScrollViewer>("sidebarScroll");
                var title = Part<TextBlock>("sidebarTitle");
                foreach (var tab in sidebar.GetVisualDescendants().OfType<Button>().Where(t => t.Classes.Contains("tab")))
                {
                    if (tab.Content is not Grid line || !line.Children.OfType<TextBlock>().Any()) continue;
                    var label = line.Children.OfType<TextBlock>().First();
                    Check(ToolTip.GetTip(tab) is not string hint || label.Text != hint, "sidebar repeats a visible label in its tooltip");
                }
                Near(Box(title).X, 124, "secondary title left");
                Near(Box(sidebar).Top, 105.6, "sidebar viewport");
                var heading = Part<TextBlock>("pageTitle");
                Near(Box(heading).Center.Y, 68.4, "heading baseline");
                if (page == Route.GameOptions)
                {
                    var back = host.GetVisualDescendants().OfType<Button>().Single(b =>
                        b.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "Page.Back");
                    var backing = (Grid)heading.Parent!;
                    var arrow = (Grid)Part<GlassPanel>("backFrost").Parent!;
                    Check(backing.Parent == arrow.Parent && arrow.ZIndex < backing.ZIndex && back.ZIndex > backing.ZIndex &&
                        !arrow.IsHitTestVisible && Box(back).Right <= Box(heading).Left && heading.Effect == null,
                        "return button's shadow must never paint over the title or block its hit target");
                    var label = column.GetVisualDescendants().OfType<GlassPanel>().First(c => c.Backdrop == GlassBackdrop.Section);
                    Check(label.Edge && label.Child is TextBlock { Effect: null } && label.Effect == null,
                        "section glass tints only the background, never the label");
                }
                Near(bounds.Top, 98.4, "page top");
                var fullWidth = page == Route.Export ? Math.Min(830, size.Full) : size.Full;
                Near(bounds.Width, fullWidth, "page width");
                Near(bounds.Left, size.Left + (size.Full - fullWidth) / 2, "page left");
                // Only the document's own bar counts. Descendant editors and
                // the sidebar can have independent scroll bars. Content height
                // alone misses margins and the export footer.
                var document = column.GetVisualAncestors().OfType<ScrollViewer>().First();
                var bar = document.GetVisualDescendants().OfType<ScrollBar>().Single(b =>
                    b.Orientation == Orientation.Vertical &&
                    b.GetVisualAncestors().OfType<ScrollViewer>().FirstOrDefault() == document);
                bool scrolls = bar.IsEffectivelyVisible;
                Check(scrolls == (document.ScrollBarMaximum.Y > 0), $"{page} vertical scrollbar visibility");
                if (scrolls) Near(bar.Bounds.Width, 12, "vertical scrollbar width");
                double usable = fullWidth - (scrolls ? 12 : 0);
                Near(document.Viewport.Width, usable, "scroll viewport width");
                var expected = page switch
                {
                    Route.GameJava => usable,
                    Route.Language => usable - 50,
                    Route.About => Math.Min(800, usable - 10),
                    _ => size.Column
                };
                Near(content.Width, expected, "content width");
                var left = page switch
                {
                    Route.Language => 25,
                    Route.About => (usable - 10 - expected) / 2,
                    _ => 0
                };
                Near(content.Left, bounds.Left + left, "content left");
                if (page is Route.GameOptions or Route.Launch or Route.GameAccount or Route.Packs or Route.Saves or Route.Overview)
                {
                    var card = column.GetVisualDescendants().OfType<GlassPanel>().First(c => c.IsEffectivelyVisible && c.Backdrop == GlassBackdrop.Body);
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
                    var cards = column.GetVisualDescendants().OfType<GlassPanel>().Where(c => c.IsEffectivelyVisible && c.Backdrop == GlassBackdrop.Body).ToArray();
                    if (viewport.Width >= 980)
                    {
                        Near(Box(cards[1]).Top, 289, "startup options card", 2);
                        Near(Box(cards[2]).Top, 592, "memory card after four settings", 2);
                    }
                    else
                    {
                        // Descriptions can wrap. Keep the inter-section gap,
                        // badge and card spacing even when a row grows.
                        Near(Box(cards[1]).Top - Box(cards[0]).Bottom, 57, "startup options spacing", 2);
                        Near(Box(cards[2]).Top - Box(cards[1]).Bottom, 57, "memory card spacing", 2);
                    }
                }
                if (page == Route.Packs)
                {
                    var origin = Box(title).Y;
                    sidebar.ScrollToEnd();
                    await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                    Near(Box(title).Y, origin, "scrolling moved sidebar heading", .1);
                    Check(Box(title).Bottom <= Box(sidebar).Top, "sidebar heading overlaps navigation");
                    Snapshot(window, $"alignment-packs-{suffix}");
                }
                if (page is Route.GameOptions or Route.GameAccount or Route.GameJava or Route.Export)
                    Snapshot(window, $"alignment-{page}-{suffix}");
            }
            var requested = string.Join(", ", group.Select(t => $"{t.Width}x{t.Height}"));
            Console.WriteLine($"PASS modern WPF layout {viewport.Width}x{viewport.Height} (requested {requested}), heading, sidebar and 14 page columns");
        }
    }
}

// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using PCLLF.Modern;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    private static async Task CheckTooltipParity(Window window, Workbench vm)
    {
        var savedFocus = window.FocusManager?.GetFocusedElement() as InputElement;
        var launch = new Button { Content = "启动" };
        var disabled = new Button { Content = "实例设置", IsEnabled = false };
        // Help rows show a truncated summary and put the full text on the nested TextBlock.
        const string description = "在实例设置中为当前游戏选择合适的 Java 版本。启动前请检查内存分配、模组依赖和运行目录，" +
            "也可以使用 Minecraft Launcher 导入已有的游戏配置。";
        var note = new TextBlock
        {
            Text = description, Width = 218, FontSize = 12, MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis, Classes = { "muted" }
        };
        ToolTip.SetTip(launch, "启动");
        ToolTip.SetTip(disabled, "请先选择一个实例");
        ToolTip.SetTip(note, description);
        var page = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = new StackPanel
            {
                Margin = new Thickness(18), Spacing = 12,
                Children = { launch, disabled, new Button { Content = note }, new Border { Height = 480 } }
            }
        };
        var host = new Window
        {
            Title = "Glass 提示", Width = 440, Height = 260, Content = page, Classes = { "reducedMotion" },
            // Leave the desktop's stationary cursor out of the scripted pointer
            // sequence. CenterOwner puts it on the help row on a fresh desktop.
            WindowStartupLocation = WindowStartupLocation.Manual,
            Position = (window.Screens.ScreenFromWindow(window)?.WorkingArea.Position ?? default) + new PixelPoint(24, 24),
            RequestedThemeVariant = vm.Dark ? ThemeVariant.Dark : ThemeVariant.Light
        };

        async Task<(ToolTip Tip, GlassTipSurface Surface, TextBlock Text)> Open(Control owner)
        {
            ToolTip.SetIsOpen(owner, true);
            ToolTip? Current() => host.OpenedPopups.SingleOrDefault(p => p.PlacementTarget == owner &&
                p.Child is ToolTip)?.Child as ToolTip;
            try { await Until(() => Current() is { IsLoaded: true, Bounds.Width: > 0 }, "load native tooltip"); }
            catch (TimeoutException)
            {
                Console.Error.WriteLine($"tooltip owner={owner}, open={ToolTip.GetIsOpen(owner)}, active={host.IsActive}, " +
                    $"targets={string.Join(", ", host.OpenedPopups.Select(p => p.PlacementTarget))}");
                throw;
            }
            var tip = Current()!;
            var surface = tip.GetVisualDescendants().OfType<GlassTipSurface>().Single(s => s.Name == "TipSurface");
            var text = surface.GetVisualDescendants().OfType<TextBlock>().Single();
            Check(ToolTip.GetIsOpen(owner) && Equals(text.Text, ToolTip.GetTip(owner)) && text.FontSize == 12 &&
                tip.MaxWidth == 360 && tip.CornerRadius == new CornerRadius(10) && tip.BorderThickness == new Thickness(.8) &&
                tip.Padding == new Thickness(11, 7, 11, 8), "Glass tooltip template, typography and content");
            return (tip, surface, text);
        }

        static void Capture(ToolTip tip, string name)
        {
            // The native Win32 popup has its own visual root, outside the owner window's bitmap.
            if (TopLevel.GetTopLevel(tip) is not PopupRoot root)
                throw new InvalidOperationException("Missing Win32 tooltip root");
            root.UpdateLayout();
            Snapshot(root, "windows-tooltip-" + name);
        }

        try
        {
            host.Show(window);
            await Until(() => note.IsLoaded && page.ScrollBarMaximum.Y > 100, "load tooltip owners");
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, Avalonia.Threading.DispatcherPriority.Background);
            Check(ToolTip.GetShowDelay(launch) == 100 && !disabled.IsEffectivelyEnabled &&
                ToolTip.GetShowOnDisabled(disabled), "100 ms tooltip delay and disabled control support");
            using var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
            void Move(Point position)
            {
                var point = launch.TranslatePoint(position, host)!.Value;
                launch.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, launch, pointer, host, point,
                    1, new PointerPointProperties(), KeyModifiers.None));
            }
            Move(new Point(5, 6));
            var shortTip = await Open(launch);
            var small = shortTip.Surface.Bounds.Size;
            // WPF Glass measures 47.6 x 32.56 DIP and 359.6 x 64.48 DIP. Allow for pixel rounding.
            Check(Math.Abs(small.Width - 47.6) < 3 && Math.Abs(small.Height - 32.56) < 3,
                $"short tooltip measured {small}");
            Capture(shortTip.Tip, "launch");
            Check(ToolTip.GetPlacement(launch) == PlacementMode.Custom &&
                Math.Abs(ToolTip.GetHorizontalOffset(launch) - 17) <= 1 &&
                Math.Abs(ToolTip.GetVerticalOffset(launch) - 24) <= 1, $"pointer tooltip anchor mode={ToolTip.GetPlacement(launch)} x={ToolTip.GetHorizontalOffset(launch)} " +
                $"y={ToolTip.GetVerticalOffset(launch)} scale={host.RenderScaling} owner={launch.Bounds} active={host.IsActive}");
            Move(new Point(21, 13));
            await Until(() => Math.Abs(ToolTip.GetHorizontalOffset(launch) - 33) <= 1 &&
                Math.Abs(ToolTip.GetVerticalOffset(launch) - 31) <= 1, "tooltip follows pointer on render");
            ToolTip.SetIsOpen(launch, false);
            Check(!launch.IsSet(ToolTip.HorizontalOffsetProperty) && !launch.IsSet(ToolTip.VerticalOffsetProperty),
                "dismissed tooltip retains no pointer offsets");
            ToolTip.SetPlacement(disabled, PlacementMode.Bottom);
            var hint = await Open(disabled);
            Check(ToolTip.GetPlacement(disabled) == PlacementMode.Bottom, "explicit tooltip placement preserved");
            Capture(hint.Tip, "disabled");
            ToolTip.SetIsOpen(disabled, false);

            var help = await Open(note);
            var large = help.Surface.Bounds.Size;
            var lines = help.Text.TextLayout.TextLines;
            Check(lines.Count == 3 && lines.All(line => !line.HasCollapsed) && help.Text.TextWrapping == TextWrapping.Wrap &&
                large.Width is >= 342 and <= 361 && Math.Abs(large.Height - 64.48) < 4,
                $"untrimmed bilingual help tooltip measured {large} with {lines.Count} lines");
            var fill = ((ISolidColorBrush)help.Tip.Background!).Color;
            var ink = ((ISolidColorBrush)help.Text.Foreground!).Color;
            Capture(help.Tip, vm.Dark ? "help-dark" : "help-light");
            host.RequestedThemeVariant = vm.Dark ? ThemeVariant.Light : ThemeVariant.Dark;
            await Until(() => help.Tip.Background is ISolidColorBrush bg && bg.Color != fill &&
                help.Text.Foreground is ISolidColorBrush fg && fg.Color != ink, "refresh open tooltip palette");
            Capture(help.Tip, vm.Dark ? "help-light" : "help-dark");

            page.Offset = new Vector(0, 72);
            await Until(() => page.Offset.Y > 0 && !ToolTip.GetIsOpen(note) && !help.Surface.IsAttachedToVisualTree(),
                "dismiss tooltip when the containing viewport scrolls");
            Check(Equals(ToolTip.GetTip(note), description), "scroll keeps the help text available");
            Console.WriteLine($"PASS Glass tooltip size {small}, disabled control, help {large}, live palette and scroll");
        }
        finally
        {
            host.Close();
            if (window.IsActive && savedFocus is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true })
                savedFocus.Focus();
        }
    }
}

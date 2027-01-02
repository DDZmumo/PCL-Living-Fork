// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PCLLF.Modern;
using Ellipse = Avalonia.Controls.Shapes.Ellipse;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    private static async Task CheckToastParity(Window window, Workbench vm)
    {
        var stack = window.GetVisualDescendants().OfType<StackPanel>().Single(c => c.Name == "ToastPanel");
        var tools = window.GetVisualDescendants().OfType<StackPanel>().Single(c => c.Name == "FloatingTools");
        var obstacle = new Border { Width = 46, Height = 46 };
        var motion = vm.Data.Motion;
        var mode = vm.Data.VisualMode;
        var theme = window.RequestedThemeVariant;
        var width = window.Width;
        var height = window.Height;
        static Color Fill(IBrush? brush) => ((ISolidColorBrush)brush!).Color;
        static void Close(Control card) => card.GetVisualDescendants().OfType<Button>()
            .Single(b => AutomationProperties.GetName(b) == PCLCS.LauncherText.Get("关闭提示"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        try
        {
            vm.ToastVisible = false;
            vm.Data.Motion = false;
            SetTestViewport(window, 810, 620);
            window.RequestedThemeVariant = ThemeVariant.Dark;
            const string info = "请先等待当前任务完成，或取消任务。";
            const string queued = "已将内容复制到剪贴板。";
            var detail = string.Join("\n", Enumerable.Range(1, 32).Select(i => $"文件 {i} · 无法读取文件内容。"));
            vm.Notify(info);
            vm.Notify(info);
            vm.Notify("本地资源列表已刷新。", GlassToastKind.Success);
            vm.Notify(detail, GlassToastKind.Error);
            vm.Notify("更改将在下次启动后生效。");
            vm.Notify(queued);
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            var cards = stack.Children.OfType<Border>().ToArray();
            Check(vm.ToastVisible && vm.Toast == queued && cards.Length == 4 &&
                cards.All(c => c.Bounds.Width <= 381 && c.Opacity == 1) &&
                cards.Count(c => AutomationProperties.GetName(c) == info) == 1 &&
                cards.All(c => AutomationProperties.GetName(c) != queued), "toast deduplication, cap and pending item");
            var colors = cards.Select(c => Fill(c.GetVisualDescendants().OfType<Ellipse>().First().Fill));
            Check(colors.SequenceEqual(new[] { "#787878", "#30D158", "#FF453A", "#787878" }.Select(c => Color.Parse(c))),
                "toast icons use explicit tones");
            var scroll = cards[2].GetVisualDescendants().OfType<ScrollViewer>().Single();
            Check(scroll.ScrollBarMaximum.Y > 0 && Fill(cards[0].Background) == Color.Parse("#F52B2B2B"),
                "dark toast and unclipped scrolling message");
            tools.Children.Add(obstacle);
            window.UpdateLayout();
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            Check(stack.Bounds.Bottom <= tools.Bounds.Top - 10 && stack.Bounds.Top >= 0,
                "toasts avoid a newly visible floating command");
            Snapshot(window, "windows-toasts-dark");
            window.RequestedThemeVariant = ThemeVariant.Light;
            window.UpdateLayout();
            Check(Fill(cards[0].Background) == Color.Parse("#FAFFFFFF"), "visible toast follows a live theme change");
            Close(cards[0]);
            window.UpdateLayout();
            Check(!cards[0].IsAttachedToVisualTree() && stack.Children.Count == 4 &&
                AutomationProperties.GetName(stack.Children.Last()) == queued, "closing one toast admits the next");
            Snapshot(window, "windows-toasts-light");
            vm.ToastVisible = false;
            Check(stack.Children.Count == 0, "clearing toast visibility dismisses every pending item");
            vm.Data.Motion = true;
            vm.Data.VisualMode = 0;
            vm.Notify(info);
            var animated = stack.Children.Single();
            Check(animated.Opacity == 0, "animated toast starts transparent");
            await Until(() => animated.Opacity > .15, "animated toast entrance");
            Close(animated);
            await Until(() => !vm.ToastVisible && stack.Children.Count == 0, "toast dismiss during entrance");
            Console.WriteLine("PASS toast queue, live theme, scrolling, placement, close and animation");
        }
        finally
        {
            vm.ToastVisible = false;
            tools.Children.Remove(obstacle);
            vm.Data.Motion = motion;
            vm.Data.VisualMode = mode;
            window.RequestedThemeVariant = theme;
            window.Width = width;
            window.Height = height;
        }
    }
}

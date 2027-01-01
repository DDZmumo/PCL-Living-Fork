// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PCLLF.Modern;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    private static async Task CheckMessageDialog(Window window, Workbench vm)
    {
        var motion = vm.Data.Motion;
        var width = window.Width;
        var height = window.Height;
        try
        {
            vm.Data.Motion = false;
            SetTestViewport(window, 810, 620);
            vm.Go(Route.Packs);
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            var command = window.GetVisualDescendants().OfType<WrapPanel>()
                .Single(p => p.Classes.Contains("resourceCommands")).Children.OfType<Button>().First();
            Check(command.Focus(NavigationMethod.Tab), "focus toolbar before confirmation");
            var confirmation = vm.Confirm("确认操作", string.Join("\n", Enumerable.Range(1, 120).Select(i => $"本地资源 {i}")));
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            var surface = window.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("messageCard"));
            var scroll = surface.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Classes.Contains("messageScroll"));
            var controls = surface.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("slim")).ToArray();
            Check(!command.IsEffectivelyEnabled && scroll.ScrollBarMaximum.Y > 0 &&
                Math.Abs(surface.Bounds.Width - Math.Min(570, window.Bounds.Width - 48)) < 1.5 &&
                controls.Length == 2, "scrolling confirmation and isolated input");
            scroll.ScrollToEnd();
            window.UpdateLayout();
            Check(controls.All(b => b.IsEffectivelyEnabled && b.TranslatePoint(default, window)!.Value.Y +
                b.Bounds.Height <= window.Bounds.Height - 18), "confirmation actions outside scroll clip");
            Snapshot(window, "windows-resource-confirm");
            controls[1].RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Check(!await confirmation.WaitAsync(TimeSpan.FromSeconds(3)), "Escape cancels confirmation");
            Check(command.IsEffectivelyEnabled && vm.Page == Route.Packs && !surface.IsAttachedToVisualTree(),
                "confirmation dismissal preserved page and released input");
            if (window.IsActive) Check(command.IsFocused, "restore caller focus after Escape");
            vm.Data.Motion = true;
            var accept = vm.Confirm("确认操作", "仅在测试工作区执行。");
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            var primary = window.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("messageCard"))
                .GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("primary"));
            primary.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(await accept.WaitAsync(TimeSpan.FromSeconds(3)) && command.IsEffectivelyEnabled, "accept while opening");
            Console.WriteLine("PASS in-window confirmation, long content scrolling, Escape, restoration and quick acceptance");
        }
        finally
        {
            vm.Data.Motion = motion;
            vm.Home();
            window.Width = width;
            window.Height = height;
        }
    }
}

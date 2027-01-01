// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PCLLF.Modern;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    private static void CheckDialogMaterial(Window window, Border surface, bool glass)
    {
        var stage = window.FindControl<Grid>("Stage")!;
        var scrim = stage.Children.OfType<Border>().Single(b => b.Classes.Contains("dialogScrim"));
        var layers = (Grid)surface.Child!;
        var frost = layers.Children.OfType<GlassPanel>().SingleOrDefault();
        var face = layers.Children.OfType<Border>().Single();
        var tint = (ISolidColorBrush)face.Background!;
        Check(!scrim.IsHitTestVisible && Math.Abs(scrim.Opacity - .18) < .001 &&
            window.FindControl<Grid>("WindowBody")!.Effect == null && surface.Effect == null,
            "only the workspace body gets a veil, leaving the rail and dialog text sharp");
        Check(glass
            ? stage.Effect is BlurEffect { Radius: 6 } &&
              frost is { IsHitTestVisible: false, Untinted: true } && frost.Bounds.Size == surface.Bounds.Size &&
              tint.Opacity is >= .70 and < 1 && face.BorderBrush is LinearGradientBrush
            : stage.Effect == null && frost == null && tint.Opacity == 1,
            "dialog material must follow the visual profile independently of motion");
        var at = surface.TranslatePoint(default, stage)!.Value;
        Check(Math.Abs(at.X + surface.Bounds.Width / 2 - stage.Bounds.Width / 2) < 1.5 &&
            Math.Abs(at.Y + surface.Bounds.Height / 2 - stage.Bounds.Height / 2) < 1.5 &&
            at.X >= 2 && at.Y >= 18, $"dialog centered inside the body at {at}, {surface.Bounds} in {stage.Bounds}");
    }

    private static async Task CheckMessageDialog(Window window, Workbench vm)
    {
        var motion = vm.Data.Motion;
        var profile = vm.Data.VisualMode;
        var density = vm.PanelOpacity;
        var width = window.Width;
        var height = window.Height;
        try
        {
            vm.Data.VisualMode = 1;
            vm.Data.Motion = false;
            vm.PanelOpacity = 0;
            SetTestViewport(window, 810, 620);
            vm.Go(Route.Packs);
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            var command = window.GetVisualDescendants().OfType<WrapPanel>()
                .Single(p => p.Classes.Contains("resourceCommands")).Children.OfType<Button>().First();
            Check(command.Focus(NavigationMethod.Tab), "focus toolbar before confirmation");
            var confirmation = vm.Confirm("确认操作", string.Join("\n", Enumerable.Range(1, 120).Select(i => $"本地资源 {i}")));
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            var surface = window.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("messageCard"));
            CheckDialogMaterial(window, surface, true);
            var face = ((Grid)surface.Child!).Children.OfType<Border>().Single();
            Check(Math.Abs(face.Background!.Opacity - .70) < .001, "dialog tint floor at zero opacity");
            vm.PanelOpacity = 1;
            Check(face.Background!.Opacity > .8, "dialog reacts to panel opacity");
            vm.PanelOpacity = density;
            var scroll = surface.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Classes.Contains("messageScroll"));
            var controls = surface.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("slim")).ToArray();
            Check(!command.IsEffectivelyEnabled && scroll.ScrollBarMaximum.Y > 0 &&
                Math.Abs(surface.Bounds.Width - Math.Min(570, window.FindControl<Grid>("Stage")!.Bounds.Width - 8)) < 1.5 &&
                controls.Length == 2, "scrolling confirmation and isolated input");
            scroll.ScrollToEnd();
            window.UpdateLayout();
            Check(controls.All(b => b.IsEffectivelyEnabled && b.TranslatePoint(default, window)!.Value.Y +
                b.Bounds.Height <= window.Bounds.Height - 18), "confirmation actions outside scroll clip");
            // Native hit testing uses the last committed scene. Scrolling to the
            // end invalidates that scene; wait for the compositor, not just layout.
            await Until(() =>
            {
                var point = controls[0].TranslatePoint(new Point(controls[0].Bounds.Width / 2, controls[0].Bounds.Height / 2), window);
                return point.HasValue && window.InputHitTest(point.Value) is Visual hit &&
                    hit.GetSelfAndVisualAncestors().Contains(controls[0]);
            }, "frost and scrim must leave confirmation buttons clickable");
            Snapshot(window, "windows-resource-confirm");
            SetTestViewport(window, 760, 540);
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            CheckDialogMaterial(window, surface, true);
            controls[1].RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Check(!await confirmation.WaitAsync(TimeSpan.FromSeconds(3)), "Escape cancels confirmation");
            Check(command.IsEffectivelyEnabled && vm.Page == Route.Packs && !surface.IsAttachedToVisualTree(),
                "confirmation dismissal preserved page and released input");
            var stage = window.FindControl<Grid>("Stage")!;
            Check(stage.Effect == null && !stage.Children.Any(c => c.Classes.Contains("dialogScrim")),
                "release the body blur and scrim after Escape");
            if (window.IsActive) Check(command.IsFocused, "restore caller focus after Escape");
            vm.Data.VisualMode = 2;
            vm.Data.Motion = true;
            var plain = vm.Confirm("确认操作", "性能模式");
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            var solid = window.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("messageCard"));
            CheckDialogMaterial(window, solid, false);
            solid.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Check(!await plain.WaitAsync(TimeSpan.FromSeconds(3)), "cancel performance mode confirmation");
            vm.Data.VisualMode = 0;
            vm.Redraw();
            var accept = vm.Confirm("确认操作", "仅在测试工作区执行。");
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            var primary = window.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("messageCard"))
                .GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("primary"));
            primary.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(await accept.WaitAsync(TimeSpan.FromSeconds(3)) && stage.IsEffectivelyEnabled && stage.Effect == null,
                "accept while opening");
            Console.WriteLine("PASS dialog frost, performance fallback, scrolling, hit testing, Escape and quick acceptance");
        }
        finally
        {
            vm.Data.VisualMode = profile;
            vm.Data.Motion = motion;
            vm.PanelOpacity = density;
            vm.Home();
            window.Width = width;
            window.Height = height;
        }
    }
}

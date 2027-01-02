// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using PCLLF.Modern;
using Shape = Avalonia.Controls.Shapes.Shape;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    private static async Task CheckGlassChoices(Window window, Workbench vm)
    {
        // Separate window, theme and group. No writes to an actual player's settings.
        var savedFocus = window.FocusManager?.GetFocusedElement() as InputElement;
        var group = Guid.NewGuid().ToString("N");
        var first = new RadioButton { Content = "自动", GroupName = group, IsChecked = true };
        var second = new RadioButton { Content = "自定义", GroupName = group };
        var local = new RadioButton { Template = new FuncControlTemplate<Button>((_, _) =>
            new Border { Name = "LocalChoice", Height = 16 }) };
        var toggle = new ToggleButton { Classes = { "switch" }, IsChecked = true };
        var box = new CheckBox { Content = "检查模组依赖", IsThreeState = true, IsChecked = false };
        var offset = new TranslateTransform(4, 7);
        var command = new Button { Content = "应用", RenderTransform = offset };
        var panel = new StackPanel
        {
            Margin = new Thickness(18), Spacing = 6,
            Children = { new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Children = { first, second } },
                box, toggle, local, command }
        };
        var host = new Window
        {
            Width = 320, Height = 310, Content = panel, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Title = "Glass 选择控件", RequestedThemeVariant = vm.Dark ? ThemeVariant.Dark : ThemeVariant.Light
        };
        static T Part<T>(Control c, string name) where T : Control =>
            c.GetVisualDescendants().OfType<T>().Single(part => part.Name == name);
        using var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        void Press(Button button) => button.RaiseEvent(new PointerPressedEventArgs(button, pointer, host,
            button.TranslatePoint(new Point(8, 8), host)!.Value, 1,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed),
            KeyModifiers.None, 1));
        try
        {
            host.Show(window);
            await Until(() => box.IsLoaded && toggle.IsLoaded, "load choice templates");
            host.UpdateLayout();
            var slide = (TranslateTransform)Part<Grid>(toggle, "ThumbTravel").RenderTransform!;
            var track = Part<Border>(toggle, "TrackActive");
            var core = (ScaleTransform)Part<Border>(box, "CheckCore").RenderTransform!;
            var active = Part<Grid>(box, "TrackActive");
            var mark = Part<Shape>(box, "CheckMark");
            Check(slide.X == 20 && track.Opacity == 1 && mark.Opacity == 0 && core.ScaleX == .52,
                "initial selection snaps on first layout");
            Check(local.GetVisualDescendants().OfType<Border>().Any(b => b.Name == "LocalChoice") &&
                !local.GetVisualDescendants().OfType<GlassChoiceSurface>().Any(), "local radio template wins");
            second.IsChecked = true;
            Check(first.IsChecked == false && Part<Border>(first, "RadioSelection").Opacity == 0 &&
                Part<Border>(second, "RadioSelection").Opacity == 1, "exclusive segmented choice");
            Check(toggle.Focus(NavigationMethod.Tab) && Part<Border>(toggle, "ChoiceFocus").Opacity == 1,
                "switch keyboard focus");
            toggle.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space });
            toggle.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Space });
            Check(toggle.IsChecked == false && slide.X == 0 && track.Opacity == 0, "keyboard toggle snaps");
            second.Focus(NavigationMethod.Tab);
            toggle.IsEnabled = false;
            Check(!toggle.Focus() && Part<Grid>(toggle, "SwitchSurface").Opacity == .42, "disabled switch");
            toggle.IsEnabled = true;

            // Reverse the actual first in-flight tick, independent of monitor or renderer frame rate.
            bool reversed = false, synchronized = true;
            void Observe(object? sender, AvaloniaPropertyChangedEventArgs e)
            {
                if (e.Property != Shape.StrokeDashOffsetProperty) return;
                double p = active.Opacity;
                synchronized &= Math.Abs(mark.StrokeDashOffset - 7.6 * (1 - p)) < .0001 &&
                    Math.Abs(core.ScaleX - (.52 + .48 * p)) < .0001;
                if (reversed || p <= 0 || p >= 1) return;
                reversed = true;
                box.IsChecked = false;
                synchronized &= active.Opacity == p;
            }
            mark.PropertyChanged += Observe;
            try
            {
                box.IsChecked = true;
                await Until(() => reversed && active.Opacity == 0, "reverse checkbox spring");
                Check(synchronized && mark.Opacity == 0 && core.ScaleX == .52, "checkmark and core share one spring");
            }
            finally { mark.PropertyChanged -= Observe; }

            var surface = command.GetVisualDescendants().OfType<GlassCommandSurface>().Single();
            Press(command);
            var scale = (ScaleTransform)surface.RenderTransform!;
            bool deflected = false;
            void ObserveScale(object? sender, AvaloniaPropertyChangedEventArgs e) => deflected |= scale.ScaleX < 1;
            scale.PropertyChanged += ObserveScale;
            try
            {
                // Keep both events in one dispatcher turn. A reversal must retain
                // the motion accumulated before the first presentation callback.
                Thread.Sleep(12);
                command.RaiseEvent(new PointerReleasedEventArgs(command, pointer, host,
                    command.TranslatePoint(new Point(8, 8), host)!.Value, 13,
                    new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased),
                    KeyModifiers.None, MouseButton.Left));
                await Until(() => deflected && scale.ScaleX == 1, "short press survives release before the first frame");
                Check(ReferenceEquals(command.RenderTransform, offset), "press preserves the caller's transform");
            }
            finally { scale.PropertyChanged -= ObserveScale; }

            Press(command);
            toggle.IsChecked = true;
            host.Classes.Add("reducedMotion");
            host.UpdateLayout();
            Check(scale.ScaleX == .98 && scale.ScaleY == .98, "disable animation during button press");
            command.RaiseEvent(new PointerCaptureLostEventArgs(command, pointer));
            Check(scale.ScaleX == 1, "lost capture resets the button");
            Check(command.Focus(NavigationMethod.Tab), "focus command before keyboard activation");
            command.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space });
            Check(scale.ScaleX == 1 && command.IsPressed, "keyboard uses the native pressed state");
            command.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Space });
            Press(toggle);
            var thumbScale = (ScaleTransform)Part<Shape>(toggle, "SwitchThumb").RenderTransform!;
            Check(thumbScale.ScaleX == .98 && slide.X == 20, "press and travel use separate transforms");
            toggle.IsEnabled = false;
            Check(thumbScale.ScaleX == 1, "disabling a pressed switch releases its thumb");
            toggle.IsEnabled = true;
            Check(slide.X == 20 && track.Opacity == 1, "reduced motion finishes active slide");
            box.IsChecked = null;
            Check(Part<Shape>(box, "CheckMixed").Opacity == 1 && mark.Opacity == 0, "mixed state");
            box.IsChecked = true;
            Check(mark.Opacity == 1 && mark.StrokeDashOffset == 0, "reduced motion updates immediately");
            host.RequestedThemeVariant = vm.Dark ? ThemeVariant.Light : ThemeVariant.Dark;
            host.UpdateLayout();
            Check(slide.X == 20 && mark.Opacity == 1, "theme refresh keeps selection");
            Press(command);
            panel.Children.Remove(command);
            Check(scale.ScaleX == 1 && !surface.IsAttachedToVisualTree(), "unloaded button releases the press");
            Console.WriteLine("PASS choice templates, short press, capture loss, keyboard, focus, reversal, mixed and reduced motion");
        }
        finally
        {
            host.Close();
            if (window.IsActive && savedFocus is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true })
                savedFocus.Focus();
        }
    }
}

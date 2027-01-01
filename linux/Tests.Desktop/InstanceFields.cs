// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PCLLF.Modern;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    private static async Task CheckInstanceFields(Window window, Workbench vm)
    {
        var width = window.Width;
        var height = window.Height;
        var previous = vm.Dark;
        var data = vm.Data.For(vm.Selected!);
        var memory = data.Memory;
        var auto = data.AutomaticMemory;
        string title = PCLCS.LauncherText.Get("版本隔离");
        T ControlNamed<T>(string key) where T : Control => window.GetVisualDescendants().OfType<T>()
            .First(c => c.IsEffectivelyVisible && AutomationProperties.GetName(c) == PCLCS.LauncherText.Get(key));
        try
        {
            window.Width = 1360;
            window.Height = 900;
            if (!vm.Dark) vm.ThemeCommand.Execute(null);
            await Task.Delay(240);
            var box = ControlNamed<ComboBox>(title);
            var entry = ControlNamed<TextBox>("游戏窗口标题");
            var slider = ControlNamed<Slider>("自定义内存");
            var modes = window.GetVisualDescendants().OfType<RadioButton>()
                .Where(b => b.GroupName?.StartsWith("memory-",StringComparison.Ordinal) == true).ToArray();
            double Right(Control c) => c.TranslatePoint(new Point(c.Bounds.Width, 0), window)!.Value.X;
            Check(Math.Abs(Right(box) - Right(entry)) < 1 && Math.Abs(box.Bounds.Width - 220) < 1 &&
                  Math.Abs(entry.Bounds.Width - 220) < 1, $"instance fields misaligned {entry.Bounds} {box.Bounds}");
            Check(box.GetVisualDescendants().OfType<Border>().Any(b => b.Name == "ComboSurface"), "dropdown template");
            Check(modes.Length == 3 && modes.All(b => b.Bounds.Height >= 37 &&
                b.GetVisualDescendants().OfType<Grid>().Any(g => g.Name == "RadioSurface")), "memory mode segments");
            var thumb = slider.GetVisualDescendants().OfType<Thumb>().Single();
            var dot = thumb.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>().SingleOrDefault(s => s.Name == "ThumbDot");
            var rails = slider.GetVisualDescendants().OfType<Border>().Where(s => s.Name == "SliderLine").ToArray();
            Check(thumb.Name == "PART_Thumb" && Math.Abs(thumb.Bounds.Width - 20) < 1 && dot != null &&
                Math.Abs(dot.Bounds.Width - 12) < 1 && rails.Length == 2 && rails.All(r => Math.Abs(r.Bounds.Height - 4) < 1),
                "WPF-style slider template with 20 DIP thumb, 12 DIP center and 4 DIP rails");
            Console.WriteLine($"Controls dropdown={box.Bounds.Size} input={entry.Bounds.Size} right={Right(box):F1} radio={string.Join(',',modes.Select(m=>m.Bounds.Width))}");
            Snapshot(window, "controls-instance-dark");
            box.IsDropDownOpen = true;
            await Until(() => box.IsDropDownOpen && box.ContainerFromIndex(0) != null, "generated popup items");
            box.IsDropDownOpen = false;
            modes[2].IsChecked = true;
            slider.Value = 17;
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            Check(slider.IsEffectivelyEnabled && data.Memory == 4096, "custom memory applied");
            Snapshot(window, "controls-instance-custom");
            slider.BringIntoView();
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            using (var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true))
            {
                var center = thumb.TranslatePoint(new Point(thumb.Bounds.Width / 2, thumb.Bounds.Height / 2), window)!.Value;
                thumb.RaiseEvent(new PointerPressedEventArgs(thumb, pointer, window, center, 1,
                    new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed),
                    KeyModifiers.None, 1));
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                ToolTip? DragHint() => window.GetVisualDescendants().OfType<ToolTip>()
                    .SingleOrDefault(t => t.Classes.Contains("sliderDragHint"));
                var hint = DragHint() ?? throw new InvalidOperationException("missing slider drag hint");
                var pos = hint.TranslatePoint(default, window)!.Value;
                var raise = center.Y - thumb.Bounds.Height / 2 - pos.Y - hint.Bounds.Height;
                Check(Math.Abs(pos.X + hint.Bounds.Width / 2 - center.X) < 1.6 &&
                    Math.Abs(raise - 5) < 1.6 && hint.Content?.ToString()?.Contains("4") == true,
                    $"slider hint center and gap at {pos}, cursor {center}, gap {raise}");
                Snapshot(window, "windows-slider-hint");
                thumb.RaiseEvent(new PointerReleasedEventArgs(thumb, pointer, window, center, 2,
                    new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased),
                    KeyModifiers.None, MouseButton.Left));
                Check(DragHint() == null, "release the slider hint");
            }
            if (vm.Dark) vm.ThemeCommand.Execute(null);
            await Task.Delay(320);
            Snapshot(window, "controls-instance-light");
        }
        finally
        {
            data.Memory = memory;
            data.AutomaticMemory = auto;
            if (vm.Dark != previous) vm.ThemeCommand.Execute(null);
            window.Width = width;
            window.Height = height;
            vm.Save();
        }
    }
}

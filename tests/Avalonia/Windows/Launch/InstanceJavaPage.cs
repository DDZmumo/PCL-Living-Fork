// SPDX-License-Identifier: MPL-2.0
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PCLLF.Modern;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    private static async Task CheckInstanceJavaPage(Window window, Workbench vm)
    {
        var target = vm.Selected!;
        var settings = vm.Data.For(target);
        var previous = (settings.JavaMode, settings.JavaRange, settings.Java, settings.FolderJava);
        var global = vm.JavaPath;
        void Select(int mode)
        {
            var button = window.GetVisualDescendants().OfType<Button>()
                .Single(b => AutomationProperties.GetAutomationId(b) == "Instance.Java.Mode." + mode);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
        }
        try
        {
            Select(1);
            var range = window.GetVisualDescendants().OfType<TextBox>()
                .Single(t => AutomationProperties.GetName(t) == PCLCS.LauncherText.Get("Java 版本区间"));
            Check(range.IsEffectivelyVisible && settings.JavaMode == 1, "Java range editor");
            range.Text = "[22, 17)";
            Select(2);
            Check(settings.JavaMode == 1, "invalid Java range stays on the active tile");
            range.Text = "[17, 22)";
            Select(2);
            Check(settings.JavaMode == 2 && settings.JavaRange == "[17, 22)", "range saved on mode change");
            Select(3);
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            Check(window.GetVisualDescendants().OfType<ComboBox>().Any(c => c.IsEffectivelyVisible &&
                AutomationProperties.GetName(c) == PCLCS.LauncherText.Get("指定 Java")), "forced Java picker");
            Snapshot(window, "windows-gamejava-picker");
            Select(0);
            Check(settings.JavaMode == 0 && vm.JavaPath == global && ReferenceEquals(vm.Selected, target),
                "instance Java policies do not reorder the global preference");
            Console.WriteLine("PASS instance Java four modes, range validation and selection retention.");
        }
        finally
        {
            (settings.JavaMode, settings.JavaRange, settings.Java, settings.FolderJava) = previous;
            vm.Save();
        }
    }
}

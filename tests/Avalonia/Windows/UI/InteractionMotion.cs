// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PCLLF.Modern;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    // Exercise the actual export editor. A static screenshot cannot distinguish
    // a functional reverse from a second copy overlaid on top of a hidden form.
    private static async Task CheckExportMotion(Window window, Workbench vm, WorkspaceHost host)
    {
        var motion = vm.Data.Motion;
        var profile = vm.Data.VisualMode;
        try
        {
            vm.Data.Motion = true;
            vm.Data.VisualMode = 1;
            var button = host.GetVisualDescendants().OfType<Button>().Single(b =>
                b.IsEffectivelyVisible && AutomationProperties.GetName(b) == "高级选项");
            var container = (StackPanel)button.GetVisualParent()!;
            var section = (StackPanel)container.Children[container.Children.IndexOf(button) + 1];
            var owner = button.GetVisualAncestors().OfType<ScrollViewer>().First();
            void Toggle() => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(!section.IsVisible, "advanced panel initially closed");
            owner.ScrollToEnd();
            window.UpdateLayout();
            Toggle();
            await Until(() => section.IsVisible && section.Opacity is > 0 and < 1, "advanced opening frames");
            var editor = section.Children[1];
            Toggle();
            Check(!section.IsHitTestVisible, "collapsing panel must stop taking pointer input immediately");
            Toggle();
            await Until(() => section.IsHitTestVisible && section.Opacity == 1 &&
                double.IsPositiveInfinity(section.MaxHeight), "reversed reveal restores natural size");
            Check(ReferenceEquals(editor, section.Children[1]), "reversal keeps the same editor");
            owner.ScrollToEnd();
            window.UpdateLayout();
            Snapshot(window, "windows-export-options");
            Toggle();
            await Until(() => !section.IsVisible, "advanced collapsed after reverse");
            vm.Data.Motion = false;
            Toggle();
            Check(section.IsVisible && section.Opacity == 1 && section.IsHitTestVisible, "reduced-motion open");
            Toggle();
            Check(!section.IsVisible && !section.IsHitTestVisible, "reduced-motion close");
            vm.Data.Motion = true;
            vm.Go(Route.Clone);
            vm.Go(Route.Export);
            vm.Go(Route.GameOptions);
            var deck = (Grid)host.Content!;
            await Until(() => deck.Children.Count == 1 && deck.Children[0].IsHitTestVisible, "retired pages released");
            Check(vm.Page == Route.GameOptions && !button.IsAttachedToVisualTree(), "rapid page reverse");
            Console.WriteLine("PASS export opening, reversal, input guard, reduced motion and rapid page changes");
        }
        finally
        {
            vm.Data.Motion = motion;
            vm.Data.VisualMode = profile;
        }
    }
}

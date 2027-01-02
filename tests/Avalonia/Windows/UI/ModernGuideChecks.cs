// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PCLLF.Modern;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    private static async Task CheckModernGuide(MainWindow window, Workbench vm)
    {
        var original = (vm.Data.GuideStep, vm.Data.GuideStop, vm.Data.GuideOnly, vm.Data.Motion,
            window.Width, window.Height, vm.Page);
        var layer = window.FindControl<Grid>("GuideLayer")!;
        var body = window.FindControl<Grid>("WindowBody")!;
        T? Part<T>(string name) where T : Control => layer.GetVisualDescendants().OfType<T>()
            .FirstOrDefault(c => AutomationProperties.GetAutomationId(c) == "Guide." + name && c.IsEffectivelyVisible);
        async Task Press(string name)
        {
            await Until(() => Part<Button>(name) is { IsLoaded: true, IsEffectivelyEnabled: true }, "guide action " + name);
            Part<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        }
        try
        {
            SetTestViewport(window, 980, 620);
            vm.Data.Motion = false;
            vm.Home();
            vm.Data.GuideStep = vm.Data.GuideStop = 0;
            vm.Data.GuideOnly = false;
            window.StartGuide(vm, false);
            await Until(() => Part<GlassPanel>("Card")?.Bounds.Height > 0, "welcome panel");
            Check(!body.IsHitTestVisible, "welcome panel owns input");
            Snapshot(window, "windows-guide-welcome");
            await Press("Next");
            await Press("Next");
            Check(vm.Data.GuideStep == 2, "sign-in step follows the introduction");
            await Press("Accounts");
            Check(vm.Page == Route.Accounts && body.IsHitTestVisible, "use the actual account page");
            await Press("Resume");
            Check(vm.Data.GuideStep == 3, "install step");
            await Press("Next");
            Check(vm.Data.GuideStep == 4 && vm.Data.GuideStop == 0 && vm.IsHome, "first live tour stop");
            Snapshot(window, "windows-guide-home");
            await Press("Next");
            Check(vm.Data.GuideStop == 8, "stable identifier for expanded launch options");
            await Press("Previous");
            Check(vm.Data.GuideStop == 0, "tour reversal");
            await Press("Skip");
            Check(vm.Data.GuideStep == 7 && vm.IsHome && !layer.IsVisible && body.IsHitTestVisible, "dismiss and restore");
            window.StartGuide(vm, false);
            Check(!layer.IsVisible, "no repeated first-run offer");
            window.StartGuide(vm, true);
            await Press("Next");
            Check(vm.Data.GuideStep == 4, "requested tour skips setup");
            for (int n = 0; n < 12 && vm.Data.GuideStep == 4; n++)
            {
                var card = Part<GlassPanel>("Card")!;
                var location = card.TranslatePoint(default, window)!.Value;
                Check(location.X >= 0 && location.Y >= 0 && location.X + card.Bounds.Width < window.Bounds.Width &&
                    location.Y + card.Bounds.Height < window.Bounds.Height,
                    $"tour stop {vm.Data.GuideStop} was clipped at {location} {card.Bounds.Size}");
                if (vm.Data.GuideStop == 6) Snapshot(window, "windows-guide-settings");
                await Press("Next");
            }
            Check(vm.Data.GuideStep == 5 && vm.IsHome, "arrive at farewell");
            await Press("Next");
            Check(vm.Data.GuideStep == 6 && !layer.IsVisible && body.IsHitTestVisible, "finish guide");
            Console.WriteLine("PASS Modern welcome, real account route, stop IDs, reversal, skip and replay");
        }
        finally
        {
            (vm.Data.GuideStep, vm.Data.GuideStop, vm.Data.GuideOnly, vm.Data.Motion, window.Width, window.Height) =
                (original.GuideStep, original.GuideStop, original.GuideOnly, original.Motion, original.Width, original.Height);
            vm.Go(original.Page);
            vm.Save();
        }
    }
}

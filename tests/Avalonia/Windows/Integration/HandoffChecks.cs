// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PCLCS;
using PCLLF.Desktop.TestFixtures;
using PCLLF.Modern;
using NativeGlass = PCLLF.Host.Windows.WindowsGlass;
using RecoveryAction = PCLLF.Host.Windows.WindowsGlass.RecoveryAction;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    private static void CheckVisibilityDecisions()
    {
        var aligned = new NativeGlass.Visibility(true, false, 0, true, 0);
        Check(aligned.Decide(0) == RecoveryAction.Aligned, "owner and backdrop visible");
        foreach (uint? value in new uint?[] { 1, 2, 4, 6, null })
        {
            var interrupted = aligned with { OwnerCloak = value };
            Check(interrupted.Decide(2) == RecoveryAction.WaitForOwner, "respect app, shell and inherited cloaking");
        }
        Check((aligned with { Iconic = true }).Decide(1) == RecoveryAction.Hidden, "new minimize supersedes restore");
        Check((aligned with { Visible = false }).Decide(1) == RecoveryAction.Hidden, "hidden owner");
        foreach (var missing in new[] { aligned with { CompanionVisible = false }, aligned with { CompanionCloak = 2 } })
            Check(missing.Decide(0) == RecoveryAction.Reposition && missing.Decide(1) == RecoveryAction.Rebuild &&
                missing.Decide(2) == RecoveryAction.UseWallpaper, "bounded recovery for lost companion");
        Console.WriteLine("PASS owner cloaking and companion recovery decisions");
    }

    private static async Task CheckHandoff(MainWindow window, Workbench vm)
    {
        CheckVisibilityDecisions();
        var pages = window.GetVisualDescendants().OfType<WorkspaceHost>().Single().Pages;
        var log = new Queue<string>();
        var previous = vm.Page;
        var oldToken = pages.Context.Token;
        void Observe()
        {
            var source = new StackTrace(false).GetFrames().Select(f => f.GetMethod())
                .SkipWhile(m => m?.Name != nameof(Workbench.Go)).Skip(1).FirstOrDefault();
            var step = $"{Elapsed.ElapsedMilliseconds} ms {previous} -> {vm.Page} " +
                $"via {source?.Name ?? "redraw"}, outgoing canceled={oldToken.IsCancellationRequested}";
            if (log.Count == 60) log.Dequeue();
            log.Enqueue(step);
            previous = vm.Page;
            oldToken = pages.Context.Token;
        }
        vm.PageUpdated += Observe;
        try
        {
            await CheckMonitorTransfer(window, vm);
            PreparePreviewFiles(vm.Selected!);
            await CheckVoxelRendering(vm.Selected!);
            await CheckCustomHome(window, vm);
            await CheckAppearance(window, vm);
            await CheckModernGuide(window, vm);
            await CheckToolbox(window, vm, pages);
            await CheckAgentHelp(window, vm);
            await CheckInputParity(window, vm);
            await CheckTooltipParity(window, vm);
            await CheckGlassParity(window, vm);
            await CheckManagedInstances(window, vm);
            await CheckFastSwitch(window, vm, pages);
            await CheckTaskParity(window, vm);
            await CheckMediaLifetime(window, vm);
            await CheckProfileSessionAsync(window, vm);
            await CheckInstanceAdmission(vm.Selected!);
            var saved = (window.Width, window.Height, vm.Data.Motion);
            try
            {
                vm.Data.Motion = false;
                SetTestViewport(window, 1360, 840);
                vm.Go(Route.GameAccount);
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                await CheckAccountDraft(window, vm);
                await CheckAccountLayout(window, vm);
            }
            finally
            {
                (window.Width, window.Height, vm.Data.Motion) = saved;
                vm.Home();
            }
            await CheckLists(window, vm);
            await CheckWpfSettings(window, vm, Path.GetDirectoryName(vm.Root)!);
            Console.WriteLine("PASS Windows handoff navigation, input, glass and session");
        }
        catch
        {
            Snapshot(window, "windows-handoff-failure");
            Console.Error.WriteLine(string.Join(Environment.NewLine, log));
            throw;
        }
        finally { vm.PageUpdated -= Observe; }
    }

    private static async Task CheckFastSwitch(MainWindow window, Workbench vm, WorkspacePages pages)
    {
        var saved = (vm.Root, vm.Data.Motion, vm.Data.SkipWindowAnimations, vm.Data.VisualMode);
        var root = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(vm.Root)!, "managed-switch")).FullName;
        var fixture = await Task.Run(() => ManagedInstanceFixture.Publish(root));
        string help = LauncherText.Get("帮助");
        string prompt = LauncherText.Get("搜索组件 ID、版本或来源");
        var layer = window.FindControl<Grid>("GuideLayer")!;
        var frame = window.FindControl<Grid>("WindowBody")!;
        void Tap(string id) => layer.GetVisualDescendants().OfType<Button>().Single(b =>
            AutomationProperties.GetAutomationId(b) == "Guide." + id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Go(Route route)
        {
            var token = pages.Context.Token;
            vm.Go(route);
            Check(token.IsCancellationRequested && vm.Page == route && !pages.Context.Token.IsCancellationRequested,
                "route and cancellation " + route);
        }
        try
        {
            vm.Data.SkipWindowAnimations = false;
            vm.Data.VisualMode = 1;
            for (int pass = 0; pass < 4; pass++)
            {
                vm.Data.Motion = pass % 2 == 0;
                vm.Home();
                window.StartGuide(vm, true);
                Tap("Next");
                Tap("Skip");
                Check(!layer.IsVisible && frame.IsHitTestVisible && vm.IsHome, "rapid guide dismissal");
                Go(Route.Agent);
                window.UpdateLayout();
                var retired = pages.Surface.Deck.GetVisualDescendants().OfType<Button>()
                    .First(b => b.Classes.Contains("tab") && AutomationProperties.GetName(b) == help);
                Go(Route.Help);
                Go(Route.Instances);
                await vm.ChangeFolderAsync(root);
                Check(vm.Selected?.ManagedId == fixture.Details!.Id, "activate managed selection");
                Go(Route.GameModify);
                // Reproduce a click dispatched by a sidebar that is leaving or already detached.
                retired.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(vm.Page == Route.GameModify, "a retired help tab stole the current page");
                await Until(() => pages.Surface.Deck.GetVisualDescendants().OfType<TextBox>()
                    .Any(t => t.IsEffectivelyVisible && t.PlaceholderText == prompt), "managed search after rapid navigation");
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                Check(vm.Page == Route.GameModify && pages.Layout.VisiblePage == Route.GameModify &&
                      vm.Selected?.ManagedId == fixture.Details.Id, "completion after selection switch");
                vm.Home();
                await vm.ChangeFolderAsync(saved.Root);
                Check(vm.Selected?.Id == "1.21.1", "restore original selection");
                Console.WriteLine($"PASS guide, agent, help, selection, MMC and stale input round {pass + 1}");
            }
            vm.Data.Motion = true;
            vm.LogsCommand.Execute(null);
            await Until(() => window.OutputWindow is { IsVisible: true }, "detached log");
            var output = window.OutputWindow!;
            await Until(() => output.FindControl<Grid>("LogFrame")!.Opacity > .99, "log entered");
            for (int i = 0; i < 3; i++)
            {
                output.Close();
                Check(!output.IsHitTestVisible, "log exit owns input");
                vm.LogsCommand.Execute(null);
                await Until(() => output.IsHitTestVisible && output.FindControl<Grid>("LogFrame")!.Opacity > .99,
                    "cancel log exit");
                Check(output == window.OutputWindow && output.Owner == null, "log reopened once");
            }
            output.Close();
            await Until(() => window.OutputWindow == null, "release log after last close");
            int attempts = 0;
            void Veto(object? sender, WindowClosingEventArgs e) { if (++attempts > 1) e.Cancel = true; }
            window.Closing += Veto;
            try
            {
                window.Close();
                await Until(() => attempts == 2 && window.IsVisible && window.IsHitTestVisible && frame.Opacity == 1,
                    "second close veto restores input");
                Go(Route.Help);
                vm.Home();
            }
            finally { window.Closing -= Veto; }
            Console.WriteLine("PASS log reopen during exit and main-window close veto");
        }
        finally
        {
            (vm.Data.Motion, vm.Data.SkipWindowAnimations, vm.Data.VisualMode) =
                (saved.Motion, saved.SkipWindowAnimations, saved.VisualMode);
        }
    }
}

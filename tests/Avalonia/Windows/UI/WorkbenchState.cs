// SPDX-License-Identifier: MPL-2.0
using PCLLF.Modern;
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    private static async Task CheckStopConfirmation(Workbench vm)
    {
        var previous = vm.Confirm;
        var setting = vm.Data.ConfirmStop;
        try
        {
            bool asked = false;
            vm.Data.ConfirmStop = true;
            vm.Confirm = (_, _) => { asked = true; return Task.FromResult(false); };
            await vm.StopAsync();
            Check(asked && vm.ProcessActive && vm.Launching, "decline stop before a readiness marker");
        }
        finally
        {
            vm.Data.ConfirmStop = setting;
            vm.Confirm = previous;
        }
    }

    private static async Task CheckWorkbenchState(Workbench vm)
    {
        // This fixture uses PCLLF_PREVIEW_HOME. Simulate a concurrent writer without changing its data.
        var profile = Path.Combine(DesktopPaths.Config, "workspace.json");
        var prior = File.ReadAllBytes(profile);
        using (File.Open(profile + ".lock", FileMode.Open, FileAccess.Write, FileShare.None))
        {
            Check(!vm.TrySave(), "a conflicting settings save must report failure");
            Check(File.ReadAllBytes(profile).SequenceEqual(prior), "conflict must keep the old profile");
        }
        Check(vm.TrySave(), "saving resumes after the other writer releases the file");
        vm.ToastVisible = false;

        var selected = vm.Selected!;
        vm.Go(Route.Clone);
        var old = vm.AfterInstall(vm.Root, selected.Id);
        vm.InvalidateInstallFlow();
        await old();
        Check(vm.Page == Route.Clone, $"an abandoned install form must not navigate, got {vm.Page}");

        old = vm.AfterInstall(vm.Root, selected.Id);
        vm.Go(Route.Overview);
        int rendered = 0;
        void Rendered() => rendered++;
        vm.PageUpdated += Rendered;
        try
        {
            vm.Go(Route.Overview);
            await old();
            Check(rendered == 0 && vm.Page == Route.Overview && ReferenceEquals(vm.Selected, selected),
                "background refresh must retain the editor and selected target");
        }
        finally { vm.PageUpdated -= Rendered; }

        vm.Go(Route.Clone);
        old = vm.AfterInstall(vm.Root, selected.Id);
        vm.Go(Route.Overview);
        Check(vm.Page == Route.Overview, $"could not leave first form: {vm.Page}");
        vm.Go(Route.Clone);
        Check(vm.Page == Route.Clone, $"could not re-enter clone form: {vm.Page}");
        await old();
        Check(vm.Page == Route.Clone, $"returning to a route must not revive a previous installation, got {vm.Page}");

        old = vm.AfterInstall(vm.Root, selected.Id);
        var current = vm.AfterInstall(vm.Root, selected.Id);
        await old();
        Check(vm.Page == Route.Clone, "a newer installation takes priority");
        vm.Go(Route.Tasks);
        await current();
        Check(vm.IsHome, "direct visit to the active install task should retain completion navigation");
        Console.WriteLine("PASS stop confirmation, save conflict, install navigation and editor retention");
    }
}

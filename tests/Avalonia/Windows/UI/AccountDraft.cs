// SPDX-License-Identifier: MPL-2.0
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using PCLLF.Modern;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    // Use a synthetic site binding, never a connection or a credential.
    private static async Task CheckAccountDraft(Window window, Workbench vm)
    {
        var settings = vm.Data.For(vm.Selected!);
        var original = (settings.LoginMethod, settings.Profile, settings.LoginServer, vm.Data.ProfileName);
        const string site = "https://example.invalid/yggdrasil";
        var config = Path.Combine(DesktopPaths.Config, "workspace.json");
        async Task Click(string id)
        {
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            var button = window.GetVisualDescendants().OfType<Button>()
                .Single(control => AutomationProperties.GetAutomationId(control) == "Instance.Login." + id);
            if (button is RadioButton radio) radio.IsChecked = true;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        async Task OpenPicker()
        {
            await Click("Default");
            await Click("Account");
            Check(vm.Page == Route.Accounts, "open the default account picker");
        }
        bool Bound() => settings.LoginMethod == LoginMethod.External && settings.LoginServer == site;
        try
        {
            settings.LoginMethod = LoginMethod.External;
            settings.LoginServer = site;
            settings.Profile = null;
            vm.ApplyGamePreferences();
            Check(vm.TrySave(), "prepare an instance-specific login method");
            var before = File.ReadAllBytes(config);
            vm.Redraw();
            await OpenPicker();
            Check(Bound(), "opening the default picker must not clear the previous site");
            var previousAvatar = vm.Avatar;
            vm.Back();
            Check(vm.PickingAccount == null, "leaving the instance picker retires the choice");
            try
            {
                vm.SelectIdentity(vm.Data.Profiles[0], null, null);
                throw new InvalidOperationException("A delayed offline result replaced a fixed external role.");
            }
            catch (IOException) { }
            Check(ReferenceEquals(vm.Avatar, previousAvatar) && Bound(), "obsolete account result preserved the avatar and binding");
            Check(vm.Page == Route.GameAccount && Bound() && File.ReadAllBytes(config).SequenceEqual(before),
                "back from the account picker must preserve the saved instance method");
            await OpenPicker();
            var local = vm.Data.Profiles[0];
            using (File.Open(config + ".lock", FileMode.Open, FileAccess.Write, FileShare.None))
                vm.UseProfile(local, true);
            Check(vm.Page == Route.Accounts && Bound(), "a save failure keeps the draft and previous binding");
            vm.UseProfile(local, true);
            Check(vm.Page == Route.GameAccount && settings.LoginMethod == LoginMethod.Follow &&
                settings.LoginServer == null && settings.Profile == null && vm.Player == local.Name,
                "confirm a default profile without fixing that login method to the instance");

            settings.LoginMethod = LoginMethod.Offline;
            settings.Profile = local.Name;
            vm.ApplyGamePreferences();
            vm.Redraw();
            await Click("Default");
            await Click("Confirm");
            Check(vm.Page == Route.GameAccount && settings.LoginMethod == LoginMethod.Follow && settings.Profile == null,
                "the explicit confirmation button can switch to the default directly");
            Console.WriteLine("PASS account drafts, cancellation, save conflict, and explicit confirmation");
        }
        finally
        {
            (settings.LoginMethod, settings.Profile, settings.LoginServer, vm.Data.ProfileName) = original;
            vm.ApplyGamePreferences();
            vm.Save();
            vm.ToastVisible = false;
        }
    }
}

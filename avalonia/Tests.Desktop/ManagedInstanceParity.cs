// SPDX-License-Identifier: MPL-2.0
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PCLCS;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.TestFixtures;
using PCLLF.Modern;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    private static async Task CheckManagedInstances(MainWindow window, Workbench vm)
    {
        var home = Environment.GetEnvironmentVariable("PCLLF_PREVIEW_HOME") ?? throw new IOException("Missing preview home.");
        var parent = Directory.GetParent(home);
        var previous = vm.Root;
        Check(parent?.Name.StartsWith("lf-ava-", StringComparison.Ordinal) == true &&
            string.Equals(parent.Parent?.FullName, Path.TrimEndingDirectorySeparator(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) &&
            previous == Path.Combine(home, "game") && vm.Selected is { Id: "1.21.1", HasDataDirectory: true },
            "managed UI checks require the disposable preview profile");
        var root = Directory.CreateDirectory(Path.Combine(home, "managed-" + Guid.NewGuid().ToString("N"))).FullName;
        var published = await Task.Run(() => ManagedInstanceFixture.Publish(root));
        var setup = Path.Combine(published.Owner.Folder, "PCL", "Setup.ini");
        string? ReadIni() => File.Exists(setup) ? File.ReadAllText(setup) : null;
        var oldSetup = ReadIni();
        var motion = vm.Data.Motion;
        var route = vm.Page;
        IEnumerable<T> Visible<T>() where T : Control =>
            window.GetVisualDescendants().OfType<T>().Where(x => x.IsEffectivelyVisible);
        Button? Find(string text) => Visible<Button>().FirstOrDefault(b => b.Content as string == LauncherText.Get(text));
        ComboBox? Picker(string text) => Visible<ComboBox>().FirstOrDefault(b =>
            AutomationProperties.GetName(b) == LauncherText.Get(text));
        Border? Dialog() => Visible<Border>().FirstOrDefault(b => b.Classes.Contains("messageCard"));
        static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        async Task CancelDialog(string accept)
        {
            await Until(() => Dialog() != null && Find(accept) != null, "managed confirmation " + accept);
            var cancel = Dialog()!.GetVisualDescendants().OfType<Button>()
                .Single(b => b.Content as string == LauncherText.Get("取消"));
            Click(cancel);
            await Until(() => Dialog() == null, "dismiss managed confirmation");
        }
        try
        {
            vm.Data.Motion = false;
            vm.Home();
            await vm.ChangeFolderAsync(root);
            var game = vm.Selected!;
            Check(game?.ManagedId == published.Details!.Id && game.ManagedSelection != null, "select fixture publication");
            vm.Go(Route.GameModify);
            await Until(() => Visible<TextBox>().Any(x => x.PlaceholderText == LauncherText.Get("搜索组件 ID、版本或来源")),
                "open MMC component editor");
            var search = Visible<TextBox>().Single(x => x.PlaceholderText == LauncherText.Get("搜索组件 ID、版本或来源"));
            search.Text = "fixture.custom";
            await Until(() => Visible<TextBlock>().Any(t => t.Text == "1 / 2") && Find("修改此组件") != null,
                "filter the user-editable component");
            window.UpdateLayout();
            Snapshot(window, "windows-mmc-components");
            Click(Find("修改此组件")!);
            await Until(() => Picker("本次修改") != null && Find("预览组件修改") != null, "open inline MMC editor");
            var action = Picker("本次修改")!;
            action.SelectedItem = LauncherText.Get("禁用此组件");
            Check(action.SelectedIndex >= 0, "nonessential component permits disabling");
            Click(Find("预览组件修改")!);
            await Until(() => Find("按以上结果修改") != null, "fixed MMC component preview");
            window.UpdateLayout();
            Snapshot(window, "windows-mmc-component-preview");
            await CancelDialog("按以上结果修改");
            await Until(() => action.IsEffectivelyEnabled, "component draft restored");
            Check(action.SelectedItem as string == LauncherText.Get("禁用此组件") &&
                ManagedInstances.Read(game!, default).Details!.Generation == published.Details.Generation,
                "canceled proposal keeps draft and original publication");
            vm.Go(Route.GameJava);
            await Until(() => Picker("内存") != null && Find("保存启动偏好") != null, "open MMC runtime preferences");
            var memory = Picker("内存")!;
            memory.SelectedIndex = (int)MmcPreferenceSource.Custom;
            window.UpdateLayout();
            Snapshot(window, "windows-mmc-preferences");
            Click(Find("保存启动偏好")!);
            await CancelDialog("确认保存");
            Check(ReadIni() == oldSetup && memory.SelectedIndex == (int)MmcPreferenceSource.Custom,
                "canceled preferences keep the draft and write no settings");
            // Exercise the real decision dialog with inert display data. This does
            // not construct a launch request or invoke any process entry point.
            vm.Launching = true;
            var decision = vm.ReviewManagedLaunch!(game!, new(new string('a', 64),
                [new("PreLaunchCommand", "fixture-template-only")]), default);
            await Until(() => Find("仅本次允许") != null, "command review");
            window.UpdateLayout();
            Snapshot(window, "windows-mmc-command-review");
            Click(Find("仅本次允许")!);
            Check(!await decision.WaitAsync(TimeSpan.FromSeconds(5)), "unchecked package commands must not be accepted");
            Check(ReadIni() == oldSetup, "no persistent command approval");
            Console.WriteLine("PASS managed components, fixed preview, local drafts and one-time command review");
        }
        catch
        {
            Snapshot(window, "windows-mmc-failure");
            Console.Error.WriteLine($"Managed fixture page {vm.Page}, instance {vm.Selected?.Id}, " +
                string.Join(" | ", Visible<TextBlock>().Select(text => text.Text).Where(text => !string.IsNullOrEmpty(text)).Take(28)));
            throw;
        }
        finally
        {
            vm.Launching = false;
            vm.Home();
            await vm.ChangeFolderAsync(previous);
            vm.Data.Folders.Remove(root);
            vm.Data.Selections.Remove(root);
            vm.Data.Games.Remove(published.Owner.Folder);
            vm.Data.Motion = motion;
            vm.Save();
            vm.Go(route);
        }
    }
}

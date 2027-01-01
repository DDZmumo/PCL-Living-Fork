// SPDX-License-Identifier: MPL-2.0
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PCLLF.Modern;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    private static async Task CheckLoaderChoices(Window window, Workbench vm)
    {
        T? Find<T>(string id) where T : Control => window.GetVisualDescendants().OfType<T>()
            .FirstOrDefault(c => c.IsEffectivelyVisible && AutomationProperties.GetAutomationId(c) == "Install." + id);
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => Find<Button>("Choose.Forge") != null, "load installer component controls");
        foreach (var name in new[] { "Fabric", "Quilt", "Forge", "NeoForge", "OptiFine" })
            Check(Find<Button>("Choose." + name) is { IsEffectivelyEnabled: true }, "enabled component " + name);
        Check(Find<Button>("Choose.LiteLoader") == null, "no incompatible legacy loader on 1.21.1");

        if (Environment.GetEnvironmentVariable("PCLLF_CATALOG_TEST") != "1") return;
        var previous = vm.Selected;
        var before = Directory.GetDirectories(Path.Combine(vm.Root, "versions"));
        async Task Pick(string name)
        {
            var open = Find<Button>("Choose." + name)!;
            open.BringIntoView();
            Click(open);
            await Until(() => Find<ListBox>("List." + name)?.GetRealizedContainers().Any() == true, "load " + name);
            var list = Find<ListBox>("List." + name)!;
            list.BringIntoView();
            await Task.Delay(440);
            Snapshot(window, "windows-install-" + name.ToLowerInvariant());
            var button = list.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("row"));
            Click(button);
            await Until(() => Find<Button>("Remove." + name) != null, "selected loader " + name);
        }
        await Pick("NeoForge");
        await Pick("Quilt");
        Check(Find<Button>("Remove.NeoForge") == null, "different primary loaders are mutually exclusive");
        Check(Find<Button>("Choose.OptiFine") is { IsEffectivelyEnabled: false }, "Quilt excludes direct OptiFine installation");
        Click(Find<Button>("Remove.Quilt")!);
        await Until(() => Find<Button>("Choose.OptiFine") is { IsEffectivelyEnabled: true }, "clear incompatible loader");
        Click(Find<Button>("Choose.Minecraft")!);
        await Until(() => Find<TextBox>("Search.Minecraft") != null, "search installable game releases");
        var search = Find<TextBox>("Search.Minecraft")!;
        search.BringIntoView();
        search.Text = "1.20.1";
        Button? Release() => Find<ListBox>("List.Minecraft")?.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(b => AutomationProperties.GetName(b)?.StartsWith("1.20.1 ", StringComparison.Ordinal) == true);
        await Until(() => Release() != null, "filter Minecraft 1.20.1");
        Click(Release()!);
        await Pick("Fabric");
        Check(Find<Button>("Choose.OptiFabric") == null, "no bridge without OptiFine");
        await Pick("OptiFine");
        await Until(() => Find<Button>("Remove.OptiFabric") != null, "select a verified OptiFabric version");
        Find<Button>("Choose.OptiFabric")!.BringIntoView();
        await Task.Delay(440);
        Snapshot(window, "windows-install-optifabric-selected");
        Click(Find<Button>("Remove.OptiFabric")!);
        await Pick("OptiFabric");
        Click(Find<Button>("Remove.OptiFine")!);
        await Until(() => Find<Button>("Choose.OptiFabric") == null, "clear obsolete bridge");
        Check(Find<Button>("Remove.Fabric") != null, "clearing OptiFine keeps Fabric");
        Console.WriteLine("PASS Fabric + OptiFine bridge recommendation, manual override and clearing");
        Check(vm.Selected == previous && before.SequenceEqual(Directory.GetDirectories(Path.Combine(vm.Root, "versions"))),
            "changing choices does not start an install");
        Console.WriteLine("PASS online version pickers, exclusive loader, compatibility, clear and no implicit install");
    }
}

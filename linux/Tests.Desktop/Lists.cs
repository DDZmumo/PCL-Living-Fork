// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PCLLF.Modern;
using PCLLF.UI.Shared;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    private static async Task CheckLists(Window window, Workbench vm)
    {
        vm.Data.Motion = false;
        SetTestViewport(window, 1360, 840);
        var game = vm.Selected!;
        var mods = Directory.CreateDirectory(Path.Combine(game.Data, "mods")).FullName;
        for (int i = 0; i < 1000; i++)
            File.WriteAllText(Path.Combine(mods, (i < 4 ? "fixture-" : "sample-") + i.ToString("D4") + ".jar"), "");
        await Task.Delay(300);
        var timer = Stopwatch.StartNew();
        vm.Go(Route.Mods);
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        var list = window.GetVisualDescendants().OfType<ViewportList<string>>().Single();
        await Until(() => list.GetRealizedContainers().Any(), "materialize initial rows");
        var pageSize = window.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Classes.Contains("resourcePageSize"));
        Check(list.ItemCount == 30 && pageSize.SelectedIndex == 1, "WPF default local page size");
        pageSize.SelectedIndex = pageSize.ItemCount - 1;
        await Until(() => list.ItemCount == 1000, "unpaged resource view");
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        var elapsed = timer.ElapsedMilliseconds;
        var scroller = list.GetVisualAncestors().OfType<ScrollViewer>().First();
        Console.WriteLine($"Mods {window.Bounds.Size}, initial layout {elapsed} ms, {list.BoundRows}/{list.ItemCount} rows");
        Check(list.ItemCount == 1000 && list.BoundRows is > 0 and < 60, "bounded first layout");
        Snapshot(window, "windows-mods");
        var hover = list.GetRealizedContainers().SelectMany(x => x.GetVisualDescendants().OfType<Border>())
            .First(b => b.Classes.Contains("resourceHoverBand") && b.TranslatePoint(default, window) is { Y: > 280 and < 600 });
        var row = (Grid)hover.Parent!;
        var body = row.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("bandContent"));
        var target = body.TranslatePoint(new Point(105, 18), window)!.Value;
        using (var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true))
        {
            void PointAt(bool over) => row.RaiseEvent(new PointerEventArgs(over ? InputElement.PointerEnteredEvent :
                InputElement.PointerExitedEvent, row, pointer, window, target, 1, new PointerPointProperties(), KeyModifiers.None));
            PointAt(true);
            await Until(() => hover.Opacity == 1, "resource hover settled");
            Check(hover.Background is LinearGradientBrush { GradientStops.Count: 4 } brush &&
                brush.GradientStops[0].Color.A == 0 && brush.GradientStops[3].Color.A == 0 &&
                brush.GradientStops[1].Offset == .14 && brush.GradientStops[2].Offset == .86,
                "use a single full-width hover band with feathered ends");
            Check(ToolTip.GetTip(body) is not string tip || tip.Contains('\n'), "no duplicate filename tooltip");
            Check(body.GetVisualDescendants().OfType<Border>().First(c => c.Name == "Highlight").Opacity == 0,
                "resource content adds no second highlight");
            window.UpdateLayout();
            Snapshot(window, "windows-resource-hover");
            PointAt(false);
            await Until(() => hover.Opacity == 0, "resource hover clears on exit");
        }
        Console.WriteLine("PASS single feathered hover strip, tooltip and pointer exit");
        var search = scroller.GetVisualDescendants().OfType<TextBox>().First();
        timer.Restart();
        search.Text = "sample-0";
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        await Until(() => list.ItemCount == 996, "filter rows");
        Console.WriteLine($"Mods filter {timer.ElapsedMilliseconds} ms, {list.GetRealizedContainers().Count()}/{list.ItemCount} rows");
        await Task.Delay(300);
        for (int i = 1; i <= 8; i++)
        {
            scroller.Offset = new Vector(0, scroller.ScrollBarMaximum.Y * i / 8);
            await Task.Delay(100);
            window.UpdateLayout();
            Verify();
        }
        Check(list.GetRealizedContainers().Any(c => list.IndexFromContainer(c) > 970), "last page");
        Check(list.BoundRows > list.CreatedContainers && list.CreatedContainers < 70, "recycled containers");
        var last = list.GetRealizedContainers().MaxBy(c => list.IndexFromContainer(c))!;
        var check = last.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Classes.Contains("resourceRowCheck"));
        check.IsChecked = true;
        window.UpdateLayout();
        scroller.ScrollToEnd();
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        var dock = window.GetVisualDescendants().OfType<Control>().Single(c => c.Classes.Contains("resourceSelection") && c.IsEffectivelyVisible);
        Check(pageSize.TranslatePoint(default, window)!.Value.Y + pageSize.Bounds.Height <=
            dock.TranslatePoint(default, window)!.Value.Y + 1, "selection dock covers last page or pager");
        var home = window.GetVisualDescendants().OfType<Control>().Single(c => c.Classes.Contains("workspaceScrollHome"));
        Check(home.IsEffectivelyVisible && home.TranslatePoint(default, window)!.Value.X >=
            scroller.TranslatePoint(default, window)!.Value.X + scroller.Bounds.Width,
            "back-to-top action overlaps the resource viewport");
        Snapshot(window, "windows-mods-end-selected");
        check.IsChecked = false;
        window.UpdateLayout();
        Check(!dock.IsEffectivelyVisible, "last row deselection closes the toolbar");
        home.GetVisualDescendants().OfType<Button>().Single().RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Until(() => scroller.Offset.Y < 1 && !home.IsVisible, "return to list top and hide action");
        search.Text = "fixture";
        search.Text = "sample-00";
        search.Text = "sample-098";
        await Until(() => list.ItemCount == 10, "coalesced filter");
        window.UpdateLayout();
        Verify();
        Check(ReferenceEquals(vm.Selected, game), "filter preserved selection");
        Console.WriteLine($"PASS rapid filter, scroll, row identity and selection, {list.CreatedContainers} containers, {list.BoundRows} bindings");
        search.Clear();
        await Until(() => list.ItemCount == 1000, "clear filter for pagination");
        pageSize.SelectedIndex = 1;
        await Until(() => list.ItemCount == 30, "restore default page size");
        var pager = (Panel)pageSize.Parent!;
        Button Nav(string label) => pager.Children.OfType<Button>().Single(button =>
            Avalonia.Automation.AutomationProperties.GetName(button) == PCLCS.LauncherText.Get(label));
        var firstPage = Nav("第一页");
        var nextPage = Nav("下一页");
        var original = (string)list.Items[0]!;
        Check(!firstPage.IsEnabled && nextPage.IsEnabled, "first page commands");
        async Task Page(Button action)
        {
            Check(action.IsEnabled, "pager action enabled");
            action.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        }
        await Page(nextPage);
        await Page(nextPage);
        Check(firstPage.IsEnabled && original != (string)list.Items[0]!, "moved to page three");
        scroller.ScrollToEnd();
        window.UpdateLayout();
        Snapshot(window, "windows-mods-pager");
        await Page(firstPage);
        Check((string)list.Items[0]! == original && !firstPage.IsEnabled && scroller.Offset.Y < 1,
            $"first-page reset: first={list.Items[0]}, expected={original}, enabled={firstPage.IsEnabled}, y={scroller.Offset.Y}");
        Console.WriteLine("PASS resource pagination, first-page command and scroll reset");
        var metadata = File.ReadAllText(Path.Combine(game.Folder, game.Id + ".json"));
        await Task.Run(() =>
        {
            for (int i = 1; i < 1000; i++)
            {
                var name = $"example-{i:D4}";
                string dir = Directory.CreateDirectory(Path.Combine(game.Root, "versions", name)).FullName;
                File.WriteAllText(Path.Combine(dir, name + ".json"), metadata);
            }
        });
        Console.WriteLine("Refreshing 1000 instances");
        await vm.RefreshAsync();
        Console.WriteLine($"Refreshed {vm.Versions.Count} instances, selected reference retained: {ReferenceEquals(game, vm.Selected)}");
        Check(vm.Versions.Count == 1000 && vm.Selected?.Id == game.Id,
            $"catalog retained selection ({vm.Versions.Count}, {vm.Selected?.Id}, {vm.Status})");
        vm.Go(Route.Instances);
        await Task.Delay(450);
        var catalogs = window.GetVisualDescendants().OfType<ViewportList<Backend.Instance[]>>().ToArray();
        var created = catalogs.Sum(c => c.BoundRows);
        Check(catalogs.Sum(c => c.ItemCount) == 1000 && created is > 0 and < 65, $"instance rows {created}");
        Snapshot(window, "windows-instances");
        Console.WriteLine($"PASS 1000 instances, {created} initial row bindings");
        vm.Home();
        var config = Directory.CreateDirectory(Path.Combine(game.Folder, "PCL")).FullName;
        File.WriteAllText(Path.Combine(config, "Setup.ini"), "Logo:PCL\\Logo.png\nLogoCustom:True\n");
        File.WriteAllBytes(Path.Combine(config, "Logo.png"), TestIcon());
        await vm.RefreshAsync();
        var custom = vm.Versions.Single(x => x.Id == game.Id);
        Check(custom.Logo == @"PCL\Logo.png", "catalog local icon: " + custom.Logo);
        var slot = window.FindControl<Border>("PrimaryIcon")!;
        static bool HasIcon(Image image) => image.Source is Bitmap { PixelSize.Width: 48 };
        await Until(() => slot.Child is Image image && HasIcon(image), "custom home icon");
        Snapshot(window, "windows-home-custom");
        vm.Go(Route.Instances);
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        var filter = window.GetVisualDescendants().OfType<TextBox>()
            .Single(box => Avalonia.Automation.AutomationProperties.GetName(box) == PCLCS.LauncherText.Get("搜索实例、版本或加载器"));
        filter.Text = custom.Label;
        await Until(() => window.GetVisualDescendants().OfType<ViewportList<Backend.Instance[]>>()
            .Any(c => c.GetVisualDescendants().OfType<Image>().Any(HasIcon)), "custom list icon");
        vm.PickGame(custom, false);
        vm.PickGame(vm.Versions.First(x => x.Id != game.Id), false);
        await Task.Delay(350);
        Check(slot.Child is Image current && !HasIcon(current), "home icon after switching instances");
        Console.WriteLine("PASS custom instance logo in home and list, fallback after selection change");

        void Verify()
        {
            var realized = list.GetRealizedContainers().ToArray();
            Check(realized.Length is > 0 and < 60, "bounded scroll");
            foreach (var row in realized)
            {
                var index = list.IndexFromContainer(row);
                var name = Path.GetFileName((string)list.Items[index]!);
                Check(row.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == name), "wrong row " + name);
            }
        }
    }

    private static byte[] TestIcon()
    {
        using var input = AssetLoader.Open(new Uri("avares://PCLLF.Avalonia.Modern/Assets/Egg.png"));
        using var buffer = new MemoryStream();
        input.CopyTo(buffer);
        return buffer.ToArray();
    }
}

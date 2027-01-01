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
    private static async Task CheckJavaParity(Window window, Workbench vm)
    {
        await Until(() => !vm.JavaScanning, "wait for startup Java discovery");
        var original = (vm.Data.Motion, vm.Runtimes, vm.SelectedJava, vm.JavaPath, vm.Data.JavaPriority);
        var prompts = (vm.Confirm, vm.Data.JavaSuggestions);
        var size = window.Bounds.Size;
        var target = DesktopTarget.Current;
        JavaRuntime Entry(string folder, int major, string vendor) =>
            new(Path.Combine(vm.Root, "fixture-java", folder, "bin", target.JavaFile), major, target.JavaArch)
            { Version = major + ".0.1", Vendor = vendor, Machine = "OpenJDK 64-Bit Server VM" };
        var first = Entry("甲-" + new string('a', 95), 21, "Eclipse Adoptium");
        var second = Entry("乙", 21, "Eclipse Adoptium");
        var old = Entry("legacy", 17, "Unknown runtime") with { Version = "" };
        IEnumerable<T> Parts<T>(string id) where T : Control => window.GetVisualDescendants().OfType<T>()
            .Where(c => c.IsEffectivelyVisible && AutomationProperties.GetAutomationId(c) == id);
        string[] Paths() => Parts<TextBlock>("Java.Path").Select(c => (string)ToolTip.GetTip(c)!).ToArray();
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        async Task Layout() => await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        Flyout? popup = null;
        try
        {
            vm.Data.Motion = false;
            vm.Data.JavaSuggestions = [];
            vm.Runtimes = [old, first, second, first];
            vm.SelectedJava = first;
            vm.Go(Route.Java);
            await Until(() => Parts<Grid>("Java.Installed").Count() == 3, "load grouped Java list");
            await Layout();
            Check(Paths().SequenceEqual([first.Path, second.Path, old.Path]), "Java major groups descending and distinct full paths");
            var query = Parts<TextBox>("Java.Filter").Single();
            var check = Parts<Button>("Java.CheckUpdates").Single();
            var priority = Parts<Button>("Java.Priority").Single();
            foreach (int width in new[] { 1360, 760 })
            {
                SetTestViewport(window, width, width == 760 ? 540 : 840);
                await Layout();
                var path = Parts<TextBlock>("Java.Path").First();
                Check(path.Text == Path.GetDirectoryName(first.Path) && path.Bounds.Width > 80 &&
                    path.TextLayout.TextLines.Count == 1, "Java path ellipsis retains the full executable tooltip");
                Check(priority.Bounds.Width > 160 && query.Bounds.Width > 120, "Java priority and filter remain usable");
                Snapshot(window, "windows-java-list-" + width);
            }

            query.Text = "temurin 21";
            await Until(() => Paths().Length == 2, "combine Java vendor and major filters");
            popup = (Flyout)priority.Flyout!;
            popup.ShowAt(priority);
            var list = (ScrollViewer)popup.Content!;
            Button[] Commands(string id) => list.GetVisualDescendants().OfType<Button>()
                .Where(c => AutomationProperties.GetAutomationId(c) == id).ToArray();
            await Until(() => list.IsLoaded && Commands("Java.Priority.Entry").Length == 3, "open priority popup");
            Check(list.MaxHeight == 260 && Commands("Java.Priority.Entry").All(b => b.Bounds.Width > 80),
                "narrow Java priority popup keeps runtime names readable");
            Click(Commands("Java.Priority.Up")[2]);
            await Until(() => Paths().SequenceEqual([second.Path, first.Path]), "refresh filtered Java order in place");
            Check(query.Text == "temurin 21" && vm.JavaPath == second.Path, "priority change selects first compatible Java and keeps filter");
            popup.Hide();

            query.Text = "legacy";
            await Until(() => Paths().SequenceEqual([old.Path]), "match Java executable path");
            // Missing version metadata takes the deterministic offline update path.
            Click(check);
            await Until(() => Parts<Border>("Java.UpdateStatus").Any(), "display per-installation update status");
            Check(AutomationProperties.GetName(Parts<Border>("Java.UpdateStatus").Single()) == PCLCS.LauncherText.Get("未确认"),
                "unknown Java metadata must not appear up to date");
            query.Text = "no-such-runtime";
            await Until(() => Paths().Length == 0 && !check.IsEnabled && Parts<TextBlock>("Java.Status").Any(),
                "empty filter result disables update check");
            vm.Runtimes = [];
            await Until(() => Parts<TextBlock>("Java.Status").Any(c =>
                c.Text == PCLCS.LauncherText.Get("尚未找到 Java，可以刷新搜索或手动导入。")), "clear stale runtimes after discovery");
            query.Text = "";
            vm.Runtimes = [first];
            await Until(() => Paths().SequenceEqual([first.Path]) && check.IsEnabled, "fill previously empty Java list");
            Check(!Parts<Border>("Java.UpdateStatus").Any(), "new Java inventory drops old update badges");
            string? confirmation = null;
            vm.Confirm = (_, message) => { confirmation = message; return Task.FromResult(false); };
            vm.Data.JavaSuggestions = [first.Path, old.Path, old.Path];
            vm.Runtimes = [first, second];
            await Until(() => Parts<Button>("Java.ConfirmImport").Count() == 1, "show only unverified WPF paths");
            var before = vm.JavaPath;
            Check(confirmation == null && !Paths().Contains(old.Path), "WPF suggestions stay separate from verified Java");
            Click(Parts<Button>("Java.ConfirmImport").Single());
            await Until(() => confirmation != null, "ask before verifying an imported WPF executable");
            Check(confirmation!.Contains(old.Path) && vm.JavaPath == before && !Paths().Contains(old.Path),
                "declined WPF Java import leaves the selected executable and list unchanged");
            query.Text = "temurin 21";
            await Layout();
            var index = query.GetVisualAncestors().OfType<ScrollViewer>().First();
            index.ScrollToEnd();
            await Layout();
            double offset = index.Offset.Y;
            Click(Parts<Button>("Java.Download").Single());
            await Until(() => vm.Page == Route.JavaDownload && Parts<Control>("Java.Catalog").Any() &&
                !Parts<TextBox>("Java.Filter").Any(), "Java catalogue must replace the local page");
            await Layout();
            Snapshot(window, "windows-java-catalog-compact");
            SetTestViewport(window, 1360, 840);
            await Layout();
            Snapshot(window, "windows-java-catalog");
            var workspace = window.GetVisualDescendants().OfType<WorkspaceHost>().Single();
            var sample = new PCLCS.JavaRuntimePackage("abc123", "temurin", "21.0.6+7", 21, "x64",
                "jdk", "Test.zip", 100);
            var install = workspace.Pages.Layout.JavaDownloadAction(sample, CancellationToken.None);
            Click(install);
            await Until(() => Parts<ComboBox>("Java.InstallMode").Any(), "open Java install decision");
            var method = Parts<ComboBox>("Java.InstallMode").Single();
            Check(method.ItemCount == 3 && method.SelectedIndex == 0, "ZIP is default; saving and MSI are opt-in");
            Snapshot(window, "windows-java-install-method");
            var card = method.GetVisualAncestors().OfType<Border>().First(b => b.Classes.Contains("messageCard"));
            Click(card.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, PCLCS.LauncherText.Get("取消"))));
            await Until(() => !card.IsAttachedToVisualTree(), "cancel installer before a network request");
            Check(!vm.Working && vm.Page == Route.JavaDownload, "no Java job after cancellation");
            SetTestViewport(window, 760, 540);
            await Layout();
            window.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent,
                Key = Avalonia.Input.Key.Escape });
            window.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyUpEvent,
                Key = Avalonia.Input.Key.Escape });
            await Until(() => vm.Page == Route.Java && Parts<TextBox>("Java.Filter").Any(c => c.Text == "temurin 21") &&
                !Parts<Control>("Java.Catalog").Any(), "return to the filtered local Java list");
            await Layout();
            var restored = Parts<TextBox>("Java.Filter").Single().GetVisualAncestors().OfType<ScrollViewer>().First();
            Check(Math.Abs(restored.Offset.Y - offset) < 2, $"local Java offset {offset} restored as {restored.Offset.Y}");
            Console.WriteLine("PASS separate Java download route, narrow catalogue, Escape, filter and scroll restoration");
            Console.WriteLine("PASS Java groups, paths, narrow priority popup, reordering, offline update status and empty inventory.");
        }
        finally
        {
            popup?.Hide();
            vm.Home();
            (vm.Confirm, vm.Data.JavaSuggestions) = prompts;
            (vm.Data.Motion, vm.Runtimes, vm.SelectedJava, vm.JavaPath, vm.Data.JavaPriority) = original;
            SetTestViewport(window, size.Width, size.Height);
            vm.Save();
            await Layout();
        }
    }
}

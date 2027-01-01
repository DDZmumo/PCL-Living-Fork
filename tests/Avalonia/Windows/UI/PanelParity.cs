// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PCLCS;
using PCLLF.Modern;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    private static async Task CheckPanelParity(Window window, Workbench vm)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime lifetime)
            throw new InvalidOperationException("Missing desktop lifetime");
        var windows = lifetime.Windows.ToArray();
        var host = window.GetVisualDescendants().OfType<WorkspaceHost>().Single();
        var game = vm.Selected!;
        var settings = vm.Data.For(game);
        var original = settings.Notes;
        var motion = vm.Data.Motion;
        var width = window.Width;
        var height = window.Height;
        var profile = Environment.GetEnvironmentVariable("PCLLF_PREVIEW_HOME") ?? throw new IOException("Missing preview home.");
        Check(game.Root == Path.Combine(profile, "game") && game.Id == "1.21.1" &&
            game.Data == (game.Isolated ? game.Folder : game.Root), "panel checks require the disposable preview game");
        string? fixture = null;

        static void Click(Button command) => command.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Press(TextBox input, Key key)
        {
            input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = key });
        }
        async Task<Border> Open(string label)
        {
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            var command = host.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                (b.Content as string == LauncherText.Get(label) || AutomationProperties.GetName(b) == label ||
                    AutomationProperties.GetName(b) == LauncherText.Get(label)));
            Click(command);
            window.UpdateLayout();
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            Check(lifetime.Windows.SequenceEqual(windows), label + " opened a native window");
            var card = window.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("messageCard"));
            Check(card.Parent is Grid { Name: "DialogLayer" } && !host.IsEffectivelyEnabled, label + " must isolate page input");
            CheckDialogMaterial(window, card, vm.Data.VisualMode != 2);
            return card;
        }
        async Task Closed(Border card)
        {
            await Until(() => !card.IsAttachedToVisualTree() && host.IsEffectivelyEnabled, "release embedded panel");
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        }
        try
        {
            vm.Data.Motion = false;
            SetTestViewport(window, 980, 620);
            vm.Go(Route.Overview);
            var rename = await Open("重命名");
            var name = rename.GetVisualDescendants().OfType<TextBox>().Single();
            Check(name.IsFocused && name.SelectedText == game.Id && name.MaxLength == 100,
                $"rename selection: active={window.IsActive}, focused={name.IsFocused}, selection={name.SelectionStart}–{name.SelectionEnd}, max={name.MaxLength}");
            name.Text = "discard";
            Press(name, Key.Escape);
            await Closed(rename);
            Check(vm.Page == Route.Overview && ReferenceEquals(vm.Selected, game), "Escape preserves instance and page");

            var description = await Open("修改描述");
            var edit = description.GetVisualDescendants().OfType<TextBox>().Single();
            Check(edit.IsFocused && edit.MaxLength == 300, "description focus and limit");
            edit.Text = "  local description  ";
            Snapshot(window, "windows-instance-description");
            Press(edit, Key.Enter);
            await Closed(description);
            Check(settings.Notes == "local description", "Enter accepts and trims instance description");

            vm.Go(Route.Favorites);
            var groups = vm.Data.Collections.ToArray();
            var create = await Open("新建收藏夹");
            create.GetVisualDescendants().OfType<TextBox>().Single().Text = "discard";
            vm.Home();
            await Closed(create);
            Check(vm.Data.Collections.SequenceEqual(groups), "page cancellation discarded favorite folder draft");

            var mods = Directory.CreateDirectory(Path.Combine(game.Data, "mods")).FullName;
            var path = Path.Combine(mods, "panel-fixture.jar");
            using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                fixture = path;
                using var entry = archive.CreateEntry("fabric.mod.json").Open();
                entry.Write("""{"schemaVersion":1,"id":"panel_fixture","version":"1.0.0","name":"Panel fixture"}"""u8);
            }
            vm.Go(Route.Mods);
            CheckBox? RowCheck() => host.GetVisualDescendants().OfType<CheckBox>()
                .SingleOrDefault(b => b.Classes.Contains("resourceRowCheck") && b.IsEffectivelyVisible);
            await Until(() => RowCheck() != null, "materialize local mod row");
            Check(RowCheck()!.Focus(NavigationMethod.Tab), "reveal mod actions");
            // Dismiss on the same UI turn, before the background reader can publish its result.
            var pending = await Open("查看模组依赖关系");
            Click(pending.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == LauncherText.Get("确定")));
            await Closed(pending);
            Check(RowCheck()!.Focus(NavigationMethod.Tab), "reopen mod actions");
            var relations = await Open("查看模组依赖关系");
            Button? Action(string label) => relations.GetVisualDescendants().OfType<Button>()
                .SingleOrDefault(b => b.Content as string == LauncherText.Get(label));
            await Until(() => Action("模组星图") != null, "load local dependencies");
            Click(Action("模组星图")!);
            await Until(() => relations.GetVisualDescendants().OfType<Canvas>().Any(c =>
                AutomationProperties.GetAutomationId(c) == "ModStars.View" && c.Bounds.Height > 0 &&
                c.GetVisualDescendants().OfType<Button>().Any()), "populate finite graph viewport");
            Check(Action("取消") == null && Action("关闭") == null, "no duplicate graph close controls");
            Snapshot(window, "windows-mod-graph-panel");
            Click(Action("确定")!);
            await Closed(relations);
            Check(vm.Page == Route.Mods && lifetime.Windows.SequenceEqual(windows), "graph returns to the same mods page");
            Console.WriteLine("PASS embedded rename, description, favorite folder cancellation and local mod graph");
        }
        finally
        {
            vm.Home();
            settings.Notes = original;
            vm.Data.Motion = motion;
            vm.Save();
            window.Width = width;
            window.Height = height;
            if (fixture != null)
            {
                // A cancelled archive read can briefly retain a handle on Windows.
                for (int retry = 0; ; retry++)
                {
                    try { File.Delete(fixture); break; }
                    catch (IOException) when (retry < 10) { await Task.Delay(30); }
                }
            }
        }
    }
}

// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Threading;
using PCLCS;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class JavaPages : WorkspacePage
{
    private Button JavaPriority(Func<string, Task> select, Func<Task> import, Action manual)
    {
        var token = Token;
        var rows = Stack();
        rows.Spacing = 3;
        var list = Scroll(rows);
        list.MaxHeight = 260;
        var reveal = Pages.Instances.JavaReveal(list, -8);
        var flyout = new Flyout { Content = list, FlyoutPresenterClasses = { "priority" } };
        var trigger = new Button { Classes = { "slim" }, Flyout = flyout, VerticalAlignment = VerticalAlignment.Center };
        Avalonia.Automation.AutomationProperties.SetName(trigger, "启动优先级");
        Avalonia.Automation.AutomationProperties.SetAutomationId(trigger, "Java.Priority");
        trigger.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Up or Key.Down or Key.Home or Key.End)) return;
            flyout.ShowAt(trigger);
            e.Handled = true;
        };
        int render = 0;
        void Populate(int moved = -1, int delta = 0)
        {
            int turn = ++render;
            var previous = list.Offset;
            Button? focus = null;
            rows.Children.Clear();
            var catalog = vm.Runtimes;
            var runtimes = catalog.DistinctBy(j => j.Path, JavaPaths).ToList();
            bool Current() => !token.IsCancellationRequested && !vm.JavaScanning &&
                turn == render && ReferenceEquals(catalog, vm.Runtimes);
            for (int i = 0; i < runtimes.Count; i++)
            {
                var rowIndex = i;
                var runtime = runtimes[i];
                var vendor = JavaGraphics.VendorOf(runtime.Vendor);
                var logo = new Image { Source = vendor.Logo, Width = 22, Height = 22 };
                Avalonia.Automation.AutomationProperties.SetName(logo, vendor.Name);
                var name = SingleLine($"Java {runtime.Major}  ·  {vendor.Name} {runtime.Version}", 13);
                var choice = AsyncBtn(runtime.Path, async () =>
                {
                    flyout.Hide();
                    if (Current()) await select(runtime.Path);
                });
                choice.IsEnabled = DesktopTarget.Current.MatchesArchitecture(runtime.Arch);
                choice.Classes.Clear();
                choice.Classes.Add("row");
                choice.Padding = new Thickness(6, 4);
                if (JavaPaths.Equals(runtime.Path, vm.JavaPath))
                {
                    choice.Bind(Button.BackgroundProperty, new DynamicResourceExtension("Picked"));
                    Avalonia.Automation.AutomationProperties.SetItemStatus(choice, LauncherText.Get("使用中"));
                }
                var labels = Stack(name, SingleLine(runtime.Path, 11));
                labels.Spacing = 1;
                labels.Children[1].Classes.Add("muted");
                choice.Content = Leading(logo, labels, 10);
                choice.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                var description = $"{vendor.Name} {runtime.Version}\n{runtime.Path}";
                ToolTip.SetTip(choice, description);
                Avalonia.Automation.AutomationProperties.SetName(choice, description);
                Avalonia.Automation.AutomationProperties.SetAutomationId(choice, "Java.Priority.Entry");
                void Move(int by)
                {
                    if (!Current() || rowIndex + by < 0 || rowIndex + by >= runtimes.Count) return;
                    runtimes.RemoveAt(rowIndex);
                    runtimes.Insert(rowIndex + by, runtime);
                    if (vm.PrioritizeJava(runtimes)) Populate(rowIndex + by, by);
                    else Populate();
                }
                var up = Symbol(Filled(LegacyBaseIcons.IconButtonArrowUp), "提高优先级", () => Move(-1));
                var down = Symbol(Filled(LegacyBaseIcons.IconButtonArrowDown), "降低优先级", () => Move(1));
                up.IsEnabled = rowIndex > 0;
                down.IsEnabled = rowIndex + 1 < runtimes.Count;
                var remove = Symbol(Filled(LegacyBaseIcons.IconButtonDelete), "从列表中移除", () =>
                {
                    flyout.Hide();
                    if (!Current()) return;
                    runtimes.Remove(runtime);
                    bool saved = vm.PrioritizeJava(runtimes);
                    if (saved) vm.Notify("已从列表中移除，刷新可重新检测。");
                });
                var open = Symbol(Filled(LegacyBaseIcons.IconButtonOpen), "打开文件夹", () => vm.Services.Files.OpenFolder(Path.GetDirectoryName(runtime.Path)!));
                var actions = Row(up, down, remove, open);
                Avalonia.Automation.AutomationProperties.SetAutomationId(up, "Java.Priority.Up");
                Avalonia.Automation.AutomationProperties.SetAutomationId(down, "Java.Priority.Down");
                actions.Spacing = 0;
                foreach (var action in actions.Children)
                {
                    action.Width = trigger.Bounds.Width < 310 ? 30 : 38;
                    action.Height = 34;
                    if (action is Button { Content: Control glyph }) glyph.Width = glyph.Height = 14;
                }
                // At 980 DIP the priority field is about 268 DIP wide. Keep the popup
                // anchored to the field; move the toolbar below the text on smaller hosts.
                bool stacked = list.Width < 318;
                if (stacked) actions.HorizontalAlignment = HorizontalAlignment.Right;
                Control line = stacked ? Lines(1, choice, actions) : Pair(choice, actions);
                if (line is Grid columns) columns.ColumnSpacing = 6;
                rows.Children.Add(line);
                if (moved == i) focus = delta > 0 && down.IsEnabled ? down : delta < 0 && up.IsEnabled ? up : choice;
                if (moved >= 0 && (moved == i || moved - delta == i))
                {
                    var slide = Pages.Instances.JavaReveal(line, (moved == i ? -delta : delta) * 20);
                    line.Loaded += (_, _) => slide();
                }
            }
            var add = AsyncBtn("＋   导入电脑中已有的 Java…", async () => { flyout.Hide(); await import(); });
            add.Classes.Clear();
            add.Classes.Add("row");
            add.HorizontalContentAlignment = HorizontalAlignment.Left;
            Avalonia.Automation.AutomationProperties.SetName(add, LauncherText.Get("导入电脑中已有的 Java"));
            rows.Children.Add(add);
            var type = Btn("手动输入 Java 路径…", () => { flyout.Hide(); if (Current()) manual(); });
            type.Classes.Clear();
            type.Classes.Add("row");
            type.HorizontalContentAlignment = HorizontalAlignment.Left;
            Avalonia.Automation.AutomationProperties.SetAutomationId(type, "Java.Priority.Manual");
            rows.Children.Add(type);
            if (focus != null)
                Dispatcher.UIThread.Post(() =>
                {
                    if (token.IsCancellationRequested || turn != render || !flyout.IsOpen) return;
                    list.Offset = previous;
                    focus.Focus();
                    focus.BringIntoView();
                }, DispatcherPriority.Loaded);
        }
        flyout.Opening += (_, _) =>
        {
            // Reserve the Glass flyout's border and padding. The outer shadow is transparent.
            list.Width = Math.Max(180, trigger.Bounds.Width - 10);
            Populate();
        };
        flyout.Opened += (_, _) => reveal();
        return trigger;
    }
}

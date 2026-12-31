// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using PCLCS;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private Button JavaPriority(GameSettings? local, IReadOnlyList<JavaRuntime> candidates,
        Func<string, Task> select, Func<Task> import, Action reordered)
    {
        var token = Token;
        var rows = Stack();
        rows.Spacing = 3;
        var list = Scroll(rows);
        list.MaxHeight = 300;
        var flyout = new Flyout { Content = list, FlyoutPresenterClasses = { "priority" } };
        var trigger = new Button { Classes = { "slim" }, Flyout = flyout, VerticalAlignment = VerticalAlignment.Center };
        Avalonia.Automation.AutomationProperties.SetName(trigger, "启动优先级");
        trigger.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Up or Key.Down or Key.Home or Key.End)) return;
            flyout.ShowAt(trigger);
            e.Handled = true;
        };
        void Populate()
        {
            rows.Children.Clear();
            if (local != null)
                rows.Children.Add(Btn("跟随全局设置", () =>
                {
                    flyout.Hide();
                    if (token.IsCancellationRequested) return;
                    var previous = local.Java;
                    local.Java = "";
                    if (!vm.TrySave()) { local.Java = previous; return; }
                    vm.Redraw();
                }));
            var runtimes = (local == null ? vm.Runtimes : candidates).ToList();
            for (int i = 0; i < runtimes.Count; i++)
            {
                var rowIndex = i;
                var runtime = runtimes[i];
                var vendor = JavaGraphics.VendorOf(runtime.Vendor);
                var logo = new Image { Source = vendor.Logo, Width = 22, Height = 22 };
                var name = SingleLine($"{runtime.Version}  ·  {vendor.Name}", 13);
                var choice = AsyncBtn(runtime.Path, async () =>
                {
                    flyout.Hide();
                    token.ThrowIfCancellationRequested();
                    await select(runtime.Path);
                });
                choice.IsEnabled = (local == null || runtime.Supports(vm.Selected?.Java ?? 17)) &&
                    DesktopTarget.Current.MatchesArchitecture(runtime.Arch);
                choice.Classes.Clear();
                choice.Classes.Add("row");
                choice.Padding = new Thickness(6, 4);
                var labels = Stack(name, SingleLine(runtime.Path, 11));
                labels.Spacing = 1;
                labels.Children[1].Classes.Add("muted");
                choice.Content = Leading(logo, labels, 10);
                choice.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                var description = $"{vendor.Name} {runtime.Version}\n{runtime.Path}";
                ToolTip.SetTip(choice, description);
                Avalonia.Automation.AutomationProperties.SetName(choice, description);
                void Move(int by)
                {
                    if (token.IsCancellationRequested || local != null) return;
                    runtimes.RemoveAt(rowIndex);
                    runtimes.Insert(rowIndex + by, runtime);
                    vm.PrioritizeJava(runtimes);
                    reordered();
                    Populate();
                }
                var up = Symbol(Filled(LegacyBaseIcons.IconButtonArrowUp), "提高优先级", () => Move(-1));
                var down = Symbol(Filled(LegacyBaseIcons.IconButtonArrowDown), "降低优先级", () => Move(1));
                up.IsEnabled = rowIndex > 0;
                down.IsEnabled = rowIndex + 1 < runtimes.Count;
                var remove = Symbol(Filled(LegacyBaseIcons.IconButtonDelete), "从列表中移除", () =>
                {
                    flyout.Hide();
                    if (token.IsCancellationRequested || local != null) return;
                    runtimes.Remove(runtime);
                    bool saved = vm.PrioritizeJava(runtimes);
                    vm.Redraw();
                    if (saved) vm.Notify("已从列表中移除，刷新可重新检测。");
                });
                var open = Symbol(Icon(Route.Instances), "打开文件夹", () => DesktopPaths.OpenFolder(Path.GetDirectoryName(runtime.Path)!));
                var actions = local == null ? Row(up, down, remove, open) : Row(open);
                actions.Spacing = 0;
                foreach (var action in actions.Children)
                {
                    action.Width = trigger.Bounds.Width < 310 ? 30 : 38;
                    action.Height = 34;
                    if (action is Button { Content: Control glyph }) glyph.Width = glyph.Height = 14;
                }
                var line = Pair(choice, actions);
                line.ColumnSpacing = 6;
                rows.Children.Add(line);
            }
            var add = AsyncBtn("＋   导入电脑中已有的 Java…", async () => { flyout.Hide(); await import(); });
            add.Classes.Clear();
            add.Classes.Add("row");
            add.HorizontalContentAlignment = HorizontalAlignment.Left;
            rows.Children.Add(add);
        }
        flyout.Opening += (_, _) =>
        {
            // The Fluent flyout has its own scroll viewer. Fit all actions inside the field,
            // allowing only the runtime name and path to ellipsize.
            list.Width = Math.Clamp(trigger.Bounds.Width - 12, 284, 430);
            Populate();
        };
        return trigger;
    }
}

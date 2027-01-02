// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PCLCS;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class KeybindingPages : WorkspacePage
{
    private Action? cancelBinding;

    // Both the per-instance editor and the personal settings editor capture a single physical
    // operation. The editor decides whether to stage it or commit it after a conflict check.
    internal void CaptureBinding(Button target, string title, Func<string, Task> apply, Func<Task>? reset = null)
    {
        if (TopLevel.GetTopLevel(target) is not MainWindow owner || !owner.IsActive) return;
        cancelBinding?.Invoke();
        var page = Token;
        var pane = documentHost;
        var content = body;
        var margin = content.Margin;
        var previous = target.Content;
        bool wasPrimary = target.Classes.Contains("primary");
        bool finished = false;
        IDisposable? keys = null, pointer = null;
        CancellationTokenRegistration registration = default;
        var status = SingleLine(title + "：按下新按键，Esc 取消", 12.5, true);
        ToolTip.SetTip(status, status.Text);
        var dot = new Border { Width = 6, Height = 6, CornerRadius = new(3), VerticalAlignment = VerticalAlignment.Center };
        dot.Bind(Border.BackgroundProperty, new DynamicResourceExtension("Action"));
        var badge = Surface(Leading(dot, status, 7), "Picked", 9, false);
        badge.Height = 32;
        badge.Padding = new(10, 0, 11, 0);
        badge.MaxWidth = 360;
        var actions = Row();
        actions.Spacing = 2;
        var dock = new GlassPanel
        {
            Child = Pair(badge, actions), CornerRadius = new(14), Padding = new(6, 5),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new(12, 0, 12, 18), ZIndex = 12
        };
        void Command(string label, string glyph, Action click)
        {
            var command = Btn(label, click);
            command.Classes.Clear();
            command.Classes.Add("segment");
            command.Height = 32;
            command.Padding = new(8, 0);
            var icon = Glyph(glyph);
            icon.Width = icon.Height = 14;
            icon.Margin = default;
            var caption = SingleLine(label, 13);
            command.Content = Row(icon, caption);
            AutomationProperties.SetName(command, label);
            ToolTip.SetTip(command, label);
            void Resize() => caption.IsVisible = pane.Bounds.Width >= (reset == null ? 415 : 510);
            dock.SizeChanged += (_, _) => Resize();
            Resize();
            actions.Children.Add(command);
        }
        Command("取消绑定", Filled(LegacyBaseIcons.IconButtonDelete), () => Complete("key.keyboard.unknown"));
        if (reset != null) Command("恢复默认", ReloadIcon, () =>
        {
            if (finished) return;
            Cancel();
            if (!page.IsCancellationRequested) _ = Guard(reset);
        });
        Command("取消修改", Filled(LegacyBaseIcons.IconButtonCross), Cancel);
        target.Content = LauncherText.Get("请按键…");
        target.Classes.Set("primary", true);
        content.Margin = new(margin.Left, margin.Top, margin.Right, margin.Bottom + 80);
        pane.Children.Add(dock);
        var pose = new Pose(dock);
        pose.Apply(0, 14, .96);
        new Motion(dock, 0, .24, .86, value => pose.Apply(value, (1 - value) * 14, .96 + .04 * value))
            .To(1, !Data.Motion);

        void LostWindow(object? sender, EventArgs args) => Cancel();
        void Detached(object? sender, VisualTreeAttachmentEventArgs args) => Cancel();
        void Cancel()
        {
            if (finished) return;
            finished = true;
            cancelBinding = null;
            keys?.Dispose();
            pointer?.Dispose();
            registration.Dispose();
            owner.Deactivated -= LostWindow;
            target.DetachedFromVisualTree -= Detached;
            target.Content = previous;
            target.Classes.Set("primary", wasPrimary);
            content.Margin = margin;
            pane.Children.Remove(dock);
        }
        void Complete(string value)
        {
            if (finished) return;
            // Stop listening before the conflict confirmation opens.
            Cancel();
            if (!page.IsCancellationRequested) _ = Guard(() => apply(value));
        }

        // Class handlers run before the main window's tunnel shortcuts (F5, Esc and mouse back).
        // Keep them scoped to this one window and remove them on every exit, including navigation.
        cancelBinding = Cancel;
        owner.Deactivated += LostWindow;
        target.DetachedFromVisualTree += Detached;
        keys = InputElement.KeyDownEvent.AddClassHandler<MainWindow>((sender, e) =>
        {
            if (sender != owner || finished || page.IsCancellationRequested) return;
            e.Handled = true;
            if (e.Key == Key.Escape) { Cancel(); return; }
            string? key = KeyboardName(e.Key, e.PhysicalKey);
            if (key != null) Complete("key.keyboard." + key);
            else vm.Notify("暂不支持这个按键，请选择其他键。");
        }, RoutingStrategies.Tunnel, true);
        pointer = InputElement.PointerPressedEvent.AddClassHandler<MainWindow>((sender, e) =>
        {
            if (sender != owner || finished || page.IsCancellationRequested) return;
            if (e.Source is Visual hit && hit.GetSelfAndVisualAncestors().Contains(dock)) return;
            var value = e.GetCurrentPoint(owner).Properties.PointerUpdateKind switch
            {
                PointerUpdateKind.LeftButtonPressed => "left",
                PointerUpdateKind.RightButtonPressed => "right",
                PointerUpdateKind.MiddleButtonPressed => "middle",
                PointerUpdateKind.XButton1Pressed => "4",
                PointerUpdateKind.XButton2Pressed => "5",
                _ => null
            };
            e.Handled = true;
            if (value != null) Complete("key.mouse." + value);
        }, RoutingStrategies.Tunnel, true);
        registration = page.Register(() =>
        {
            if (Dispatcher.UIThread.CheckAccess()) Cancel();
            else Dispatcher.UIThread.Post(Cancel);
        });
    }

    // Keep persisted names compatible with KeybindingPageController.KeyboardName.
    internal static string? KeyboardName(Key key, PhysicalKey physical = PhysicalKey.None)
    {
        if (physical == PhysicalKey.NumPadEnter) return "keypad.enter";
        if (key >= Key.A && key <= Key.Z || key >= Key.F1 && key <= Key.F24)
            return key.ToString().ToLowerInvariant();
        if (key >= Key.D0 && key <= Key.D9) return ((int)key - (int)Key.D0).ToString();
        if (key >= Key.NumPad0 && key <= Key.NumPad9) return "keypad." + ((int)key - (int)Key.NumPad0);
        return key switch
        {
            Key.Space => "space", Key.Return => "enter", Key.Tab => "tab", Key.Back => "backspace",
            Key.LeftCtrl => "left.control", Key.RightCtrl => "right.control",
            Key.LeftShift => "left.shift", Key.RightShift => "right.shift",
            Key.LeftAlt => "left.alt", Key.RightAlt => "right.alt",
            Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.Insert or Key.Delete =>
                key.ToString().ToLowerInvariant(),
            Key.PageUp => "page.up", Key.PageDown => "page.down",
            Key.OemMinus => "minus", Key.OemPlus => "equal", Key.Oem1 => "semicolon",
            Key.Oem2 => "slash", Key.Oem3 => "grave.accent", Key.Oem4 => "left.bracket",
            Key.Oem5 or Key.OemBackslash => "backslash", Key.Oem6 => "right.bracket",
            Key.Oem7 => "apostrophe", Key.OemComma => "comma", Key.OemPeriod => "period",
            Key.Capital => "caps.lock", Key.NumLock => "num.lock", Key.Scroll => "scroll.lock",
            Key.LWin => "left.win", Key.RWin => "right.win", Key.Apps => "menu",
            Key.Pause => "pause", Key.Snapshot => "print.screen", Key.Add => "keypad.add",
            Key.Subtract => "keypad.subtract", Key.Multiply => "keypad.multiply",
            Key.Divide => "keypad.divide", Key.Decimal => "keypad.decimal",
            _ => null
        };
    }
}

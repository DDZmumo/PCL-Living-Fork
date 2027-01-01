// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;
using PCLLF.UI.Shared;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    // Keep test-only navigation out of the released workbench.
    private static async Task CheckGallery(Window owner)
    {
        var input = ControlParts.Input("输入实例名称");
        var note = new TextBlock { Text = "请输入名称" };
        var progress = new ProgressBar { Minimum = 0, Maximum = 1, Height = 6 };
        var select = new ComboBox { ItemsSource = new[] { "浅色", "深色" }, SelectedIndex = 1 };
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int clicks = 0, ticks = 0;
        var command = ControlParts.Command("应用", async () =>
        {
            clicks++;
            note.Text = "正在处理";
            await release.Task;
            note.Text = "已应用";
        }, true);
        command.IsEnabled = false;
        input.TextChanged += (_, _) =>
        {
            command.IsEnabled = !string.IsNullOrWhiteSpace(input.Text);
            note.Text = command.IsEnabled ? "就绪" : "请输入名称";
        };
        var list = new ViewportList<string>(name => new TextBlock { Text = name, Height = 30 })
        {
            ItemsSource = Enumerable.Range(1, 1000).Select(i => $"实例 {i}").ToArray()
        };
        var page = new StackPanel { Spacing = 10, Margin = new Thickness(20) };
        var card = ControlParts.Surface(page);
        var host = new Window
        {
            Title = "Avalonia 公共控件", Width = 440, Height = 470, Content = card,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            RequestedThemeVariant = ThemeVariant.Dark
        };
        var motion = new Motion(progress, 0, .20, .88, v => { ticks++; progress.Value = Motion.Unit(v); });
        select.SelectionChanged += (_, _) => host.RequestedThemeVariant = select.SelectedIndex == 0 ? ThemeVariant.Light : ThemeVariant.Dark;
        var popup = ControlParts.Surface(new TextBlock { Text = "确认保存当前实例？", Margin = new Thickness(12) }, "Sheet");
        popup.IsVisible = false;
        var show = ControlParts.Command("确认面板", () => { popup.IsVisible = !popup.IsVisible; return Task.CompletedTask; });
        var tabs = new TabControl { Height = 150, ItemsSource = new[]
        {
            new TabItem { Header = "实例", Content = new ScrollViewer { Content = list, Height = 96 } },
            new TabItem { Header = "提示", Content = new TextBlock { Text = "按 Enter 应用" } }
        }};
        page.Children.AddRange([input, select, progress, command, note, tabs, show, popup]);
        host.Show(owner);
        try
        {
            await Task.Delay(300);
            Snapshot(host, "controls-dark");
            Check(!command.IsEnabled && !command.Focus(), "disabled button cannot focus");
            Check(input.Focus(NavigationMethod.Tab), "keyboard focus");
            var dark = card.Background;
            select.SelectedIndex = 0;
            await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
            Check(host.ActualThemeVariant == ThemeVariant.Light && !Equals(dark, card.Background), "live theme change");
            input.Text = "新实例";
            await Until(() => command.IsEnabled, "valid input");
            Check(command.Focus(NavigationMethod.Tab), "tab to command");
            command.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Check(clicks == 1 && !command.IsEnabled, "keyboard invoke and busy state");
            command.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(clicks == 1, "no duplicate submission");
            release.TrySetResult();
            await Until(() => command.IsEnabled && note.Text == "已应用", "complete once");
            var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var operationComplete = false;
            var guarded = ControlParts.Command("处理中", async () => { await pending.Task; operationComplete = true; });
            page.Children.Add(guarded);
            guarded.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(!guarded.IsEnabled, "busy override disabled");
            guarded.IsEnabled = false;
            pending.SetResult();
            await Until(() => operationComplete, "busy operation finished");
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Check(!guarded.IsEnabled, "busy completion must preserve a later disabled state");
            guarded.IsEnabled = true;
            Check(guarded.IsEnabled, "busy override released");
            page.Children.Remove(guarded);
            show.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(popup.IsVisible, "confirmation panel");
            host.UpdateLayout();
            Snapshot(host, "controls-light");
            await CheckRecycledImage(page);
            tabs.SelectedIndex = 1;
            motion.To(1);
            await Task.Delay(50);
            motion.To(0);
            await Until(() => progress.Value < .01, "reverse motion");
            motion.To(1);
            await Task.Delay(25);
        }
        finally { host.Close(); }
        var finished = ticks;
        await Task.Delay(200);
        Check(ticks == finished, "animation after detach");
        Console.WriteLine("PASS shared controls, live theme, keyboard, focus, validation, busy, notification, reverse and detach");
    }

    private static async Task CheckRecycledImage(StackPanel page)
    {
        var old = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var image = new Image { Width = 24, Height = 24 };
        CancellationToken first = default;
        int requests = 0;
        ViewportImage.Load(image, default, ct =>
        {
            if (++requests != 1) return Task.FromResult<byte[]?>(TestIcon());
            first = ct;
            return old.Task;
        });
        Check(requests == 0, "unattached image requested");
        page.Children.Add(image);
        page.Children.Remove(image);
        Check(first.IsCancellationRequested, "cancel image on detach");
        page.Children.Add(image);
        var current = image.Source;
        Check(requests == 2 && current != null, "reattach loads new image");
        old.SetResult(TestIcon());
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Check(ReferenceEquals(current, image.Source), "late icon must not overwrite a recycled row");
        page.Children.Remove(image);
        Check(image.Source == null, "clear image reference");
    }
}

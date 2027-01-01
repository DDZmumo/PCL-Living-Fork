// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using PCLCS;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using static PCLLF.Modern.WorkspaceControls;
using static PCLLF.Modern.WorkspaceLayout;

namespace PCLLF.Modern;

internal abstract partial class WorkspacePage
{
    internal GlassPanel Frost(bool arrow = false)
    {
        bool plain = Data.VisualMode == 2;
        return new GlassPanel
        {
            Backdrop = GlassBackdrop.Heading, Edge = false, IsHitTestVisible = false,
            CornerRadius = new CornerRadius(arrow ? plain ? 18 : 26 : plain ? 9 : 14),
            Margin = arrow ? new Thickness(plain ? 0 : -8) :
                plain ? new Thickness(-7, 0) : new Thickness(-14, -6, -16, -6),
            Effect = plain ? null : new BlurEffect { Radius = 10 }
        };
    }
    internal void Add(params Control[] controls)
    {
        foreach (var control in controls)
        {
            bool bare = control is GlassPanel or StackPanel { Orientation: Orientation.Vertical };
            body.Children.Add(bare ? control : new GlassPanel { Child = control, Padding = new Thickness(14, 10) });
        }
    }

    internal async Task Guard(Func<Task> action)
    {
        var token = Token;
        try { await action(); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            var cause = ex.GetBaseException();
            vm.Notify(Data.DebugDetails ? $"{cause.GetType().Name} · {cause.Message}" : cause.Message, GlassToastKind.Error);
        }
    }

    internal Button Btn(string label, Action click, bool primary = false) =>
        AsyncBtn(label, () => { click(); return Task.CompletedTask; }, primary);

    internal Button AsyncBtn(string label, Func<Task> click, bool primary = false) =>
        UI.Shared.ControlParts.Command(LauncherText.Get(label), () => Guard(click), primary);

    internal Button Nav(string label, Route target) => Btn(label, () => Go(target));
    internal Button Tab(string label, bool chosen, Action action)
    {
        var b = Btn(label, action);
        b.Classes.Remove("slim");
        b.Classes.Add("tab");
        if (chosen) b.Classes.Add("chosen");
        b.Content = SingleLine(label);
        ToolTip.SetTip(b, label);
        return b;
    }
    internal void Enter(TextBox box, Func<Task> submit) => box.KeyDown += async (_, e) =>
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await Guard(submit);
    };

    internal CheckBox Check(string label, bool value, Action<bool> set)
    {
        var toggle = new CheckBox { Content = LauncherText.Get(label), IsChecked = value };
        toggle.IsCheckedChanged += (_, _) => { set(toggle.IsChecked == true); vm.Save(); };
        return toggle;
    }

    internal async Task<string?> Pick(string title, params string[] patterns)
    {
        var token = Token;
        var list = await TopLevel.GetTopLevel(deck)!.StorageProvider.OpenFilePickerAsync(new()
        {
            Title = title, FileTypeFilter = [new FilePickerFileType(title) { Patterns = patterns }]
        });
        token.ThrowIfCancellationRequested();
        return list.FirstOrDefault()?.TryGetLocalPath();
    }

    internal async Task Copy(string value)
    {
        var clipboard = TopLevel.GetTopLevel(deck)?.Clipboard ?? throw new IOException("剪贴板不可用。");
        await clipboard.SetTextAsync(value);
        vm.Notify("已复制到剪贴板。");
    }

    internal void Open(string path)
    {
        Directory.CreateDirectory(path);
        vm.Services.Files.OpenFolder(path);
    }

    internal void Visit(string url) => vm.Services.Files.Visit(url);

    public static Task<bool> ConfirmAsync(Window owner, string title, string message) => ConfirmAsync(owner, title, message, true);

    internal static async Task<bool> ConfirmDemoAsync(MainWindow owner)
    {
        var message = MessageText(LauncherText.Get("你必须先登录正版账号，才能进行离线登录！"));
        var purchase = new Button { Content = LauncherText.Get("购买正版") };
        var panel = Stack(message);
        using var decision = new CancellationTokenSource();
        purchase.Click += (_, _) =>
        {
            const string address = "https://www.xbox.com/zh-cn/games/store/minecraft-java-bedrock-edition-for-pc/9nxp44l49shj";
            try { owner.Services.Files.Visit(address); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or NotSupportedException)
            {
                message.Text = LauncherText.Get("无法打开浏览器") + " · " + LauncherText.Get("请复制下方地址，在浏览器中打开。");
                if (panel.Children.Count == 1) panel.Children.Add(new TextBox { Text = address, IsReadOnly = true });
                return;
            }
            decision.Cancel();
        };
        // Keep the explicit choice identifiable to desktop accessibility tools.
        var oldTitle = owner.Title;
        var caption = LauncherText.Get("正版验证");
        try
        {
            owner.Title = caption;
            return await owner.ShowPanelAsync(caption, panel, "试玩", cancellation: decision.Token,
                extra: purchase, cancelLabel: "返回");
        }
        finally { if (owner.Title == caption) owner.Title = oldTitle; }
    }

    internal static Task<bool> ConfirmAsync(Window owner, string title, string message, bool canCancel) =>
        owner is MainWindow main ? main.ShowMessageAsync(title, message, canCancel) : Task.FromResult(false);

    internal static SelectableTextBlock MessageText(string message) => new()
    {
        Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 14, Margin = new Thickness(0, 0, 0, 6)
    };

    internal static GlassDialogCard MessageCard(string title, Control body, Panel actions, bool stretch = false)
    {
        var label = Text(title, 21, true);
        label.Margin = new Thickness(2, 0, 2, 15);
        var scroll = stretch ? body : Scroll(body);
        if (!stretch) scroll.Classes.Add("messageScroll");
        var layout = new Grid { RowDefinitions = new("Auto,*,Auto") };
        Grid.SetRow(scroll, 1);
        Grid.SetRow(actions, 2);
        actions.Margin = new Thickness(0, 12, 0, 0);
        foreach (var command in actions.Children.OfType<Button>())
        {
            command.Classes.Add("slim");
            command.MinWidth = 88;
            command.Padding = new Thickness(13, 0);
            command.Margin = new Thickness(8, 5, 0, 0);
        }
        layout.Children.AddRange([label, scroll, actions]);
        return new GlassDialogCard(layout);
    }
}
